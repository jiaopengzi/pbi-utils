// FilePath    : pbi-utils\tests\PbiUtils.UnitTests\LocalUdfReadmeImageTests.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 验证本地 UDF 文档图片的编号、版本隔离及保存和删除边界.

using System.Security.Cryptography;
using System.Text.Json.Nodes;
using PbiUtils.Application.Udf;
using PbiUtils.Core;
using PbiUtils.Infrastructure.Udf;
using Xunit;

namespace PbiUtils.UnitTests;

/// <summary>使用独立用户数据根验证权威定义、图片字节及草稿之间的实际文件行为.</summary>
public sealed class LocalUdfReadmeImageTests : IDisposable
{
    private const string Png = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=";
    private const string DataUrl = "data:image/png;base64," + Png;
    private const string OtherTag = "1.1.0";
    private readonly string root = Path.Combine(Path.GetTempPath(), "pbi-udf-readme-" + Guid.NewGuid().ToString("N"));

    /// <summary>保存现有编号附件后, Markdown 与物理图片都迁入集中目录, 老 ID 目录随之退役.</summary>
    [Fact]
    public async Task SavingLegacyNumberedImageUsesReadableCentralFolder()
    {
        var store = new LocalUdfStore(root);
        var source = await SeedLegacyAsync(store, "![](images/001.png)", OtherTag);
        var old = Path.Combine(StoreFolder, source.Id, OtherTag, "images", "001.png");
        Directory.CreateDirectory(Path.GetDirectoryName(old)!);
        await File.WriteAllBytesAsync(old, Convert.FromBase64String(Png));
        Assert.Equal(new("images/001.png", DataUrl), Assert.Single((await store.GetWithReadmeImagesAsync(source.Id, default)).ReadmeImages!));
        var saved = await store.UpdateAsync(source.Id, source.Baseline, source.Definition, default);
        const string path = "images/Local.One-1.1.0/001.png";
        Assert.Equal($"![]({path})", saved.Definition.Description);
        Assert.Equal(Convert.FromBase64String(Png), await File.ReadAllBytesAsync(Path.Combine(StoreFolder, path)));
        Assert.Equal(new(path, DataUrl), Assert.Single((await store.GetWithReadmeImagesAsync(source.Id, default)).ReadmeImages!));
        Assert.False(Directory.Exists(Path.Combine(StoreFolder, source.Id)));
    }

    /// <summary>详情预算只能截断单次返回, 后续读取补齐去重后的剩余引用并保留精确基线.</summary>
    [Fact]
    public async Task DetailPagesReturnAllReferencedImagesAndSkipDuplicates()
    {
        var store = new LocalUdfStore(root);
        var draft = Guid.NewGuid().ToString("N");
        var paths = new List<string>();
        for (var index = 0; index < 34; index++)
            paths.Add((await store.SaveImageAsync(Upload(draft), default)).Path);
        var saved = await store.CreateAsync(Definition(images: [paths[0], .. paths])
            with
        { ImageDraftId = draft }, default);
        File.Delete(Path.Combine(StoreFolder, paths[33]));
        var first = await store.GetWithReadmeImagesAsync(saved.Id, default);
        Assert.Equal(paths.Take(32), first.ReadmeImages!.Keys);
        Assert.Equal(32, first.ReadmeImageNextOffset);
        var second = await store.GetWithReadmeImagesAsync(saved.Id, default, first.ReadmeImageNextOffset);
        Assert.Equal(saved.Baseline, second.Baseline);
        Assert.Equal(new(paths[32], DataUrl), Assert.Single(second.ReadmeImages!));
        Assert.Null(second.ReadmeImageNextOffset);
        var error = await Assert.ThrowsAsync<AppException>(() => store.GetWithReadmeImagesAsync(saved.Id, default, -1));
        Assert.Equal("INVALID_ARGUMENT", error.Code);
    }

