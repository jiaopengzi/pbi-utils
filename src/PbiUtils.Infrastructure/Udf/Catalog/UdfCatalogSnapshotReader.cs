// FilePath    : pbi-utils\src\PbiUtils.Infrastructure\Udf\Catalog\UdfCatalogSnapshotReader.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 固定不可变目录索引, 按包轻量分页并按需验证完整包正文.

using System.Collections.ObjectModel;
using System.Text.Json;
using PbiUtils.Application.Udf;
using PbiUtils.Core;

namespace PbiUtils.Infrastructure.Udf.Catalog;

/// <summary>索引固定同一代, 正文每次按需读取并复制, 不暴露内部可变集合.</summary>
internal sealed class UdfCatalogSnapshotReader(UdfCatalogSnapshotStore.Snapshot snapshot) : IUdfCatalogSnapshotProvider
{
    /// <inheritdoc />
    public void Dispose() => snapshot.Dispose();

    /// <inheritdoc />
    public UdfCatalogStatus Status { get; } = snapshot.Status;

    /// <inheritdoc />
    public Task<IReadOnlyList<UdfPackageSummary>> SearchAsync(string query, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(snapshot.Lease.SafeFileHandle.IsClosed, this);
        cancellationToken.ThrowIfCancellationRequested();
        if (query is null || query.Length > 256) throw Invalid();
        IReadOnlyList<UdfPackageSummary> result = Ranked(ChoosePackageVersions(null), query.Trim(), cancellationToken)
            .Select(package => new UdfPackageSummary(package.Id, package.Version, package.Description!)).ToArray();
        return Task.FromResult(result);
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<string>> GetVersionsAsync(string packageId, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(snapshot.Lease.SafeFileHandle.IsClosed, this);
        cancellationToken.ThrowIfCancellationRequested(); UdfValidation.PackageIdentity(packageId, "0.0.0");
        return Task.FromResult<IReadOnlyList<string>>(snapshot.Entries.Where(package => package.Id.Equals(packageId, StringComparison.OrdinalIgnoreCase)).Select(package => package.Version).ToArray());
    }

    /// <inheritdoc />
    public async Task<UdfPackage> GetAsync(string packageId, string version, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(snapshot.Lease.SafeFileHandle.IsClosed, this);
        cancellationToken.ThrowIfCancellationRequested(); UdfValidation.PackageIdentity(packageId, version);
        var entry = snapshot.Entries.SingleOrDefault(package => package.Id.Equals(packageId, StringComparison.OrdinalIgnoreCase) && package.Version == version)
            ?? throw new AppException("UDF_PACKAGE_MISSING", "本地完整目录中不存在所选精确函数版本, 请显式更新来源", 3);
        var package = await Task.Run(() => snapshot.Load(entry), cancellationToken).ConfigureAwait(false);
        ObjectDisposedException.ThrowIf(snapshot.Lease.SafeFileHandle.IsClosed, this);
        cancellationToken.ThrowIfCancellationRequested();
        return package with
        {
            LicenseFiles = new ReadOnlyDictionary<string, string>(new Dictionary<string, string>(package.LicenseFiles)),
            Dependencies = Array.AsReadOnly(package.Dependencies.ToArray()),
            Metadata = package.Metadata is { } metadata ? metadata with { Tags = [.. metadata.Tags] } : null,
            Functions = Array.AsReadOnly(package.Functions.Select(function => function with
            {
                Annotations = new ReadOnlyDictionary<string, string>(new Dictionary<string, string>(function.Annotations))
            }).ToArray())
        };
    }

    /// <inheritdoc />
    public Task<UdfPackagePage> QueryPackagesAsync(UdfPackageQuery query, string? expectedBaseline, CancellationToken cancellationToken)
    {
        CheckBaseline(expectedBaseline); cancellationToken.ThrowIfCancellationRequested();
        if (query is null || query.Query is null || query.Query.Length > 256 || query.Offset is < 0 or > 1024 || query.Limit is < 1 or > 500 || query.PackageVersions?.Count > 1024) throw Invalid();
        var overrides = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in query.PackageVersions ?? new Dictionary<string, string>())
        {
            UdfValidation.PackageIdentity(pair.Key, pair.Value);
            if (!overrides.TryAdd(pair.Key, pair.Value) || !snapshot.Entries.Any(item => item.Id.Equals(pair.Key, StringComparison.OrdinalIgnoreCase) && item.Version == pair.Value)) throw Invalid();
        }
        var all = Ranked(ChoosePackageVersions(overrides), query.Query.Trim(), cancellationToken).ToArray();
        if (all.Length > 1024 || query.Offset > all.Length) throw Invalid();
        var items = new List<UdfCatalogPackage>();
        var page = new UdfPackagePage(items, all.Length, query.Offset < all.Length ? query.Offset : null, Status);
        foreach (var package in all.Skip(query.Offset).Take(query.Limit))
        {
            ObjectDisposedException.ThrowIf(snapshot.Lease.SafeFileHandle.IsClosed, this);
            cancellationToken.ThrowIfCancellationRequested();
            // 日期来自同代已验证的精确版本目录最后修改提交, 未知保持 null, 不以仓库 HEAD 或缓存时间代替.
            items.Add(new(package.Id, package.Version, package.Hash!, package.Description!, package.Authors!, [.. package.Tags!], package.CommittedAt, package.IconKey, package.Functions!.Length));
            var next = query.Offset + items.Count;
            var candidate = new UdfPackagePage(items, all.Length, next < all.Length ? next : null, Status);
            if (JsonSerializer.SerializeToUtf8Bytes(candidate, JsonSerializerOptions.Web).Length > 48 * 1024)
            {
                items.RemoveAt(items.Count - 1);
                if (items.Count == 0) throw new AppException("UDF_CATALOG_RESPONSE_LIMIT", "单个函数包摘要超出显示大小限制", 3);
                break;
            }
            page = candidate;
        }
        return Task.FromResult(page);
    }

