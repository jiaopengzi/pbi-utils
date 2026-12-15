// FilePath    : pbi-utils\tests\PbiUtils.UnitTests\PbirMeasureUpdateTests.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 验证独立报表文件更新只覆盖绑定范围, 并保护并发编辑和事务恢复.

using PbiUtils.Application.Models;
using PbiUtils.Core;
using PbiUtils.Infrastructure.Models;
using PbiUtils.Infrastructure.Models.Pbip;
using PbiUtils.Infrastructure.Projects;
using Xunit;

namespace PbiUtils.UnitTests;

/// <summary>仅在独立临时 PBIP 及测试用户根内操作, 不调用实际 Desktop.</summary>
public sealed class PbirMeasureUpdateTests : IDisposable
{
    private const string Binding = """{"Measure":{"Expression":{"SourceRef":{"Entity":"销售"}},"Property":"销售额"}}""";
    private readonly string root = Path.Combine(Path.GetTempPath(), "pbi-report-update-" + Guid.NewGuid().ToString("N"));
    private string Project => Path.Combine(root, "example", "pbip");
    private string User => Path.Combine(root, "user");
    private string Definition => Path.Combine(Project, "report", "definition");
    private string Report => Path.Combine(Definition, "report.json");
    private string Page => Path.Combine(Definition, "pages/main/page.json");
    private string Visual => Path.Combine(Definition, "pages/main/visuals/card/visual.json");
    private string Bookmark => Path.Combine(Definition, "bookmarks/sales.bookmark.json");
    private string Version => Path.Combine(Definition, "version.json");
    private static ReportMeasureChanges Rename => new(true, new Dictionary<MeasureBinding, MeasureBinding>(MeasureBinding.Comparer)
    {
        [new("销售", "销售额")] = new("销售", "销售额.单位")
    }, new HashSet<MeasureBinding>());

    /// <summary>准备阶段和原始核验只读. 发布后只更新该报表内命中的文件, 复核结果且不允许重放.</summary>
    [Fact]
    public async Task ApplyOnlyWritesFrozenReportReferences()
    {
        var snapshot = await CreateAsync();
        var neighbor = Path.Combine(Project, "other.Report", "definition", "report.json");
        Directory.CreateDirectory(Path.GetDirectoryName(neighbor)!);
        File.WriteAllText(neighbor, Binding);
        var original = Files();
        var plan = PbirMeasureUpdate.Prepare(snapshot, Rename, default);
        Assert.True(plan.HasChanges);
        Assert.Equal(4, plan.ChangedFileCount);
        plan.VerifyOriginal(default);
        AssertUnchanged(original);
        Assert.False(Directory.Exists(User));
        plan.Apply(User, default);
        plan.VerifyApplied(default);
        Assert.Equal("PLAN_NOT_FOUND", Assert.Throws<AppException>(() => plan.Apply(User, default)).Code);
        foreach (var path in new[] { Report, Page, Visual, Bookmark })
        {
            Assert.Contains("\"Property\":\"销售额.单位\"", File.ReadAllText(path));
            original.Remove(Path.GetFullPath(path));
        }
        foreach (var pair in original) Assert.Equal(pair.Value, File.ReadAllBytes(pair.Key));
        Assert.Contains("\"displayName\":\"销售额\"", File.ReadAllText(Page));
        Assert.Empty(Directory.GetDirectories(Project, ".pbi-utils-stage-*"));
        File.AppendAllText(Version, " ");
        Assert.Equal("STALE_BASELINE", Assert.Throws<AppException>(() => plan.VerifyApplied(default)).Code);
    }

    /// <summary>提交模型后的磁盘模型正文变化不属于报表写入, 仅有公式变更时无需暂存任何文件.</summary>
    [Fact]
    public async Task FormulaWithoutRebindingDoesNotCreateAFileTransaction()
    {
        var snapshot = await CreateAsync();
        var plan = PbirMeasureUpdate.Prepare(snapshot, new(true, new Dictionary<MeasureBinding, MeasureBinding>(),
            new HashSet<MeasureBinding>()), default);
        File.AppendAllText(Path.Combine(Project, "model/model.bim"), " ");
        var original = Files();
        Assert.False(plan.HasChanges);
        plan.Apply(User, default);
        plan.VerifyApplied(default);
        Assert.False(Directory.Exists(User));
        AssertUnchanged(original);
    }

    /// <summary>覆盖入口、绑定及未被修改的额外定义, 任一变化都保留外部编辑并停止整批.</summary>
    [Theory]
    [InlineData("entry")]
    [InlineData("binding")]
    [InlineData("modelDescriptor")]
    [InlineData("visual")]
    [InlineData("added")]
    [InlineData("removed")]
    [InlineData("extra")]
    [InlineData("legacy")]
    public async Task InterveningChangesInvalidateTheWholePlan(string changed)
    {
        var snapshot = await CreateAsync();
        var plan = PbirMeasureUpdate.Prepare(snapshot, Rename, default);
        switch (changed)
        {
            case "entry": File.AppendAllText(snapshot.ProjectPath, " "); break;
            case "binding": File.AppendAllText(Path.Combine(Project, "report/definition.pbir"), " "); break;
            case "modelDescriptor": File.AppendAllText(Path.Combine(Project, "model/definition.pbism"), " "); break;
            case "visual": File.AppendAllText(Visual, " "); break;
            case "added": File.WriteAllText(Path.Combine(Definition, "new.json"), "{}"); break;
            case "removed": File.Delete(Bookmark); break;
            case "extra": File.AppendAllText(Version, " "); break;
            case "legacy": File.WriteAllText(Path.Combine(Project, "report/report.json"), "{}"); break;
            default: throw new ArgumentOutOfRangeException(nameof(changed));
        }
        var current = Files();
        Assert.Equal("STALE_BASELINE", Assert.Throws<AppException>(() => plan.VerifyOriginal(default)).Code);
        Assert.Equal("STALE_BASELINE", Assert.Throws<AppException>(() => plan.Apply(User, default)).Code);
        AssertUnchanged(current);
    }

