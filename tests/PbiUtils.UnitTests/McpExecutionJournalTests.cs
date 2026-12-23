// FilePath    : pbi-utils\tests\PbiUtils.UnitTests\McpExecutionJournalTests.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 以隔离文件验证 MCP 提交账本、未知阻塞、人工核销修订与重置保护.

using PbiUtils.Infrastructure.Storage;
using PbiUtils.Infrastructure.Execution;
using System.Text.Json;
using PbiUtils.Core;
using PbiUtils.Infrastructure;
using PbiUtils.Infrastructure.Mcp;
using Xunit;

namespace PbiUtils.UnitTests;

public sealed class McpExecutionJournalTests : IDisposable
{
    private readonly string temporary = Path.Combine(Path.GetTempPath(), "pbi-mcp-receipts-" + Guid.NewGuid().ToString("N"));
    private string Root => Path.Combine(temporary, ".pbi-utils");
    private static readonly JsonElement Parameters = JsonSerializer.SerializeToElement(new { level = "private-input-value" });

    /// <summary>持久阶段先于外部副作用, 完成后只保存摘要并拒绝相同运行重放.</summary>
    [Fact]
    public void CompletedExecutionIsDurableAndNeverStoresParameters()
    {
        var journal = new ExecutionJournal(Root);
        var id = Guid.NewGuid().ToString("N");
        using (var execution = journal.Prepare(id, "logging.save", Parameters, "workspace"))
        {
            var path = Path.Combine(Root, "mcp", "executions", id + ".json");
            Assert.Contains("prepared", File.ReadAllText(path));
            Assert.DoesNotContain("private-input-value", File.ReadAllText(path));
            Assert.Equal("USER_DATA_BUSY", Assert.Throws<AppException>(() => journal.List()).Code);
            execution.CommitStarted();
            execution.CommitStarted();
            Assert.Contains("commit_started", File.ReadAllText(path));
            execution.Finish(true);
        }
        var record = Assert.Single(new ExecutionJournal(Root).List());
        Assert.Equal("completed", record.Record.State);
        Assert.True(record.Record.CommitStarted);
        journal.RequireResetSafe();
        Assert.Equal("RUN_ALREADY_EXECUTED", Assert.Throws<AppException>(() => journal.Prepare(id, "logging.save", Parameters, "workspace")).Code);
    }

    /// <summary>中断提交跨实例阻止新副作用和重置, 首个删除前保留其他用户数据.</summary>
    [Fact]
    public async Task UnknownCommitBlocksFutureWritesAndResetAcrossInstances()
    {
        var journal = new ExecutionJournal(Root);
        using (var execution = journal.Prepare(Guid.NewGuid().ToString("N"), "logging.save", Parameters, "workspace")) execution.CommitStarted();
        var preserved = Path.Combine(Root, "preserved.txt");
        await File.WriteAllTextAsync(preserved, "untouched");
        var restarted = new ExecutionJournal(Root);
        Assert.Equal("EXECUTION_NEEDS_VERIFICATION", Assert.Throws<AppException>(() => restarted.Prepare(Guid.NewGuid().ToString("N"), "logging.save", Parameters, "other-workspace")).Code);
        Assert.Equal("EXECUTION_NEEDS_VERIFICATION", (await Assert.ThrowsAsync<AppException>(() => new UserDataReset(Root).ResetAsync(default))).Code);
        Assert.Equal("untouched", await File.ReadAllTextAsync(preserved));
    }

    /// <summary>重启后可重新连接核验并查看日志, 不解除原回执, 不允许模型、文件写入或重置.</summary>
    [Fact]
    public void PendingModelAllowsInspectionWithoutReleasingWrites()
    {
        var journal = new ExecutionJournal(Root);
        using (var edit = journal.Prepare(Guid.NewGuid().ToString("N"), "model.edit", Parameters, "workspace"))
        {
            edit.CommitStarted();
            edit.Finish(false, "DESKTOP_SAVE_FAILED");
        }
        var original = Assert.Single(journal.List());
        var restarted = new ExecutionJournal(Root);
        foreach (var method in new[] { "project.connectLocal", "logging.openDirectory", "project.disconnect" })
        {
            using var inspection = restarted.Prepare(Guid.NewGuid().ToString("N"), method, Parameters, "application");
            inspection.CommitStarted();
            inspection.Finish(true);
        }
        Assert.Contains(original, restarted.List());
        foreach (var method in new[] { "model.edit", "configuration.apply", "sample.generate", "project.openPath" })
            Assert.Equal("EXECUTION_NEEDS_VERIFICATION", Assert.Throws<AppException>(() =>
                restarted.Prepare(Guid.NewGuid().ToString("N"), method, Parameters, "other")).Code);
        Assert.Equal("EXECUTION_NEEDS_VERIFICATION", Assert.Throws<AppException>(restarted.RequireResetSafe).Code);
    }

