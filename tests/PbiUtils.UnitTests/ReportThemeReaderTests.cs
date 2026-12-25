// FilePath    : pbi-utils\tests\PbiUtils.UnitTests\ReportThemeReaderTests.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 用临时报表、独立主题和异常绑定验证颜色模板来源及安全边界.

using PbiUtils.Application.TemplateMeasures;
using PbiUtils.Core;
using PbiUtils.Infrastructure.TemplateMeasures;
using Xunit;

namespace PbiUtils.UnitTests;

/// <summary>同一组槽位在默认、报表和导出主题之间保持名称稳定, 颜色按实际来源决定.</summary>
public sealed class ReportThemeReaderTests
{
    private static readonly string[] Defaults =
    [
        "#1E2F56", "#C19220", "#2D1F58", "#154D4D", "#C1401F", "#188838", "#AAAAAA", "#333333",
        "#188818", "#DD8800", "#BB1818", "#276EDF", "#7DA8EE", "#DDEEFF", "#DDEEFF"
    ];

    /// <summary>通过四种本地入口读取同一份临时报表, 验证自定义资源覆盖全部十五个基础主题槽位.</summary>
    [Fact]
    public async Task AllReportEntriesUseRegisteredThemeOverFluentBase()
    {
        const string basis = """{"name":"Fluent2-CY26SU11","visualStyles":{}}""";
        const string overlay = """
            {
              "dataColors":["#110001","#110002","#110003","#110004","#110005","#110006","#110007","#110008"],
              "good":"#220001","neutral":"#220002","bad":"#220003",
              "maximum":"#330001","center":"#330002","minimum":"#330003","null":"#440001"
            }
            """;
        string[] fluent =
        [
            "#118DFF", "#12239E", "#E66C37", "#6B007B", "#E044A7", "#744EC2", "#D9B300", "#D64550",
            "#9FD89F", "#FDCFB4", "#EEACB2", "#D4EDFC", "#FAFAFA", "#FCE4D6", "#FF7F48"
        ];
        Assert.Equal(fluent, ReportThemeReader.Parse(basis).Measures.Select(m => m.Value));
        var custom = ReportThemeReader.Parse(overlay);
        Assert.Equal(["#110001", "#110002", "#110003", "#110004", "#110005", "#110006", "#110007", "#110008",
            "#220001", "#220002", "#220003", "#330001", "#330002", "#330003", "#440001"], custom.Measures.Select(m => m.Value));
        Assert.Empty(custom.Defaulted);
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var entry = Path.Combine(root.FullName, "Palette.pbip");
            File.WriteAllText(entry, """{"artifacts":[{"report":{"path":"Bound.Report"}}]}""");
            var report = root.CreateSubdirectory("Bound.Report");
            WriteReport(report, "Fluent2-CY26SU11", basis, overlay);
            foreach (var path in new[] { root.FullName, entry, report.FullName, Path.Combine(report.FullName, "definition.pbir") })
            {
                var actual = await ReportThemeReader.ReadAsync(path, default);
                Assert.Equal("report", actual.Source);
                Assert.Equal("Fluent2-CY26SU11", actual.BaseTheme);
                Assert.Empty(actual.Defaulted);
                Assert.Equal(custom.Measures, actual.Measures);
                Assert.Equal(custom.AlternateMeasures, actual.AlternateMeasures);
            }
        }
        finally { root.Delete(true); }
    }

    /// <summary>无模型和 PBIX 都直接提供普通文本, 无需访问 PBIX 文件.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("unopened.PbIx")]
    public async Task DefaultsAreEditableTextTemplates(string? entry)
    {
        var result = await ReportThemeReader.ReadAsync(entry, default);
        Assert.Equal("defaults", result.Source);
        Assert.Empty(result.Defaulted);
        Assert.Equal(Defaults, result.Measures.Select(m => m.Value));
        TemplateMeasureValidation.Validate(result.Measures);
        Assert.All(result.Measures, m =>
        {
            Assert.True(m.Enabled);
            Assert.False(m.IsExpression);
            Assert.Equal("Uncategorized", m.DataCategory);
            Assert.Equal("主题", m.DisplayFolder);
        });
        Assert.Equal(["颜色.1", "颜色.2", "颜色.3", "颜色.4", "颜色.5", "颜色.6", "颜色.7", "颜色.8",
            "颜色.较好", "颜色.一般", "颜色.较差", "颜色.最大值", "颜色.中间值", "颜色.最小值", "颜色.空值"], result.Measures.Select(m => m.Name));
        Assert.Equal("null，空值", result.Measures[^1].Description);
        Assert.Equal("Color.Null", result.AlternateMeasures[^1].Name);
        Assert.Equal("Null theme color", result.AlternateMeasures[^1].Description);
        Assert.Equal(Defaults, result.AlternateMeasures.Select(m => m.Value));
        TemplateMeasureValidation.Validate(result.AlternateMeasures);
    }

    /// <summary>英文命名只改变模板文字. 补缺清单与实际名称对应, 默认来源和导入来源使用相同目录.</summary>
    [Fact]
    public async Task EnglishNamesPreserveSlotsAndIdentifyDefaultedMeasures()
    {
        var defaults = await ReportThemeReader.ReadAsync(null, default, englishNames: true);
        Assert.Equal(Defaults, defaults.Measures.Select(m => m.Value));
        Assert.Equal(["Color.1", "Color.2", "Color.3", "Color.4", "Color.5", "Color.6", "Color.7", "Color.8",
            "Color.Good", "Color.Neutral", "Color.Bad", "Color.Maximum", "Color.Center", "Color.Minimum", "Color.Null"],
            defaults.Measures.Select(m => m.Name));
        Assert.All(defaults.Measures, m => Assert.Equal("Theme", m.DisplayFolder));
        Assert.Equal("Theme color 1", defaults.Measures[0].Description);
        Assert.Equal("Null theme color", defaults.Measures[^1].Description);
        TemplateMeasureValidation.Validate(defaults.Measures);
        var imported = ReportThemeReader.Parse("""{"good":"#123"}""", englishNames: true);
        Assert.Equal("#112233", imported.Measures[8].Value);
        Assert.Equal(defaults.Measures.Where(m => m.Name != "Color.Good").Select(m => m.Name), imported.Defaulted);
        var chinese = ReportThemeReader.Parse("""{"good":"#123"}""");
        Assert.Equal(chinese.Measures, imported.AlternateMeasures);
        Assert.Equal(imported.Measures, chinese.AlternateMeasures);
        Assert.Equal(chinese.Defaulted, imported.Measures.Select((m, i) => imported.Defaulted.Contains(m.Name)
            ? imported.AlternateMeasures[i].Name : null).OfType<string>());
    }

    /// <summary>显式基础主题优先于导出声明. 仅覆盖给定槽位, 短十六进制展开供色盘编辑.</summary>
    [Theory]
    [InlineData("classic2018", "#374649", "#01B8AA")]
    [InlineData("classic2026", "#12239E", "#118DFF")]
    [InlineData("fluent2", "#12239E", "#D4EDFC")]
    [InlineData(null, "#374649", "#01B8AA")]
    public void ExplicitOrDeclaredBaseFillsMissingSlots(string? basis, string second, string maximum)
    {
        var result = ReportThemeReader.Parse("""{"baseTheme":"CY18SU07","dataColors":["#abc"],"good":"#121abc"}""", basis);
        Assert.Equal("#AABBCC", result.Measures[0].Value);
        Assert.Equal(second, result.Measures[1].Value);
        Assert.Equal("#121ABC", result.Measures[8].Value);
        Assert.Equal(maximum, result.Measures[11].Value);
        Assert.Empty(result.Defaulted);
    }

    /// <summary>缺失且无法推断时逐项告知回填. 经典 2018 原文件仅含样式也能按内置调色板读取.</summary>
    [Fact]
    public void MissingColorsAreDisclosed()
    {
        var partial = ReportThemeReader.Parse("""{"good":"#000","baseTheme":"future"}""");
        Assert.Equal(partial.Measures.Where((_, i) => i != 8).Select(m => m.Name), partial.Defaulted);
        Assert.Equal(Defaults[0], partial.Measures[0].Value);
        var classic = ReportThemeReader.Parse("""{"name":"CY18SU07","visualStyles":{}}""");
        Assert.Empty(classic.Defaulted);
        Assert.Equal("#01B8AA", classic.Measures[0].Value);
    }

    /// <summary>拒绝歧义、非主题文件及非法色值, 不将错误降级为用户默认值.</summary>
    [Theory]
    [InlineData("{}")]
    [InlineData("""{"good":"#abc","good":"#123"}""")]
    [InlineData("""{"dataColors":["#12G"]}""")]
    [InlineData("""{"good":null}""")]
    public void RejectsInvalidTheme(string json) =>
        Assert.Equal("INVALID_THEME_JSON", Assert.Throws<AppException>(() => ReportThemeReader.Parse(json)).Code);

    /// <summary>活动自定义资源只覆盖给出的槽位. 拒绝包外路径和取消后的读取.</summary>
    [Fact]
    public async Task ReportHonorsManifestAndRejectsEscapes()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var report = root.FullName;
            var definition = WriteReport(root, "CY18SU07", """{"bad":"#123456"}""", """{"good":"#456789"}""");
            var preview = await ReportThemeReader.ReadAsync(report, default);
            Assert.Equal("#01B8AA", preview.Measures[0].Value);
            Assert.Equal("#456789", preview.Measures[8].Value);
            Assert.Equal("#123456", preview.Measures[10].Value);
            var manifest = File.ReadAllText(definition);
            File.WriteAllText(definition, manifest.Replace("chosen.json", "../SharedResources/BaseThemes/base.json", StringComparison.Ordinal));
            Assert.Equal("THEME_UNAVAILABLE", (await Assert.ThrowsAsync<AppException>(() => ReportThemeReader.ReadAsync(report, default))).Code);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ReportThemeReader.ReadAsync(report, new CancellationToken(true)));
        }
        finally { root.Delete(true); }
    }

    /// <summary>在临时报表目录写入指定基础主题和自定义主题, 返回可用于异常绑定测试的报表清单路径. 写入失败直接传播.</summary>
    private static string WriteReport(DirectoryInfo report, string baseName, string basis, string overlay)
    {
        File.WriteAllText(Path.Combine(report.FullName, "definition.pbir"), "{}");
        var definition = Path.Combine(report.CreateSubdirectory("definition").FullName, "report.json");
        var shared = report.CreateSubdirectory("StaticResources/SharedResources/BaseThemes");
        var registered = report.CreateSubdirectory("StaticResources/RegisteredResources");
        File.WriteAllText(Path.Combine(shared.FullName, "base.json"), basis);
        File.WriteAllText(Path.Combine(registered.FullName, "chosen.json"), overlay);
        File.WriteAllText(definition, $$"""
            {
              "themeCollection":{
                "baseTheme":{"type":"SharedResources","name":"{{baseName}}"},
                "customTheme":{"type":"RegisteredResources","name":"chosen"}
              },
              "resourcePackages":[
                {"name":"SharedResources","type":"SharedResources","items":[{"type":"BaseTheme","name":"{{baseName}}","path":"BaseThemes/base.json"}]},
                {"name":"RegisteredResources","type":"RegisteredResources","items":[
                  {"type":"CustomTheme","name":"unused","path":"other.json"},
                  {"type":"CustomTheme","name":"chosen","path":"chosen.json"}
                ]}
              ]
            }
            """);
        return definition;
    }
}
