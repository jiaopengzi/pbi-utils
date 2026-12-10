// FilePath    : pbi-utils\tests\PbiUtils.UnitTests\ReportThemeReaderTests.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 用随仓库报表、独立主题和异常绑定验证颜色模板来源及安全边界.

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

    /// <summary>直接读取随仓库示例的两份主题, 再从 PBIP 入口验证活动的自定义资源覆盖全部十五项.</summary>
    [Fact]
    public async Task DemoUsesRegisteredThemeOverFluentBase()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "AGENTS.md"))) directory = directory.Parent;
        var demo = Path.Combine(directory!.FullName, "src/PbiUtils.Infrastructure/SampleData/Assets/pbip/demo");
        var report = Path.Combine(demo, "demo.Report");
        var resources = Path.Combine(report, "StaticResources");
        var basis = ReportThemeReader.Parse(await File.ReadAllTextAsync(Path.Combine(resources, "SharedResources/BaseThemes/Fluent2-CY26SU11.json")));
        var custom = ReportThemeReader.Parse(await File.ReadAllTextAsync(Path.Combine(resources, "RegisteredResources/jiaopengzi7131206860418096.json")));
        string[] fluent =
        [
            "#118DFF", "#12239E", "#E66C37", "#6B007B", "#E044A7", "#744EC2", "#D9B300", "#D64550",
            "#9FD89F", "#FDCFB4", "#EEACB2", "#D4EDFC", "#FAFAFA", "#FCE4D6", "#FF7F48"
        ];
        Assert.Equal(fluent, basis.Measures.Select(m => m.Value));
        Assert.Equal(Defaults, custom.Measures.Select(m => m.Value));
        Assert.Empty(custom.Defaulted);
        foreach (var path in new[] { demo, Path.Combine(demo, "demo.pbip"), report, Path.Combine(report, "definition.pbir") })
        {
            var actual = await ReportThemeReader.ReadAsync(path, default);
            Assert.Equal("report", actual.Source);
            Assert.Equal("Fluent2-CY26SU11", actual.BaseTheme);
            Assert.Empty(actual.Defaulted);
            Assert.Equal(custom.Measures, actual.Measures);
            Assert.Equal(custom.AlternateMeasures, actual.AlternateMeasures);
        }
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
            File.WriteAllText(Path.Combine(report, "definition.pbir"), "{}");
            var definition = Path.Combine(root.CreateSubdirectory("definition").FullName, "report.json");
            var shared = root.CreateSubdirectory("StaticResources/SharedResources");
            var registered = root.CreateSubdirectory("StaticResources/RegisteredResources");
            File.WriteAllText(Path.Combine(shared.FullName, "base.json"), """{"bad":"#123456"}""");
            File.WriteAllText(Path.Combine(registered.FullName, "chosen.json"), """{"good":"#456789"}""");
            const string manifest = """
                {
                  "themeCollection":{
                    "baseTheme":{"type":"SharedResources","name":"CY18SU07"},
                    "customTheme":{"type":"RegisteredResources","name":"chosen"}
                  },
                  "resourcePackages":[
                    {"name":"SharedResources","type":"SharedResources","items":[{"type":"BaseTheme","name":"CY18SU07","path":"base.json"}]},
                    {"name":"RegisteredResources","type":"RegisteredResources","items":[
                      {"type":"CustomTheme","name":"unused","path":"other.json"},
                      {"type":"CustomTheme","name":"chosen","path":"chosen.json"}
                    ]}
                  ]
                }
                """;
            File.WriteAllText(definition, manifest);
            var preview = await ReportThemeReader.ReadAsync(report, default);
            Assert.Equal("#01B8AA", preview.Measures[0].Value);
            Assert.Equal("#456789", preview.Measures[8].Value);
            Assert.Equal("#123456", preview.Measures[10].Value);
            File.WriteAllText(definition, manifest.Replace("chosen.json", "../SharedResources/base.json", StringComparison.Ordinal));
            Assert.Equal("THEME_UNAVAILABLE", (await Assert.ThrowsAsync<AppException>(() => ReportThemeReader.ReadAsync(report, default))).Code);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ReportThemeReader.ReadAsync(report, new CancellationToken(true)));
        }
        finally { root.Delete(true); }
    }
}