    /// <summary>不能用已经过期的 ProjectReader 清单准备写入, 也不重新认领后出现的书签.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PrepareRequiresTheOriginallyObservedReferenceFiles(bool added)
    {
        var snapshot = await CreateAsync();
        if (added) File.WriteAllText(Path.Combine(Definition, "bookmarks/unseen.bookmark.json"), Binding);
        else File.AppendAllText(Visual, " ");
        var current = Files();
        Assert.Equal("STALE_BASELINE", Assert.Throws<AppException>(() => PbirMeasureUpdate.Prepare(snapshot, Rename, default)).Code);
        AssertUnchanged(current);
    }

    /// <summary>取消与同一工程的离线写租约都必须在替换前生效.</summary>
    [Fact]
    public async Task CancellationAndTheSharedProjectLeasePreventWrites()
    {
        var snapshot = await CreateAsync();
        var before = Files();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.Throws<OperationCanceledException>(() => PbirMeasureUpdate.Prepare(snapshot, Rename, cancellation.Token));
        var plan = PbirMeasureUpdate.Prepare(snapshot, Rename, default);
        Assert.Throws<OperationCanceledException>(() => plan.Apply(User, cancellation.Token));
        using var lease = ChangeWorkspaceFiles.LockProject(snapshot.ProjectPath, User);
        Assert.Equal("USER_DATA_BUSY", Assert.Throws<AppException>(() => plan.Apply(User, default)).Code);
        AssertUnchanged(before);
    }

    /// <summary>锁住排序靠后的报表文件, 先前被替换的投影和书签须按原字节恢复.</summary>
    [Fact]
    public async Task LockedLaterFileRestoresEarlierReplacements()
    {
        var snapshot = await CreateAsync();
        var before = Files();
        var plan = PbirMeasureUpdate.Prepare(snapshot, Rename, default);
        using (File.Open(Report, FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.Equal("CHANGE_ROLLED_BACK", Assert.Throws<AppException>(() => plan.Apply(User, default)).Code);
        plan.VerifyOriginal(default);
        AssertUnchanged(before);
        Assert.Empty(Directory.GetDirectories(Project, ".pbi-utils-stage-*"));
    }

    /// <summary>准备后插入目录联接时, 不读取或替换联接目标下的文件.</summary>
    [Fact]
    public async Task ReparsePointIntroducedAfterPrepareIsRejected()
    {
        var snapshot = await CreateAsync();
        var plan = PbirMeasureUpdate.Prepare(snapshot, Rename, default);
        var link = Path.Combine(Definition, "bookmarks");
        var external = Path.Combine(root, "detached");
        Directory.Move(link, external);
        if (OperatingSystem.IsWindows())
        {
            var start = new System.Diagnostics.ProcessStartInfo("cmd.exe") { UseShellExecute = false, CreateNoWindow = true };
            foreach (var argument in new[] { "/d", "/c", "mklink", "/J", link, external }) start.ArgumentList.Add(argument);
            using var process = System.Diagnostics.Process.Start(start)!;
            await process.WaitForExitAsync();
            Assert.Equal(0, process.ExitCode);
        }
        else Directory.CreateSymbolicLink(link, external);
        try
        {
            Assert.Equal("UNSAFE_PROJECT_PATH", Assert.Throws<AppException>(() => plan.Apply(User, default)).Code);
            Assert.Equal(Binding, File.ReadAllText(Path.Combine(external, "sales.bookmark.json")));
            Assert.Equal(Binding, File.ReadAllText(Report));
        }
        finally { Directory.Delete(link); }
    }

    /// <summary>创建真实读取器可解析的最小 PBIP, 同时放入一个不参与改写的定义文件.</summary>
    private Task<ProjectSnapshot> CreateAsync()
    {
        var entry = PbipFixture.Create(Project);
        Directory.CreateDirectory(Path.GetDirectoryName(Visual)!);
        Directory.CreateDirectory(Path.GetDirectoryName(Bookmark)!);
        File.WriteAllText(Report, Binding);
        File.WriteAllText(Page, "{\"name\":\"main\",\"displayName\":\"销售额\",\"field\":" + Binding + "}");
        File.WriteAllText(Visual, "{\"name\":\"card\",\"field\":" + Binding + "}");
        File.WriteAllText(Bookmark, Binding);
        File.WriteAllText(Version, """{"version":"2.0.0"}""");
        return new ProjectReader().ReadAsync(entry, default);
    }

    /// <summary>采集本例的完整磁盘字节, 不用修改时间推断一致性.</summary>
    private Dictionary<string, byte[]> Files() => Directory.GetFiles(Project, "*", SearchOption.AllDirectories)
        .ToDictionary(file => file, File.ReadAllBytes);

    /// <summary>验证原文件均未改变且未新增文件.</summary>
    private void AssertUnchanged(Dictionary<string, byte[]> expected)
    {
        var actual = Files();
        Assert.Equal(expected.Count, actual.Count);
        foreach (var pair in expected) Assert.Equal(pair.Value, actual[pair.Key]);
    }

    /// <summary>仅清理本测试实例创建的临时目录.</summary>
    public void Dispose() { if (Directory.Exists(root)) Directory.Delete(root, true); }
}