    /// <summary>满足单张限制的图片超过单批传输预算时, 下一批仍按正文顺序交付.</summary>
    [Fact]
    public async Task DetailPagesContinueAfterDataUrlBudget()
    {
        var store = new LocalUdfStore(root);
        var draft = Guid.NewGuid().ToString("N");
        var large = "data:image/png;base64," + Convert.ToBase64String(UdfPackageMetadataTests.Png(1, 1, 1_650_000));
        var first = await store.SaveImageAsync(Upload(draft, dataUrl: large), default);
        var second = await store.SaveImageAsync(Upload(draft, dataUrl: large), default);
        var small = await store.SaveImageAsync(Upload(draft), default);
        var saved = await store.CreateAsync(Definition(images: [first.Path, second.Path, small.Path]) with { ImageDraftId = draft }, default);
        var initial = await store.GetWithReadmeImagesAsync(saved.Id, default);
        Assert.Equal(first.Path, Assert.Single(initial.ReadmeImages!).Key);
        Assert.Equal(1, initial.ReadmeImageNextOffset);
        var remaining = await store.GetWithReadmeImagesAsync(saved.Id, default, initial.ReadmeImageNextOffset);
        Assert.Equal([second.Path, small.Path], remaining.ReadmeImages!.Keys);
        Assert.Null(remaining.ReadmeImageNextOffset);
    }

    /// <summary>普通保存只回收失去最后一个引用的文件, 并从已提交最大号续发.</summary>
    [Fact]
    public async Task SavingRemovesUnreferencedFilesAndNeverReusesNumbers()
    {
        var store = new LocalUdfStore(root);
        var draft = Guid.NewGuid().ToString("N");
        var one = await store.SaveImageAsync(Upload(draft), default);
        var two = await store.SaveImageAsync(Upload(draft), default);
        var three = await store.SaveImageAsync(Upload(draft), default);
        Assert.Equal("images/Local.One-1.0.0/001.png", one.Path);
        Assert.Equal("images/Local.One-1.0.0/002.png", two.Path);
        Assert.Equal("images/Local.One-1.0.0/003.png", three.Path);
        var saved = await store.CreateAsync(Definition(images: [one.Path, two.Path, two.Path, three.Path]) with { ImageDraftId = draft }, default);
        Assert.Null(saved.Definition.ImageDraftId);
        Assert.False(Directory.Exists(Path.Combine(StoreFolder, saved.Id)));

        var reopened = await new LocalUdfStore(root).GetWithReadmeImagesAsync(saved.Id, default);
        Assert.Equal(3, reopened.ReadmeImages!.Count);
        Assert.Null(Assert.Single(await store.ListAsync(default)).ReadmeImages);
        var reference = Definition() with { Description = $"![]({one.Path})\n![][chart]\n![]({three.Path})\n\n[chart]: {two.Path}" };
        var updated = await store.UpdateAsync(saved.Id, saved.Baseline, reference, default);
        Assert.True(File.Exists(ImageFile(saved, "002.png")));
        Assert.Contains(two.Path, (await store.GetWithReadmeImagesAsync(saved.Id, default)).ReadmeImages!.Keys);
        draft = Guid.NewGuid().ToString("N");
        var four = await store.SaveImageAsync(Upload(draft, updated), default);
        Assert.Equal("images/Local.One-1.0.0/004.png", four.Path);
        updated = await store.UpdateAsync(saved.Id, updated.Baseline,
            Definition(images: [one.Path, three.Path, four.Path]) with { ImageDraftId = draft }, default);
        Assert.False(File.Exists(ImageFile(saved, "002.png")));
        updated = await store.UpdateAsync(saved.Id, updated.Baseline, Definition(images: [one.Path, three.Path]), default);
        Assert.False(File.Exists(ImageFile(saved, "004.png")));
        Assert.Equal("images/Local.One-1.0.0/005.png", (await new LocalUdfStore(root).SaveImageAsync(
            Upload(Guid.NewGuid().ToString("N"), updated), default)).Path);
    }

