// FilePath    : pbi-utils\src\PbiUtils.Infrastructure\Udf\LocalUdfReadmeImages.Drafts.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 处理本地 UDF 说明图片草稿的显式丢弃及超期回收.

using PbiUtils.Application.Udf;
using PbiUtils.Core;
using PbiUtils.Infrastructure.Storage;

namespace PbiUtils.Infrastructure.Udf;

internal static partial class LocalUdfReadmeImages
{
    private static readonly TimeSpan DraftRetention = TimeSpan.FromDays(7);

    /// <summary>在库锁下按草稿原始归属丢弃暂存. 草稿不存在返回 false, 归属不符或回收失败返回业务错误.</summary>
    internal static bool DiscardDraft(string root, LocalUdfImageDraftDiscard discard, Action? committing, CancellationToken token)
    {
        if (discard is null || !ValidDraftOwner(new(discard.Id, discard.Baseline))) throw InvalidDraft();
        var folder = DraftFolder(root, discard.DraftId);
        try
        {
            if (!CheckOwner(folder, new(discard.Id, discard.Baseline))) return false;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw DraftCleanupFailed();
        }
        token.ThrowIfCancellationRequested();
        committing?.Invoke();
        RemoveVerifiedDraft(folder, removeStagingRoot: true);
        return true;
    }

    /// <summary>仅在上传已进入提交阶段后回收七天未更新的可核验草稿. 当前上传草稿始终保留.</summary>
    private static void SweepExpiredDrafts(string root, string activeDraftId)
    {
        var staging = Path.GetDirectoryName(DraftFolder(root, activeDraftId))!;
        UserDataStore.Check(staging);
        if (!Directory.Exists(staging)) return;
        var cutoff = DateTime.UtcNow - DraftRetention;
        foreach (var folder in Directory.EnumerateDirectories(staging))
        {
            var draftId = Path.GetFileName(folder);
            if (!IsDraftId(draftId) || draftId == activeDraftId) continue;
            try
            {
                UserDataStore.Check(folder);
                // 暂存每张图片均新增 PNG 与路径清单, 目录写入时间随最近操作更新.
                if (Directory.GetLastWriteTimeUtc(folder) >= cutoff || ReadOwner(folder) is not { } owner || !ValidDraftOwner(owner)) continue;
            }
            catch (AppException error) when (error.Code is "UDF_LOCAL_IMAGE_DRAFT_INVALID" or "UNSAFE_USER_DATA_PATH")
            {
                // 缺少有效所有权或包含重解析点的内容不属于自动回收范围.
                continue;
            }
            RemoveVerifiedDraft(folder, removeStagingRoot: false);
        }
    }

    /// <summary>只有无来源的新建草稿和完整绑定精确来源的草稿具有可核验归属.</summary>
    private static bool ValidDraftOwner(DraftOwner owner) =>
        owner.Id is null ? owner.Baseline is null
        : IsDraftId(owner.Id) && owner.Baseline is { Length: 64 } baseline && baseline.AsSpan().IndexOfAnyExcept(LowerHex) < 0;

    /// <summary>回收经过归属核验的草稿, 保留未识别文件并将文件系统失败转成可诊断的结果.</summary>
    private static void RemoveVerifiedDraft(string folder, bool removeStagingRoot)
    {
        try { CleanupDraft(folder, removeStagingRoot); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { throw DraftCleanupFailed(); }
    }

    private static AppException DraftCleanupFailed() => new("UDF_LOCAL_IMAGE_DRAFT_CLEANUP_FAILED", "无法回收说明图片草稿, 请检查访问权限或文件占用情况", 4);
}