    /// <summary>已停用操作的磁盘回执仍可核验并解除阻塞, 该操作不能获得新回执.</summary>
    [Theory]
    [InlineData("change_apply")]
    [InlineData("calendar.savePreferences")]
    [InlineData("documentation.refresh")]
    public void RetiredOperationReceiptCanBeReviewedButCannotBeIssued(string method)
    {
        var journal = new ExecutionJournal(Root);
        var id = Guid.NewGuid().ToString("N");
        Assert.Equal("INVALID_RECEIPT", Assert.Throws<AppException>(() => journal.Prepare(id, method, Parameters, "workspace")).Code);
        var directory = Directory.CreateDirectory(Path.Combine(Root, "mcp", "executions")).FullName;
        var record = new ExecutionRecord(1, id, method, new string('a', 64), "local-files", "commit_started", true, null, DateTimeOffset.UtcNow);
        File.WriteAllText(Path.Combine(directory, id + ".json"), JsonSerializer.Serialize(record, JsonSerializerOptions.Web));
        var observed = Assert.Single(journal.List());
        Assert.Equal("EXECUTION_NEEDS_VERIFICATION", Assert.Throws<AppException>(journal.RequireResetSafe).Code);
        Assert.Equal("EXECUTION_NEEDS_VERIFICATION", Assert.Throws<AppException>(() => journal.Prepare(Guid.NewGuid().ToString("N"), "logging.save", Parameters, "workspace")).Code);
        journal.Resolve(id, observed.RecordDigest, "verified-not-applied", new string('b', 64));
        journal.RequireResetSafe();
    }

    /// <summary>只按实际业务和已证实的失败阶段组合结案, 其他提交异常跨重启保持阻断.</summary>
    [Theory]
    [InlineData("model.edit", "DESKTOP_SAVE_ROLLED_BACK", true)]
    [InlineData("model.edit", "CHANGE_ROLLED_BACK", true)]
    [InlineData("configuration.apply", "CHANGE_ROLLED_BACK", true)]
    [InlineData("configuration_apply", "CHANGE_ROLLED_BACK", true)]
    [InlineData("configuration_apply", "DESKTOP_SAVE_ROLLED_BACK", false)]
    [InlineData("model.edit", "RESTORE_REQUIRED", false)]
    [InlineData("logging.save", "CHANGE_ROLLED_BACK", false)]
    [InlineData("model.save", "DESKTOP_SAVE_ROLLED_BACK", true)]
    [InlineData("configuration.apply", "DESKTOP_SAVE_ROLLED_BACK", true)]
    [InlineData("configuration.complete", "DESKTOP_SAVE_ROLLED_BACK", true)]
    [InlineData("logging.save", "DESKTOP_SAVE_ROLLED_BACK", false)]
    [InlineData("model.edit", "DESKTOP_SAVE_FAILED", false)]
    [InlineData("configuration.apply", "EXECUTION_NEEDS_VERIFICATION", false)]
    [InlineData("model.exportTables", "EXPORT_DESTINATION_CHANGED", true)]
    [InlineData("model.exportTables", "EXPORT_NOT_PUBLISHED", true)]
    [InlineData("model.exportTables", "EXPORT_PUBLISHED_CLEANUP_FAILED", true)]
    [InlineData("model.exportTables", "EXPORT_RESTORE_CONFLICT", false)]
    [InlineData("scaffold.create", "SCAFFOLD_NOT_PUBLISHED", true)]
    [InlineData("scaffold_create", "SCAFFOLD_NOT_PUBLISHED", true)]
    [InlineData("udf.catalogRefresh", "UDF_CATALOG_CLEANUP_FAILED", true)]
    [InlineData("udf_local_update", "UDF_LOCAL_IMAGE_CLEANUP_FAILED", true)]
    [InlineData("udf.localDelete", "UDF_LOCAL_IMAGE_CLEANUP_FAILED", true)]
    [InlineData("udf.localSave", "UDF_LOCAL_ROLLED_BACK", true)]
    [InlineData("udf.localExport", "UDF_EXPORT_FAILED", true)]
    [InlineData("udf_local_export", "UDF_EXPORT_FAILED", true)]
    [InlineData("udf.localExport", "UDF_EXPORT_CLEANUP_FAILED", true)]
    [InlineData("udf_local_export", "UDF_EXPORT_CLEANUP_FAILED", true)]
    [InlineData("udf.localExport", "UDF_EXPORT_RECOVERY_REQUIRED", false)]
    [InlineData("udf_local_export", "UDF_EXPORT_RECOVERY_REQUIRED", false)]
    [InlineData("udf.localSave", "UDF_EXPORT_FAILED", false)]
    [InlineData("logging.openDirectory", "DIRECTORY_UNAVAILABLE", true)]
    [InlineData("scaffold.openTemplates", "DIRECTORY_UNAVAILABLE", false)]
    [InlineData("ui.saveSettings", "USER_DATA_REPLACE_DENIED", true)]
    [InlineData("remote.mutate", "USER_DATA_REPLACE_DENIED", true)]
    [InlineData("model.edit", "USER_DATA_REPLACE_DENIED", false)]
    public void OnlyConfirmedBusinessFailuresReleaseWrites(string method, string code, bool known)
    {
        using (var execution = new ExecutionJournal(Root).Prepare(Guid.NewGuid().ToString("N"), method, Parameters, "workspace"))
        {
            execution.CommitStarted();
            execution.Finish(false, code);
        }
        var restarted = new ExecutionJournal(Root);
        var record = Assert.Single(restarted.List()).Record;
        Assert.True(record.CommitStarted);
        Assert.Equal(code, record.ErrorCode);
        Assert.Equal(known ? "failed" : "needs_verification", record.State);
        if (known) restarted.RequireResetSafe();
        else Assert.Equal("EXECUTION_NEEDS_VERIFICATION", Assert.Throws<AppException>(restarted.RequireResetSafe).Code);
    }