    /// <inheritdoc />
    public UdfDependencyPage QueryDependencies(string query, int offset, int limit, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(snapshot.Lease.SafeFileHandle.IsClosed, this);
        cancellationToken.ThrowIfCancellationRequested();
        if (query is null || query.Length > 256 || offset < 0 || limit is < 1 or > 500) throw Invalid();
        var needle = query.Trim();
        var items = new List<UdfDependencyOption>();
        // 仅遍历同代索引, 旧版本独有的函数也能选择. 预留页头和状态空间, 按实际序列化字节短页续传.
        var remaining = 47 * 1024;
        var total = 0;
        foreach (var package in snapshot.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach (var function in package.Functions!)
            {
                if (function.Name.Length > 128 || !function.Name.Contains(needle, StringComparison.OrdinalIgnoreCase)) continue;
                if (total++ < offset || items.Count == limit || remaining <= 0) continue;
                var option = new UdfDependencyOption(function.Name, package.Version, package.Id, package.Hash!);
                remaining -= JsonSerializer.SerializeToUtf8Bytes(option, JsonSerializerOptions.Web).Length + 1;
                if (remaining >= 0) items.Add(option);
            }
        }
        if (offset > total) throw Invalid();
        var next = offset + items.Count;
        return new(items, total, next < total ? next : null, Status);
    }

