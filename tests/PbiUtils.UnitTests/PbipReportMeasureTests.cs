// FilePath    : pbi-utils\tests\PbiUtils.UnitTests\PbipReportMeasureTests.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 在独立 PBIP 文件事务内验证度量引用联动、拒绝删除、并发保护与回滚.

using System.Text.Json;
using PbiUtils.Application.Models.Configuration;
using PbiUtils.Application.Models.Editing;
using PbiUtils.Core;
using PbiUtils.Infrastructure.Models.Configuration;
using PbiUtils.Infrastructure.Models.Pbip;
using PbiUtils.Infrastructure.Projects;
using TOM = Microsoft.AnalysisServices.Tabular;
using Xunit;

namespace PbiUtils.UnitTests;

/// <summary>临时工程使用实际 TOM 及 PBIR 文件, 不连接用户的 Power BI Desktop.</summary>
public sealed class PbipReportMeasureTests : IDisposable
{
    private const string Binding = """{"Measure":{"Expression":{"SourceRef":{"Entity":"销售"}},"Property":"销售额"}}""";
    private readonly string root = Path.Combine(Path.GetTempPath(), "pbi-report-measure-" + Guid.NewGuid().ToString("N"));
    private readonly ProjectReader reader = new();
    private string Project => Path.Combine(root, "source", "pbip");
    private string Definition => Path.Combine(Project, "report", "definition");
    private string Bookmark => Path.Combine(Definition, "bookmarks", "b.bookmark.json");
    private string Visual => Path.Combine(Definition, "pages", "main", "visuals", "card", "visual.json");
    private string Bim => Path.Combine(Project, "model", "model.bim");
    private static ModelConfigurationRequest Tag => new(TemplateQueries: ["Unit"], UnitMarker: ".单位",
        CalculationGroupBaseMeasures: new() { ["Unit"] = ["销售额"] });

    /// <summary>同一绑定下的报表、页面、视觉和书签与模型共同发布, 其他工程及业务文本不被改写.</summary>
    /// <param name="tmdl">分别通过 TMDL 和 BIM 实际序列化与回读.</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TaggingPublishesModelAndOnlyTheBoundReport(bool tmdl)
    {
        var entry = Create();
        if (tmdl)
        {
            using var db = TOM.JsonSerializer.DeserializeDatabase(File.ReadAllText(Bim));
            TOM.TmdlSerializer.SerializeDatabaseToFolder(db, Path.Combine(Project, "model", "definition"));
            File.Delete(Bim);
            File.WriteAllText(Path.Combine(Project, "model", "definition.pbism"), """{"version":"4.2"}""");
        }
        var neighbor = Path.Combine(Project, "other.Report", "definition", "report.json");
        Directory.CreateDirectory(Path.GetDirectoryName(neighbor)!);
        File.WriteAllText(neighbor, Binding);
        using var compiler = new ModelConfigurationCompiler();
        using var workspace = new ChangeWorkspace(Path.Combine(root, "user"));
        using var edits = new ModelEditService(reader, workspace);
        var baseline = await reader.ReadAsync(entry, default);
        edits.Select(baseline);
        var request = await compiler.PrepareAsync(Tag, baseline, default);
        var saved = await edits.EditConfigurationAndSaveAsync(request, default);
        Assert.Contains(saved.Model.Measures, item => item.Name == "销售额.单位");
        Assert.Equal(saved.BaselineId, (await reader.ReadAsync(entry, default)).BaselineId);
        foreach (var file in new[] { Visual, Bookmark, Path.Combine(Definition, "report.json"), Path.Combine(Definition, "pages", "main", "page.json") })
            Assert.Contains("\"Property\":\"销售额.单位\"", File.ReadAllText(file));
        Assert.Contains("\"displayName\":\"销售额\"", File.ReadAllText(Visual));
        Assert.Contains("\"queryRef\":\"销售.销售额.单位\"", File.ReadAllText(Visual));
        Assert.Equal(Binding, File.ReadAllText(neighbor));
        Assert.Empty(Directory.GetDirectories(root, ".pbi-utils-stage-*", SearchOption.AllDirectories));
    }

