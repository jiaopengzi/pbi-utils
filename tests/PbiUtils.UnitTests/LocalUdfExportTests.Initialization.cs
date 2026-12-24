// FilePath    : pbi-utils\tests\PbiUtils.UnitTests\LocalUdfExportTests.Initialization.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 核验 DAX Lib 清单表单的只读预览、精确提交、现有内容保护和失败恢复.

using System.Text.Json;
using PbiUtils.Application.Udf;
using PbiUtils.Core;
using Xunit;

namespace PbiUtils.UnitTests;

public sealed partial class LocalUdfExportTests
{
    private static readonly LocalUdfExportManifest Draft = new("JPZ.Color", "2.0.0-beta", "甲,乙", "报表的\"颜色\"与配色。");

    /// <summary>无清单时首次预览只能绑定目录. 填写后可再选版本, 取消和错误提交均不创建文件.</summary>
    [Fact]
    public async Task NewPackageNeedsAnExplicitManifestAndFinalPreview()
    {
        Directory.CreateDirectory(Repository);
        await Save("JPZ.Color.Sentiment", "1.0.0");
        await Save("JPZ.Color.Sentiment", "1.1.0-beta");
        await Save("JPZ.Str.Unquote", "1.0.0");
        var prompt = await Service.PreviewAsync(Repository, null, default);
        Assert.True(prompt.NeedsManifest);
        Assert.Equal(["JPZ.Color", "JPZ.Str"], prompt.SuggestedPackageIds);
        Assert.Empty(prompt.Files);
        Assert.Empty(prompt.Packages);
        Assert.Empty(prompt.Issues);
        Assert.Equal("UDF_EXPORT_MANIFEST", (await Assert.ThrowsAsync<AppException>(() =>
            Service.ExportAsync(Repository, prompt.Digest, true, true, null, () => Assert.Fail(), default))).Code);
        var options = new LocalUdfExportOptions(Manifest: Draft);
        var stable = await Service.PreviewAsync(Repository, options, default);
        Assert.False(stable.NeedsManifest);
        Assert.NotEqual(prompt.Digest, stable.Digest);
        Assert.Equal("1.0.0", Assert.Single(Assert.Single(stable.Packages).Functions).Version);
        Assert.Contains("src/manifest.daxlib", stable.Files);
        Assert.Empty(stable.OverwriteFiles);
        var revised = options with { Choices = [new(Draft.Id, "JPZ.Color.Sentiment", "1.1.0-beta")] };
        var preview = await Service.PreviewAsync(Repository, revised, default);
        Assert.Equal("1.1.0-beta", Assert.Single(Assert.Single(preview.Packages).Functions).Version);
        foreach (var mismatch in new[] { options, revised with { Manifest = Draft with { Authors = "其他人" } } })
            Assert.Equal("UDF_EXPORT_CHANGED", (await Assert.ThrowsAsync<AppException>(() =>
                Service.ExportAsync(Repository, preview.Digest, true, true, mismatch, () => Assert.Fail(), default))).Code);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Service.ExportAsync(Repository, preview.Digest, false, false, revised, () => Assert.Fail(), new(true)));
        Assert.Empty(Directory.GetFileSystemEntries(Repository));

