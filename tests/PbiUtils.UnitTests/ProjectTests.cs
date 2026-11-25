// FilePath    : pbi-utils\tests\PbiUtils.UnitTests\ProjectTests.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 以临时独立工程验证内容识别, 官方模型读取与路径安全.

using PbiUtils.Infrastructure.Projects;
using PbiUtils.Infrastructure.Models.Pbip;
using PbiUtils.Application.Models.Editing;
using PbiUtils.Application.Models;
using PbiUtils.Application;
using PbiUtils.Core;
using PbiUtils.Infrastructure;
using Xunit;

namespace PbiUtils.UnitTests;

/// <summary>独立夹具不会读取或改写用户工程.</summary>
public sealed class ProjectTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "pbi-utils-tests", Guid.NewGuid().ToString("N"));
    private readonly ProjectService service = new(new ProjectReader());

    /// <summary>建立最小内容契约夹具, 不声称为 Desktop 黄金模板.</summary>
    public ProjectTests()
    {
        Write("示例.pbip", """{"version":"1.0","artifacts":[{"report":{"path":"report"}}]}""");
        Write("report/definition.pbir", """{"version":"4.0","datasetReference":{"byPath":{"path":"../model"}}}""");
        Write("report/definition/report.json", "{}");
        Write("report/definition/pages/pages.json", """{"pageOrder":["p1"]}""");
        Write("report/definition/pages/p1/page.json", """{"name":"p1","displayName":"中文页","width":1280,"height":720}""");
        Write("model/definition.pbism", """{"version":"1.0"}""");
        Write("model/model.bim", """{"name":"测试","compatibilityLevel":1600,"model":{"culture":"zh-CN","tables":[{"name":"销售","columns":[{"name":"金额","dataType":"int64","sourceColumn":"金额"}],"measures":[{"name":"销售额","expression":"SUM('销售'[金额])","formatString":"0.00","description":"说明"}]}]}}""");
    }
    /// <summary>只在本测试唯一目录写入已知夹具.</summary>
    private void Write(string relative, string text)
    {
        var path = Path.Combine(root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }
    /// <summary>验证真实解析结果、原文保留、重复读取基线一致和源字节不变.</summary>
    [Fact]
    public async Task ReadsBoundModelAndReportWithoutChangingSource()
    {
        var before = File.ReadAllBytes(Path.Combine(root, "model/model.bim"));
        var result = await service.InspectAsync(root, default);
        Assert.Equal("TMSL", result.ModelFormat);
        Assert.Equal("PBIR", result.ReportFormat);
        Assert.Equal("销售额", Assert.Single(result.Model.Measures).Name);
        Assert.Equal("SUM('销售'[金额])", result.Model.Measures[0].Expression);
        Assert.Equal("中文页", Assert.Single(result.Pages).DisplayName);
        Assert.Equal(result.BaselineId, (await service.InspectAsync(root, default)).BaselineId);
        Assert.Equal(before, File.ReadAllBytes(Path.Combine(root, "model/model.bim")));
    }
    /// <summary>页面及视觉目录可独立更名. 只按定义身份应用顺序, 未列出的定义按显示名补齐.</summary>
    /// <param name="metadata">可选的页面排序文件, null 表示没有文件.</param>
    /// <param name="expected">预期显示顺序中的页面身份.</param>
    [Theory]
    [InlineData(null, "p2,p3,p1")]
    [InlineData("{}", "p2,p3,p1")]
    [InlineData("{\"pageOrder\":[]}", "p2,p3,p1")]
    [InlineData("{\"pageOrder\":[\"missing\",\"p3\",\"p3\"]}", "p3,p2,p1")]
    public async Task OrdersDefinedPagesByIdentityAndDisplayName(string? metadata, string expected)
    {
        var pages = Path.Combine(root, "report/definition/pages");
        Directory.Move(Path.Combine(pages, "p1"), Path.Combine(pages, "Sales"));
        Write("report/definition/pages/Sales/page.json", """{"name":"p1","displayName":"Zulu"}""");
        Write("report/definition/pages/Sales/visuals/RevenueCard/visual.json", """{"name":"v1","visual":{"visualType":"card"}}""");
        Write("report/definition/pages/Details/page.json", """{"name":"p3","displayName":"Middle"}""");
        Write("report/definition/pages/Overview/page.json", """{"name":"p2","displayName":"Alpha"}""");
        if (metadata is null) File.Delete(Path.Combine(pages, "pages.json"));
        else Write("report/definition/pages/pages.json", metadata);
        var snapshot = await service.InspectAsync(root, default);
        Assert.Equal(expected.Split(','), snapshot.Pages.Select(page => page.Id));
        Assert.Equal("v1", Assert.Single(snapshot.Pages.Single(page => page.Id == "p1").Visuals).Id);
        Assert.Contains(snapshot.Files, file => file.Path.EndsWith("Details/page.json", StringComparison.Ordinal));
    }

    /// <summary>坏绑定、未知版本、重复身份和畸形 JSON 均为明确失败.</summary>
    [Theory]
    [InlineData("report/definition.pbir", "{\"version\":\"4.0\",\"datasetReference\":{\"byPath\":{\"path\":\"../../outside\"}}}", "UNSAFE_PROJECT_PATH")]
    [InlineData("model/definition.pbism", "{\"version\":\"99.0\"}", "UNSUPPORTED_VERSION")]
    [InlineData("model/definition.pbism", "{\"version\":\"1.0\",\"version\":\"4.0\"}", "INVALID_PROJECT")]
    [InlineData("report/definition.pbir", "{\"version\":\"4.0\",\"datasetReference\":{\"byConnection\":{}}}", "REMOTE_MODEL_UNSUPPORTED")]
    [InlineData("model/model.bim", "not json", "MODEL_PARSE_FAILED")]
    [InlineData("report/definition/pages/Duplicate/page.json", "{\"name\":\"p1\",\"displayName\":\"冲突\"}", "INVALID_REPORT_REFERENCE")]
    public async Task RejectsInvalidContent(string file, string content, string code)
    {
        Write(file, content);
        Assert.Equal(code, (await Assert.ThrowsAsync<AppException>(() => service.InspectAsync(root, default))).Code);
    }
    /// <summary>不任意选择第一个工程, 并在取消后不继续读取.</summary>
    [Fact]
    public async Task AmbiguityAndCancellation()
    {
        Write("第二.pbip", "{}");
        Assert.Equal("AMBIGUOUS_PROJECT", (await Assert.ThrowsAsync<AppException>(() => service.InspectAsync(root, default))).Code);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.InspectAsync(root, new(true)));
    }
    /// <summary>清理本测试拥有的唯一临时根, 不操作其他目录.</summary>
    public void Dispose() => Directory.Delete(root, true);

    /// <summary>通过当前模型写入入口核验日期与期间生成的幂等性, 并保留外部修改的度量值.</summary>
    [Fact]
    public async Task CalendarAndPeriodEditsAreIdempotentAndRejectManualEdits()
    {
        var entry = Path.Combine(root, "示例.pbip");
        var reader = new ProjectReader();
        using var workspace = new ChangeWorkspace();
        using var edits = new ModelEditService(reader, workspace);
        edits.Select(await reader.ReadAsync(entry, default));
        var calendar = new ModelEditRequest("calendar.create", "Calendar", "config", """{"startYear":2024,"endYear":2025}""");
        var calendarResult = await edits.EditAndSaveAsync(calendar, default);
        Assert.Equal(7, calendarResult.Model.Tables.Single(t => t.Name == "Calendar").Columns.Count);
        Assert.Equal(calendarResult.BaselineId, (await edits.EditAndSaveAsync(calendar, default)).BaselineId);

        var period = new ModelEditRequest("period.generate", "销售额", "config", """{"dateTable":"Calendar","dateColumn":"Date","measureTable":"销售","templates":["YTD","YOY","PY"]}""");
        var periodResult = await edits.EditAndSaveAsync(period, default);
        Assert.Equal(4, periodResult.Model.Measures.Count);
        Assert.Equal("0.00%", periodResult.Model.Measures.Single(m => m.Name == "销售额 同比率").FormatString);
        Assert.Equal(periodResult.BaselineId, (await edits.EditAndSaveAsync(period, default)).BaselineId);
        var bim = Path.Combine(root, "model/model.bim");
        var json = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(bim))!;
        json["model"]!["tables"]![0]!["measures"]![1]!["expression"] = "123";
        File.WriteAllText(bim, json.ToJsonString());
        edits.Select(await reader.ReadAsync(entry, default));
        Assert.Equal("GENERATED_OBJECT_CONFLICT", (await Assert.ThrowsAsync<AppException>(() => edits.EditAndSaveAsync(period, default))).Code);
    }
}
