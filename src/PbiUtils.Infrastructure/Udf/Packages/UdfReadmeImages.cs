// FilePath    : pbi-utils\src\PbiUtils.Infrastructure\Udf\Packages\UdfReadmeImages.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 解析包内静态 PNG, 在读取 DAXLib 详情时按需补齐当前包的文档图片.

using System.Net;
using System.Text.RegularExpressions;
using PbiUtils.Application.Udf;
using PbiUtils.Core;
using PbiUtils.Infrastructure.Udf.Repositories;

namespace PbiUtils.Infrastructure.Udf.Packages;

/// <summary>图片为可选说明, 不改写原始 README、许可和安装脚本. 普通浏览不创建网络客户端.</summary>
internal static partial class UdfReadmeImages
{
    internal const int MaxImageBytes = 512 * 1024;
    private const int MaxPackageCharacters = 3 * 1024 * 1024;
    private const int MaxImages = 32;
    internal const string Prefix = "data:image/png;base64,";
    private static readonly Uri Origin = new("https://raw.githubusercontent.com/");

    // 仅发现常用内联 Markdown 及带引号的 HTML 图片, 正文仍由前端 Markdown 解析器处理.
    [GeneratedRegex("""<img\b[^<>]*?\ssrc\s*=\s*["'](?<path>[^"'<>]+)["']|!\[[^\]\r\n]*\]\(\s*<?(?<path>[^<>\s]+?\.png)>?(?:\s+["'][^\r\n]*?["'])?\s*\)""",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex References();

    /// <summary>按原文顺序去重, 只考虑有界 PNG 名称, 无匹配时返回空序列.</summary>
    internal static IEnumerable<string> Paths(string markdown) => PathReferences(markdown).Select(path => path.Value)
        .Distinct(StringComparer.Ordinal).Take(MaxImages);

    /// <summary>保留图片路径在原文中的位置, 供本地说明精确替换链接. 不应用远端预览张数上限.</summary>
    internal static IEnumerable<Group> PathReferences(string markdown) => References().Matches(markdown)
        .Select(match => match.Groups["path"])
        .Where(path => path.Length <= 1024 && path.Value.EndsWith(".png", StringComparison.OrdinalIgnoreCase) && !path.Value.Any(char.IsControl));

    /// <summary>相对引用仅在已核验包部件字典中解析, 允许回到包根, 不能越过包根或访问磁盘.</summary>
    internal static IReadOnlyDictionary<string, string>? Embedded(string markdown, string readmePath, Dictionary<string, byte[]> files)
    {
        var images = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var path in Paths(markdown))
        {
            if (path.StartsWith("//", StringComparison.Ordinal) || path.IndexOfAny([':', '\\', '?', '#']) >= 0) continue;
            List<string> parts = path.StartsWith('/') ? [] : [.. readmePath.Split('/').SkipLast(1)];
            var valid = true;
            foreach (var segment in path.Split('/'))
            {
                if (segment is "" or ".") continue;
                if (segment != "..") parts.Add(Uri.UnescapeDataString(segment));
                else if (parts.Count > 0) parts.RemoveAt(parts.Count - 1);
                else { valid = false; break; }
            }
            if (valid && files.TryGetValue(string.Join('/', parts), out var bytes) && Encode(bytes) is { } data) Add(images, path, data);
        }
        return images.Count == 0 ? null : images;
    }

    /// <summary>只处理正在查看的精确包. 已验证的包内图和独立缓存优先, 缺图才联网, 每张成功即落盘.
    /// 图片阶段截止时返回已有图片, 用户取消继续向上传播. 不写目录快照、回执或模型.
    /// </summary>
    internal static async Task<IReadOnlyDictionary<string, string>?> ReadAsync(UdfPackage package, string root, Func<HttpClient> createClient, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var paths = Paths(package.Readme).Where(IsRemote).ToArray();
        if (paths.Length == 0) return package.ReadmeImages;
        var cache = new UdfReadmeImageCache(root, package);
        var images = package.ReadmeImages?.ToDictionary(StringComparer.Ordinal) ?? new Dictionary<string, string>(StringComparer.Ordinal);
        var missing = new List<string>();
        foreach (var path in paths)
        {
            token.ThrowIfCancellationRequested();
            if (cache.Read(path) is { } existing) Add(images, path, existing);
            else if (images.TryGetValue(path, out var packaged)) await cache.SaveAsync(path, packaged, token).ConfigureAwait(false);
            else missing.Add(path);
        }
        if (missing.Count == 0) return images;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(20));
        using var client = createClient();
        var loaded = new string?[missing.Count];
        try
        {
            await Parallel.ForEachAsync(Enumerable.Range(0, missing.Count), new ParallelOptions { MaxDegreeOfParallelism = 2, CancellationToken = deadline.Token },
                async (index, cancellation) =>
                {
                    var path = missing[index];
                    var data = await DownloadAsync(client, path, cancellation).ConfigureAwait(false);
                    if (data is not null) loaded[index] = await cache.SaveAsync(path, data, cancellation).ConfigureAwait(false);
                }).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested && !token.IsCancellationRequested)
        {
            // 单次图片预算耗尽, 下次打开只补缺失项.
        }
        token.ThrowIfCancellationRequested();
        for (var index = 0; index < missing.Count; index++)
            if (loaded[index] is { } data) Add(images, missing[index], data);
        return images.Count == 0 ? null : images;
    }
    /// <summary>客户端使用仓库现有公网地址核验、TLS、无代理/凭据且禁止重定向的连接策略.</summary>
    internal static HttpClient CreateClient() => UdfSourceNetwork.CreateGitClient(Origin, allowPrivateAddresses: false);

