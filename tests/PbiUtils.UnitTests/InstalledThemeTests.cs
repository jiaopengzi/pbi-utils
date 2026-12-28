// FilePath    : pbi-utils\tests\PbiUtils.UnitTests\InstalledThemeTests.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 用独立临时安装目录核验动态版本选取、逐项继承和异常边界.

using PbiUtils.Core;
using PbiUtils.Infrastructure.TemplateMeasures;
using Xunit;

namespace PbiUtils.UnitTests;

/// <summary>安装资源使用与产品备用色板不同的颜色, 不要求测试机安装 Power BI Desktop.</summary>
public sealed class InstalledThemeTests : IDisposable
{
    private const string Future = "Fluent2-CY99SU12";
    private const string Complete = """
        {
          "name":"Fluent 2 (Preview)",
          "dataColors":["#100001","#100002","#100003","#100004","#100005","#100006","#100007","#100008","#FFFFFF"],
          "good":"#200001","neutral":"#200002","bad":"#200003",
          "maximum":"#300001","center":"#300002","minimum":"#300003","null":"#400001"
        }
        """;
    private static readonly string[] Expected =
    [
        "#100001", "#100002", "#100003", "#100004", "#100005", "#100006", "#100007", "#100008",
        "#200001", "#200002", "#200003", "#300001", "#300002", "#300003", "#400001"
    ];
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory();

    /// <summary>为每个用例创建独立安装目录, 支持在同一测试中切换目录或在线替换精确版本文件.</summary>
    private string Install(string name, string json, string installation = "Desktop")
    {
        var folder = root.CreateSubdirectory(installation + "/BaseThemes").FullName;
        File.WriteAllText(Path.Combine(folder, name + ".json"), json);
        return folder;
    }

    /// <summary>仅命中当前版本文件名, 不按资源内部显示名、目录顺序或已知版本清单挑选. 两种命名均完整读取.</summary>
    [Theory]
    [InlineData("CY18SU07")]
    [InlineData("CY21SU03")]
    [InlineData("CY26SU12")]
    [InlineData("Fluent2-CY26SU12")]
    [InlineData("CY99SU12")]
    [InlineData(Future)]
    [InlineData("Fluent3-CY99SU12")]
    [InlineData("NextSeries-2030-Q1")]
    public async Task ReadsExactInstalledVersionEvenWithoutMapping(string name)
    {
        var report = root.CreateSubdirectory("Bound.Report");
        ReportThemeFixture.Write(report, name, null, null);
        Install("Fluent2-CY99SU11", $$"""{"name":"{{name}}","good":"#000000"}""");
        var folder = Install(name, Complete);
        var actual = await ReportThemeReader.ReadAsync(report.FullName, default, resolveDesktopThemes: _ => Task.FromResult<string?>(folder));
        Assert.Equal("report", actual.Source);
        Assert.Equal(name, actual.BaseTheme);
        Assert.Empty(actual.Defaulted);
        Assert.Equal(Expected, actual.Measures.Select(m => m.Value));
        Assert.Equal(Expected, actual.AlternateMeasures.Select(m => m.Value));
    }

    /// <summary>同名文件在不同安装中有不同配色. 每次按目标重读, 同目录更新后不能沿用旧结果.</summary>
    [Fact]
    public async Task RechecksInstallationAndContentsOnEveryPreview()
    {
        var report = root.CreateSubdirectory("Bound.Report");
        ReportThemeFixture.Write(report, Future, null, null);
        var directory = Install(Future, """{"neutral":"#123456"}""");
        async Task<string> ReadNeutralAsync() => (await ReportThemeReader.ReadAsync(report.FullName, default,
            resolveDesktopThemes: _ => Task.FromResult<string?>(directory))).Measures[9].Value;
        Assert.Equal("#123456", await ReadNeutralAsync());
        directory = Install(Future, """{"neutral":"#987654"}""", "Store");
        Assert.Equal("#987654", await ReadNeutralAsync());
        Install(Future, """{"neutral":"#abc"}""", "Store");
        Assert.Equal("#AABBCC", await ReadNeutralAsync());
    }

    /// <summary>一份报表同时继承自定义、工程基础、安装资源和内置备用四层, 每个槽位独立取值.</summary>
    [Fact]
    public async Task EachLayerFillsOnlyMissingSlots()
    {
        const string name = "Fluent2-CY26SU12";
        var report = root.CreateSubdirectory("Bound.Report");
        ReportThemeFixture.Write(report, name, """{"dataColors":["#201","#202"],"bad":"#203"}""",
            """{"dataColors":["#101"],"good":"#102"}""");
        var folder = Install(name, """{"dataColors":["#301","#302","#303"],"good":"#304","bad":"#305","neutral":"#306"}""");
        var result = await ReportThemeReader.ReadAsync(report.FullName, default, resolveDesktopThemes: _ => Task.FromResult<string?>(folder));
        Assert.Equal(["#110011", "#220022", "#330033", "#6B007B", "#E044A7", "#744EC2", "#D9B300", "#D64550",
            "#110022", "#330066", "#220033", "#D4EDFC", "#FAFAFA", "#FCE4D6", "#FF7F48"], result.Measures.Select(m => m.Value));
        Assert.Empty(result.Defaulted);
    }