    /// <summary>书签引用阻止即时删除后允许继续编辑, 书签变化时拒绝基于原观察的修改.</summary>
    [Fact]
    public async Task BookmarkGuardsDeletionAndParticipatesInOriginalBaseline()
    {
        var entry = PbipFixture.Create(Project);
        Directory.CreateDirectory(Path.GetDirectoryName(Bookmark)!);
        File.WriteAllText(Bookmark, Binding);
        var original = File.ReadAllBytes(Bim);
        using var workspace = new ChangeWorkspace(Path.Combine(root, "user"));
        using var edits = new ModelEditService(reader, workspace);
        var baseline = await reader.ReadAsync(entry, default);
        edits.Select(baseline);
        var delete = new ModelEditRequest("measure.batch", "批量", "items",
            JsonSerializer.Serialize(new MeasureBatch(baseline.BaselineId, [new("delete", "销售", "销售额")]), JsonSerializerOptions.Web));
        var error = await Assert.ThrowsAsync<AppException>(() => edits.EditAndSaveAsync(delete, default));
        Assert.Equal("REPORT_MEASURE_IN_USE", error.Code);
        Assert.False(edits.HasPendingChanges);
        Assert.Equal(original, File.ReadAllBytes(Bim));
        Assert.Equal(Binding, File.ReadAllText(Bookmark));
        var next = await edits.EditAndSaveAsync(new("measure.set", "销售额", "description", "仍可编辑", "销售"), default);
        Assert.Equal("仍可编辑", Assert.Single(next.Model.Measures).Description);
        var changed = File.ReadAllBytes(Bim);
        File.WriteAllText(Bookmark, "{}");
        var stale = await Assert.ThrowsAsync<AppException>(() => workspace.CreateDraftAsync(next, default));
        Assert.Equal("STALE_BASELINE", stale.Code);
        Assert.Equal("{}", File.ReadAllText(Bookmark));
        Assert.Equal(changed, File.ReadAllBytes(Bim));
    }

    /// <summary>显式暂存的用户草稿因报表引用被拒绝时保留原内容, 直至用户放弃.</summary>
    [Fact]
    public async Task ReportRejectionPreservesExplicitlyStagedDraft()
    {
        var entry = Create();
        using var workspace = new ChangeWorkspace(Path.Combine(root, "user"));
        using var edits = new ModelEditService(reader, workspace);
        var baseline = await reader.ReadAsync(entry, default);
        edits.Select(baseline);
        var delete = new ModelEditRequest("measure.batch", "批量", "items",
            JsonSerializer.Serialize(new MeasureBatch(baseline.BaselineId, [new("delete", "销售", "销售额")]), JsonSerializerOptions.Web));
        await edits.StageAsync(delete, default);
        var error = await Assert.ThrowsAsync<AppException>(() => edits.SaveAsync(default));
        Assert.Equal("REPORT_MEASURE_IN_USE", error.Code);
        Assert.True(edits.HasPendingChanges);
        Assert.Empty((await edits.ReadAsync(entry, default)).Model.Measures);
        Assert.Equal(baseline.BaselineId, (await edits.DiscardAsync(default)).BaselineId);
        Assert.False(edits.HasPendingChanges);
    }

    /// <summary>模型文件发布后锁住视觉文件, 逐文件事务应恢复本轮写入的模型与报表原始字节.</summary>
    [Fact]
    public async Task LockedVisualRollsBackModelAndEarlierReportChanges()
    {
        var entry = Create();
        var originals = Directory.GetFiles(Project, "*", SearchOption.AllDirectories).ToDictionary(file => file, File.ReadAllBytes);
        using var compiler = new ModelConfigurationCompiler();
        using var workspace = new ChangeWorkspace(Path.Combine(root, "user"));
        var snapshot = await reader.ReadAsync(entry, default);
        var request = await compiler.PrepareAsync(Tag, snapshot, default);
        using var configuration = request.Configuration!;
        var transaction = await workspace.PrepareAsync(snapshot, [request], default);
        FileStream? locked = null;
        try
        {
            var failure = await Assert.ThrowsAsync<AppException>(() => workspace.PublishAsync(transaction, default,
                () => locked = File.Open(Visual, FileMode.Open, FileAccess.Read, FileShare.Read)));
            Assert.Equal("CHANGE_ROLLED_BACK", failure.Code);
        }
        finally { locked?.Dispose(); }
        foreach (var file in originals) Assert.Equal(file.Value, File.ReadAllBytes(file.Key));
        Assert.Empty(Directory.GetDirectories(root, ".pbi-utils-stage-*", SearchOption.AllDirectories));
    }

    /// <summary>创建只含一个度量的嵌套测试入口, 报表各层均带同一绑定.</summary>
    private string Create()
    {
        var entry = PbipFixture.Create(Project);
        Directory.CreateDirectory(Path.GetDirectoryName(Bookmark)!);
        Directory.CreateDirectory(Path.GetDirectoryName(Visual)!);
        File.WriteAllText(Bookmark, Binding);
        File.WriteAllText(Path.Combine(Definition, "report.json"), "{\"filterConfig\":{\"filters\":[{\"field\":" + Binding + "}]}}");
        File.WriteAllText(Path.Combine(Definition, "pages", "main", "page.json"),
            "{\"name\":\"main\",\"displayName\":\"销售额\",\"filterConfig\":{\"filters\":[{\"field\":" + Binding + "}]}}");
        File.WriteAllText(Visual, "{\"name\":\"card\",\"visual\":{\"visualType\":\"card\",\"query\":{\"queryState\":{\"Values\":{\"projections\":[{\"field\":"
            + Binding + ",\"queryRef\":\"销售.销售额\",\"displayName\":\"销售额\"}]}}}}}");
        return entry;
    }

    /// <summary>仅删除当前用例独占的临时工程与用户数据.</summary>
    public void Dispose() { if (Directory.Exists(root)) Directory.Delete(root, true); }
}