    /// <summary>不同精确 tag 可分别拥有同名图片, 删除其中一版时另一版的字节和定义均保持.</summary>
    [Fact]
    public async Task DeletingOneTagDoesNotDeleteSameNumberFromAnotherTag()
    {
        var store = new LocalUdfStore(root);
        var firstDraft = Guid.NewGuid().ToString("N");
        var otherDraft = Guid.NewGuid().ToString("N");
        const string firstPath = "images/Local.One-1.0.0/001.png";
        const string otherPath = "images/Local.One-1.1.0/001.png";
        var otherBytes = UdfPackageMetadataTests.Png(2, 2);
        var otherImage = "data:image/png;base64," + Convert.ToBase64String(otherBytes);
        Assert.Equal(firstPath, (await store.SaveImageAsync(Upload(firstDraft), default)).Path);
        Assert.Equal(otherPath, (await store.SaveImageAsync(Upload(otherDraft, version: OtherTag, dataUrl: otherImage), default)).Path);
        var first = await store.CreateAsync(Definition(images: [firstPath, firstPath]) with { ImageDraftId = firstDraft }, default);
        var other = await store.CreateAsync(Definition(OtherTag, otherPath, otherPath) with { ImageDraftId = otherDraft }, default);
        Assert.Equal(Convert.FromBase64String(Png), await File.ReadAllBytesAsync(ImageFile(first, "001.png")));
        Assert.Equal(otherBytes, await File.ReadAllBytesAsync(ImageFile(other, "001.png")));

        var unsaved = Guid.NewGuid().ToString("N");
        await store.SaveImageAsync(Upload(unsaved, first), default);
        var draftFolder = Path.Combine(StoreFolder, ".image-drafts", unsaved);
        Assert.True(Directory.Exists(draftFolder));
        await store.DeleteAsync(first.Id, first.Baseline, default);
        Assert.False(File.Exists(ImageFile(first, "001.png")));
        Assert.False(Directory.Exists(Path.GetDirectoryName(ImageFile(first, "001.png"))));
        Assert.False(Directory.Exists(draftFolder));
        Assert.Equal(otherBytes, await File.ReadAllBytesAsync(ImageFile(other, "001.png")));
        var reopened = await new LocalUdfStore(root).GetWithReadmeImagesAsync(other.Id, default);
        Assert.Equal(other.Baseline, reopened.Baseline);
        Assert.Equal(new(otherPath, otherImage), Assert.Single(reopened.ReadmeImages!));
        await File.WriteAllBytesAsync(ImageFile(other, "001.png"), [0]);
        Assert.Null((await store.GetWithReadmeImagesAsync(other.Id, default)).ReadmeImages);
    }

    /// <summary>派生版本复制当前仍引用的源图和本站草稿图片, 自身独立管理文件与最大号.</summary>
    [Fact]
    public async Task ForkCopiesSourceImagesAndContinuesNumberingIndependently()
    {
        var store = new LocalUdfStore(root);
        var sourceDraft = Guid.NewGuid().ToString("N");
        var one = await store.SaveImageAsync(Upload(sourceDraft), default);
        var two = await store.SaveImageAsync(Upload(sourceDraft), default);
        var source = await store.CreateAsync(Definition(images: [one.Path, two.Path]) with { ImageDraftId = sourceDraft }, default);
        var forkDraft = Guid.NewGuid().ToString("N");
        var three = await store.SaveImageAsync(Upload(forkDraft, source, OtherTag), default);
        var fork = await store.UpdateAsync(source.Id, source.Baseline,
            Definition(OtherTag, one.Path, three.Path) with { ImageDraftId = forkDraft }, default, fork: true);
        Assert.NotEqual(source.Id, fork.Id);
        Assert.Equal("images/Local.One-1.1.0/003.png", three.Path);
        Assert.Equal("![](images/Local.One-1.1.0/001.png)\n![](images/Local.One-1.1.0/003.png)", fork.Definition.Description);
        Assert.True(File.Exists(ImageFile(source, "002.png")));
        Assert.True(File.Exists(ImageFile(fork, "001.png")));
        Assert.False(File.Exists(ImageFile(fork, "002.png")));
        Assert.True(File.Exists(ImageFile(fork, "003.png")));
        await store.DeleteAsync(source.Id, source.Baseline, default);
        Assert.Equal(2, (await store.GetWithReadmeImagesAsync(fork.Id, default)).ReadmeImages!.Count);
        Assert.Equal("images/Local.One-1.1.0/004.png", (await store.SaveImageAsync(
            Upload(Guid.NewGuid().ToString("N"), fork), default)).Path);
    }

