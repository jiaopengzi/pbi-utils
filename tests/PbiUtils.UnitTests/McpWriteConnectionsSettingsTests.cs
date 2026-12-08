// FilePath    : pbi-utils\tests\PbiUtils.UnitTests\McpWriteConnectionsSettingsTests.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 验证 MCP 设置、日志、学习及远端历史维护的真实隔离副作用和持久化边界.

using PbiUtils.Core;
using PbiUtils.Infrastructure.Settings;
using PbiUtils.Infrastructure.Updates;
using PbiUtils.Application.Updates;
using PbiUtils.Infrastructure.Logging;
using PbiUtils.Infrastructure.Connections;
using PbiUtils.Host.Bridge.Connections;
using PbiUtils.Application.Settings;
using PbiUtils.Application.Logging;
using PbiUtils.Application.Connections;
using System.Security;
using PbiUtils.Application;
using PbiUtils.Host.Bridge;
using PbiUtils.Infrastructure.Gui;
using PbiUtils.Infrastructure;
using Xunit;
using static PbiUtils.UnitTests.McpWriteConnectionsFixture;

namespace PbiUtils.UnitTests;

/// <summary>本地设置及 DPAPI 文件真实执行, 系统目录打开和浏览器只采用受控适配器.</summary>
public sealed class McpWriteConnectionsSettingsTests
{
    /// <summary>真实 Windows 共享锁拒绝原子替换后保留原设置, 释放锁即可继续保存.</summary>
    [Fact]
    public async Task LockedSettingsDoNotBlockFurtherWrites()
    {
        await using var fixture = new McpWriteConnectionsFixture();
        await fixture.Invoke("logging.save", new { level = "Debug" });
        var path = Path.Combine(fixture.Root, "logging-settings.json");
        using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var error = await Assert.ThrowsAsync<AppException>(() => fixture.Invoke("logging.save", new { level = "Warning" }));
            Assert.Equal("USER_DATA_REPLACE_DENIED", error.Code);
            Assert.Equal("Debug", fixture.Logging.Read().Level);
            Assert.Equal("failed", fixture.Journal.List()[^1].Record.State);
        }
        fixture.Journal.RequireResetSafe();
        await fixture.Invoke("logging.save", new { level = "Warning" });
        Assert.Equal("Warning", fixture.Logging.Read().Level);
    }

    /// <summary>通过写工具补丁切源, 保存后独立验证未提交的偏好、只读状态回读和一次提交回执.</summary>
    [Fact]
    public async Task UpdatePreferencesPersistExactPatchAndReceipt()
    {
        await using var fixture = new McpWriteConnectionsFixture();
        var store = new LocalProductUpdateStore(fixture.Root);
        store.Save(new(AutomaticCheck: false), default);
        var saved = Assert.IsType<ProductUpdateState>(await fixture.Write("updates.save", new { source = "gitee" }, () =>
            Assert.Equal(new ProductUpdateSettings(false, "github"), store.Read().Settings)));
        Assert.Equal(new ProductUpdateSettings(false, "gitee"), saved.Settings);
        Assert.Null(saved.LastCheck);
        Assert.Equal(saved, new LocalProductUpdateStore(fixture.Root).Read());
        Assert.Equal(saved, await fixture.Invoke("updates.status", new { }));
    }

    /// <summary>保存全部界面偏好后从新存储实例回读, 调用之前保持默认设置和无设置文件.</summary>
    [Fact]
    public async Task UiSettingsPersistExactPatchWithoutConfirmation()
    {
        await using var fixture = new McpWriteConnectionsFixture();
        var result = Assert.IsType<UiSettings>(await fixture.Write("ui.saveSettings",
            new { locale = "en-us", showRecentFiles = false, daxFormatStyle = "short" }, () =>
            {
                Assert.Equal(new UiSettings(), fixture.Settings.Read());
                Assert.False(File.Exists(Path.Combine(fixture.Root, "ui-settings.json")));
            }));
        Assert.Equal(new UiSettings("en-us", false, "short"), result);
        Assert.Equal(result, new LocalUiSettingsStore(fixture.Root).Read());
        Assert.Equal(result, await fixture.Invoke("ui.settings", new { }));
    }

    /// <summary>日志真实持久化后重建运行时验证, 打开目录只传宿主确定的隔离日志目录.</summary>
    [Fact]
    public async Task LoggingSaveAndOpenDirectoryUsePersistedSettingsAndOwnedDirectory()
    {
        await using var fixture = new McpWriteConnectionsFixture();
        var saved = Assert.IsType<LoggingView>(await fixture.Write("logging.save", new { level = "Debug" }, () =>
        {
            Assert.Equal("Information", fixture.Logging.Read().Level);
            Assert.False(File.Exists(Path.Combine(fixture.Root, "logging-settings.json")));
        }));
        Assert.Equal("Debug", saved.Level);
        Assert.Equal(Path.Combine(fixture.Root, "logs"), saved.Directory);
        Assert.Equal(saved, await fixture.Invoke("logging.settings", new { }));
        using (var reread = new LoggingRuntime(fixture.Root, "test")) Assert.Equal("Debug", reread.Read().Level);
        var opened = Json(await fixture.Write("logging.openDirectory", new { }, () =>
            Assert.Empty(fixture.OpenedLogDirectories)) ?? throw new InvalidOperationException());
        Assert.True(opened.GetProperty("opened").GetBoolean());
        Assert.Equal([saved.Directory], fixture.OpenedLogDirectories);
    }

    /// <summary>学习网站只有 commit_started 落盘后才调用固定宿主打开入口.</summary>
    [Fact]
    public async Task LearningOpenInvokesOwnedBrowserAdapterWithoutConfirmation()
    {
        await using var fixture = new McpWriteConnectionsFixture();
        var result = Json(await fixture.Write("learning.open", new { }, () =>
            Assert.Equal(0, fixture.LearningOpens)) ?? throw new InvalidOperationException());
        Assert.True(result.GetProperty("opened").GetBoolean());
        Assert.Equal(1, fixture.LearningOpens);
        Assert.Empty(fixture.Reader.Targets);
    }

    /// <summary>旧表单中的记录已被其他客户端移除或文件替换被拒绝, 均不得阻止后续写入.</summary>
    /// <param name="action">删除记录或清除已保存密码.</param>
    /// <param name="locked">只读共享文件强制替换失败, 否则模拟另一客户端抢先删除.</param>
    [Theory]
    [InlineData("delete", false)]
    [InlineData("clearPassword", false)]
    [InlineData("delete", true)]
    [InlineData("clearPassword", true)]
    public async Task RejectedRemoteMutationAllowsNextWrite(string action, bool locked)
    {
        await using var fixture = new McpWriteConnectionsFixture();
        using var address = new RemoteModelAddress("fixture-server", "fixture-model");
        var recordId = fixture.Remote.Save(address, false, default);
        var form = Assert.IsType<RemoteConnectionFormView>(await fixture.Invoke("remote.form", new { }));
        if (!locked) new LocalRemoteConnectionStore(fixture.Root).Delete(recordId);
        using (locked ? File.OpenRead(Path.Combine(fixture.Root, "remote-connections.json")) : null)
        {
            var error = await Assert.ThrowsAsync<AppException>(() => fixture.Invoke("remote.mutate", new { formId = form.FormId, action, recordId }));
            Assert.Equal(locked ? "USER_DATA_REPLACE_DENIED" : "REMOTE_CONNECTION_NOT_FOUND", error.Code);
            var receipt = Assert.Single(fixture.Journal.List(), item => item.Record.Method == "remote.mutate").Record;
            Assert.Equal(locked, receipt.CommitStarted);
            Assert.Equal(locked ? "failed" : "not_committed", receipt.State);
            Assert.Equal(locked, fixture.Remote.Load().Any(item => item.Id == recordId));
        }
        fixture.Journal.RequireResetSafe();
        await fixture.Invoke("logging.save", new { level = "Warning" });
        Assert.Equal("Warning", fixture.Logging.Read().Level);
    }

    /// <summary>删除或清除密码针对本地展示记录, 真实 DPAPI 只保护测试密码, 不调用网络或用户账号.</summary>
    [Theory]
    [InlineData("delete")]
    [InlineData("clearPassword")]
    public async Task RemoteMutationPersistsSelectedRecordChangeWithoutConfirmation(string action)
    {
        await using var fixture = new McpWriteConnectionsFixture();
        using var secret = new SecureString();
        foreach (var character in "isolated-test-secret") secret.AppendChar(character);
        using var address = new RemoteModelAddress("fixture-server", "fixture-model", new RemoteWindowsCredential("fixture-domain\\fixture-user", secret));
        var selectedId = fixture.Remote.Save(address, true, default);
        using var otherAddress = new RemoteModelAddress("other-fixture-server", "other-fixture-model");
        var otherId = fixture.Remote.Save(otherAddress, false, default);
        var form = Assert.IsType<RemoteConnectionFormView>(await fixture.Invoke("remote.form", new { }));
        var parameters = new { formId = form.FormId, action, recordId = selectedId };
        var mutated = Assert.IsType<RemoteConnectionFormView>(await fixture.Write("remote.mutate", parameters, () =>
        {
            var before = fixture.Remote.Load();
            Assert.Equal(2, before.Count);
            Assert.True(Assert.Single(before, item => item.Id == selectedId).HasSavedPassword);
        }));
        Assert.NotEqual(form.FormId, mutated.FormId);
        var reread = new LocalRemoteConnectionStore(fixture.Root);
        var stored = reread.Load();
        Assert.Equal(stored.ToArray(), mutated.Recent.ToArray());
        Assert.Contains(stored, item => item.Id == otherId);
        if (action == "delete")
        {
            Assert.Single(stored);
            Assert.DoesNotContain(stored, item => item.Id == selectedId);
        }
        else
        {
            Assert.Equal(2, stored.Count);
            Assert.False(Assert.Single(stored, item => item.Id == selectedId).HasSavedPassword);
            Assert.Null(reread.ReadCredential(selectedId));
        }
        Assert.Empty(fixture.Reader.RemoteAddresses);
        Assert.DoesNotContain("isolated-test-secret", File.ReadAllText(Path.Combine(fixture.Root, "remote-connections.json")));
        Assert.DoesNotContain("isolated-test-secret", string.Join('\n', fixture.Messages.Select(item => item.GetRawText())));
    }
}