    /// <summary>跨重启只允许原目标核验, 回读期间人工核销与其他写入不能越过租约.</summary>
    [Fact]
    public void PendingReadRequiresOriginalWorkspaceAndRetainsJournalLock()
    {
        var id = Guid.NewGuid().ToString("N");
        using (var execution = new ExecutionJournal(Root).Prepare(id, "configuration.apply", Parameters, "workspace"))
            execution.CommitStarted();
        var restarted = new ExecutionJournal(Root);
        var original = Assert.Single(restarted.List());
        Assert.Equal("EXECUTION_NEEDS_VERIFICATION", Assert.Throws<AppException>(() => restarted.AcquirePendingModelRead("other")).Code);
        using (var lease = restarted.AcquirePendingModelRead("workspace"))
        {
            Assert.NotNull(lease);
            Assert.Throws<AppException>(() => restarted.Resolve(id, original.RecordDigest, "verified-complete", new string('a', 64)));
        }
        Assert.Equal(original, Assert.Single(restarted.List()));
        Assert.Equal("EXECUTION_NEEDS_VERIFICATION", Assert.Throws<AppException>(restarted.RequireResetSafe).Code);
        restarted.Resolve(id, original.RecordDigest, "verified-complete", new string('a', 64));
        Assert.Null(restarted.AcquirePendingModelRead("workspace"));
    }

    /// <summary>人工核验必须匹配审阅修订和证据摘要, 保留原始未知状态且只解除阻塞.</summary>
    [Fact]
    public void ManualReviewKeepsOriginalUnknownFactsAndRejectsStaleReview()
    {
        var journal = new ExecutionJournal(Root);
        using (var execution = journal.Prepare(Guid.NewGuid().ToString("N"), "logging.save", Parameters, "workspace"))
        { execution.CommitStarted(); execution.Finish(false, "CONTROLLED_FAILURE"); }
        var current = Assert.Single(journal.List());
        Assert.Equal("RECEIPT_CONFLICT", Assert.Throws<AppException>(() => journal.Resolve(current.Record.ExecutionId, new string('a', 64), "verified-complete", new string('b', 64))).Code);
        var reviewed = journal.Resolve(current.Record.ExecutionId, current.RecordDigest, "verified-complete", new string('b', 64));
        Assert.Equal("needs_verification", reviewed.Record.State);
        Assert.Equal("CONTROLLED_FAILURE", reviewed.Record.ErrorCode);
        Assert.Equal("verified-complete", reviewed.Record.ReviewOutcome);
        Assert.NotEqual(current.RecordDigest, reviewed.RecordDigest);
        journal.RequireResetSafe();
        Assert.Equal("RECEIPT_REVIEW_NOT_ALLOWED", Assert.Throws<AppException>(() => journal.Resolve(current.Record.ExecutionId, reviewed.RecordDigest, "verified-not-applied", new string('c', 64))).Code);
        using var next = journal.Prepare(Guid.NewGuid().ToString("N"), "logging.save", Parameters, "workspace");
        next.Finish(false, "CANCELLED");
    }