    /// <summary>改名时改写本版本已存图片和改名前上传的草稿路径, 发布后清理旧目录.</summary>
    [Fact]
    public async Task RenameMovesSavedAndDraftImagesToCurrentName()
    {
        var store = new LocalUdfStore(root);
        var firstDraft = Guid.NewGuid().ToString("N");
        var first = await store.SaveImageAsync(Upload(firstDraft), default);
        var source = await store.CreateAsync(Definition(images: [first.Path]) with { ImageDraftId = firstDraft }, default);
        var nextDraft = Guid.NewGuid().ToString("N");
        var next = await store.SaveImageAsync(Upload(nextDraft, source), default);
        var saved = await store.UpdateAsync(source.Id, source.Baseline, Definition(images: [first.Path, next.Path]) with
        {
            Name = "Local.Renamed",
            Tmdl = "function 'Local.Renamed' = () => 1",
            ImageDraftId = nextDraft
        }, default);
        Assert.Equal(source.Id, saved.Id);
        Assert.Equal("![](images/Local.Renamed-1.0.0/001.png)\n![](images/Local.Renamed-1.0.0/002.png)", saved.Definition.Description);
        Assert.False(Directory.Exists(Path.GetDirectoryName(ImageFile(source, "001.png"))));
        Assert.True(File.Exists(ImageFile(saved, "001.png")));
        Assert.True(File.Exists(ImageFile(saved, "002.png")));
        Assert.Equal(2, (await store.GetWithReadmeImagesAsync(saved.Id, default)).ReadmeImages!.Count);
    }

    /// <summary>仅修改函数名大小写时复用属于自身的物理目录, 清理不会误删仍引用的图片.</summary>
    [Fact]
    public async Task CaseOnlyRenameRetainsItsOwnImageFolder()
    {
        var store = new LocalUdfStore(root);
        var draft = Guid.NewGuid().ToString("N");
        var image = await store.SaveImageAsync(Upload(draft), default);
        var first = await store.CreateAsync(Definition(images: [image.Path]) with { ImageDraftId = draft }, default);
        var saved = await store.UpdateAsync(first.Id, first.Baseline, first.Definition with
        {
            Name = "local.one",
            Tmdl = "function 'local.one' = () => 1"
        }, default);
        Assert.Equal("![](images/local.one-1.0.0/001.png)", saved.Definition.Description);
        Assert.Single(Directory.GetDirectories(Path.Combine(StoreFolder, "images")));
        Assert.Equal(new("images/local.one-1.0.0/001.png", DataUrl), Assert.Single((await store.GetWithReadmeImagesAsync(saved.Id, default)).ReadmeImages!));
    }

    /// <summary>可读路径在 Windows 等价或由不同名称版本拼出时, 保留原所有者图片.</summary>
    [Theory]
    [InlineData("1.0.0-rc", "Local.One", "1.0.0-RC")]
    [InlineData("1.0.0-2.0.0", "Local.One-1.0.0", "2.0.0")]
    public async Task CollidingReadableFolderNeverOverwritesAnExistingOwner(string version, string otherName, string otherVersion)
    {
        var store = new LocalUdfStore(root);
        var draft = Guid.NewGuid().ToString("N");
        var asset = await store.SaveImageAsync(Upload(draft, version: version), default);
        var first = await store.CreateAsync(Definition(version, asset.Path) with { ImageDraftId = draft }, default);
        var otherDraft = Guid.NewGuid().ToString("N");
        var otherUrl = "data:image/png;base64," + Convert.ToBase64String(UdfPackageMetadataTests.Png(2, 2));
        var error = await Assert.ThrowsAsync<AppException>(async () =>
        {
            var otherAsset = await store.SaveImageAsync(new(otherUrl, otherDraft, otherName, otherVersion), default);
            await store.CreateAsync(Definition(otherVersion, otherAsset.Path) with
            {
                Name = otherName,
                Tmdl = $"function '{otherName}' = () => 1",
                ImageDraftId = otherDraft
            }, default);
        });
        Assert.Equal("UDF_LOCAL_IMAGE_SCOPE_CONFLICT", error.Code);
        Assert.Equal(new(asset.Path, DataUrl), Assert.Single((await store.GetWithReadmeImagesAsync(first.Id, default)).ReadmeImages!));
        Assert.Equal(first.Id, Assert.Single(await store.ListAsync(default)).Id);
    }

    /// <summary>正文中的其他版本路径不授予图片读取和删除权限.</summary>
    [Fact]
    public async Task AnotherVersionsReadableLinkCannotClaimItsImage()
    {
        var store = new LocalUdfStore(root);
        var draft = Guid.NewGuid().ToString("N");
        var asset = await store.SaveImageAsync(Upload(draft), default);
        var first = await store.CreateAsync(Definition(images: [asset.Path]) with { ImageDraftId = draft }, default);
        var other = await SeedLegacyAsync(store, $"![]({asset.Path})", OtherTag);
        Assert.Null((await store.GetWithReadmeImagesAsync(other.Id, default)).ReadmeImages);
        await store.DeleteAsync(other.Id, other.Baseline, default);
        Assert.Equal(new(asset.Path, DataUrl), Assert.Single((await store.GetWithReadmeImagesAsync(first.Id, default)).ReadmeImages!));
    }

