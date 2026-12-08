// FilePath    : pbi-utils\src\PbiUtils.Infrastructure\Projects\ChangeWorkspace.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 离线 PBIP 在私有 staging 核验当前模型编辑, 并通过可回滚文件事务提交.

using PbiUtils.Infrastructure.Storage;
using PbiUtils.Infrastructure.Models.Pbip;
using PbiUtils.Infrastructure.Models;
using PbiUtils.Infrastructure.Diagnostics;
using PbiUtils.Application.Models.Editing;
using PbiUtils.Application.Models;
using PbiUtils.Application.Logging;
using System.Collections.Concurrent;
using System.Text;
using PbiUtils.Application;
using PbiUtils.Core;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using TOM = Microsoft.AnalysisServices.Tabular;
using PbiUtils.Infrastructure.Scaffolding;
using static PbiUtils.Infrastructure.Projects.ChangeWorkspaceFiles;

using PbiUtils.Infrastructure.Models.Configuration;

namespace PbiUtils.Infrastructure.Projects;

/// <summary>在 staging 准备模型草稿的变更, 通过文件事务更新当前 PBIP.</summary>
public sealed partial class ChangeWorkspace(string? userDirectory = null, ILogger<ChangeWorkspace>? logger = null) : IModelEditWorkspace, IDisposable
{
    private readonly ILogger log = logger ?? NullLogger<ChangeWorkspace>.Instance;
    private sealed record Prepared(string Source, string Staging, PbipTransactionScope Scope, Dictionary<string, string> Before,
        Dictionary<string, string> After, IReadOnlyList<FileChange> Changes, TableDeleteBatch[] DateBatches);
    private readonly ConcurrentDictionary<string, Prepared> prepared = new();
    private readonly ProjectService projects = new(new ProjectReader());

    /// <summary>在同卷私有目录应用已冻结的编辑批次, 绑定完整源文件清单, 供本轮事务提交.</summary>
    /// <param name="baseline">已读取的当前 PBIP 入口及完整模型基线.</param>
    /// <param name="edits">已在内存校验的模型编辑及冻结配置资产.</param>
    /// <param name="token">准备、复制及清单复核期间的取消令牌.</param>
    /// <returns>当前工作区持有的临时事务标识.</returns>
    /// <exception cref="AppException">模型基线已变化、路径不安全或资产校验失败.</exception>
    internal async Task<string> PrepareAsync(ProjectSnapshot baseline, IReadOnlyList<ModelEditRequest> edits, CancellationToken token)
    {
        var fresh = await AssertBaselineAsync(baseline, token);
        var dateBatches = edits.Where(edit => edit.Operation == TableDeleteBatch.RemoveLocalDateTables)
            .Select(edit => TableDeleteBatch.Parse(edit.Value)).ToArray();
        foreach (var batch in dateBatches) batch.RequireReportClear(fresh.Model);
        var entry = Path.GetFullPath(baseline.ProjectPath);
        var source = PbipProjectLayout.ProjectRoot(entry);
        var scope = PbipTransactionScope.Bind(fresh, source);
        var parent = Path.GetDirectoryName(source) ?? throw new AppException("INVALID_OUTPUT", "工程根需要可创建临时目录的父目录");
        CheckNoLinks(parent);
        var before = scope.Inventory(source, token);
        var id = Guid.NewGuid().ToString("N");
        // 同卷临时目录仅在本轮事务中使用.
        var staging = Path.Combine(parent, ".pbi-utils-stage-" + id);
        Directory.CreateDirectory(staging);
        try
        {
            foreach (var file in before.Keys)
            {
                token.ThrowIfCancellationRequested();
                var destination = Path.Combine(staging, file);
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                await CopyPrivateFileAsync(Path.Combine(source, file), destination, false, token);
            }
            var stagedEntry = Path.Combine(staging, scope.Entry);
            await AssertBaselineAsync(baseline with { ProjectPath = stagedEntry }, token);
            var model = Path.Combine(staging, scope.Model);
            foreach (var edit in edits)
            {
                MutateModel(edit, model, baseline.ModelFormat, token);
                if (edit.Configuration is { } configuration)
                {
                    if (!string.Equals(configuration.AssetRoot, source, StringComparison.OrdinalIgnoreCase)) throw new AppException("CONFIGURATION_TARGET_CHANGED", "冻结配置不属于当前工程", 3);
                    foreach (var asset in configuration.Assets)
                    {
                        var destination = ModelConfigurationCompiler.AssetPath(staging, asset.RelativePath);
                        var actual = File.Exists(destination) ? FileHash(destination, token) : null;
                        if (actual != asset.BeforeHash)
                            throw new AppException("STALE_BASELINE", "冻结文件资产与当前基线不一致", 3);
                        if (asset.AfterHash is null)
                        {
                            if (asset.SourceFile is not null || asset.Bytes != 0 || asset.BeforeHash is null)
                                throw new AppException("CONFIGURATION_ASSET_CONFLICT", "冻结删除计划无效, 未修改文件", 3);
                            File.Delete(destination);
                            continue;
                        }
                        if (asset.SourceFile is null) throw new AppException("CONFIGURATION_ASSET_CONFLICT", "冻结文件来源缺失", 3);
                        UserDataStore.Check(asset.SourceFile);
                        if (new FileInfo(asset.SourceFile).Length != asset.Bytes || FileHash(asset.SourceFile, token) != asset.AfterHash)
                            throw new AppException("STALE_BASELINE", "冻结文件资产与当前基线不一致", 3);
                        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                        await CopyPrivateFileAsync(asset.SourceFile, destination, true, token);
                    }
                }
            }
            token.ThrowIfCancellationRequested();
            await projects.InspectAsync(stagedEntry, token);
            var after = scope.Inventory(staging, token);
            AssertSame(before, scope.Inventory(source, token));
            var changes = before.Keys.Union(after.Keys).Order(StringComparer.Ordinal).Where(f => before.GetValueOrDefault(f) != after.GetValueOrDefault(f))
                .Select(f => new FileChange(f, before.GetValueOrDefault(f), after.GetValueOrDefault(f))).ToArray();
            await AssertBaselineAsync(baseline, token);
            prepared[id] = new(source, staging, scope, before, after, changes, dateBatches);
            return id;
        }
        catch (Exception failure)
        {
            if (!TryDeleteStage(staging)) throw new AppException("STAGING_RETAINED", $"准备失败 ({(failure as AppException)?.Code ?? "EXECUTION_FAILED"}), 未提交工程。临时目录尚未清理: {staging}", 4);
            throw;
        }
    }

