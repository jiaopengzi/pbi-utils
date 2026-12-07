// FilePath    : pbi-utils\tests\PbiUtils.UnitTests\LocalUdfMarkdownImageReferenceTests.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 验证本地 UDF Markdown 图片在读取、改名和派生时保留文件.

using PbiUtils.Application.Udf;
using PbiUtils.Infrastructure.Udf;
using Xunit;

namespace PbiUtils.UnitTests;

/// <summary>使用隔离函数库验证可渲染图片的真实读写边界.</summary>
public sealed class LocalUdfMarkdownImageReferenceTests : IDisposable
{
    private const string Name = "Local.One";
    private const string Renamed = "Local.Renamed";
    private const string Tag = "1.0.0";
    private const string ForkTag = "1.1.0";
    private const string Png = "data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=";
    private readonly string root = Path.Combine(Path.GetTempPath(), "pbi-udf-image-reference-" + Guid.NewGuid().ToString("N"));

    /// <summary>多种可渲染图片形式保留原排版, 改名只在新文件生效后清理旧文件.</summary>
    [Theory]
    [InlineData("![截图]({0} (截图))")]
    [InlineData("![截图 [v1]]({0})")]
    [InlineData("![截图][ Doc   Image ]\n\n[doc image]:\n  <{0}>")]
    [InlineData("> ![截图][chart]\n>\n> [chart]: {0}")]
    [InlineData("<img\n  alt='截图'\n  src='{0}'>")]
    public async Task RenderingAndRenamePreserveImages(string template)
    {
        var store = new LocalUdfStore(root);
        var (saved, oldPath) = await CreateAsync(store);
        var text = string.Format(System.Globalization.CultureInfo.InvariantCulture, template, oldPath);
        var edited = await store.UpdateAsync(saved.Id, saved.Baseline, Definition(Name, Tag, text), default);
        var images = Assert.IsType<IReadOnlyDictionary<string, string>>(
            (await store.GetWithReadmeImagesAsync(edited.Id, default)).ReadmeImages, exactMatch: false);
        Assert.Equal(Png, images[oldPath]);
        const string nextPath = "images/Local.Renamed-1.0.0/001.png";
        var renamed = await store.UpdateAsync(edited.Id, edited.Baseline, Definition(Renamed, Tag, edited.Definition.Description), default);
        Assert.Equal(text.Replace(oldPath, nextPath, StringComparison.Ordinal), renamed.Definition.Description);
        Assert.Equal(Png, (await store.GetWithReadmeImagesAsync(renamed.Id, default)).ReadmeImages![nextPath]);
        Assert.False(File.Exists(ImageFile(oldPath)));
    }

    /// <summary>只有图片引用会计入详情, 代码和无图片使用的定义保持原文.</summary>
    [Fact]
    public async Task UnusedReferenceDefinitionsAndQuotedCodeAreNotRenderedOrRewritten()
    {
        var store = new LocalUdfStore(root);
        var (saved, path) = await CreateAsync(store);
        var prose = $"[unused]: {path}\n\n> ```md\n> ![]({path})\n> ```\n\n仅有 [普通链接][unused]。";
        var edited = await store.UpdateAsync(saved.Id, saved.Baseline, Definition(Name, Tag, prose), default);
        Assert.Null((await store.GetWithReadmeImagesAsync(edited.Id, default)).ReadmeImages);
        var renamed = await store.UpdateAsync(edited.Id, edited.Baseline, Definition(Renamed, Tag, prose), default);
        Assert.Equal(prose, renamed.Definition.Description);
    }

    /// <summary>普通文字和列表内的代码样例即使提及旧路径, 也不妨碍改名和重写真实图片.</summary>
    [Fact]
    public async Task RenameRewritesActualImageButPreservesPathExamples()
    {
        var store = new LocalUdfStore(root);
        var (saved, path) = await CreateAsync(store);
        var example = $"\n\n旧文件位置 {path}。示例：\n\n- ```md\n  ![]({path})\n  ```";
        var updated = await store.UpdateAsync(saved.Id, saved.Baseline, Definition(Renamed, Tag, $"![]({path})" + example), default);
        const string expected = "images/Local.Renamed-1.0.0/001.png";
        Assert.Equal($"![]({expected})" + example, updated.Definition.Description);
        Assert.Equal(Png, (await store.GetWithReadmeImagesAsync(updated.Id, default)).ReadmeImages![expected]);
        Assert.False(File.Exists(ImageFile(path)));
    }

    /// <summary>Markdown 目的地允许转义函数限定名的点, 保存应保留该真实图片并规范化新路径.</summary>
    [Fact]
    public async Task EscapedDestinationStillRefersToTheStoredImage()
    {
        var store = new LocalUdfStore(root);
        var (saved, path) = await CreateAsync(store);
        var escaped = path.Replace("Local.One", @"Local\.One", StringComparison.Ordinal);
        var edited = await store.UpdateAsync(saved.Id, saved.Baseline, Definition(Name, Tag, $"![]({escaped})"), default);
        Assert.Equal($"![]({path})", edited.Definition.Description);
        Assert.Equal(Png, (await store.GetWithReadmeImagesAsync(edited.Id, default)).ReadmeImages![path]);
    }

    /// <summary>派生正文已指向目标目录时, 精确来源与草稿提供真实图片, 源版本保持独立.</summary>
    [Fact]
    public async Task ForkCanSaveImagesAlreadyRebasedToItsTargetPrefix()
    {
        var store = new LocalUdfStore(root);
        var (saved, path) = await CreateAsync(store);
        var draft = Guid.NewGuid().ToString("N");
        var staged = await store.SaveImageAsync(new(Png, draft, Name, Tag, saved.Id, saved.Baseline), default);
        const string target = "images/Local.One-1.1.0/";
        var definition = Definition(Name, ForkTag, $"![]({target}001.png)\n![]({target}002.png)") with { ImageDraftId = draft };
        Assert.Equal("images/Local.One-1.0.0/002.png", staged.Path);
        var fork = await store.UpdateAsync(saved.Id, saved.Baseline, definition, default, fork: true);
        Assert.Equal(definition.Description, fork.Definition.Description);
        Assert.Equal(2, (await store.GetWithReadmeImagesAsync(fork.Id, default)).ReadmeImages!.Count);
        Assert.Equal(Png, (await store.GetWithReadmeImagesAsync(saved.Id, default)).ReadmeImages![path]);
    }

    /// <summary>建立一个带真实 PNG 文件的函数版本供后续操作.</summary>
    private static async Task<(LocalUdfEntry Entry, string Path)> CreateAsync(LocalUdfStore store)
    {
        var draft = Guid.NewGuid().ToString("N");
        var staged = await store.SaveImageAsync(new(Png, draft, Name, Tag), default);
        var entry = await store.CreateAsync(Definition(Name, Tag, $"![]({staged.Path})") with { ImageDraftId = draft }, default);
        return (entry, staged.Path);
    }

    /// <summary>计算测试文档引用在隔离函数库中的文件位置.</summary>
    private string ImageFile(string path) => Path.Combine(root, "udf", "local-packages", path);

    /// <summary>生成带有效 TMDL 和指定说明的测试定义.</summary>
    private static LocalUdfDefinition Definition(string name, string version, string markdown) =>
        new(1, name, version, $"function '{name}' = () => 1", markdown, []);

    /// <summary>回收此用例创建的隔离函数库.</summary>
    public void Dispose()
    {
        if (Directory.Exists(root)) Directory.Delete(root, true);
    }
}
