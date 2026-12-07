// FilePath    : pbi-utils\tests\PbiUtils.UnitTests\LocalUdfImageDraftTests.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 验证本地 UDF 说明图片草稿的所有权、丢弃和过期回收.

using PbiUtils.Application.Udf;
using PbiUtils.Core;
using PbiUtils.Infrastructure.Udf;
using Xunit;

namespace PbiUtils.UnitTests;

/// <summary>使用独立用户数据目录检查草稿文件及正常函数保存之间的边界.</summary>
public sealed class LocalUdfImageDraftTests : IDisposable
{
    private const string Png = "data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=";
    private readonly string root = Path.Combine(Path.GetTempPath(), "pbi-udf-image-draft-" + Guid.NewGuid().ToString("N"));

    /// <summary>下次暂存时回收长期未更新的草稿, 保留本次草稿、近期草稿及归属不明的目录.</summary>
    [Fact]
    public async Task StageReclaimsExpiredDraftsWhileProtectingCurrentAndUnknownDirectories()
    {
        var store = new LocalUdfStore(root);
        var expired = await StageAsync(store);
        var active = await StageAsync(store);
        var current = await StageAsync(store);
        var unknown = Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(DraftFolder(unknown));
        var unrelated = Path.Combine(DraftFolder(unknown), "keep.txt");
        await File.WriteAllTextAsync(unrelated, "unrelated");
        var stale = DateTime.UtcNow.AddDays(-8);
        Directory.SetLastWriteTimeUtc(DraftFolder(expired), stale);
        Directory.SetLastWriteTimeUtc(DraftFolder(unknown), stale);
        Directory.SetLastWriteTimeUtc(DraftFolder(current), stale);

        await Assert.ThrowsAsync<InvalidOperationException>(() => store.SaveImageAsync(Upload(current), default,
            () => throw new InvalidOperationException()));
        Assert.True(Directory.Exists(DraftFolder(expired)));
        var image = await store.SaveImageAsync(Upload(current), default);

        Assert.EndsWith("/002.png", image.Path, StringComparison.Ordinal);
        Assert.False(Directory.Exists(DraftFolder(expired)));
        Assert.True(File.Exists(Path.Combine(DraftFolder(active), "001.png")));
        Assert.True(File.Exists(Path.Combine(DraftFolder(current), "001.png")));
        Assert.True(File.Exists(unrelated));
        var failure = await Assert.ThrowsAsync<AppException>(() =>
            store.SaveImageAsync(Upload(expired) with { RequireExistingDraft = true }, default));
        Assert.Equal("UDF_LOCAL_IMAGE_DRAFT_INVALID", failure.Code);
        Assert.False(Directory.Exists(DraftFolder(expired)));
    }

    /// <summary>取消新建的草稿只回收该草稿, 回执失败保留暂存, 再取消安全返回 false.</summary>
    [Fact]
    public async Task DiscardNewDraftRespectsReceiptAndCanBeRepeated()
    {
        ILocalUdfStore store = new LocalUdfStore(root);
        var id = await StageAsync(store);
        var other = await StageAsync(store);
        var discard = new LocalUdfImageDraftDiscard(id);

        await Assert.ThrowsAsync<InvalidOperationException>(() => store.DiscardImageDraftAsync(discard, default,
            () => throw new InvalidOperationException()));
        Assert.True(File.Exists(Path.Combine(DraftFolder(id), "001.png")));
        Assert.True(await store.DiscardImageDraftAsync(discard, default));
        Assert.False(await store.DiscardImageDraftAsync(discard, default, () => throw new InvalidOperationException()));
        Assert.False(Directory.Exists(DraftFolder(id)));
        Assert.True(File.Exists(Path.Combine(DraftFolder(other), "001.png")));
    }

    /// <summary>已保存来源后来发生变更时, 仅原草稿记录的来源标识与旧基线能清理它.</summary>
    [Fact]
    public async Task DiscardRequiresOriginalDraftOwnerEvenWhenVersionHasChanged()
    {
        ILocalUdfStore store = new LocalUdfStore(root);
        var definition = new LocalUdfDefinition(1, "Local.One", "1.0.0", "function 'Local.One' = () => 1", "", []);
        var source = await store.CreateAsync(definition, default);
        var draft = Guid.NewGuid().ToString("N");
        await store.SaveImageAsync(Upload(draft, source), default);
        var changed = await store.UpdateAsync(source.Id, source.Baseline, definition with { Description = "changed" }, default);

        var error = await Assert.ThrowsAsync<AppException>(() =>
            store.DiscardImageDraftAsync(new(draft, changed.Id, changed.Baseline), default));
        Assert.Equal("UDF_LOCAL_IMAGE_DRAFT_INVALID", error.Code);
        Assert.True(Directory.Exists(DraftFolder(draft)));
        Assert.True(await store.DiscardImageDraftAsync(new(draft, source.Id, source.Baseline), default));
        Assert.Equal(changed.Baseline, (await store.GetAsync(source.Id, default)).Baseline);
    }

    /// <summary>为新建函数暂存一张说明图片并返回草稿标识.</summary>
    private static async Task<string> StageAsync(ILocalUdfStore store)
    {
        var id = Guid.NewGuid().ToString("N");
        await store.SaveImageAsync(Upload(id), default);
        return id;
    }

    /// <summary>构造同一目标函数的有效图片暂存请求.</summary>
    private static LocalUdfImageUpload Upload(string draftId, LocalUdfEntry? source = null) =>
        new(Png, draftId, "Local.One", "1.0.0", source?.Id, source?.Baseline);

    /// <summary>获取给定草稿的物理暂存目录供测试核对.</summary>
    private string DraftFolder(string id) => Path.Combine(root, "udf", "local-packages", ".image-drafts", id);

    /// <summary>仅移除本用例创建的独立用户数据目录.</summary>
    public void Dispose()
    {
        if (Directory.Exists(root)) Directory.Delete(root, true);
    }
}
