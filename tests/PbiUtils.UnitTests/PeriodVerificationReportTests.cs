// FilePath    : pbi-utils\tests\PbiUtils.UnitTests\PeriodVerificationReportTests.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 按 Desktop 的 PBIP 相对路径、PBIR 页面筛选和矩阵投影核验固定验证工程.

using System.Text.Json;
using PbiUtils.Application.Calendar.TimeIntelligence;
using PbiUtils.Infrastructure.Calendar.TimeIntelligence;
using PbiUtils.Infrastructure.SampleData;
using Xunit;
using TOM = Microsoft.AnalysisServices.Tabular;

namespace PbiUtils.UnitTests;

/// <summary>从工程入口沿报表和模型定位核验页, 避免仅测试两个生成结果相等.</summary>
public sealed class PeriodVerificationReportTests
{
    /// <summary>实际值、预设值和判定使用同一日期筛选, 矩阵按原始顺序展示全部正式度量.</summary>
    [Fact]
    public void MatrixUsesAllProductionMeasuresOnRowsWithOneLockedDay()
    {
        var directory = Directory.CreateTempSubdirectory("pbi-utils-period-report-");
        try
        {
            PeriodVerificationProject.Write(directory.FullName, CancellationToken.None);
            var page = AssertVerificationMatrix(directory.FullName);
            Assert.Equal(1920, page.GetProperty("width").GetInt32());
            Assert.Equal(1080, page.GetProperty("height").GetInt32());
        }
        finally { directory.Delete(true); }
    }

