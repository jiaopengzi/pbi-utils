// FilePath    : pbi-utils\tests\PbiUtils.UnitTests\LocalUdfExportTests.Authors.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 验证新建命名空间的作者和说明预填、编辑及清单边界.

using System.Text.Json;
using PbiUtils.Application.Udf;
using PbiUtils.Core;
using Xunit;

namespace PbiUtils.UnitTests;

public sealed partial class LocalUdfExportTests
{
    /// <summary>按完整命名空间隔离作者, 同名版本取最新稳定版, 同包多个函数的重复作者只出现一次.</summary>
    [Fact]
    public async Task NamespaceAuthorsUseOnePreferredVersionPerFunction()
    {
        Directory.CreateDirectory(Repository);
        await SaveAuthored("JPZ.Color.Sentiment", "1.0.0", " alice , 乙,, 甲 ");
        await SaveAuthored("JPZ.Color.Contrast", "2.0.0-beta", "预发");
        await SaveAuthored("JPZ.Color.Contrast", "1.9.0", "旧版");
        await SaveAuthored("JPZ.Color.Contrast", "1.10.0", "Alice, 甲", "单个函数的摘要");
        await SaveAuthored("JPZ.Color.Scale.Two", "1.0.0-rc.2", "预发旧版", "旧摘要");
        await SaveAuthored("JPZ.Color.Scale.Two", "1.0.0-rc.10", "子包作者", "子包摘要");
        await SaveAuthored("JPZ.Str.Unquote", "1.0.0", "字符串作者", "字符串摘要");
        await SaveAuthored("JPZ.Empty.One", "1.0.0", " , , ");
        await Save("JPZ.Empty.Two", "1.0.0");
        var initial = await Service.PreviewAsync(Repository, null, default);
        Assert.True(initial.NeedsManifest);
        Assert.Equal(["JPZ.Color", "JPZ.Color.Scale", "JPZ.Empty", "JPZ.Str"], initial.SuggestedPackageIds);
        Assert.Equal("Alice,甲,乙", initial.SuggestedPackageAuthors[Draft.Id]);
        Assert.Equal("子包作者", initial.SuggestedPackageAuthors["JPZ.Color.Scale"]);
        Assert.Equal("字符串作者", initial.SuggestedPackageAuthors[Strings.Id]);
        Assert.DoesNotContain("JPZ.Empty", initial.SuggestedPackageAuthors.Keys);
        Assert.Equal("子包摘要", initial.SuggestedPackageDescriptions["JPZ.Color.Scale"]);
        Assert.Equal("字符串摘要", initial.SuggestedPackageDescriptions[Strings.Id]);
        Assert.DoesNotContain(Draft.Id, initial.SuggestedPackageDescriptions.Keys);
        Assert.DoesNotContain("JPZ.Empty", initial.SuggestedPackageDescriptions.Keys);
        Assert.Empty(Directory.EnumerateFileSystemEntries(Repository));
    }

    /// <summary>同名版本只算一个函数. 作者和说明采用同一稳定版, 缺失摘要不能用旧版或正文替代.</summary>
    [Fact]
    public async Task SingleFunctionSummaryUsesPreferredVersionUntilAnotherFunctionAppears()
    {
        Directory.CreateDirectory(Repository);
        await SaveAuthored("JPZ.Color.Sentiment", "2.0.0-beta", "预发作者", "预发摘要");
        await SaveAuthored("JPZ.Color.Sentiment", "1.9.0", "旧作者", "旧摘要");
        await SaveAuthored("JPZ.Color.Sentiment", "1.10.0", "作者", "  **颜色**  示例 \r\n \n  第二行 \u2028 结尾  ");
        await SaveAuthored("JPZ.Str.Unquote", "1.0.0", "作者", "旧摘要");
        await Store.CreateAsync(new(1, "JPZ.Str.Unquote", "1.1.0", "function 'JPZ.Str.Unquote' = () => 1",
            "详细文档不应进入包说明", [], new("作者", " \r\n ", "")), default);
        var initial = await Service.PreviewAsync(Repository, null, default);
        var suggestion = Assert.Single(initial.SuggestedPackageDescriptions);
        Assert.Equal(Draft.Id, suggestion.Key);
        Assert.Equal("**颜色**  示例 第二行 结尾", suggestion.Value);
        Assert.Equal("作者", initial.SuggestedPackageAuthors[Draft.Id]);

        // 第二个函数没有元数据且只有预发行版, 仍然使所在命名空间成为多函数包.
        await Save("JPZ.Color.Contrast", "1.0.0-beta");
        var multiple = await Service.PreviewAsync(Repository, null, default);
        Assert.Empty(multiple.SuggestedPackageDescriptions);
        Assert.Equal("作者", multiple.SuggestedPackageAuthors[Draft.Id]);
        Assert.NotEqual(initial.Digest, multiple.Digest);
        Assert.Empty(Directory.EnumerateFileSystemEntries(Repository));
    }