        var commits = 0;
        await Service.ExportAsync(Repository, preview.Digest, false, false, revised, () => commits++, default);
        Assert.Equal(1, commits);
        Assert.All(preview.Files, name => Assert.True(File.Exists(Path.Combine(Repository, name))));
        using var manifest = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(Repository, "src/manifest.daxlib")));
        var data = manifest.RootElement;
        Assert.Equal(Draft.Id, data.GetProperty("id").GetString());
        Assert.Equal(Draft.Version, data.GetProperty("version").GetString());
        Assert.Equal(Draft.Authors, data.GetProperty("authors").GetString());
        Assert.Equal(Draft.Description, data.GetProperty("description").GetString());
        Assert.Equal("/README.md", data.GetProperty("readme").GetString());
        Assert.False(data.TryGetProperty("icon", out _));
        var again = await Service.PreviewAsync(Repository, null, default);
        Assert.False(again.NeedsManifest);
        Assert.Empty(again.SuggestedPackageIds);
        Assert.Equal(again.Files, again.UnchangedFiles);
        Assert.Contains("src/manifest.daxlib", again.UnchangedFiles);
        Assert.Contains("manifest.lock.json", again.UnchangedFiles);
        Assert.DoesNotContain("CHANGELOG.md", again.Files);
    }

    /// <summary>检查输入和保留标记. 非法输入不得创建任何目录, 无匹配函数也不能发布空包.</summary>
    [Fact]
    public async Task InvalidPackageDraftCannotGenerateSource()
    {
        Directory.CreateDirectory(Repository);
        await Save("JPZ.Color.One", "1.0.0");
        foreach (var draft in new[]
        {
            Draft with { Id = "../JPZ" }, Draft with { Id = "JPZ..Color" }, Draft with { Version = "1.0" },
            Draft with { Version = "1.0.0-rc.1" }, Draft with { Authors = "   " }, Draft with { Authors = new('a', 129) },
            Draft with { Description = null! }, Draft with { Description = new('字', 301) },
            Draft with { Description = "<!-- pbi-utils:functions:start -->" }
        })
            Assert.Equal("UDF_EXPORT_MANIFEST", (await Assert.ThrowsAsync<AppException>(() =>
                Service.PreviewAsync(Repository, new(Manifest: draft), default))).Code);
        var empty = await Service.PreviewAsync(Repository, new(Manifest: Draft with { Id = "Other" }), default);
        Assert.Equal("noMatchingFunctions", Assert.Single(empty.Issues).Code);
        Assert.Empty(empty.Files);
        var unselected = await Service.PreviewAsync(Repository, new(Choices: [new(Draft.Id, "JPZ.Color.One", "")], Manifest: Draft), default);
        Assert.Equal("empty", Assert.Single(unselected.Issues).Code);
        Assert.Empty(Directory.GetFileSystemEntries(Repository));
    }

    /// <summary>非空目录保留手写内容. 新建清单和替换已有文件共用覆盖确认, 临近提交发生冲突时撤回清单.</summary>
    [Fact]
    public async Task InitialManifestParticipatesInRollback()
    {
        var src = Directory.CreateDirectory(Path.Combine(Repository, "src")).FullName;
        var readme = Path.Combine(src, "README.md");
        File.WriteAllText(readme, "# 手写内容");
        await Save("JPZ.Color.One", "1.0.0");
        var options = new LocalUdfExportOptions(Manifest: Draft);
        Assert.True((await Service.PreviewAsync(Repository, null, default)).NeedsManifest);
        var preview = await Service.PreviewAsync(Repository, options, default);
        Assert.Equal("src/README.md", Assert.Single(preview.OverwriteFiles));
        Assert.Equal("UDF_EXPORT_OVERWRITE_REQUIRED", (await Assert.ThrowsAsync<AppException>(() =>
            Service.ExportAsync(Repository, preview.Digest, false, false, options, () => Assert.Fail(), default))).Code);
        Assert.Equal("UDF_EXPORT_FAILED", (await Assert.ThrowsAsync<AppException>(() =>
            Service.ExportAsync(Repository, preview.Digest, true, false, options, () => File.AppendAllText(readme, "更新"), default))).Code);
        Assert.Equal("# 手写内容更新", File.ReadAllText(readme));
        Assert.Equal(readme, Assert.Single(Directory.GetFiles(Repository, "*", SearchOption.AllDirectories)));
        Assert.False(Directory.Exists(Path.Combine(src, "lib")));
        var retry = await Service.PreviewAsync(Repository, options, default);
        await Service.ExportAsync(Repository, retry.Digest, true, false, options, () => { }, default);
        Assert.StartsWith("# 手写内容更新", File.ReadAllText(readme));
    }

    /// <summary>已有包即使缺少 lib 也应复用原清单. 不允许持旧摘要或初始化参数改写现有单包或多包.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExistingPackageAlwaysWinsOverInitialization(bool nested)
    {
        Directory.CreateDirectory(Repository);
        await Save("JPZ.Color.One", "1.0.0");
        var options = new LocalUdfExportOptions(Manifest: Draft);
        var initial = await Service.PreviewAsync(Repository, options, default);
        var src = Directory.CreateDirectory(Path.Combine(Repository, nested ? "JPZ.Color/src" : "src")).FullName;
        var path = Path.Combine(src, "manifest.daxlib");
        const string text = """{"id":"JPZ.Color","version":"3.0.0","authors":"原作者","description":"说明"}""";
        File.WriteAllText(path, text);
        Assert.Equal("UDF_EXPORT_CHANGED", (await Assert.ThrowsAsync<AppException>(() =>
            Service.ExportAsync(Repository, initial.Digest, true, true, options, () => Assert.Fail(), default))).Code);
        var existing = await Service.PreviewAsync(Repository, null, default);
        Assert.False(existing.NeedsManifest);
        Assert.Equal("3.0.0", Assert.Single(existing.Packages).Version);
        Assert.False(Directory.Exists(Path.Combine(src, "lib")));
        await Service.ExportAsync(Repository, existing.Digest, false, false, null, () => { }, default);
        Assert.True(File.Exists(Path.Combine(src, "lib/functions.tmdl")));
        Assert.Equal(text, File.ReadAllText(path));
        if (nested) Assert.False(Directory.Exists(Path.Combine(Repository, "src")));
    }
}