    /// <summary>能作为函数名的 Windows 保留段不被当作可写图片目录.</summary>
    [Fact]
    public async Task ReservedWindowsImageFolderRejectsOnlyTheUpload()
    {
        var store = new LocalUdfStore(root);
        var source = await store.CreateAsync(Definition() with { Name = "NUL.Data", Tmdl = "function 'NUL.Data' = () => 1" }, default);
        var error = await Assert.ThrowsAsync<AppException>(() => store.SaveImageAsync(Upload(Guid.NewGuid().ToString("N"), source), default));
        Assert.Equal("UDF_LOCAL_IMAGE_SCOPE_CONFLICT", error.Code);
        Assert.Null((await store.GetWithReadmeImagesAsync(source.Id, default)).ReadmeImages);
        Assert.Equal(source.Baseline, (await store.GetAsync(source.Id, default)).Baseline);
    }

    /// <summary>已签发路径对应的暂存 PNG 损坏时, 保存应在提交前拒绝.</summary>
    [Fact]
    public async Task DamagedStagedImageCannotPublishADanglingLink()
    {
        var store = new LocalUdfStore(root);
        var draft = Guid.NewGuid().ToString("N");
        var asset = await store.SaveImageAsync(Upload(draft), default);
        await File.WriteAllBytesAsync(Path.Combine(StoreFolder, ".image-drafts", draft, "001.png"), [0]);
        var commits = 0;
        await Assert.ThrowsAsync<AppException>(() => store.CreateAsync(Definition(images: [asset.Path]) with { ImageDraftId = draft }, default, () => commits++));
        Assert.Equal(0, commits);
        Assert.Empty(await store.ListAsync(default));
        Assert.False(File.Exists(Path.Combine(StoreFolder, asset.Path)));
    }

    /// <summary>迁移后 Markdown 若超限, 保留现有定义和可读旧图片.</summary>
    [Fact]
    public async Task MigrationOverLengthLimitDoesNotPublishAnUnreadableDefinition()
    {
        var store = new LocalUdfStore(root);
        const string legacyLink = "\n![](images/001.png)";
        var source = await SeedLegacyAsync(store, new string('x', 8192 - legacyLink.Length) + legacyLink);
        var legacy = LegacyImageFile(source, "001.png");
        Directory.CreateDirectory(Path.GetDirectoryName(legacy)!);
        await File.WriteAllBytesAsync(legacy, Convert.FromBase64String(Png));
        var error = await Assert.ThrowsAsync<AppException>(() => store.UpdateAsync(source.Id, source.Baseline, source.Definition, default));
        Assert.Equal("UDF_DEFINITION_INVALID", error.Code);
        Assert.Equal(source.Baseline, (await store.GetAsync(source.Id, default)).Baseline);
        Assert.True(File.Exists(legacy));
        Assert.False(File.Exists(ImageFile(source, "001.png")));
    }

    /// <summary>保存迁入旧摘要图片时仅回收无人引用的共享旧文件, 不改写其他版本正文.</summary>
    [Fact]
    public async Task MigratesLegacyHashOnlyForSavedVersionAndRetainsSharedLegacyFileUntilLastRemoval()
    {
        var png = Convert.FromBase64String(Png);
        var name = Convert.ToHexStringLower(SHA256.HashData(png)) + ".png";
        var legacy = Path.Combine(StoreFolder, "images", name);
        Directory.CreateDirectory(Path.GetDirectoryName(legacy)!);
        await File.WriteAllBytesAsync(legacy, png);
        var store = new LocalUdfStore(root);
        var sample = $"\n\n`![](images/{name})`\n\n```md\n![](images/{name})\n```";
        var description = $"![说明](images/{name})" + sample;
        var first = await SeedLegacyAsync(store, description);
        var other = await SeedLegacyAsync(store, description, OtherTag);
        Assert.Equal(new($"images/{name}", DataUrl), Assert.Single((await store.GetWithReadmeImagesAsync(first.Id, default)).ReadmeImages!));

        var updated = await store.UpdateAsync(first.Id, first.Baseline, first.Definition, default);
        Assert.Equal("![说明](images/Local.One-1.0.0/001.png)" + sample, updated.Definition.Description);
        Assert.Equal(png, await File.ReadAllBytesAsync(ImageFile(updated, "001.png")));
        Assert.True(File.Exists(legacy));
        Assert.Equal(description, (await store.GetAsync(other.Id, default)).Definition.Description);
        updated = await store.UpdateAsync(updated.Id, updated.Baseline, Definition(images: ["images/Local.One-1.0.0/001.png"]), default);

        await store.DeleteAsync(other.Id, other.Baseline, default);
        Assert.False(File.Exists(legacy));
        Assert.True(File.Exists(ImageFile(updated, "001.png")));
    }

