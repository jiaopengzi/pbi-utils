// FilePath    : pbi-utils\src\PbiUtils.Infrastructure\Udf\Catalog\UdfCatalogProvider.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 将生产浏览限定于轻量本地索引, 显式更新持有发布锁且固定读者拥有明确释放边界.

using Microsoft.Extensions.Logging;
using PbiUtils.Application.Logging;
using PbiUtils.Application.Udf;
using PbiUtils.Core;

using PbiUtils.Infrastructure.Udf.Repositories;
using PbiUtils.Infrastructure.Udf.Packages;
using PbiUtils.Infrastructure.Udf.Sources;

namespace PbiUtils.Infrastructure.Udf.Catalog;

/// <summary>来源绑定不跨缓存回退; 仅显式目录刷新与精确包图片请求允许联网.</summary>
internal sealed class UdfCatalogProvider(string userDataRoot, UdfSourceEntry source, UdfSourceStore sources,
    Func<UdfSourceEntry, HttpClient>? clientFactory, ILogger log) : IUdfCatalogProvider, IUdfCatalogSnapshotSource, IUdfReadmeImageProvider
{
    private readonly UdfCatalogSnapshotStore store = new(userDataRoot, source);

    /// <summary>自定义仓库只展示包内部件, 内置来源仅在打开精确详情后补齐缺图. 图片缓存不改写目录快照.</summary>
    public Task<IReadOnlyDictionary<string, string>?> ReadImagesAsync(UdfPackage package, CancellationToken token) =>
        source == UdfSourceDefaults.Official
            ? UdfReadmeImages.ReadAsync(package, userDataRoot, () => clientFactory?.Invoke(source) ?? UdfReadmeImages.CreateClient(), token)
            : Task.FromResult(package.ReadmeImages);

    /// <inheritdoc />
    public async Task<UdfCatalogStatus> GetStatusAsync(CancellationToken cancellationToken)
    {
        try
        {
            return await ReadAsync(snapshot =>
            {
                // 状态入口保留完整性核验; 包分页直接绑定轻量索引, 不经过此入口.
                snapshot?.ReadAll(cancellationToken);
                return snapshot?.Status ?? new(false, null, null, 0, 0, 0);
            }, cancellationToken, required: false).ConfigureAwait(false);
        }
        catch (AppException error) when (error.Code == "UDF_CATALOG_UPDATE_REQUIRED")
        {
            await CheckSourceAsync(cancellationToken).ConfigureAwait(false);
            return new(false, null, null, 0, 0, 0);
        }
    }

    /// <inheritdoc />
    public async Task<IUdfCatalogSnapshotProvider> OpenSnapshotAsync(CancellationToken cancellationToken)
    {
        await CheckSourceAsync(cancellationToken).ConfigureAwait(false);
        var snapshot = await Task.Run(store.Read, cancellationToken).ConfigureAwait(false)
            ?? throw new AppException("UDF_CATALOG_UNINITIALIZED", "此来源尚无完整本地目录, 请先显式更新来源", 3);
        try
        {
            await CheckSourceAsync(cancellationToken).ConfigureAwait(false);
            return new UdfCatalogSnapshotReader(snapshot);
        }
        catch { snapshot.Dispose(); throw; }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<UdfPackageSummary>> SearchAsync(string query, bool includePrerelease, CancellationToken cancellationToken)
    {
        using var reader = await OpenSnapshotAsync(cancellationToken).ConfigureAwait(false);
        return await reader.SearchAsync(query, includePrerelease, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<string>> GetVersionsAsync(string packageId, CancellationToken cancellationToken)
    {
        using var reader = await OpenSnapshotAsync(cancellationToken).ConfigureAwait(false);
        return await reader.GetVersionsAsync(packageId, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<UdfPackage> GetAsync(string packageId, string version, CancellationToken cancellationToken)
    {
        using var reader = await OpenSnapshotAsync(cancellationToken).ConfigureAwait(false);
        return await reader.GetAsync(packageId, version, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<UdfPackagePage> QueryPackagesAsync(UdfPackageQuery query, string? expectedBaseline, CancellationToken cancellationToken)
    {
        using var reader = await OpenSnapshotAsync(cancellationToken).ConfigureAwait(false);
        return await reader.QueryPackagesAsync(query, expectedBaseline, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<UdfCatalogIcon> GetIconAsync(string packageId, string version, string iconKey, string? expectedBaseline, CancellationToken cancellationToken)
    {
        using var reader = await OpenSnapshotAsync(cancellationToken).ConfigureAwait(false);
        return await reader.GetIconAsync(packageId, version, iconKey, expectedBaseline, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public Task<UdfCatalogStatus> RefreshAsync(IProgress<UdfCatalogProgress>? progress, CancellationToken cancellationToken, Action? committing = null) =>
        BusinessLog.RunAsync(log, "Udf.CatalogRefresh", () => RefreshCoreAsync(progress, committing, cancellationToken));

    /// <summary>在同一业务关联内记录下载和缓存发布阶段, 保持请求取消、发布回读及候选清理顺序.</summary>
    /// <param name="progress">可选客户端阶段通知, 与 Debug 日志独立.</param>
    /// <param name="committing">宿主在缓存提交前通知原请求的回调.</param>
    /// <param name="cancellationToken">调用方取消与整次更新截止.</param>
    /// <returns>完整缓存的回读结果; 失败与取消交给原业务边界.</returns>
    private async Task<UdfCatalogStatus> RefreshCoreAsync(IProgress<UdfCatalogProgress>? progress, Action? committing, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(10));
        var token = timeout.Token;
        BusinessLog.UdfCatalogStage(log, "CheckingSource");
        await CheckSourceAsync(token).ConfigureAwait(false);
        BusinessLog.UdfCatalogStage(log, "LockingRefresh");
        using var gate = await Task.Run(store.LockRefresh, token).ConfigureAwait(false);
        BusinessLog.UdfCatalogStage(log, "ReadingCurrentCache");
        var original = await Task.Run(() => store.ReadRefreshRevision(token), token).ConfigureAwait(false);
        var isDaxLib = source == UdfSourceDefaults.Official;
        var preferGitHub = isDaxLib && await sources.GetDaxLibPreferGitHubAsync(token).ConfigureAwait(false);
        BusinessLog.UdfRefreshPolicy(log, !isDaxLib ? "RegisteredRepository" : preferGitHub ? "GitHubFirst" : "GiteeOnly");
        progress?.Report(new("catalog", 0, 0));
        var (download, fellBackToMirror) = await DownloadAsync(preferGitHub, progress, token).ConfigureAwait(false);
        var packages = download.Packages;
        progress?.Report(new("validate", 0, 0));
        var repository = new UdfRepositoryRevision(download.RepositoryUrl, download.RequestedRef, download.ResolvedCommit);
        BusinessLog.UdfCatalogStage(log, "StagingCache");
        var candidate = await Task.Run(() => store.Stage(packages, repository, token), token).ConfigureAwait(false);
        Exception? firstFailure = null;
        try
        {
            BusinessLog.UdfCatalogStage(log, "CheckingPublication");
            using var configurationGate = await Task.Run(sources.LockConfiguration, token).ConfigureAwait(false);
            await CheckSourceAsync(token).ConfigureAwait(false);
            if (isDaxLib && preferGitHub != await sources.GetDaxLibPreferGitHubAsync(token).ConfigureAwait(false))
                throw new AppException("UDF_SOURCE_CHANGED", "DAXLib 下载偏好已变化, 请重新更新来源", 3);
            BusinessLog.UdfCatalogStage(log, "PublishingCache");
            using var published = await Task.Run(() => store.Publish(candidate, original, () =>
            {
                committing?.Invoke();
                BusinessLog.UdfCatalogStage(log, "CacheCommitStarted");
            }, token), CancellationToken.None).ConfigureAwait(false);
            BusinessLog.UdfCatalogStage(log, "CacheConfirmed");
            return published.Status with { FellBackToMirror = fellBackToMirror };
        }
        catch (Exception error) { firstFailure = error; throw; }
        finally
        {
            // 成功发布代已跨越提交边界, 即使指针随后被外部移除也不能再当作未发布候选删除.
            if (firstFailure is not null)
            {
                BusinessLog.UdfCatalogStage(log, "CheckingCandidateCleanup");
                await Task.Run(() => store.CleanupCandidate(candidate, firstFailure), CancellationToken.None).ConfigureAwait(false);
            }
        }
    }

    /// <summary>内置 DAXLib 默认仅取 Gitee, 优先 GitHub 时允许网络错误触发镜像; 自定义来源只取登记仓库.</summary>
    /// <param name="preferGitHub">刷新开始时固定的内置来源偏好.</param>
    /// <param name="progress">当前显式更新的下载与解析进度.</param>
    /// <param name="token">整个更新的截止时间与调用方取消令牌.</param>
    /// <returns>完整下载结果及本次是否自动回退; 镜像失败时保留其下载错误.</returns>
    private async Task<(UdfRepositoryDownload Download, bool FellBackToMirror)> DownloadAsync(bool preferGitHub,
        IProgress<UdfCatalogProgress>? progress, CancellationToken token)
    {
        if (source == UdfSourceDefaults.Official && !preferGitHub)
            return (await DownloadGiteeAsync("git.gitee", progress, token).ConfigureAwait(false), false);
        try
        {
            BusinessLog.UdfRepositoryAttempt(log, preferGitHub ? "DaxLibGitHub" : "RegisteredRepository");
            using var client = clientFactory?.Invoke(source);
            // 优先 GitHub 时为镜像保留下载时间, 自定义来源沿用单仓库预算.
            var download = await new GitUdfCatalogSource(userDataRoot, source, client, log)
                .DownloadSnapshotAsync(progress, token, preferGitHub ? TimeSpan.FromMinutes(3) : null).ConfigureAwait(false);
            return (download, false);
        }
        catch (AppException error) when (preferGitHub && !token.IsCancellationRequested &&
            error.Code is "UDF_GIT_NETWORK" or "UDF_GIT_TIMEOUT" or "UDF_GIT_HTTP_FAILED" or "UDF_GIT_RATE_LIMIT" or "UDF_GIT_FORBIDDEN" or "UDF_GIT_AUTH_REQUIRED")
        {
            BusinessLog.UdfRepositoryFallback(log, error.Code);
            return (await DownloadGiteeAsync("git.mirror", progress, token).ConfigureAwait(false), true);
        }
    }

    /// <summary>直连与回退都使用同一固定公网镜像, 阶段区分实际选中 Gitee 与自动切换.</summary>
    private async Task<UdfRepositoryDownload> DownloadGiteeAsync(string stage, IProgress<UdfCatalogProgress>? progress, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        BusinessLog.UdfRepositoryAttempt(log, "DaxLibGitee");
        progress?.Report(new(stage, 0, 0));
        var mirror = UdfSourceDefaults.DaxLibMirror;
        using var client = clientFactory?.Invoke(mirror)
            ?? UdfSourceNetwork.CreateGitClient(new Uri(mirror.BaseUrl!), allowPrivateAddresses: false);
        return await new GitUdfCatalogSource(userDataRoot, mirror, client, log).DownloadSnapshotAsync(progress, token).ConfigureAwait(false);
    }

    /// <summary>来源复核前后固定一代索引, 旧提供者不能继续读取已删除或改变的配置.</summary>
    private async Task<T> ReadAsync<T>(Func<UdfCatalogSnapshotStore.Snapshot?, T> read, CancellationToken token, bool required = true)
    {
        await CheckSourceAsync(token).ConfigureAwait(false);
        var result = await Task.Run(() =>
        {
            token.ThrowIfCancellationRequested();
            using var snapshot = store.Read();
            if (required && snapshot is null) throw new AppException("UDF_CATALOG_UNINITIALIZED", "此来源尚无完整本地目录, 请先显式更新来源", 3);
            var observed = read(snapshot); token.ThrowIfCancellationRequested(); return observed;
        }, token).ConfigureAwait(false);
        await CheckSourceAsync(token).ConfigureAwait(false);
        return result;
    }

    /// <summary>旧来源配置不能读取或发布到新的来源绑定, 不按名字迁移缓存.</summary>
    private async Task CheckSourceAsync(CancellationToken token)
    {
        var observed = await sources.GetAsync(source.Id, token).ConfigureAwait(false);
        if (observed != source) throw new AppException("UDF_SOURCE_CHANGED", "函数来源已变化, 请重新选择来源", 3);
    }
}