    /// <summary>报表颜色已完整或用户显式选择补色方案时不应请求安装目录.</summary>
    [Fact]
    public async Task CompleteReportAndExplicitChoiceSkipInstallation()
    {
        var report = root.CreateSubdirectory("Bound.Report");
        ReportThemeFixture.Write(report, Future, null, Complete);
        var preview = await ReportThemeReader.ReadAsync(report.FullName, default, resolveDesktopThemes: Unexpected);
        Assert.Equal(Expected, preview.Measures.Select(m => m.Value));
        var imported = await ReportThemeReader.ParseAsync("""{"baseTheme":"CY99SU01","good":"#123"}""", "classic2018",
            resolveDesktopThemes: Unexpected);
        Assert.Equal("#01B8AA", imported.Measures[0].Value);
        Assert.Equal("#112233", imported.Measures[8].Value);

        static Task<string?> Unexpected(CancellationToken _) => throw new InvalidOperationException("不应解析安装目录");
    }

    /// <summary>没有目标文件时不取同系列其他版本. 未知配色只补已标注默认值, 完全无颜色时报告无法读取.</summary>
    [Fact]
    public async Task MissingExactVersionNeverSelectsAnotherFile()
    {
        var folder = Install("Fluent2-CY99SU11", Complete);
        var report = root.CreateSubdirectory("Bound.Report");
        ReportThemeFixture.Write(report, Future, null, null);
        var error = await Assert.ThrowsAsync<AppException>(() => ReportThemeReader.ReadAsync(report.FullName, default,
            resolveDesktopThemes: _ => Task.FromResult<string?>(folder)));
        Assert.Equal("THEME_UNAVAILABLE", error.Code);
        ReportThemeFixture.Write(report, Future, null, """{"center":"#135"}""");
        var result = await ReportThemeReader.ReadAsync(report.FullName, default, resolveDesktopThemes: _ => Task.FromResult<string?>(folder));
        Assert.Equal("#113355", result.Measures[12].Value);
        Assert.Equal(result.Measures.Where((_, i) => i != 12).Select(m => m.Name), result.Defaulted);
    }

    /// <summary>安装缺失、仅样式、重复键或部分色值无效时, 不得混入损坏文件中的其他颜色.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("""{"visualStyles":{}}""")]
    [InlineData("""{"good":"#123","good":"#234"}""")]
    [InlineData("""{"dataColors":["#123"],"bad":"red"}""")]
    [InlineData("{")]
    public async Task UnusableInstallationPreservesKnownFallback(string? json)
    {
        var folder = json is null ? null : Install("CY18SU07", json);
        var result = await ReportThemeReader.ParseAsync("""{"baseTheme":"CY18SU07","center":"#123"}""",
            resolveDesktopThemes: _ => Task.FromResult(folder));
        Assert.Equal("#01B8AA", result.Measures[0].Value);
        Assert.Equal("#3BB44A", result.Measures[8].Value);
        Assert.Equal("#112233", result.Measures[12].Value);
        Assert.Empty(result.Defaulted);
    }

    /// <summary>外部声明不能作为目录或文件路径进入安装查询. 仍保留有效的导入颜色.</summary>
    [Theory]
    [InlineData("../CY99SU12")]
    [InlineData(@"C:\Other\CY99SU12")]
    [InlineData("CY99SU12.json")]
    [InlineData("prefix:CY99SU12")]
    [InlineData("NUL")]
    [InlineData("com1")]
    public async Task ImportRejectsPathsForInstalledLookup(string reference)
    {
        var json = System.Text.Json.JsonSerializer.Serialize(new { baseTheme = reference, good = "#abc" });
        var result = await ReportThemeReader.ParseAsync(json,
            resolveDesktopThemes: _ => throw new InvalidOperationException("不应解析安装目录"));
        Assert.Equal("#AABBCC", result.Measures[8].Value);
        Assert.Equal(14, result.Defaulted.Length);
    }

    /// <summary>安装查询期间取消时即使已有备用颜色也不能返回结果.</summary>
    [Fact]
    public async Task CancelDuringResolutionStopsPreview()
    {
        using var cancellation = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            ReportThemeReader.ParseAsync("""{"name":"Fluent2-CY26SU12"}""", resolveDesktopThemes: token =>
            {
                Assert.Equal(cancellation.Token, token);
                cancellation.Cancel();
                return Task.FromResult<string?>(null);
            }, token: cancellation.Token));
    }

    /// <summary>仅移除本用例创建的临时目录, 清理失败交给测试框架.</summary>
    public void Dispose() => root.Delete(true);
}