    /// <summary>一次性消费本工作区准备的文件事务, 在写入前复核完整清单, 完成后释放临时材料.</summary>
    /// <param name="id">PrepareAsync 返回的本轮事务标识.</param>
    /// <param name="token">提交开始前生效的取消令牌.</param>
    /// <param name="committing">在第一项写入前可靠记录提交边界.</param>
    /// <returns>从实际工程重新读取的模型快照.</returns>
    /// <exception cref="AppException">事务不可用、基线变化、回滚或核验失败.</exception>
    internal async Task<ProjectSnapshot> PublishAsync(string id, CancellationToken token, Action? committing = null)
    {
        if (!prepared.TryRemove(id, out var item)) throw new AppException("PLAN_NOT_FOUND", "文件事务不可用", 3);
        var rollback = Path.Combine(Path.GetDirectoryName(item.Staging)!, ".pbi-utils-stage-" + Guid.NewGuid().ToString("N"));
        ProjectSnapshot saved;
        try { saved = await PublishInPlaceAsync(item, rollback, committing, token); }
        catch (Exception failure)
        {
            var error = failure as AppException;
            var retained = Cleanup(error?.Code == "RESTORE_REQUIRED");
            if (retained.Count == 0) throw;
            throw new AppException(error?.Code ?? "STAGING_RETAINED",
                $"{error?.Message ?? "文件事务未成功完成"}。保留的临时目录: {string.Join(", ", retained)}", error?.ExitCode ?? 4);
        }
        var remaining = Cleanup(false);
        return remaining.Count == 0 ? saved : saved with
        {
            Warnings = [.. saved.Warnings, $"当前 PBIP 文件已保存。临时目录尚未清理: {string.Join(", ", remaining)}"]
        };

        // 回滚未完成时保留准确原状. 清理失败不抹掉已回读的成功结果或原有失败码.
        List<string> Cleanup(bool retainRollback)
        {
            List<string> retained = [];
            if (retainRollback || !TryDeleteStage(rollback)) retained.Add(rollback);
            if (!TryDeleteStage(item.Staging)) retained.Add(item.Staging);
            return retained;
        }
    }

