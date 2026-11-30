// FilePath    : pbi-utils\tests\PbiUtils.UnitTests\PeriodVerificationReportTests.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 按 Desktop 的 PBIP 相对路径、PBIR 页面筛选和矩阵投影核验固定验证工程.

using System.Globalization;
using System.Text.Json;
using PbiUtils.Application.Calendar.TimeIntelligence;
using PbiUtils.Infrastructure.SampleData;
using Xunit;
using TOM = Microsoft.AnalysisServices.Tabular;

namespace PbiUtils.UnitTests;

/// <summary>从工程入口沿报表和模型定位核验页, 避免仅测试两个生成结果相等.</summary>
public sealed class PeriodVerificationReportTests
{
    /// <summary>从正式入口生成工程, 与手工模板逐文件逐字节核对, 并检查矩阵绑定.</summary>
    [Fact]
    public async Task GeneratedProjectMatchesMaintainedTemplate()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "AGENTS.md"))) root = root.Parent;
        Assert.NotNull(root);
        var template = Path.Combine(root.FullName, "src", "PbiUtils.Infrastructure", "SampleData", "Assets", "pbip", "TimeIntelligence");
        var directory = Directory.CreateTempSubdirectory("pbi-utils-period-report-");
        try
        {
            var result = await new SampleDataAdapter().VerifyTimeIntelligenceAsync(directory.FullName, null, CancellationToken.None);
            var output = Path.GetDirectoryName(result.ProjectPath)!;
            var files = Directory.GetFiles(template, "*", SearchOption.AllDirectories)
                .Select(file => Path.GetRelativePath(template, file))
                .Where(file => !file.Split(Path.DirectorySeparatorChar).Contains(".mimosa")
                    && !file.EndsWith(Path.Combine(".pbi", "localSettings.json"), StringComparison.OrdinalIgnoreCase)
                    && !file.EndsWith(Path.Combine(".pbi", "cache.abf"), StringComparison.OrdinalIgnoreCase))
                .Order(StringComparer.Ordinal).ToArray();
            Assert.Equal(files, Directory.GetFiles(output, "*", SearchOption.AllDirectories)
                .Select(file => Path.GetRelativePath(output, file)).Order(StringComparer.Ordinal));
            foreach (var file in files)
                Assert.Equal(File.ReadAllBytes(Path.Combine(template, file)), File.ReadAllBytes(Path.Combine(output, file)));
            AssertVerificationMatrix(output);
        }
        finally { directory.Delete(true); }
    }

    /// <summary>沿 PBIP 入口核对指定工程的正式度量、单选核对日和视觉资源.</summary>
    private static void AssertVerificationMatrix(string project)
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
        var calculationItems = model.Tables["核验"].CalculationGroup.CalculationItems;
        Assert.Equal(["实际值", "预设值", "判定"], calculationItems
            .OrderBy(item => item.Ordinal).Select(item => item.Name));
        var pages = Path.Combine(report, "definition", "pages");
        var pageId = Read(Path.Combine(pages, "pages.json")).GetProperty("activePageName").GetString()!;
        var page = Read(Path.Combine(pages, pageId, "page.json"));
        Assert.Equal("ActualSize", page.GetProperty("displayOption").GetString());

        var filter = Assert.Single(page.GetProperty("filterConfig").GetProperty("filters").EnumerateArray());
        var filterOptions = filter.GetProperty("objects").GetProperty("general")[0].GetProperty("properties");
        Assert.Equal("true", filterOptions.GetProperty("requireSingleSelect").GetProperty("expr").GetProperty("Literal").GetProperty("Value").GetString());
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
            .Select(Read).ToArray();
        var matrix = Assert.Single(visuals, item => item.GetProperty("visual").GetProperty("visualType").GetString() == "pivotTable");
        var visual = matrix.GetProperty("visual");
        var matrixMeasureFilters = matrix.GetProperty("filterConfig").GetProperty("filters").EnumerateArray()
            .Select(item => item.GetProperty("field"))
            .Where(field => field.TryGetProperty("Measure", out _))
            .Select(field => field.GetProperty("Measure")).ToArray();
        AssertReportBrand(report, Assert.Single(visuals.Select(item => item.GetProperty("visual")),
            item => item.GetProperty("visualType").GetString() == "image"));
        var valueOptions = visual.GetProperty("objects").GetProperty("values")[0].GetProperty("properties");
        Assert.Equal("true", valueOptions.GetProperty("valuesOnRow").GetProperty("expr").GetProperty("Literal").GetProperty("Value").GetString());
        var query = visual.GetProperty("query").GetProperty("queryState");
        var column = Assert.Single(query.GetProperty("Columns").GetProperty("projections").EnumerateArray());
        AssertField(column.GetProperty("field").GetProperty("Column"), "核验", "核验列");
        using var presetStream = typeof(PeriodVerificationReportTests).Assembly.GetManifestResourceStream("PbiUtils.Tests.PeriodVerification.Expected");
        Assert.NotNull(presetStream);
        using var presets = JsonDocument.Parse(presetStream);
        var ids = presets.RootElement.EnumerateArray().Select(row => row.GetProperty("id").GetString()!).ToArray();
        var expected = ScaffoldTimeIntelligence.Generate("销售额", new("日期", "日期", "事实", ["销售额"], ids));
        var values = query.GetProperty("Values").GetProperty("projections");
        Assert.Equal(51, values.GetArrayLength());
        Assert.Equal(values.GetArrayLength(), matrixMeasureFilters.Length);
        for (var index = 0; index < expected.Count; index++)
        {
            var measure = expected[index];
            // 固定样例的矩阵绑定沿用已存度量名. 当前生成器只用于核对相同基础度量的计算正文.
            var id = ids[index];
            var fixtureName = $"销售额.{index.ToString("00", CultureInfo.InvariantCulture)}.{id}{(id.EndsWith('%') ? "" : ".单位")}";
            var projection = values[index];
            AssertField(projection.GetProperty("field").GetProperty("Measure"), "事实", fixtureName);
            Assert.Equal("事实." + fixtureName, projection.GetProperty("queryRef").GetString());
            Assert.Equal(fixtureName, projection.GetProperty("nativeQueryRef").GetString());
            var measureFilter = Assert.Single(matrixMeasureFilters, field => field.GetProperty("Property").GetString() == fixtureName);
            AssertField(measureFilter, "事实", fixtureName);
            var savedMeasure = model.Tables["事实"].Measures[fixtureName];
            Assert.Equal(@"时间智能\销售额", savedMeasure.DisplayFolder);
            Assert.Equal(measure.Expression.Trim().ReplaceLineEndings(), savedMeasure.Expression.Trim().ReplaceLineEndings());
            var selectedMeasure = $"ISSELECTEDMEASURE ( [{fixtureName}] )";
            Assert.Contains(selectedMeasure, calculationItems["预设值"].Expression, StringComparison.Ordinal);
            Assert.Contains(selectedMeasure, calculationItems["判定"].Expression, StringComparison.Ordinal);
        }
    }

    /// <summary>从实际资源包定位主题和品牌图形, 校验实际主题文件及品牌图形.</summary>
    /// <param name="report">报表定义与静态资源所在的目录.</param>
    /// <param name="image">引用已注册品牌图形的视觉对象.</param>
    private static void AssertReportBrand(string report, JsonElement image)
    {
        var definition = Read(Path.Combine(report, "definition", "report.json"));
        var themes = definition.GetProperty("themeCollection");
        var packages = definition.GetProperty("resourcePackages");
        foreach (var kind in new[] { "baseTheme", "customTheme" })
        {
            var theme = themes.GetProperty(kind);
            var packageName = theme.GetProperty("type").GetString()!;
            var package = Assert.Single(packages.EnumerateArray(), item => item.GetProperty("name").GetString() == packageName);
            var asset = Assert.Single(package.GetProperty("items").EnumerateArray(), item => item.GetProperty("name").GetString() == theme.GetProperty("name").GetString());
            var relative = "StaticResources/" + packageName + "/" + asset.GetProperty("path").GetString();
            var path = Path.Combine(report, relative);
            Assert.Equal(JsonValueKind.Object, Read(path).ValueKind);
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