    /// <summary>只读核对手工维护的 PBIP, 允许 Desktop 调整页面布局和保存工程元数据.</summary>
    [Fact]
    public void CheckedInMatrixUsesProductionMeasuresOnTheLockedDay()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "AGENTS.md"))) root = root.Parent;
        Assert.NotNull(root);
        AssertVerificationMatrix(Path.Combine(root.FullName, "tests", "TimeIntelligence", "TimeIntelligence"));
    }

    /// <summary>从指定 PBIP 入口核对模型关系、核验列、日期筛选与全部度量绑定, 返回活动页供布局检查.</summary>
    private static JsonElement AssertVerificationMatrix(string project)
    {
        var entry = Read(Path.Combine(project, "TimeIntelligence.pbip"));
        var report = Path.Combine(project, entry.GetProperty("artifacts")[0].GetProperty("report").GetProperty("path").GetString()!);
        var binding = Read(Path.Combine(report, "definition.pbir")).GetProperty("datasetReference").GetProperty("byPath").GetProperty("path").GetString()!;
        using var database = TOM.TmdlSerializer.DeserializeDatabaseFromFolder(Path.Combine(report, binding, "definition"));
        var model = database.Model;
        var relationship = Assert.IsType<TOM.SingleColumnRelationship>(Assert.Single(model.Relationships));
        Assert.True(relationship.IsActive);
        Assert.Same(model.Tables["事实"].Columns["日期"], relationship.FromColumn);
        Assert.Same(model.Tables["日期"].Columns["日期"], relationship.ToColumn);
        Assert.Equal(["实际值", "预设值", "判定"], model.Tables["核验"].CalculationGroup.CalculationItems
            .OrderBy(item => item.Ordinal).Select(item => item.Name));
        var pages = Path.Combine(report, "definition", "pages");
        var pageId = Read(Path.Combine(pages, "pages.json")).GetProperty("activePageName").GetString()!;
        var page = Read(Path.Combine(pages, pageId, "page.json"));
        Assert.Equal("ActualSize", page.GetProperty("displayOption").GetString());

        var filter = Assert.Single(page.GetProperty("filterConfig").GetProperty("filters").EnumerateArray());
        Assert.True(filter.GetProperty("isLockedInViewMode").GetBoolean());
        AssertField(filter.GetProperty("field").GetProperty("Column"), "日期", "日期");
        var predicate = filter.GetProperty("filter");
        var source = Assert.Single(predicate.GetProperty("From").EnumerateArray());
        Assert.Equal("日期", source.GetProperty("Entity").GetString());
        var selection = predicate.GetProperty("Where")[0].GetProperty("Condition").GetProperty("In");
        var dateColumn = Assert.Single(selection.GetProperty("Expressions").EnumerateArray()).GetProperty("Column");
        Assert.Equal(source.GetProperty("Name").GetString(), dateColumn.GetProperty("Expression").GetProperty("SourceRef").GetProperty("Source").GetString());
        Assert.Equal("日期", dateColumn.GetProperty("Property").GetString());
        var dateValue = Assert.Single(Assert.Single(selection.GetProperty("Values").EnumerateArray()).EnumerateArray());
        Assert.Equal("datetime'2026-11-27T00:00:00'", dateValue.GetProperty("Literal").GetProperty("Value").GetString());

        var visuals = Directory.GetFiles(Path.Combine(pages, pageId, "visuals"), "visual.json", SearchOption.AllDirectories)
            .Select(path => Read(path).GetProperty("visual")).ToArray();
        var visual = Assert.Single(visuals, item => item.GetProperty("visualType").GetString() == "pivotTable");
        AssertSampleBrand(report, Assert.Single(visuals, item => item.GetProperty("visualType").GetString() == "image"));
        var valueOptions = visual.GetProperty("objects").GetProperty("values")[0].GetProperty("properties");
        Assert.Equal("true", valueOptions.GetProperty("valuesOnRow").GetProperty("expr").GetProperty("Literal").GetProperty("Value").GetString());
        var query = visual.GetProperty("query").GetProperty("queryState");
        var column = Assert.Single(query.GetProperty("Columns").GetProperty("projections").EnumerateArray());
        AssertField(column.GetProperty("field").GetProperty("Column"), "核验", "核验列");
        string[] ids = [.. ScaffoldTimeIntelligence.Templates.Select(template => template.Id)];
        var expected = ScaffoldTimeIntelligence.Generate("销售额", new("日期", "日期", "事实", ["销售额"], ids));
        var values = query.GetProperty("Values").GetProperty("projections");
        Assert.Equal(51, values.GetArrayLength());
        for (var index = 0; index < expected.Count; index++)
        {
            var measure = expected[index];
            AssertField(values[index].GetProperty("field").GetProperty("Measure"), "事实", measure.Name);
            Assert.Equal(measure.Expression.Trim().ReplaceLineEndings(), model.Tables["事实"].Measures[measure.Name].Expression.Trim().ReplaceLineEndings());
        }
        return page;
    }

    /// <summary>从报表和标识视觉的实际注册表定位资源, 逐字节比较两个示例主题并核对品牌图形.</summary>
    private static void AssertSampleBrand(string report, JsonElement image)
    {
        const string source = "pbip/demo.Report/";
        using var sample = JsonDocument.Parse(SampleResources.Read(source + "definition/report.json"));
        var definition = Read(Path.Combine(report, "definition", "report.json"));
        var themes = definition.GetProperty("themeCollection");
        Assert.True(JsonElement.DeepEquals(sample.RootElement.GetProperty("themeCollection"), themes));
        var packages = definition.GetProperty("resourcePackages");
        foreach (var theme in themes.EnumerateObject())
        {
            var packageName = theme.Value.GetProperty("type").GetString()!;
            var package = Assert.Single(packages.EnumerateArray(), item => item.GetProperty("name").GetString() == packageName);
            var asset = Assert.Single(package.GetProperty("items").EnumerateArray(), item => item.GetProperty("name").GetString() == theme.Value.GetProperty("name").GetString());
            var relative = "StaticResources/" + packageName + "/" + asset.GetProperty("path").GetString();
            Assert.Equal(SampleResources.Read(source + relative), File.ReadAllBytes(Path.Combine(report, relative)));
        }
        var reference = image.GetProperty("objects").GetProperty("general")[0].GetProperty("properties").GetProperty("imageUrl").GetProperty("expr").GetProperty("ResourcePackageItem");
        var images = Assert.Single(packages.EnumerateArray(), p => p.GetProperty("name").GetString() == reference.GetProperty("PackageName").GetString());
        var logo = Assert.Single(images.GetProperty("items").EnumerateArray(), item => item.GetProperty("name").GetString() == reference.GetProperty("ItemName").GetString());
        var logoFile = Path.Combine(report, "StaticResources", images.GetProperty("name").GetString()!, logo.GetProperty("path").GetString()!);
        Assert.Contains("jiaopengzi-logo-svg", File.ReadAllText(logoFile));
    }

    /// <summary>读取生成的工程定义并释放 JSON 文档, 文件损坏时直接使测试失败.</summary>
    private static JsonElement Read(string path)
    {
        using var json = JsonDocument.Parse(File.ReadAllText(path));
        return json.RootElement.Clone();
    }

    /// <summary>核对 PBIR 直接引用的表与列或度量, 包括重名字段的表限定.</summary>
    private static void AssertField(JsonElement field, string entity, string property)
    {
        Assert.Equal(entity, field.GetProperty("Expression").GetProperty("SourceRef").GetProperty("Entity").GetString());
        Assert.Equal(property, field.GetProperty("Property").GetString());
    }
}
