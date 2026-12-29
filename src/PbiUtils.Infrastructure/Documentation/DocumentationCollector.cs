// FilePath    : pbi-utils\src\PbiUtils.Infrastructure\Documentation\DocumentationCollector.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 对照 Learn 最新目录及双语用途指纹, 仅将已审阅的自编简介提供给阅读器.

using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Xml;
using PbiUtils.Core;
using PbiUtils.Core.Documentation;

namespace PbiUtils.Infrastructure.Documentation;

/// <summary>限制网络来源、并发、大小、重试及超时, 仅在所有目录页处理成功后返回新快照.</summary>
public sealed class DocumentationCollector(HttpClient client)
{
    private const int MaxResponseBytes = 2 * 1024 * 1024;
    // 多语言备用链接使 M 分片解压后超过 2 MiB. 仅官方站点地图允许更大响应.
    private const int MaxSitemapBytes = 8 * 1024 * 1024;
    private const int MaxAttempts = 3;
    private const string GuideSitemap = "https://dax.guide/wp-sitemap-posts-post-1.xml";
    private static readonly TimeSpan CollectionTimeout = TimeSpan.FromMinutes(12);
    private readonly TimeProvider clock = TimeProvider.System;
    private sealed record Group(string Language, SourceCategory Category, SourceCategory? Chinese);
    private sealed record Row(Group Group, string Slug, string Name, string? DescriptionEn, string? DescriptionZh);

    /// <summary>使用指定的 HTTP 客户端与时钟, 以便确定性验证冷却和取消.</summary>
    internal DocumentationCollector(HttpClient client, TimeProvider clock) : this(client) => this.clock = clock;

    /// <summary>附加站点此次不可用时按语言及官方详情路径沿用随包目录的链接; 从未核实的函数保持空链接.</summary>
    public static DocSnapshot PreserveGuideLinks(DocSnapshot current, DocSnapshot previous)
    {
        if (current.GuideVerified) return current;
        var links = previous.Entries.DistinctBy(entry => (entry.Language, entry.Slug))
            .ToDictionary(entry => (entry.Language, entry.Slug), entry => entry.GuideSlug);
        var entries = current.Entries.Select(entry => entry with { GuideSlug = links.GetValueOrDefault((entry.Language, entry.Slug)) }).ToArray();
        return current with { Entries = entries };
    }