    /// <summary>直接逐文件原子替换当前工程; 失败使用本轮临时原内容恢复.</summary>
    private async Task<ProjectSnapshot> PublishInPlaceAsync(Prepared item, string rollback, Action? committing, CancellationToken token)
    {
        var source = item.Source;
        var entry = Path.Combine(source, item.Scope.Entry);
        var transactionRoot = Path.Combine(userDirectory ?? RuntimeEnvironment.UserDataDirectory(), "transactions", "pbip");
        UserDataStore.Check(transactionRoot);
        Directory.CreateDirectory(transactionRoot);
        var identity = Hash(Encoding.UTF8.GetBytes(Path.GetFullPath(entry).ToUpperInvariant()));
        using var lease = UserDataStore.Lock(Path.Combine(transactionRoot, identity + ".lock"));
        await projects.InspectAsync(Path.Combine(item.Staging, item.Scope.Entry), token);
        AssertSame(item.Before, item.Scope.Inventory(source, token));
        AssertSame(item.After, item.Scope.Inventory(item.Staging, token));
        // 本轮回滚仅保存准确的当前文件字节, 正常结束后删除临时材料, 不保留历史定义.
        CheckNoLinks(Path.GetDirectoryName(rollback)!); Directory.CreateDirectory(rollback);
        foreach (var change in item.Changes.Where(change => change.BeforeHash is not null))
        {
            token.ThrowIfCancellationRequested();
            var original = Path.Combine(source, change.Path); UserDataStore.Check(original);
            var copy = Path.Combine(rollback, change.Path); Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
            await CopyPrivateFileAsync(original, copy, false, token);
            if (FileHash(copy, token) != change.BeforeHash) throw new AppException("STALE_BASELINE", "本轮回滚快照与准备基线不一致", 3);
        }
        // 清单核实所有文件哈希. 新增但尚无 visual.json 的目录也会使报表检查失效, 需在提交前重新分析.
        if (item.DateBatches.Length != 0)
        {
            var fresh = await projects.InspectAsync(entry, token);
            foreach (var batch in item.DateBatches) batch.RequireReportClear(fresh.Model);
        }
        AssertSame(item.Before, item.Scope.Inventory(source, token));
        token.ThrowIfCancellationRequested();
        committing?.Invoke();
        List<string> written = [];
        try
        {
            foreach (var change in item.Changes)
            {
                var destination = Path.Combine(source, change.Path);
                UserDataStore.Check(destination);
                var currentHash = File.Exists(destination) ? FileHash(destination, CancellationToken.None) : null;
                if (currentHash != change.BeforeHash) throw new AppException("STALE_BASELINE", "目标文件在提交期间发生变化", 3);
                written.Add(change.Path);
                if (change.AfterHash is null) File.Delete(destination);
                else
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                    CopyAtomic(Path.Combine(item.Staging, change.Path), destination);
                }
            }
            AssertSame(item.After, item.Scope.Inventory(source, CancellationToken.None));
            return await projects.InspectAsync(entry, CancellationToken.None);
        }
        catch
        {
            if (!RestoreWrittenFilesFromBackup(source, rollback, item.Changes, written))
                throw new AppException("RESTORE_REQUIRED", "修改失败, 部分文件存在外部变化或无法恢复。已保留本轮回滚快照与现有内容, 请核对后继续", 4);
            throw new AppException("CHANGE_ROLLED_BACK", "修改失败, 已恢复本轮修改前的文件", 4);
        }
    }

    /// <summary>先验证整棵临时树的绝对范围及重解析点, 再逐文件删除; 不使用递归删除.</summary>
    private bool TryDeleteStage(string staging)
    {
        try
        {
            var root = Path.GetFullPath(staging);
            if (!Path.GetFileName(root).StartsWith(".pbi-utils-stage-", StringComparison.Ordinal)) return false;
            UserDataStore.Check(root);
            try { _ = File.GetAttributes(root); }
            catch (Exception missing) when (missing is DirectoryNotFoundException or FileNotFoundException) { return true; }
            List<string> directories = [], files = [];
            void Collect(string directory)
            {
                if (!Inside(root, directory)) throw new IOException("临时目录越界");
                CheckNoLinks(directory);
                directories.Add(directory);
                foreach (var file in Directory.GetFiles(directory)) { CheckNoLinks(file); files.Add(file); }
                foreach (var child in Directory.GetDirectories(directory)) Collect(child);
            }
            Collect(root);
            foreach (var file in files) { CheckNoLinks(file); File.Delete(file); }
            foreach (var directory in directories.AsEnumerable().Reverse()) { CheckNoLinks(directory); Directory.Delete(directory, false); }
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or AppException)
        {
            BusinessLog.StagingCleanupIncomplete(log);
            return false;
        }
    }

    /// <summary>退出时只清理由当前实例创建且仍持有的临时目录.</summary>
    public void Dispose()
    {
        foreach (var id in prepared.Keys)
            if (prepared.TryRemove(id, out var item)) TryDeleteStage(item.Staging);
    }

    /// <summary>只修改被批准的单对象属性; 模型 UDF 由当前 TOM 验证兼容性, 不推断查询内函数能力.</summary>
    /// <param name="request">绑定工程基线的编辑请求.</param>
    /// <param name="modelPath">本轮拥有的临时模型目录.</param>
    /// <param name="format">当前模型文件格式.</param>
    /// <param name="token">同步文件与 SDK 边界之外取消只读度量预检.</param>
    private static void MutateModel(ModelEditRequest request, string modelPath, string format, CancellationToken token)
    {
        using var db = format == "TMDL" ? TOM.TmdlSerializer.DeserializeDatabaseFromFolder(Path.Combine(modelPath, "definition"))
            : TOM.JsonSerializer.DeserializeDatabase(File.ReadAllText(Path.Combine(modelPath, "model.bim")));
        ModelMutation.Apply(db, request, token);
        if (format == "TMDL") TOM.TmdlSerializer.SerializeDatabaseToFolder(db, Path.Combine(modelPath, "definition"));
        else File.WriteAllText(Path.Combine(modelPath, "model.bim"), TOM.JsonSerializer.SerializeDatabase(db));
    }
}
