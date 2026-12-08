// FilePath    : pbi-utils\tests\PbiUtils.UnitTests\LocalUdfCommitTests.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 验证本地 UDF 可靠回执钩子只在完整校验后触发, 钩子失败不会修改定义.

using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using PbiUtils.Application.Udf;
using PbiUtils.Core;
using PbiUtils.Infrastructure.Commands;
using PbiUtils.Infrastructure.Udf;
using Xunit;

namespace PbiUtils.UnitTests;

public sealed class LocalUdfCommitTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "pbi-udf-commit-" + Guid.NewGuid().ToString("N"));

    /// <summary>提交后共享读句柄阻止替换和删除. 仅原定义可核实时报告已恢复, 释放句柄后可继续使用.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DeniedPublicationWithOriginalBytesIsKnownFailure(bool delete)
    {
        var store = new LocalUdfStore(root);
        var entry = await store.CreateAsync(new(1, "Local.One", "1.0.0", "function 'Local.One' = () => 1", "", []), default);
        var path = Path.Combine(root, "udf", "local-packages", entry.Id + ".json");
        var commits = 0;
        using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var error = await Assert.ThrowsAsync<AppException>(() => delete
                ? store.DeleteAsync(entry.Id, entry.Baseline, default, () => commits++)
                : store.UpdateAsync(entry.Id, entry.Baseline, entry.Definition with { Description = "changed" }, default, () => commits++));
            Assert.Equal("UDF_LOCAL_ROLLED_BACK", error.Code);
        }
        Assert.Equal(1, commits);
        Assert.Equal(entry.Baseline, (await store.GetAsync(entry.Id, default)).Baseline);
        await store.DeleteAsync(entry.Id, entry.Baseline, default);
        Assert.Empty(await store.ListAsync(default));
    }

    /// <summary>登记提交后外部替换并占用原文件, 无法再核实原基线时保留底层失败, 不错误报告已恢复.</summary>
    [Fact]
    public async Task ChangedDefinitionCannotBeReportedAsRolledBack()
    {
        var store = new LocalUdfStore(root);
        var entry = await store.CreateAsync(new(1, "Local.One", "1.0.0", "function 'Local.One' = () => 1", "", []), default);
        var path = Path.Combine(root, "udf", "local-packages", entry.Id + ".json");
        FileStream? blocked = null;
        try
        {
            await Assert.ThrowsAnyAsync<IOException>(() => store.DeleteAsync(entry.Id, entry.Baseline, default, () =>
            {
                File.AppendAllText(path, " ");
                blocked = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            }));
        }
        finally { blocked?.Dispose(); }
        Assert.NotEqual(entry.Baseline, (await store.GetAsync(entry.Id, default)).Baseline);
    }

    /// <summary>唯一性、精确基线和回执写入失败都发生在真实存储副作用之前.</summary>
    [Fact]
    public async Task ValidatesBeforeCommitAndReceiptFailurePreservesOriginalDefinition()
    {
        var store = new LocalUdfStore(root);
        var definition = new LocalUdfDefinition(1, "Local.Checked", "1.0.0", "function 'Local.Checked' =\n\t\t() => 1", "", []);
        var commits = 0;
        var created = await store.CreateAsync(definition, default, () => commits++);
        Assert.Equal(1, commits);
        await Assert.ThrowsAsync<AppException>(() => store.CreateAsync(definition, default, () => commits++));
        await Assert.ThrowsAsync<AppException>(() => store.UpdateAsync(created.Id, "stale", definition, default, () => commits++));
        Assert.Equal(1, commits);
        var changed = definition with { Tmdl = "function 'Local.Checked' =\n\t\t() => 2" };
        Assert.Equal("RECEIPT_SAVE_FAILED", (await Assert.ThrowsAsync<AppException>(() => store.UpdateAsync(created.Id, created.Baseline, changed, default,
            () => throw new AppException("RECEIPT_SAVE_FAILED", "controlled")))).Code);
        var unchanged = await store.GetAsync(created.Id, default);
        Assert.Equal(created.Baseline, unchanged.Baseline);
        Assert.Equal(created.Definition.Tmdl, unchanged.Definition.Tmdl);
        var updated = await store.UpdateAsync(created.Id, created.Baseline, changed, default, () => commits++);
        await Assert.ThrowsAsync<AppException>(() => store.DeleteAsync(updated.Id, created.Baseline, default, () => commits++));
        Assert.Equal(2, commits);
        await store.DeleteAsync(updated.Id, updated.Baseline, default, () => commits++);
        Assert.Equal(3, commits);
        Assert.Empty(await store.ListAsync(default));
    }

    /// <summary>CLI 按来源基线派生独立版本, 原始字节、旧引用及删除权限仍只属于原版本.</summary>
    [Fact]
    public async Task CliExplicitForkReturnsIndependentIdentityAndPreservesSource()
    {
        var store = new LocalUdfStore(root);
        var original = await store.CreateAsync(new(1, "Local.Example", "1.0.0-beta", "function 'Local.Example' = () => 1", "# Old", []), default);
        var path = Path.Combine(root, "udf", "local-packages", original.Id + ".json");
        var bytes = await File.ReadAllBytesAsync(path);
        var next = original.Definition with
        {
            Name = "LOCAL.Example",
            Version = "1.0.0-BETA",
            Tmdl = "function 'LOCAL.Example' = () => 2",
            Description = "# New"
        };
        var request = Path.Combine(root, "next.json");
        await File.WriteAllTextAsync(request, JsonSerializer.Serialize(next, JsonSerializerOptions.Web));
        string[] edit = ["udf", "local", "update", "--id", original.Id, "--baseline", original.Baseline, "--request", request];
        var denied = await Assert.ThrowsAsync<AppException>(() => CliBusinessCommands.RunAsync(edit, root, NullLoggerFactory.Instance, default));
        Assert.Equal("UDF_LOCAL_VERSION_IMMUTABLE", denied.Code);
        string[] command = [.. edit, "--fork"];
        var result = await CliBusinessCommands.RunAsync(command, root, NullLoggerFactory.Instance, default);
        var saved = Assert.IsType<LocalUdfEntry>(result);
        Assert.NotEqual(original.Id, saved.Id);
        Assert.NotEqual(original.Baseline, saved.Baseline);
        Assert.Equal(bytes, await File.ReadAllBytesAsync(path));
        var reopened = new LocalUdfStore(root);
        Assert.Equal(2, (await reopened.ListAsync(default)).Count);
        Assert.Equivalent(original, await reopened.GetAsync(original.Id, default), strict: true);
        Assert.Equivalent(next, (await reopened.GetAsync(saved.Id, default)).Definition, strict: true);
        var collision = await Assert.ThrowsAsync<AppException>(() => CliBusinessCommands.RunAsync(command, root, NullLoggerFactory.Instance, default));
        Assert.Equal("UDF_LOCAL_VERSION_EXISTS", collision.Code);
        var renamed = await reopened.UpdateAsync(saved.Id, saved.Baseline, next with
        {
            Name = "Local.Renamed",
            Tmdl = "function 'Local.Renamed' = () => 3"
        }, default);
        Assert.Equal(saved.Id, renamed.Id);
        await reopened.DeleteAsync(renamed.Id, renamed.Baseline, default);
        Assert.Equal(original.Baseline, Assert.Single(await reopened.ListAsync(default)).Baseline);
    }

    /// <summary>改名不改变操作意图. 普通编辑保持版本, 显式派生必须换版本, 拒绝时不触发提交回执.</summary>
    [Fact]
    public async Task RenamingCannotBypassExplicitVersionMode()
    {
        var store = new LocalUdfStore(root);
        var source = await store.CreateAsync(new(1, "Local.One", "1.0.0", "function 'Local.One' = () => 1", "", []), default);
        var rename = source.Definition with { Name = "Local.Two", Tmdl = "function 'Local.Two' = () => 2" };
        var next = rename with { Version = "1.0.1" };
        var commits = 0;
        var immutable = await Assert.ThrowsAsync<AppException>(() => store.UpdateAsync(source.Id, source.Baseline, next, default, () => commits++));
        Assert.Equal("UDF_LOCAL_VERSION_IMMUTABLE", immutable.Code);
        var unchanged = await Assert.ThrowsAsync<AppException>(() => store.UpdateAsync(source.Id, source.Baseline, rename, default, () => commits++, fork: true));
        Assert.Equal("UDF_LOCAL_FORK_VERSION_REQUIRED", unchanged.Code);
        Assert.Equal(0, commits);
        var fork = await store.UpdateAsync(source.Id, source.Baseline, next, default, () => commits++, fork: true);
        Assert.Equal(1, commits);
        Assert.NotEqual(source.Id, fork.Id);
        Assert.Equivalent(next, (await store.GetAsync(fork.Id, default)).Definition, strict: true);
        Assert.Equivalent(source, await store.GetAsync(source.Id, default), strict: true);
    }

    /// <summary>派生版本仍须核验原基线、取消和回执. 同一目标并发提交只能发布一次.</summary>
    [Fact]
    public async Task NewVersionHonorsSourceBaselineCancellationAndCommitBoundary()
    {
        var store = new LocalUdfStore(root);
        var first = await store.CreateAsync(new(1, "Local.Example", "1.0.0", "function 'Local.Example' = () => 1", "", []), default);
        var source = await store.UpdateAsync(first.Id, first.Baseline, first.Definition with { Description = "Updated" }, default);
        var next = source.Definition with { Version = "2.0.0" };
        var commits = 0;
        var stale = await Assert.ThrowsAsync<AppException>(() => store.UpdateAsync(first.Id, first.Baseline, next, default, () => commits++, fork: true));
        Assert.Equal("UDF_BASELINE_CHANGED", stale.Code);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => store.UpdateAsync(source.Id, source.Baseline, next, new CancellationToken(true), () => commits++, fork: true));
        Assert.Equal(0, commits);
        await Assert.ThrowsAsync<IOException>(() => store.UpdateAsync(source.Id, source.Baseline, next, default, () => throw new IOException("receipt"), fork: true));
        Assert.Equal(source.Baseline, Assert.Single(await store.ListAsync(default)).Baseline);
        async Task<string> Publish()
        {
            try
            {
                var value = await new LocalUdfStore(root).UpdateAsync(source.Id, source.Baseline, next, default, () => Interlocked.Increment(ref commits), fork: true);
                return value.Id;
            }
            catch (AppException error) when (error.Code is "UDF_LOCAL_VERSION_EXISTS" or "USER_DATA_BUSY") { return error.Code; }
        }
        var results = await Task.WhenAll(Publish(), Publish());
        Assert.Equal(1, commits);
        Assert.Single(results, result => result is "UDF_LOCAL_VERSION_EXISTS" or "USER_DATA_BUSY");
        var entries = await store.ListAsync(default);
        Assert.Equal(2, entries.Count);
        Assert.Equal(source.Baseline, (await store.GetAsync(source.Id, default)).Baseline);
        Assert.Contains(Assert.Single(entries, item => item.Definition.Version == next.Version).Id, results);
    }

    /// <summary>只清理本测试持有的随机隔离根.</summary>
    public void Dispose() { if (Directory.Exists(root)) Directory.Delete(root, true); }
}
