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

    /// <summary>通过四种本地入口核验完整自定义配色. 即使新版只引用共享资源, 也不应丢失已知的十五项.</summary>
    [Theory]
    [InlineData("Fluent2-CY26SU11", true)]
    [InlineData("Fluent2-CY26SU12", false)]
    [InlineData("Fluent2-CY99SU99", false)]
    public async Task AllReportEntriesUseRegisteredThemeOverFluentBase(string baseName, bool embedded)
    {
        const string overlay = """
            {
              "dataColors":["#110001","#110002","#110003","#110004","#110005","#110006","#110007","#110008"],
              "good":"#220001","neutral":"#220002","bad":"#220003",
              "maximum":"#330001","center":"#330002","minimum":"#330003","null":"#440001"
            }
            """;
        var custom = await ReportThemeReader.ParseAsync(overlay);
        Assert.Equal(["#110001", "#110002", "#110003", "#110004", "#110005", "#110006", "#110007", "#110008",
            "#220001", "#220002", "#220003", "#330001", "#330002", "#330003", "#440001"], custom.Measures.Select(m => m.Value));
        Assert.Empty(custom.Defaulted);
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var entry = Path.Combine(root.FullName, "Palette.pbip");
            File.WriteAllText(entry, """{"artifacts":[{"report":{"path":"Bound.Report"}}]}""");
            var report = root.CreateSubdirectory("Bound.Report");
            ReportThemeFixture.Write(report, baseName, embedded ? """{"dataColors":["#123456"]}""" : null, overlay);
            foreach (var path in new[] { root.FullName, entry, report.FullName, Path.Combine(report.FullName, "definition.pbir") })
            {
                var actual = await ReportThemeReader.ReadAsync(path, default);
                Assert.Equal("report", actual.Source);
                Assert.Equal(baseName, actual.BaseTheme);
                Assert.Empty(actual.Defaulted);
                Assert.Equal(custom.Measures, actual.Measures);
                Assert.Equal(custom.AlternateMeasures, actual.AlternateMeasures);
            }
        }
        finally { root.Delete(true); }
    }

    // 固定已核实的整组期望值, 避免报表和导入入口共用的映射出错时互相印证.
    private const string Classic2018 = "#01B8AA #374649 #FD625E #F2C80F #5F6B6D #8AD4EB #FE9666 #A66999 "
        + "#3BB44A #F2C811 #E81123 #01B8AA #F5D33F #FD625E #FF7F48";
    private const string Series = "#118DFF #12239E #E66C37 #6B007B #E044A7 #744EC2 #D9B300 #D64550 ";
    private const string EarlierClassic = Series + "#1AAB40 #D9B300 #D64554 #118DFF #D9B300 #DEEFFF #FF7F48";
    private const string Classic2026 = Series + "#9FD89F #FDCFB4 #EEACB2 #118DFF #D9B300 #DEEFFF #FF7F48";
    private const string EarlierFluent = Series + "#1AAB40 #D9B300 #D64554 #D4EDFC #FAFAFA #FCE4D6 #FF7F48";
    private const string Fluent2 = Series + "#9FD89F #FDCFB4 #EEACB2 #D4EDFC #FAFAFA #FCE4D6 #FF7F48";

    /// <summary>无本地共享文件时按活动版本选择系列色、语义色及渐变色. 独立导入同名基础主题应得到相同的完整配色.</summary>
    [Theory]
    [InlineData("CY18SU07", Classic2018)]
    [InlineData("CY21SU07", EarlierClassic)]
    [InlineData("CY26SU07", EarlierClassic)]
    [InlineData("CY26SU08", Classic2026)]
    [InlineData("CY26SU12", Classic2026)]
    [InlineData("Fluent2-CY26SU03", EarlierClassic)]
    [InlineData("Fluent2-CY26SU04", EarlierFluent)]
    [InlineData("Fluent2-CY26SU07", EarlierFluent)]
    [InlineData("Fluent2-CY26SU08", Fluent2)]
    [InlineData("Fluent2-CY26SU11", Fluent2)]
    [InlineData("Fluent2-CY26SU12", Fluent2)]
    public async Task SharedThemeUsesExactVersion(string name, string expected)
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            ReportThemeFixture.Write(root, name, null, null);
            // 目录中仍有其他已登记文件时, 也只能使用当前活动版本.
            var shared = root.CreateSubdirectory("StaticResources/SharedResources/BaseThemes");
            File.WriteAllText(Path.Combine(shared.FullName, "unused.json"), """{"dataColors":["#000000"]}""");
            var result = await ReportThemeReader.ReadAsync(root.FullName, default);
            Assert.Equal("report", result.Source);
            Assert.Equal(name, result.BaseTheme);
            Assert.Empty(result.Defaulted);
            Assert.Equal(expected.Split(' '), result.Measures.Select(m => m.Value));
            var standalone = await ReportThemeReader.ParseAsync($$$"""{"name":"{{{name}}}","visualStyles":{}}""");
            Assert.Equal(result.Measures, standalone.Measures);
            Assert.Empty(standalone.Defaulted);
        }
        finally { root.Delete(true); }
    }

    /// <summary>活动自定义主题只改第一色和 good. 其余槽位优先取报表文件, 文件省略时按核实过的版本继承.</summary>
    [Theory]
    [InlineData("Fluent2-CY26SU12", null, "#12239E", "#D4EDFC")]
    [InlineData("CY26SU12", null, "#12239E", "#118DFF")]
    [InlineData("CY18SU07", null, "#374649", "#01B8AA")]
    [InlineData("Fluent2-CY26SU12", """{"dataColors":["#000","#def"],"maximum":"#aabbcc"}""", "#DDEEFF", "#AABBCC")]
    public async Task PartialCustomThemeInheritsOnlyMissingColors(string name, string? basis, string second, string maximum)
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            ReportThemeFixture.Write(root, name, basis, """{"name":"CY18SU07","dataColors":["#abc"],"good":"#121abc"}""");
            var preview = await ReportThemeReader.ReadAsync(root.FullName, default);
            Assert.Equal("#AABBCC", preview.Measures[0].Value);
            Assert.Equal(second, preview.Measures[1].Value);
            Assert.Equal("#121ABC", preview.Measures[8].Value);
            Assert.Equal(maximum, preview.Measures[11].Value);
            Assert.Empty(preview.Defaulted);
        }
        finally { root.Delete(true); }
    }

    /// <summary>未知版本不按名称前缀猜测配色. 有自定义颜色时逐项标明缺失, 完全没有颜色时不可假装已读报表.</summary>
    [Fact]
    public async Task UnknownSharedVersionOnlyUsesAvailableColors()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            const string name = "Fluent2-CY99SU99";
            ReportThemeFixture.Write(root, name, null, null);
            Assert.Equal("THEME_UNAVAILABLE", (await Assert.ThrowsAsync<AppException>(() => ReportThemeReader.ReadAsync(root.FullName, default))).Code);
            ReportThemeFixture.Write(root, name, null, """{"good":"#123456"}""");
            var preview = await ReportThemeReader.ReadAsync(root.FullName, default, englishNames: true);
            Assert.Equal("#123456", preview.Measures[8].Value);
            Assert.Equal(preview.Measures.Where((_, i) => i != 8).Select(m => m.Name), preview.Defaulted);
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
        var imported = await ReportThemeReader.ParseAsync("""{"good":"#123"}""", englishNames: true);
        Assert.Equal("#112233", imported.Measures[8].Value);
        Assert.Equal(defaults.Measures.Where(m => m.Name != "Color.Good").Select(m => m.Name), imported.Defaulted);
        var chinese = await ReportThemeReader.ParseAsync("""{"good":"#123"}""");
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
    public async Task ExplicitOrDeclaredBaseFillsMissingSlots(string? basis, string second, string maximum)
    {
        var result = await ReportThemeReader.ParseAsync("""{"baseTheme":"CY18SU07","dataColors":["#abc"],"good":"#121abc"}""", basis);
        Assert.Equal("#AABBCC", result.Measures[0].Value);
        Assert.Equal(second, result.Measures[1].Value);
        Assert.Equal("#121ABC", result.Measures[8].Value);
        Assert.Equal(maximum, result.Measures[11].Value);
        Assert.Empty(result.Defaulted);
    }

    /// <summary>缺失且无法推断时逐项告知回填. 经典 2018 原文件仅含样式也能按内置调色板读取.</summary>
    [Fact]
    public async Task MissingColorsAreDisclosed()
    {
        var partial = await ReportThemeReader.ParseAsync("""{"good":"#000","baseTheme":"future"}""");
        Assert.Equal(partial.Measures.Where((_, i) => i != 8).Select(m => m.Name), partial.Defaulted);
        Assert.Equal(Defaults[0], partial.Measures[0].Value);
        var classic = await ReportThemeReader.ParseAsync("""{"name":"CY18SU07","visualStyles":{}}""");
        Assert.Empty(classic.Defaulted);
        Assert.Equal("#01B8AA", classic.Measures[0].Value);
    }

    /// <summary>拒绝歧义、非主题文件及非法色值, 不将错误降级为用户默认值.</summary>
    [Theory]
    [InlineData("{}")]
    [InlineData("""{"good":"#abc","good":"#123"}""")]
    [InlineData("""{"dataColors":["#12G"]}""")]
    [InlineData("""{"good":null}""")]
    public async Task RejectsInvalidTheme(string json) =>
        Assert.Equal("INVALID_THEME_JSON", (await Assert.ThrowsAsync<AppException>(() => ReportThemeReader.ParseAsync(json))).Code);

    /// <summary>活动自定义资源只覆盖给出的槽位. 拒绝包外路径和取消后的读取.</summary>
    [Fact]
    public async Task ReportHonorsManifestAndRejectsEscapes()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var report = root.FullName;
            var definition = ReportThemeFixture.Write(root, "CY18SU07", """{"bad":"#123456"}""", """{"good":"#456789"}""");
            var preview = await ReportThemeReader.ReadAsync(report, default);
            Assert.Equal("#01B8AA", preview.Measures[0].Value);
            Assert.Equal("#456789", preview.Measures[8].Value);
            Assert.Equal("#123456", preview.Measures[10].Value);
            var manifest = File.ReadAllText(definition);
            File.WriteAllText(definition, manifest.Replace("chosen.json", "../SharedResources/BaseThemes/CY18SU07.json", StringComparison.Ordinal));
            Assert.Equal("THEME_UNAVAILABLE", (await Assert.ThrowsAsync<AppException>(() => ReportThemeReader.ReadAsync(report, default))).Code);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ReportThemeReader.ReadAsync(report, new CancellationToken(true)));
        }
        finally { root.Delete(true); }
    }

    /// <summary>已知色板不能掩盖损坏的基础文件、缺失的自定义文件、歧义或不匹配的共享资源绑定.</summary>
    [Theory]
    [InlineData("{", null, null)]
    [InlineData("""{"good":"red"}""", null, null)]
    [InlineData(null, "chosen.json", "missing.json")]
    [InlineData(null, "unused", "CY26SU12")]
    [InlineData(null, "BaseTheme\"", "Image\"")]
    [InlineData(null, "BaseThemes/CY26SU12.json", "BaseThemes/other.json")]
    [InlineData(null, "BaseThemes/CY26SU12.json", "../CY26SU12.json")]
    public async Task SharedPaletteNeverMasksInvalidResources(string? basis, string? from, string? to)
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var definition = ReportThemeFixture.Write(root, "CY26SU12", basis, """{"good":"#123456"}""");
            if (from is not null)
                File.WriteAllText(definition, File.ReadAllText(definition).Replace(from, to, StringComparison.Ordinal));
            var error = await Assert.ThrowsAsync<AppException>(() => ReportThemeReader.ReadAsync(root.FullName, default));
            Assert.Equal("THEME_UNAVAILABLE", error.Code);
        }
        finally { root.Delete(true); }
    }
}
