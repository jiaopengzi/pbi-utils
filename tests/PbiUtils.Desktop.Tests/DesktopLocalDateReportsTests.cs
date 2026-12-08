// FilePath    : pbi-utils\tests\PbiUtils.Desktop.Tests\DesktopLocalDateReportsTests.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 验证已连接 Desktop 采信本地报表日期引用检查所必需的文件、进程、绑定及基线证据.

using PbiUtils.Application.Models;
using PbiUtils.Core;
using PbiUtils.Windows.Desktop;
using PbiUtils.Windows.Models.Connected;
using Xunit;

namespace PbiUtils.Desktop.Tests;

/// <summary>注入两次文件身份检查和磁盘读取, 不连接真实引擎或写入用户报表.</summary>
public sealed class DesktopLocalDateReportsTests
{
    private const int ProcessId = 42;
    private const string Entry = @"C:\Reports\Sample.pbip";
    private const string Other = @"C:\Reports\Other.pbip";
    private static readonly DesktopFileTarget Target = new(ProcessId, DateTime.UnixEpoch, Entry, false);

    /// <summary>只有绑定一致且前后均已保存时才采信逐表检查. 按名称匹配, 保留引擎模型、顺序和原基线.</summary>
    [Theory]
    [InlineData(Entry)]
    [InlineData(@"C:\Reports\Sample.Report\definition.pbir")]
    public async Task CleanMatchingReportCopiesEvidenceByTableName(string path)
    {
        var live = Live(path);
        var disk = Disk();
        var calls = new List<string>();
        var result = await DesktopLocalDateReports.ObserveAsync(live, ProcessId, default,
            (id, _) =>
            {
                Assert.Equal(ProcessId, id);
                calls.Add("inspect");
                return Task.FromResult(Target with { Path = path });
            },
            (file, _) =>
            {
                Assert.Equal(path, file.Path);
                calls.Add("read");
                return Task.FromResult(disk);
            });
        Assert.Equal(["inspect", "read", "inspect"], calls);
        Assert.Equal(live.BaselineId, result.BaselineId);
        Assert.Equal(live.Connection, result.Connection);
        Assert.Equal(live.Model.Name, result.Model.Name);
        Assert.Equal(disk.BaselineId, result.LocalDateReportBaseline);
        Assert.Equal(live.Model.Tables.Select(table => table.Name), result.Model.Tables.Select(table => table.Name));
        Assert.Equal("clear", result.Model.Tables[0].LocalDateReport?.Status);
        Assert.Equal("used", result.Model.Tables[1].LocalDateReport?.Status);
        Assert.Equal("Page / Chart", Assert.Single(result.Model.Tables[1].LocalDateReport!.References));
        Assert.Equal("old", live.LocalDateReportBaseline);
    }

    /// <summary>来源不可证明或不是支持的工程入口时不得读取磁盘, 也不得沿用旧快照的 clear.</summary>
    [Theory]
    [InlineData("identity")]
    [InlineData("dirty")]
    [InlineData("unknown")]
    [InlineData("pbix")]
    [InlineData("path")]
    [InlineData("bindings")]
    public async Task UnsupportedLiveStateInvalidatesPreviousEvidence(string scenario)
    {
        var live = Live();
        var connection = live.Connection!;
        live = scenario switch
        {
            "identity" => live with { Connection = connection with { FileIdentityStatus = "unavailable" } },
            "dirty" => live with { Connection = connection with { DesktopHasUnsavedChanges = true } },
            "unknown" => live with { Connection = connection with { DesktopHasUnsavedChanges = null } },
            "pbix" => live with { Connection = connection with { FilePath = Path.ChangeExtension(Entry, ".pbix") } },
            "path" => live with { Connection = connection with { FilePath = null } },
            _ => live with { Model = live.Model with { LocalDateBindingId = null } }
        };
        var reads = 0;
        var result = await DesktopLocalDateReports.ObserveAsync(live, ProcessId, default,
            (_, _) => Task.FromResult(Target), (_, _) =>
            {
                reads++;
                return Task.FromResult(Disk());
            });
        Assert.Equal(0, reads);
        AssertUnknown(result);
    }