    /// <summary>合并后不得截断姓名. 作者超长时用户可自行调整, 包说明允许 300 个字符. 改动只写入新包清单.</summary>
    [Fact]
    public async Task EditedAuthorsAreBoundToPreviewAndDoNotChangeFunctionMetadata()
    {
        Directory.CreateDirectory(Repository);
        var author = new string('甲', 128);
        var original = await SaveAuthored("JPZ.Color.Contrast", "1.0.0", author);
        await SaveAuthored("JPZ.Color.Sentiment", "1.0.0", "乙");
        var initial = await Service.PreviewAsync(Repository, null, default);
        var suggested = initial.SuggestedPackageAuthors[Draft.Id];
        Assert.Equal(author + ",乙", suggested);
        var draft = Draft with { Authors = "手动作者", Description = new string('字', 300) };
        foreach (var invalid in new[] { draft with { Authors = suggested }, draft with { Description = draft.Description + "字" } })
            Assert.Equal("UDF_EXPORT_MANIFEST", (await Assert.ThrowsAsync<AppException>(() =>
                Service.PreviewAsync(Repository, new(Manifests: [invalid]), default))).Code);
        var options = new LocalUdfExportOptions(Manifests: [draft]);
        var plan = await Service.PreviewAsync(Repository, options, default);
        Assert.Empty(plan.Issues);
        var changed = options with { Manifests = [draft with { Authors = "另一位作者" }] };
        Assert.Equal("UDF_EXPORT_CHANGED", (await Assert.ThrowsAsync<AppException>(() =>
            Service.ExportAsync(Repository, plan.Digest, false, false, changed, () => Assert.Fail(), default))).Code);
        Assert.Empty(Directory.EnumerateFileSystemEntries(Repository));
        await Service.ExportAsync(Repository, plan.Digest, false, false, options, () => { }, default);
        var path = Path.Combine(Repository, Draft.Id, "src/manifest.daxlib");
        using var manifest = JsonDocument.Parse(File.ReadAllBytes(path));
        Assert.Equal(draft.Authors, manifest.RootElement.GetProperty("authors").GetString());
        Assert.Equal(draft.Description, manifest.RootElement.GetProperty("description").GetString());
        var source = Assert.Single(await Store.ListAsync(default), item => item.Id == original.Id);
        Assert.Equal(original.Baseline, source.Baseline);
        Assert.Equal(author, source.Definition.Metadata!.Authors);
        Assert.Empty((await Service.PreviewAsync(Repository, null, default)).SuggestedPackageAuthors);

        await SaveAuthored("JPZ.Date.Year", "1.0.0", "日期作者", "提取年份");
        var additional = await Service.PreviewAsync(Repository, null, default);
        Assert.Equal("日期作者", Assert.Single(additional.SuggestedPackageAuthors).Value);
        Assert.Equal("提取年份", Assert.Single(additional.SuggestedPackageDescriptions).Value);
        Assert.Equal([Dates.Id], additional.SuggestedPackageIds);
        var single = await Service.PreviewAsync(Path.Combine(Repository, Draft.Id), null, default);
        Assert.Empty(single.SuggestedPackageAuthors);
        Assert.Empty(single.SuggestedPackageDescriptions);
    }

    /// <summary>在测试专属本地库保存指定作者和摘要的函数版本, 返回已验证的条目.</summary>
    private Task<LocalUdfEntry> SaveAuthored(string name, string version, string authors, string summary = "") =>
        Store.CreateAsync(new(1, name, version, $"function '{name}' = () => 1", "", [], new(authors, summary, "")), default);
}