    /// <summary>每包只展示一个版本, 优先使用精确选择, 否则在有稳定版时使用最新稳定版.</summary>
    /// <param name="overrides">已核验的精确版本覆盖项; 省略时所有包使用默认版本.</param>
    /// <returns>每个包的当前索引项, 包括只有预发行版本的包.</returns>
    private IEnumerable<UdfCatalogSnapshotStore.PackageFile> ChoosePackageVersions(Dictionary<string, string>? overrides) =>
        snapshot.Entries.GroupBy(item => item.Id, StringComparer.OrdinalIgnoreCase)
            .Select(group => overrides is not null && overrides.TryGetValue(group.Key, out var version)
                ? group.Single(item => item.Version == version)
                : group.OrderBy(item => UdfValidation.IsPrerelease(item.Version))
                    .ThenByDescending(item => Version.Parse(item.Version.Split('-', '+')[0]))
                    .ThenByDescending(item => item.Version, StringComparer.Ordinal).First());

    /// <summary>对每个可见精确版本只取最强命中, 先全目录排序再分页. 空查询与同分包使用确定的包名顺序.</summary>
    private IEnumerable<UdfCatalogSnapshotStore.PackageFile> Ranked(IEnumerable<UdfCatalogSnapshotStore.PackageFile> packages, string query, CancellationToken token)
    {
        return packages.Select(package => (Package: package, Rank: Rank(package)))
            .Where(item => item.Rank >= 0).OrderBy(item => item.Rank)
            .ThenBy(item => item.Package.Id, StringComparer.OrdinalIgnoreCase).ThenBy(item => item.Package.Id, StringComparer.Ordinal)
            .Select(item => item.Package);

        // 函数名按连续/子序列匹配, 描述保留模糊查询. DAX 按字面包含, 避免长代码凑出零散字符.
        int Rank(UdfCatalogSnapshotStore.PackageFile package)
        {
            token.ThrowIfCancellationRequested();
            if (query.Length == 0) return 0;
            var functions = package.Functions!;
            if (functions.Any(function => function.Name.Contains(query, StringComparison.OrdinalIgnoreCase))) return 0;
            if (functions.Any(function => Matches(function.Name))) return 1;
            if (functions.Any(function => Matches(function.Description))) return 2;
            if (snapshot.Expressions(package).Any(expression => expression.Contains(query, StringComparison.OrdinalIgnoreCase))) return 3;
            return Matches(package.Id) || Matches(package.Description!) || Matches(package.Authors!) || package.Tags!.Any(Matches) ? 4 : -1;
        }

        bool Matches(string text) => UdfFunctionNameMatch.Ranges(text, query) is not null;
    }

    /// <inheritdoc />
    public async Task<UdfCatalogIcon> GetIconAsync(string packageId, string version, string iconKey, string? expectedBaseline, CancellationToken cancellationToken)
    {
        CheckBaseline(expectedBaseline);
        if (iconKey is not { Length: 64 } || iconKey.Any(character => !char.IsAsciiHexDigitLower(character))) throw Invalid();
        var entry = snapshot.Entries.SingleOrDefault(item => item.Id.Equals(packageId, StringComparison.OrdinalIgnoreCase) && item.Version == version);
        if (entry?.IconKey != iconKey) throw new AppException("UDF_ICON_CHANGED", "函数库图标身份已变化, 请重新读取目录", 3);
        var package = await GetAsync(packageId, version, cancellationToken).ConfigureAwait(false);
        return new(iconKey, package.Metadata?.IconDataUrl);
    }

    /// <summary>有目录见证时严格匹配当前固定代; 首次浏览、固定版本及本地解析可不提供见证.</summary>
    private void CheckBaseline(string? expected)
    {
        ObjectDisposedException.ThrowIf(snapshot.Lease.SafeFileHandle.IsClosed, this);
        if (expected is null) return;
        if (expected.Length != 64 || expected.Any(character => !char.IsAsciiHexDigitLower(character))) throw Invalid();
        if (expected != Status.Baseline) throw new AppException("UDF_CATALOG_CHANGED", "函数目录在读取期间已更新, 请重新读取并核验选择", 3);
    }
    /// <summary>非法分页或身份不通过裁剪/取整变为有效.</summary>
    private static AppException Invalid() => new("INVALID_ARGUMENT", "函数目录查询参数无效");
}