    /// <summary>安全的旧非数字文件占据一张图片序号, 草稿和迁入后的相对路径保持独立.</summary>
    [Fact]
    public async Task ExistingNonNumericAttachmentStartsNewPasteAtTwo()
    {
        var store = new LocalUdfStore(root);
        var old = await SeedLegacyAsync(store, "![](images/func-abcd.png)");
        var oldImage = LegacyImageFile(old, "func-abcd.png");
        Directory.CreateDirectory(Path.GetDirectoryName(oldImage)!);
        await File.WriteAllBytesAsync(oldImage, Convert.FromBase64String(Png));
        var draft = Guid.NewGuid().ToString("N");
        var added = await store.SaveImageAsync(Upload(draft, old), default);
        Assert.Equal("images/Local.One-1.0.0/002.png", added.Path);
        var updated = await store.UpdateAsync(old.Id, old.Baseline,
            Definition(images: ["images/func-abcd.png", added.Path]) with { ImageDraftId = draft }, default);
        Assert.Equal("![](images/Local.One-1.0.0/001.png)\n![](images/Local.One-1.0.0/002.png)", updated.Definition.Description);
        Assert.False(File.Exists(oldImage));
        Assert.Equal(2, (await store.GetWithReadmeImagesAsync(old.Id, default)).ReadmeImages!.Count);
    }

    /// <summary>较大的历史编号按数值继续递增, 三位是最小宽度.</summary>
    [Fact]
    public async Task ContinuesAboveThreeDigits()
    {
        var store = new LocalUdfStore(root);
        var old = await SeedLegacyAsync(store, "![](images/999.png)");
        var path = LegacyImageFile(old, "999.png");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllBytesAsync(path, Convert.FromBase64String(Png));
        var draft = Guid.NewGuid().ToString("N");
        Assert.Equal("images/Local.One-1.0.0/1000.png", (await store.SaveImageAsync(Upload(draft, old), default)).Path);
    }

    /// <summary>迁入带函数名的旧数字文件时保留最高历史编号和已有空缺.</summary>
    [Fact]
    public async Task MigratesLegacyNumberedNamesWithoutFillingGaps()
    {
        var store = new LocalUdfStore(root);
        var old = await SeedLegacyAsync(store, "![](images/func-001.png)\n![](images/func-003.png)");
        var bytes = Convert.FromBase64String(Png);
        Directory.CreateDirectory(Path.GetDirectoryName(LegacyImageFile(old, "func-001.png"))!);
        await File.WriteAllBytesAsync(LegacyImageFile(old, "func-001.png"), bytes);
        await File.WriteAllBytesAsync(LegacyImageFile(old, "func-003.png"), bytes);
        var draft = Guid.NewGuid().ToString("N");
        var next = await store.SaveImageAsync(Upload(draft, old), default);
        Assert.Equal("images/Local.One-1.0.0/004.png", next.Path);
        var saved = await store.UpdateAsync(old.Id, old.Baseline, old.Definition with { ImageDraftId = draft }, default);
        Assert.Equal("![](images/Local.One-1.0.0/001.png)\n![](images/Local.One-1.0.0/003.png)", saved.Definition.Description);
        Assert.False(File.Exists(ImageFile(saved, "002.png")));
        Assert.False(File.Exists(ImageFile(saved, "004.png")));
        Assert.Equal("images/Local.One-1.0.0/005.png", (await store.SaveImageAsync(Upload(Guid.NewGuid().ToString("N"), saved), default)).Path);
    }