    /// <summary>取消准备未触发提交不形成未知事实; 损坏记录不得以空列表掩盖.</summary>
    [Fact]
    public void PreparedCancellationIsSafeButCorruptionBlocksTheWholeJournal()
    {
        var journal = new ExecutionJournal(Root);
        using (var execution = journal.Prepare(Guid.NewGuid().ToString("N"), "logging.save", Parameters, "workspace")) execution.Finish(false, "CANCELLED");
        journal.RequireResetSafe();
        var path = Path.Combine(Root, "mcp", "executions", Guid.NewGuid().ToString("N") + ".json");
        File.WriteAllText(path, "not-json");
        Assert.Equal("INVALID_RECEIPT", Assert.Throws<AppException>(() => journal.List()).Code);
        Assert.Equal("INVALID_RECEIPT", Assert.Throws<AppException>(() => journal.RequireResetSafe()).Code);
        Assert.Equal("not-json", File.ReadAllText(path));
    }

    /// <summary>业务回读既有未知结果时本次没有提交回调, 仍须跨实例阻止写入和首次重置删除.</summary>
    [Fact]
    public async Task RecoveredPendingResultWithoutNewCommitStillBlocksReset()
    {
        var journal = new ExecutionJournal(Root);
        using (var execution = journal.Prepare(Guid.NewGuid().ToString("N"), "scaffold_create", Parameters, "workspace"))
            execution.FinishNeedsVerification("GIT_INIT_NEEDS_VERIFICATION");
        var record = Assert.Single(journal.List()).Record;
        Assert.Equal("needs_verification", record.State);
        Assert.False(record.CommitStarted);
        Assert.Equal("GIT_INIT_NEEDS_VERIFICATION", record.ErrorCode);
        var preserved = Path.Combine(Root, "preserved.txt");
        await File.WriteAllTextAsync(preserved, "untouched");
        Assert.Equal("EXECUTION_NEEDS_VERIFICATION", (await Assert.ThrowsAsync<AppException>(() => new UserDataReset(Root).ResetAsync(default))).Code);
        Assert.Equal("untouched", await File.ReadAllTextAsync(preserved));
    }

    /// <summary>确定失败保留提交事实及稳定原因, 无需将已知 Git 故障误当未知提交或人工核销.</summary>
    [Fact]
    public void KnownFailurePreservesCommitFactsWithoutBlockingOrAllowingManualReview()
    {
        var journal = new ExecutionJournal(Root);
        using (var execution = journal.Prepare(Guid.NewGuid().ToString("N"), "scaffold_create", Parameters, "workspace"))
        { execution.CommitStarted(); execution.FinishKnownFailure("GIT_INIT_FAILED"); }
        var current = Assert.Single(journal.List());
        Assert.Equal("failed", current.Record.State);
        Assert.True(current.Record.CommitStarted);
        Assert.Equal("GIT_INIT_FAILED", current.Record.ErrorCode);
        journal.RequireResetSafe();
        Assert.Equal("RECEIPT_REVIEW_NOT_ALLOWED", Assert.Throws<AppException>(() => journal.Resolve(current.Record.ExecutionId,
            current.RecordDigest, "verified-complete", new string('a', 64))).Code);
        using var next = journal.Prepare(Guid.NewGuid().ToString("N"), "scaffold_create", Parameters, "workspace");
        next.Finish(false, "CANCELLED");
    }

    /// <summary>只释放本测试创建的随机隔离目录, 不操作实际应用用户数据.</summary>
    public void Dispose() { if (Directory.Exists(temporary)) Directory.Delete(temporary, true); }
}