    /// <summary>读取前后均须核对实际路径和保存状态. 同 PID 重启、文件变化或读取失败均不得复用旧证据.</summary>
    [Theory]
    [InlineData("before-path")]
    [InlineData("before-dirty")]
    [InlineData("before-pid")]
    [InlineData("missing-save-state")]
    [InlineData("after-path")]
    [InlineData("after-dirty")]
    [InlineData("restart")]
    [InlineData("legacy")]
    [InlineData("binding-change")]
    [InlineData("binding-missing")]
    [InlineData("read-error")]
    [InlineData("inspect-error")]
    public async Task UnverifiedObservationCannotAuthorizeDeletion(string scenario)
    {
        var inspections = 0;
        var result = await DesktopLocalDateReports.ObserveAsync(Live(), ProcessId, default,
            (_, _) => Task.FromResult((++inspections, scenario) switch
            {
                (1, "before-path") or (2, "after-path") => Target with { Path = Other },
                (1, "before-dirty") or (2, "after-dirty") => Target with { HasUnsavedChanges = true },
                (1, "before-pid") => Target with { ProcessId = ProcessId + 1 },
                (1, "missing-save-state") => throw new KeyNotFoundException("hasUnsavedChanges"),
                (2, "restart") => Target with { Started = Target.Started.AddSeconds(1) },
                (2, "inspect-error") => throw new IOException("unavailable"),
                _ => Target
            }),
            (_, _) =>
            {
                var disk = Disk();
                return Task.FromResult(scenario switch
                {
                    "legacy" => disk with { ReportFormat = "legacy" },
                    "binding-change" => disk with { Model = disk.Model with { LocalDateBindingId = "different" } },
                    "binding-missing" => disk with { Model = disk.Model with { LocalDateBindingId = null } },
                    "read-error" => throw new IOException("unavailable"),
                    _ => disk
                });
            });
        AssertUnknown(result);
    }

    /// <summary>平台调用无法及时中断时, 即使晚到结果本应降为未知, 也应优先传播调用者的取消.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CancellationWinsOverLateIneligibleResult(bool duringInspection)
    {
        using var source = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            DesktopLocalDateReports.ObserveAsync(Live(), ProcessId, source.Token,
                (_, _) =>
                {
                    if (duringInspection) source.Cancel();
                    return Task.FromResult(Target with { HasUnsavedChanges = duringInspection });
                },
                (_, _) =>
                {
                    source.Cancel();
                    return Task.FromResult(Disk() with { ReportFormat = "legacy" });
                }));
    }

    /// <summary>调用者在文件检查或读取期间取消时须继续传播, 不能转成无引用或未知后继续操作.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CancellationPropagates(bool duringInspection)
    {
        using var source = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            DesktopLocalDateReports.ObserveAsync(Live(), ProcessId, source.Token,
                (_, token) =>
                {
                    if (duringInspection) source.Cancel();
                    token.ThrowIfCancellationRequested();
                    return Task.FromResult(Target);
                },
                (_, token) =>
                {
                    source.Cancel();
                    token.ThrowIfCancellationRequested();
                    return Task.FromResult(Disk());
                }));
    }

    /// <summary>即使模型基线未变, 文件路径变化或任一侧缺少同一报表基线仍须拒绝提交.</summary>
    [Fact]
    public void CommitRequiresSameFileAndNonemptyReportBaseline()
    {
        var baseline = Live();
        var missing = baseline with { LocalDateReportBaseline = null };
        DesktopLocalDateReports.RequireUnchanged(baseline, baseline);
        AssertStale(baseline, baseline with { Connection = baseline.Connection! with { FilePath = Other } });
        AssertStale(baseline, baseline with { LocalDateReportBaseline = "different" });
        AssertStale(missing, baseline);
        AssertStale(baseline, missing);
        AssertStale(missing, missing);
    }

    /// <summary>拒绝必须使用可识别的陈旧基线错误码.</summary>
    private static void AssertStale(ProjectSnapshot baseline, ProjectSnapshot current) =>
        Assert.Equal("STALE_BASELINE", Assert.Throws<AppException>(() => DesktopLocalDateReports.RequireUnchanged(baseline, current)).Code);

    /// <summary>观察失败不得遗留已核验基线或任何可放行的逐表状态.</summary>
    private static void AssertUnknown(ProjectSnapshot result)
    {
        Assert.Null(result.LocalDateReportBaseline);
        Assert.All(result.Model.Tables, table => Assert.True(table.LocalDateReport?.Status is null or "unknown"));
    }

    /// <summary>模拟保留上次检查结果的引擎快照, 用于验证每次观察都重新取得证据.</summary>
    private static ProjectSnapshot Live(string path = Entry) =>
        new("desktop", "live", "engine", "TOM", "none", "1", null,
            new ModelInfo("Live", 1600, "en-US", [Date("A", new("clear", [])), Date("B", new("clear", []))], [], [], 0, 0)
            { LocalDateBindingId = "bindings" }, [], [], [],
            new ModelConnectionInfo("desktop", "test", FilePath: path, FileIdentityStatus: "verified", DesktopHasUnsavedChanges: false))
        { LocalDateReportBaseline = "old" };

    /// <summary>磁盘表顺序与引擎不同, 引用结果只能按身份映射.</summary>
    private static ProjectSnapshot Disk() =>
        new(Entry, "disk", "files", "TMDL", "PBIR", "1", "4.0",
            new ModelInfo("Disk", 1600, "en-US", [Date("b", new("used", ["Page / Chart"])), Date("A", new("clear", []))], [], [], 0, 0)
            { LocalDateBindingId = "bindings" }, [], [], []);

    /// <summary>构造带指定报表检查结果的隐藏日期表.</summary>
    private static TableInfo Date(string suffix, LocalDateReportCheck check) =>
        new("LocalDateTable_" + suffix, null, true, [], []) { LocalDateReport = check };
}