    /// <summary>提交回调失败时保留原文件和基线, 错误的草稿或数据格式无法发布图片.</summary>
    [Fact]
    public async Task FailedOrStaleSaveKeepsOriginalImagesAndBaseline()
    {
        var store = new LocalUdfStore(root);
        var draft = Guid.NewGuid().ToString("N");
        var error = await Assert.ThrowsAsync<AppException>(() => store.SaveImageAsync(Upload(draft, dataUrl: "data:image/png;base64,YQ=="), default));
        Assert.Equal("UDF_LOCAL_IMAGE_INVALID", error.Code);
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.SaveImageAsync(Upload(draft), default, () => throw new InvalidOperationException()));
        var one = await store.SaveImageAsync(Upload(draft), default);
        Assert.Equal("images/Local.One-1.0.0/001.png", one.Path);
        var saved = await store.CreateAsync(Definition(images: [one.Path]) with { ImageDraftId = draft }, default);
        var oldDraft = Guid.NewGuid().ToString("N");
        var two = await store.SaveImageAsync(Upload(oldDraft, saved), default);
        var otherDraft = Guid.NewGuid().ToString("N");
        Assert.Equal(two, await store.SaveImageAsync(Upload(otherDraft, saved), default));
        var candidate = Definition(images: [two.Path]) with { ImageDraftId = oldDraft };
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.UpdateAsync(
            saved.Id, saved.Baseline, candidate, default, () => throw new InvalidOperationException()));
        // 图片已复制后才尝试替换定义. 共享读拒绝替换时必须撤销新增图片, 保留旧图和原基线.
        using (File.Open(Path.Combine(root, "udf", "local-packages", saved.Id + ".json"), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var denied = await Assert.ThrowsAsync<AppException>(() => store.UpdateAsync(saved.Id, saved.Baseline, candidate, default));
            Assert.Equal("UDF_LOCAL_ROLLED_BACK", denied.Code);
        }
        Assert.True(File.Exists(ImageFile(saved, "001.png")));
        Assert.False(File.Exists(ImageFile(saved, "002.png")));
        Assert.Equal(saved.Baseline, (await store.GetAsync(saved.Id, default)).Baseline);

        var edited = await store.UpdateAsync(saved.Id, saved.Baseline, saved.Definition with { Description = $"![]({one.Path})\n说明" }, default);
        await Assert.ThrowsAsync<AppException>(() => store.UpdateAsync(edited.Id, edited.Baseline, candidate, default));
        Assert.Equal(edited.Baseline, (await store.GetAsync(edited.Id, default)).Baseline);
        Assert.True(File.Exists(ImageFile(edited, "001.png")));
    }

    private string StoreFolder => Path.Combine(root, "udf", "local-packages");

    /// <summary>定位当前集中附件目录, 使用函数名与精确 tag.</summary>
    private string ImageFile(LocalUdfEntry entry, string name) => Path.Combine(StoreFolder, "images", $"{entry.Definition.Name}-{entry.Definition.Version}", name);

    /// <summary>定位前一版的 ID 目录, 用于构造用户已有文件.</summary>
    private string LegacyImageFile(LocalUdfEntry entry, string name) => Path.Combine(StoreFolder, entry.Id, entry.Definition.Version, "images", name);

    /// <summary>为当前草稿和可选的来源基线构造显式上传请求.</summary>
    private static LocalUdfImageUpload Upload(string draftId, LocalUdfEntry? source = null, string? version = null, string dataUrl = DataUrl) =>
        new(dataUrl, draftId, source?.Definition.Name ?? "Local.One", version ?? source?.Definition.Version ?? "1.0.0", source?.Id, source?.Baseline);

    /// <summary>创建旧布局条目, 直接放入旧版本持久化的 Markdown, 不经本轮保存迁入.</summary>
    private async Task<LocalUdfEntry> SeedLegacyAsync(LocalUdfStore store, string description, string version = "1.0.0")
    {
        var entry = await store.CreateAsync(Definition(version), default);
        var file = Path.Combine(StoreFolder, entry.Id + ".json");
        var saved = JsonNode.Parse(await File.ReadAllTextAsync(file))!;
        saved["definition"]!["description"] = description;
        await File.WriteAllTextAsync(file, saved.ToJsonString());
        return await store.GetAsync(entry.Id, default);
    }

    /// <summary>构造有效 TMDL 和若干 Markdown 图片引用, 支持重复引用.</summary>
    private static LocalUdfDefinition Definition(string version = "1.0.0", params string[] images) =>
        new(1, "Local.One", version, "function 'Local.One' = () => 1", string.Join('\n', images.Select(path => $"![]({path})")), []);

    /// <summary>清理此测试新建的独立用户数据根.</summary>
    public void Dispose()
    {
        if (Directory.Exists(root)) Directory.Delete(root, true);
    }
}
