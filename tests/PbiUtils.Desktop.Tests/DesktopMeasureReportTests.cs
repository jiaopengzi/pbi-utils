// FilePath    : pbi-utils\tests\PbiUtils.Desktop.Tests\DesktopMeasureReportTests.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 验证当前报表保存的交互确认、非交互授权、取消及未保存编辑保护.

using System.Text.Json;
using PbiUtils.Core;
using PbiUtils.Windows.Desktop;
using PbiUtils.Windows.Desktop.Files;
using Xunit;

namespace PbiUtils.Desktop.Tests;

/// <summary>验证提交前策略, 不打开窗口、调用引擎或写入真实文件.</summary>
public sealed class DesktopMeasureReportTests
{
    private const string Entry = @"C:\Example\pbip\零售.pbip";

    /// <summary>缺失布尔参数时必须在提交前拒绝, 防止 Desktop 默认同时重载模型.</summary>
    [Theory]
    [InlineData("file.reload/v1", "\"boolean\"", true)]
    [InlineData("file.reload/v1", "[\"boolean\",\"null\"]", true)]
    [InlineData("file.reload/v1", "[\"string\",\"null\"]", false)]
    [InlineData("file.reload/v2", "\"boolean\"", false)]
    [InlineData("file.reload/v1", "null", false)]
    public void RequiresExplicitReportOnlyReload(string method, string type, bool supported)
    {
        using var parameter = JsonDocument.Parse(type);
        var properties = new { reloadModelDefinition = new { type = parameter.RootElement } };
        var schema = new { properties = new { args = new { properties } } };
        var manifest = JsonSerializer.SerializeToElement(new { methods = new[] { new { name = method, @params = schema } } });
        Assert.Equal(supported, DesktopBridgeClient.SupportsReportReload(manifest));
        Assert.False(DesktopBridgeClient.SupportsReportReload(JsonSerializer.SerializeToElement(new { methods = new[] { new { name = method } } })));
    }

    /// <summary>界面只为实际命中的整批文件询问一次, 必须等待对应工程的明确答复.</summary>
    [Fact]
    public async Task InteractiveSaveWaitsForOneAnswerForTheBoundReport()
    {
        using var cancellation = new CancellationTokenSource();
        var answer = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var prompts = new List<(string Entry, int Files, CancellationToken Token)>();
        var pending = DesktopMeasureReport.ConfirmAsync(Entry, 7, (path, count, token) =>
        {
            prompts.Add((path, count, token));
            return answer.Task;
        }, false, cancellation.Token);

        Assert.False(pending.IsCompleted);
        answer.SetResult(true);
        await pending;
        Assert.Equal((Entry, 7, cancellation.Token), Assert.Single(prompts));
    }

    /// <summary>即使请求带非交互授权标志, 也不能越过界面用户对本次保存的拒绝.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InteractiveRefusalOverridesTheRequestFlag(bool approved)
    {
        var prompts = 0;
        var error = await Assert.ThrowsAsync<AppException>(() => DesktopMeasureReport.ConfirmAsync(Entry, 2, (_, _, _) =>
        {
            prompts++;
            return Task.FromResult(false);
        }, approved, default));
        Assert.Equal(1, prompts);
        Assert.Equal("CANCELLED", error.Code);
        Assert.Equal(130, error.ExitCode);
    }

    /// <summary>CLI 和 MCP 没有弹窗回调, 对上一批的授权不能沿用到下一批.</summary>
    [Fact]
    public async Task HeadlessApprovalAppliesOnlyToTheCurrentRequest()
    {
        await DesktopMeasureReport.ConfirmAsync(Entry, 1, null, true, default);
        var error = await Assert.ThrowsAsync<AppException>(() => DesktopMeasureReport.ConfirmAsync(Entry, 1, null, false, default));
        Assert.Equal("REPORT_SAVE_APPROVAL_REQUIRED", error.Code);
        Assert.Equal(3, error.ExitCode);
    }

    /// <summary>无报表文件变化时不显示确认, 无界面客户端也不需要隐式取得文件权限.</summary>
    [Fact]
    public async Task UnchangedReportRequiresNeitherPromptNorFileApproval()
    {
        await DesktopMeasureReport.ConfirmAsync(Entry, 0, (_, _, _) => throw new InvalidOperationException("不应弹窗"), false, default);
        await DesktopMeasureReport.ConfirmAsync(Entry, 0, null, false, default);
    }

    /// <summary>取消必须先于弹窗、空变更及非交互同意生效.</summary>
    [Fact]
    public async Task PreCancelledOperationCannotProceedOrPrompt()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var token = cancellation.Token;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => DesktopMeasureReport.ConfirmAsync(Entry, 2,
            (_, _, _) => throw new InvalidOperationException("不应弹窗"), false, token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => DesktopMeasureReport.ConfirmAsync(Entry, 0, null, false, token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => DesktopMeasureReport.ConfirmAsync(Entry, 2, null, true, token));
    }

    /// <summary>宿主请求已取消后才收到的肯定答复不能让保存继续.</summary>
    [Fact]
    public async Task LateAcceptanceAfterCancellationIsRejected()
    {
        using var cancellation = new CancellationTokenSource();
        var answer = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var pending = DesktopMeasureReport.ConfirmAsync(Entry, 2, (_, _, _) => answer.Task, false, cancellation.Token);
        Assert.False(pending.IsCompleted);
        cancellation.Cancel();
        answer.SetResult(true);
        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        Assert.Equal(cancellation.Token, error.CancellationToken);
    }

    /// <summary>即使同一文件刚通过检查, 新出现的未保存内容也必须阻止后续保存或重载.</summary>
    [Fact]
    public void DirtyStateMustBeRecheckedForTheSameTarget()
    {
        var clean = new DesktopFileTarget(12, DateTime.UnixEpoch, Entry, false);
        DesktopMeasureReport.RequireClean(clean);
        var error = Assert.Throws<AppException>(() => DesktopMeasureReport.RequireClean(clean with { HasUnsavedChanges = true }));
        Assert.Equal("DESKTOP_UNSAVED_CHANGES", error.Code);
        Assert.Equal(3, error.ExitCode);
    }
}
