// FilePath    : pbi-utils\tests\PbiUtils.UnitTests\PbirLocalDateTests.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 用离线 PBIP 验证报表引用、未知保留和日期表提交前报表复核.

using System.Text.Json;
using PbiUtils.Application.Models;
using PbiUtils.Application.Models.Editing;
using PbiUtils.Core;
using PbiUtils.Infrastructure.Models.Pbip;
using PbiUtils.Infrastructure.Projects;
using TOM = Microsoft.AnalysisServices.Tabular;
using Xunit;

namespace PbiUtils.UnitTests;

public sealed class PbirLocalDateTests : IDisposable
{
    private const string Target = "localdatetable_one";
    private readonly string root = Path.Combine(Path.GetTempPath(), "pbi-date-report-" + Guid.NewGuid().ToString("N"));
    private readonly string entry;
    private readonly ProjectReader reader = new();

    /// <summary>建立含两组业务列变体和空白页的私有临时工程.</summary>
    public PbirLocalDateTests()
    {
        entry = PbipFixture.Create(Path.Combine(root, "source"));
        var file = Path.Combine(root, "source/model/model.bim");
        using var db = TOM.JsonSerializer.DeserializeDatabase(File.ReadAllText(file));
        db.CompatibilityLevel = 1702;
        McpWriteModelTests.AddLocalDates(db.Model);
        File.WriteAllText(file, TOM.JsonSerializer.SerializeDatabase(db));
        Write("version.json", """{"version":"2.0.0"}""");
        Write("pages/pages.json", """{"pageOrder":["p"]}""");
        Write("pages/p/page.json", """{"name":"p","displayName":"隐藏页","visibility":"HiddenInViewMode"}""");
    }