    /// <summary>只接受固定 HTTPS 主机下的公开文件, 不转发查询参数、片段或用户身份.</summary>
    private static bool IsRemote(string path) => path.StartsWith(Origin.AbsoluteUri, StringComparison.Ordinal)
        && path.IndexOfAny(['?', '#', '\\']) < 0 && Uri.TryCreate(path, UriKind.Absolute, out var uri)
        && uri.Authority == Origin.Authority && uri.Segments.Length >= 5;

    /// <summary>每次尝试都重新读取完整响应并验证 PNG. 拒绝响应、超额和无效图片不重试, 短暂网络错误最多补三次.</summary>
    private static async Task<string?> DownloadAsync(HttpClient client, string path, CancellationToken token)
    {
        for (var attempt = 0; attempt < 4; attempt++)
        {
            if (attempt > 0) await Task.Delay(150 * attempt, token).ConfigureAwait(false);
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(TimeSpan.FromSeconds(6));
                using var response = await client.GetAsync(path, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
                if (response.StatusCode == HttpStatusCode.RequestTimeout || (int)response.StatusCode is >= 500 and <= 599) continue;
                if (response.StatusCode != HttpStatusCode.OK || response.Content.Headers.ContentLength > MaxImageBytes) return null;
                await response.Content.LoadIntoBufferAsync(MaxImageBytes, timeout.Token).ConfigureAwait(false);
                return Encode(await response.Content.ReadAsByteArrayAsync(timeout.Token).ConfigureAwait(false));
            }
            catch (HttpRequestException error) when (error.HttpRequestError != HttpRequestError.ConfigurationLimitExceeded && error.InnerException is not AppException)
            {
                // Windows TLS 可能在已收到 200 后断流. HttpContent 将 IOException 包为 Unknown, 不依赖特定枚举或异常文案.
            }
            catch (IOException) { /* 正文尚未完整读取, 下一次从头请求. */ }
            catch (OperationCanceledException) when (!token.IsCancellationRequested) { /* 单次截止, 外层仍有预算. */ }
            catch (Exception error) when (error is HttpRequestException or AppException) { return null; }
        }
        return null;
    }
    /// <summary>校验签名、尺寸、静态块和 CRC. 无法验证时不生成可渲染资源.</summary>
    internal static string? Encode(byte[] bytes) => UdfPackageMetadataReader.IsStaticPng(bytes, MaxImageBytes, 4096)
        ? Prefix + Convert.ToBase64String(bytes) : null;

    /// <summary>限制单次详情返回的编码体积, 超出预算的图片保留文字说明.</summary>
    private static bool Add(Dictionary<string, string> images, string path, string data) =>
        images.Count < MaxImages && images.Values.Sum(value => value.Length) + data.Length <= MaxPackageCharacters && images.TryAdd(path, data);

    /// <summary>读取快照时复核静态 PNG 和单包预算, 伪造或损坏的缓存不能成为活动图片.</summary>
    internal static bool Valid(IReadOnlyDictionary<string, string>? images)
    {
        if (images is null) return true;
        if (images.Count > MaxImages) return false;
        var remaining = MaxPackageCharacters;
        foreach (var (path, data) in images)
        {
            if (path.Length > 1024 || data is null || (remaining -= data.Length) < 0 || !data.StartsWith(Prefix, StringComparison.Ordinal)) return false;
            var bytes = Convert.FromBase64String(data[Prefix.Length..]);
            if (!UdfPackageMetadataReader.IsStaticPng(bytes, MaxImageBytes, 4096)) return false;
        }
        return true;
    }
}