    /// <summary>从官方双语目录、分类、站点地图与详情生成审阅输入, 通过可选回调报告进度和新的限流等待. 失败或取消不写文件.</summary>
    public async Task<DocSnapshot> CollectForReviewAsync(Action<int, int>? progress, CancellationToken token, Action<TimeSpan>? rateLimitWait = null)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(CollectionTimeout);
        // 目录、分类和详情共用本轮冷却, 限制同一来源的请求突发.
        var cooldown = new DocumentationRequestCooldown(clock, rateLimitWait);
        var options = new ParallelOptions { CancellationToken = deadline.Token, MaxDegreeOfParallelism = 6 };
        try
        {
            var groups = new List<Group>();
            int done = 0;
            progress?.Invoke(0, 100);
            foreach (var language in new[] { "dax", "m" })
            {
                var english = DocumentationSource.Categories(await ReadAsync(Learn(language, "en-us", "toc.json"), deadline.Token, cooldown).ConfigureAwait(false), language);
                progress?.Invoke(++done * 2, 100);
                var chinese = DocumentationSource.Categories(await ReadAsync(Learn(language, "zh-cn", "toc.json"), deadline.Token, cooldown).ConfigureAwait(false), language);
                progress?.Invoke(++done * 2, 100);
                foreach (var (key, category) in english)
                {
                    // 中文发布可能滞后: 依英文确定成员及下线分类, 缺译分类使用英文名.
                    groups.Add(new(language, category, chinese.GetValueOrDefault(key)));
                }
            }

            var guide = await TryGuidePathsAsync(deadline.Token).ConfigureAwait(false);
            done = 0;
            progress?.Invoke(10, 100);
            var rows = new List<Row>();
            await Parallel.ForEachAsync(groups, options, async (group, ct) =>
            {
                var path = group.Category.Slug + "?accept=text/markdown";
                var markdown = await ReadAsync(Learn(group.Language, "en-us", path), ct, cooldown).ConfigureAwait(false);
                var members = DocumentationSource.MergeMembers(group.Category, markdown, discover: true);
                Dictionary<string, SourceMember>? chinese = null;
                if (group.Chinese is { } translated)
                {
                    // 英文分类表独有的跨分类成员也可用同一个 href 查中文说明.
                    var known = new Dictionary<string, string>(translated.Members, StringComparer.Ordinal);
                    foreach (var (slug, member) in members) known.TryAdd(slug, member.Name);
                    var local = await ReadTranslationAsync(group.Language, path, cooldown, ct).ConfigureAwait(false);
                    if (local is not null && !local.Contains("\nlocale: en-us\n", StringComparison.OrdinalIgnoreCase))
                        chinese = DocumentationSource.MergeMembers(translated with { Members = known }, local, discover: false);
                }
                lock (rows)
                {
                    rows.AddRange(members.Select(pair => new Row(group, pair.Key, pair.Value.Name, pair.Value.Description,
                        chinese?.GetValueOrDefault(pair.Key)?.Description)));
                    progress?.Invoke(10 + 10 * ++done / groups.Count, 100);
                }
            }).ConfigureAwait(false);

            // 分类成员保留全部归属, 再按路径并入站点地图发现的候选页. 已读取的分类概览不重复抓取.
            var categories = groups.ToDictionary(group => (group.Language, group.Category.Slug));
            var functions = rows.GroupBy(row => (row.Group.Language, row.Slug)).ToDictionary(group => group.Key, group => group.ToArray());
            var index = await ReadAsync(LearnDocumentationSitemap.Index, deadline.Token, cooldown, MaxSitemapBytes).ConfigureAwait(false);
            foreach (var (language, address) in LearnDocumentationSitemap.Shards(index))
            {
                var xml = await ReadAsync(address, deadline.Token, cooldown, MaxSitemapBytes).ConfigureAwait(false);
                foreach (var slug in LearnDocumentationSitemap.CandidateSlugs(xml, language))
                    if (!categories.ContainsKey((language, slug))) functions.TryAdd((language, slug), []);
            }

            var collected = new List<DocEntry>();
            done = 0;
            var lastProgress = 25;
            progress?.Invoke(lastProgress, 100);
            await Parallel.ForEachAsync(functions, options, async (function, ct) =>
            {
                var entries = await ReadEntriesAsync(function.Key, function.Value, categories, guide, cooldown, ct).ConfigureAwait(false);
                lock (collected)
                {
                    collected.AddRange(entries);
                    int percent = 25 + 74 * ++done / functions.Count;
                    if (percent > lastProgress) progress?.Invoke(percent, 100);
                    lastProgress = percent;
                }
            }).ConfigureAwait(false);

            var sorted = collected.OrderBy(entry => entry.Language, StringComparer.Ordinal)
                .ThenBy(entry => entry.Category, StringComparer.Ordinal)
                .ThenBy(entry => entry.Name, StringComparer.Ordinal).ToArray();
            token.ThrowIfCancellationRequested();
            progress?.Invoke(100, 100);
            return new(DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture), sorted, DocSnapshot.CurrentSchema,
                GuideVerified: guide is not null);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw NetworkError();
        }
        catch (Exception error) when (error is JsonException or XmlException or KeyNotFoundException or InvalidOperationException)
        {
            throw DocumentationSource.Incomplete();
        }
    }

    /// <summary>对同一规范路径只读一次双语详情, 为所有分类生成共享指纹. 仅在地图发现的 M 非函数页返回空集.</summary>
    private async Task<DocEntry[]> ReadEntriesAsync((string Language, string Slug) key, Row[] members,
        Dictionary<(string Language, string Slug), Group> categories, HashSet<string>? guide,
        DocumentationRequestCooldown cooldown, CancellationToken token)
    {
        var (language, slug) = key;
        var path = slug + "?accept=text/markdown";
        var english = await ReadAsync(Learn(language, "en-us", path), token, cooldown).ConfigureAwait(false);
        // DAX 的 DISTINCT 重载沿用目录显示名. M 的目录可能拼错, 以英文标题与调用签名一致的名称为准.
        var name = language == "dax" && members.Length > 0 ? members[0].Name : LearnDocumentationSitemap.FunctionName(english, language);
        if (name is null)
        {
            if (members.Length != 0) throw DocumentationSource.Incomplete();
            return [];
        }
        if (members.Length == 0)
        {
            var category = language == "m" ? LearnDocumentationSitemap.MCategory(name) : LearnDocumentationSitemap.DaxCategory(name);
            var other = language == "m" ? "other-functions" : "other-functions-dax";
            var group = categories.GetValueOrDefault((language, category)) ?? categories.GetValueOrDefault((language, other))
                ?? new Group(language, new(other, "Other functions", []), new(other, "其他函数", []));
            members = [new(group, slug, name, null, null)];
        }

        var chinese = await ReadTranslationAsync(language, path, cooldown, token).ConfigureAwait(false);
        var en = DocumentationDescription.Hash(DocumentationDescription.Detail(english, language, "en-us"), members.Select(row => row.DescriptionEn));
        var zh = DocumentationDescription.Hash(chinese is null ? null : DocumentationDescription.Detail(chinese, language, "zh-cn"),
            members.Select(row => row.DescriptionZh));
        var candidate = name.StartsWith("DISTINCT (", StringComparison.Ordinal) ? "distinct" : name.ToLowerInvariant().Replace('.', '-');
        var guideSlug = language == "dax" && guide?.Contains(candidate) == true ? candidate : null;
        return [.. members.Select(row => new DocEntry(language, name, slug, row.Group.Category.Slug, row.Group.Category.Title,
            row.Group.Chinese is null ? row.Group.Category.Title : DocumentationSource.ChineseTitle(row.Group.Chinese),
            "", "", guideSlug, en, zh))];
    }

    /// <summary>构造固定 Learn 来源地址; 路径来自已校验的目录单段或代码中的固定入口.</summary>
    private static string Learn(string language, string locale, string path) =>
        $"https://learn.microsoft.com/{locale}/{(language == "dax" ? "dax" : "powerquery-m")}/{path}";

    /// <summary>单独限制附加站点地图的等候时间; 未能核验时返回 null, 调用方取消及官方采集总截止仍须传播.</summary>
    private async Task<HashSet<string>?> TryGuidePathsAsync(CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            return DocumentationSource.GuidePaths(await ReadAsync(GuideSitemap, timeout.Token).ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { return null; }
        catch (Exception error) when (error is XmlException or AppException { Code: "DOCUMENTATION_INCOMPLETE" or "DOCUMENTATION_SOURCE_UNAVAILABLE" })
        {
            token.ThrowIfCancellationRequested();
            return null;
        }
    }

    /// <summary>按来源的响应上限读取目录、详情或地图. Learn 请求传入本轮共享冷却, 失败时传播来源错误.</summary>
    private async Task<string> ReadAsync(string address, CancellationToken token, DocumentationRequestCooldown? cooldown = null,
        int maxBytes = MaxResponseBytes) =>
        await ReadPageAsync(address, null, cooldown, token, maxBytes).ConfigureAwait(false) ?? throw DocumentationSource.Incomplete();

    /// <summary>仅将中文页明确的 404 或同一英文条目的重定向视为暂缺译文, 网络故障照常传播.</summary>
    private Task<string?> ReadTranslationAsync(string language, string path, DocumentationRequestCooldown cooldown, CancellationToken token) =>
        ReadPageAsync(Learn(language, "zh-cn", path), new Uri(Learn(language, "en-us", path)), cooldown, token);

    /// <summary>限量读取响应并有界重试; Learn 429 更新本轮共享冷却, 持续限流时报告明确错误.</summary>
    private async Task<string?> ReadPageAsync(string address, Uri? fallback, DocumentationRequestCooldown? cooldown, CancellationToken token,
        int maxBytes = MaxResponseBytes)
    {
        for (int attempt = 0; attempt < MaxAttempts; attempt++)
        {
            if (cooldown is not null) await cooldown.WaitAsync(token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            using var request = new HttpRequestMessage(HttpMethod.Get, address);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(25));
            var delay = TimeSpan.FromMilliseconds(400 * (attempt + 1));
            try
            {
                using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                {
                    var suggested = response.Headers.RetryAfter?.Delta ?? (response.Headers.RetryAfter?.Date - clock.GetUtcNow());
                    if (response.StatusCode == HttpStatusCode.TooManyRequests && cooldown is not null)
                    {
                        // 无有效站点提示时采用秒级指数退避和抖动. 间隔覆盖所有后续 Learn 请求.
                        var wait = suggested is { } retryAfter && retryAfter >= TimeSpan.Zero
                            ? retryAfter
                            : TimeSpan.FromSeconds(15 * Math.Pow(2, attempt)) + TimeSpan.FromMilliseconds(Random.Shared.Next(1000));
                        if (attempt == MaxAttempts - 1 || wait > CollectionTimeout) throw RateLimitedError();
                        cooldown.Extend(wait);
                        continue;
                    }
                    if (fallback is not null && (response.StatusCode == HttpStatusCode.NotFound
                        || ((int)response.StatusCode is >= 300 and < 400 && response.Headers.Location is { } redirected
                        && Uri.TryCreate(request.RequestUri, redirected, out var destination) && destination == fallback))) return null;
                    if (response.StatusCode is not (HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests)
                        && (int)response.StatusCode < 500) throw NetworkError();
                    if (suggested > delay) delay = suggested.Value;
                    if (delay > TimeSpan.FromMinutes(1)) throw NetworkError();
                    throw new HttpRequestException();
                }
                if (response.Content.Headers.ContentLength > maxBytes) throw DocumentationSource.Incomplete();
                await response.Content.LoadIntoBufferAsync(maxBytes, timeout.Token).ConfigureAwait(false);
                return await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested) { }
            catch (HttpRequestException) { }
            catch (IOException) { }
            if (attempt < MaxAttempts - 1) await Task.Delay(delay, token).ConfigureAwait(false);
        }
        throw NetworkError();
    }

    /// <summary>网络超时或失败统一转换为产品错误, 不向日志泄露远端响应或地址.</summary>
    private static AppException NetworkError() => new("DOCUMENTATION_SOURCE_UNAVAILABLE", "文档来源暂时不可用, 请稍后重试", 3);

    /// <summary>Learn 限流用固定提示, 不携带原始 URL、响应或异常.</summary>
    private static AppException RateLimitedError() => new("DOCUMENTATION_SOURCE_UNAVAILABLE", "Microsoft Learn 请求受到限流（HTTP 429），请稍后重试。", 3);
}