    /// <summary>仅向本夹具报表写入相对定义文件.</summary>
    private void Write(string relative, string json)
    {
        var file = Path.Combine(root, "source/report/definition", relative);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, json);
    }

    private static LocalDateReportCheck Check(ProjectSnapshot snapshot) =>
        Assert.IsType<LocalDateReportCheck>(snapshot.Model.Tables.Single(table => table.Name == Target).LocalDateReport);

    /// <summary>普通日期列不使用变体. 换成经查询别名绑定的日期层次结构后, 只保护对应目标.</summary>
    [Fact]
    public async Task HiddenVisualUsesOnlyTheBoundVariation()
    {
        const string path = "pages/p/visuals/v/visual.json";
        Write(path, """
            {"name":"v","visual":{"visualType":"tableEx","field":{"Column":{"Expression":{"SourceRef":{"Entity":"销售"}},"Property":"one"}},"queryRef":"销售.one"}}
            """);
        var plain = await reader.ReadAsync(entry, default);
        Assert.Equal("clear", Check(plain).Status);
        Write(path, """
            {"name":"v","visual":{"visualType":"tableEx","query":{
              "From":[{"Name":"s","Entity":"销售","Type":0}],
              "Select":[{"HierarchyLevel":{"Expression":{"Hierarchy":{"Expression":{"PropertyVariationSource":{
                "Expression":{"SourceRef":{"Source":"s"}},"Name":"Variation","Property":"one"
              }},"Hierarchy":"Date Hierarchy"}},"Level":"Day"}}]}}}
            """);
        var used = await reader.ReadAsync(entry, default);
        Assert.NotEqual(plain.BaselineId, used.BaselineId);
        Assert.NotNull(plain.Model.LocalDateBindingId);
        Assert.Equal(plain.Model.LocalDateBindingId, used.Model.LocalDateBindingId);
        Assert.Equal("used", Check(used).Status);
        Assert.Equal("隐藏页 (p) / v", Assert.Single(Check(used).References));
        Assert.Equal("clear", used.Model.Tables.Single(table => table.Name == "LocalDateTable_two").LocalDateReport?.Status);
    }

    /// <summary>报表筛选和书签分别覆盖直接引用和扁平变体投影, 不回传业务筛选值.</summary>
    [Fact]
    public async Task FiltersAndBookmarksAreIncludedInTheBaseline()
    {
        Write("report.json", """{"filterConfig":{"filters":[{"field":{"SourceRef":{"Entity":"LocalDateTable_ONE"}}}]}}""");
        var filter = await reader.ReadAsync(entry, default);
        Assert.Equal("report.json", Assert.Single(Check(filter).References));
        Write("bookmarks/bookmarks.json", """{"items":[{"name":"b"}]}""");
        Write("bookmarks/b.bookmark.json", """{"name":"b","explorationState":{"queryRef":"销售.one.Variation.Date Hierarchy.Day"}}""");
        var bookmark = await reader.ReadAsync(entry, default);
        Assert.NotEqual(filter.BaselineId, bookmark.BaselineId);
        Assert.Contains(Check(bookmark).References, value => value.Contains("b.bookmark.json", StringComparison.Ordinal));
        Assert.Contains(bookmark.Files, file => file.Path.EndsWith("b.bookmark.json", StringComparison.Ordinal));
    }

    /// <summary>报告缺项、未解析别名、未来版本或额外不透明定义均不能推断未使用.</summary>
    [Theory]
    [InlineData("version.json", """{"version":"99.0.0"}""")]
    [InlineData("pages/pages.json", """{"pageOrder":["p","missing"]}""")]
    [InlineData("bookmarks/bookmarks.json", """{"items":[{"name":"missing"}]}""")]
    [InlineData("bookmarks/b.bookmark.json", "{")]
    [InlineData("report.json", """{"field":{"SourceRef":{"Source":"missing"}}}""")]
    [InlineData("extension.bin", "opaque")]
    public async Task IncompleteReportIsUnknown(string path, string json)
    {
        Write(path, json);
        Assert.Equal("unknown", Check(await reader.ReadAsync(entry, default)).Status);
    }

    /// <summary>单独模型和旧格式报表未提供可核验的增强定义.</summary>
    [Fact]
    public async Task MissingAndLegacyReportsAreUnknown()
    {
        Assert.Equal("unknown", Check(await reader.ReadAsync(Path.Combine(root, "source/model"), default)).Status);
        Directory.Move(Path.Combine(root, "source/report/definition"), Path.Combine(root, "saved-definition"));
        File.WriteAllText(Path.Combine(root, "source/report/report.json"), "{}");
        Assert.Equal("unknown", Check(await reader.ReadAsync(entry, default)).Status);
    }

    /// <summary>计划准备后新增书签或尚无定义的视觉目录, 必须在提交回调之前停止.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PublishRechecksReportBeforeCommit(bool bookmark)
    {
        using var workspace = new ChangeWorkspace(Path.Combine(root, "user"));
        var before = await reader.ReadAsync(entry, default);
        var batch = new TableDeleteBatch(before.ProjectId, before.BaselineId, [Target]);
        var edit = new ModelEditRequest(TableDeleteBatch.RemoveLocalDateTables, "tables", "items", JsonSerializer.Serialize(batch, JsonSerializerOptions.Web));
        var plan = await workspace.PrepareAsync(before, [edit], default);
        if (bookmark)
        {
            Write("bookmarks/bookmarks.json", """{"items":[{"name":"b"}]}""");
            Write("bookmarks/b.bookmark.json", """{"name":"b","explorationState":{"SourceRef":{"Entity":"localdatetable_one"}}}""");
        }
        else Directory.CreateDirectory(Path.Combine(root, "source/report/definition/pages/p/visuals/unfinished"));
        var committed = false;
        var error = await Assert.ThrowsAsync<AppException>(() => workspace.PublishAsync(plan, default, () => committed = true));
        Assert.Equal(bookmark ? "STALE_BASELINE" : "TABLE_REFERENCED", error.Code);
        Assert.False(committed);
        Assert.Equal(bookmark ? "used" : "unknown", Check(await reader.ReadAsync(entry, default)).Status);
    }

    /// <summary>仅清理当前测试创建的独占工程.</summary>
    public void Dispose() => Directory.Delete(root, true);
}
