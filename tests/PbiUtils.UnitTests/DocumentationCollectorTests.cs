// FilePath    : pbi-utils\tests\PbiUtils.UnitTests\DocumentationCollectorTests.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 验证官方双语目录与用途指纹、待审简介、可取消的受限网络读取和完整性拒绝.

using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Threading.Channels;
using PbiUtils.Core;
using PbiUtils.Core.Documentation;
using PbiUtils.Infrastructure.Documentation;
using Xunit;

namespace PbiUtils.UnitTests;

/// <summary>模拟外部发布结构, 核验开发维护采集入口的指纹、进度及拒绝路径.</summary>
public sealed class DocumentationCollectorTests
{
    private const string FirstLearnToc = "/en-us/dax/toc.json";
    private const string LearnIndex = "/_sitemaps/sitemapindex.xml";
    private const string FirstDaxMap = "/_sitemaps/dax_en-us_1.xml";
    private const string SecondDaxMap = "/_sitemaps/dax_en-us_2.xml";
    private const string FirstMMap = "/_sitemaps/powerquery-m_en-us_1.xml";
    private const string SecondMMap = "/_sitemaps/powerquery-m_en-us_2.xml";
    private const string IndexStart = "<sitemapindex xmlns=\"http://www.sitemaps.org/schemas/sitemap/0.9\">";
    private const string DaxIndexEntry = "<sitemap><loc>https://learn.microsoft.com" + FirstDaxMap + "</loc></sitemap>";
    private const string MIndexEntry = "<sitemap><loc>https://learn.microsoft.com" + FirstMMap + "</loc></sitemap>";
    private const string UrlSetStart = "<urlset xmlns=\"http://www.sitemaps.org/schemas/sitemap/0.9\">";
    private const string MSlug = "future-table-operation";
    private const string MEn = "/en-us/powerquery-m/" + MSlug;
    private const string MZh = "/zh-cn/powerquery-m/" + MSlug;
    private const string MTitle = "# Table.Future - PowerQuery M\n\n## Syntax\n\n```\n";
    private const string MDetail = MTitle + "Table.Future(\n    source as table\n) as table\n```\n\n## About\n\n";
    private const string IndependentSlug = "future-metadata-function-dax";
    private const string IndependentEn = "/en-us/dax/" + IndependentSlug;
    private const string IndependentZh = "/zh-cn/dax/" + IndependentSlug;
    private const string IndependentTitle = "# INFO.NEW function (DAX) - DAX\n\n";
    private const string IndependentSyntax = "\n\n## Syntax\n\n```dax\ninfo.new ( ... )\n```";

    /// <summary>忽略节点位置、保留 INFO 和多重归类; 审阅草案不携带 Learn 用途或语法正文.</summary>
    [Fact]
    public async Task CollectsReorderedReferencesMultipleTablesAndVerifiedLinks()
    {
        using var client = new HttpClient(new SourceHandler());
        var progress = new List<int>();
        var snapshot = await new DocumentationCollector(client).CollectForReviewAsync((done, total) =>
        {
            Assert.Equal(100, total);
            progress.Add(done);
        }, default);

        var sum = Assert.Single(snapshot.Entries, entry => entry.Name == "SUM");
        Assert.Equal("sum", sum.GuideSlug);
        Assert.True(snapshot.GuideVerified);
        Assert.Equal("聚合测试", sum.CategoryZh);
        Assert.Equal(DocSnapshot.CurrentSchema, snapshot.SchemaVersion);
        Assert.All(snapshot.Entries, entry =>
        {
            Assert.Empty(entry.SummaryEn);
            Assert.Empty(entry.SummaryZh);
            Assert.Matches("^[A-F0-9]{64}$", entry.SourceHashEn);
            Assert.Matches("^[A-F0-9]{64}$", entry.SourceHashZh);
        });
        var extra = Assert.Single(snapshot.Entries, entry => entry.Name == "FUTURE");
        Assert.Null(extra.GuideSlug);
        Assert.Contains(snapshot.Entries, entry => entry.Name == "INFO.COLUMNS" && entry.Slug == "info-columns-function-dax");
        Assert.Contains(snapshot.Entries, entry => entry.Name == "#table" && entry.Slug == "sharptable");
        var repeated = snapshot.Entries.Where(entry => entry.Name == "Table.PartitionValues").ToArray();
        Assert.Equal(2, repeated.Length);
        Assert.Single(repeated.Select(entry => (entry.SourceHashEn, entry.SourceHashZh)).Distinct());
        Assert.Equal(100, progress[^1]);
        Assert.Equal(progress.Order(), progress);
    }

    /// <summary>从后一分片补录独立详情, 按英文标题与语法核名, 已在目录或分类发现的页面每种语言只请求一次.</summary>
    [Fact]
    public async Task DiscoversStandaloneDaxDetailsAcrossSitemapsWithoutDuplicatingKnownPages()
    {
        using var handler = new SourceHandler();
        using var client = new HttpClient(handler);
        var snapshot = await new DocumentationCollector(client).CollectForReviewAsync(null, default);

        var added = Assert.Single(snapshot.Entries, entry => entry.Slug == IndependentSlug);
        Assert.Equal("dax", added.Language);
        Assert.Equal("INFO.NEW", added.Name);
        Assert.False(string.IsNullOrWhiteSpace(added.CategoryEn));
        Assert.False(string.IsNullOrWhiteSpace(added.CategoryZh));
        Assert.Single(snapshot.Entries, entry => entry.Name == "SUM");
        Assert.Single(snapshot.Entries, entry => entry.Name == "FUTURE");
        Assert.DoesNotContain("/en-us/dax/dax-overview", handler.Paths);
        foreach (var path in new[] { LearnIndex, FirstDaxMap, SecondDaxMap })
            Assert.Single(handler.Paths, requested => requested == path);
        foreach (var slug in new[] { "sum-function-dax", "future-function-dax", "info-columns-function-dax", IndependentSlug })
        {
            Assert.Single(handler.Paths, path => path == "/en-us/dax/" + slug);
            Assert.Single(handler.Paths, path => path == "/zh-cn/dax/" + slug);
        }
    }

    /// <summary>官方分类后续补上独立函数时只保留官方归类, 同一页面跨分片重复出现也不重复读取.</summary>
    [Fact]
    public async Task PrefersPublishedCategoryWhenAnIndependentPageIsListedLater()
    {
        const string category = "| [SUM](sum-function-dax) | total |\n| [FUTURE](future-function-dax) | more |\n"
            + "| [INFO.NEW](" + IndependentSlug + ") | published |";
        using var handler = new SourceHandler("/en-us/dax/aggregation-functions-dax", category);
        using var client = new HttpClient(handler);
        var snapshot = await new DocumentationCollector(client).CollectForReviewAsync(null, default);

        var entry = Assert.Single(snapshot.Entries, row => row.Slug == IndependentSlug);
        Assert.Equal("aggregation-functions-dax", entry.Category);
        Assert.Equal("聚合测试", entry.CategoryZh);
        Assert.Single(handler.Paths, path => path == IndependentEn);
        Assert.Single(handler.Paths, path => path == IndependentZh);
    }

    /// <summary>M 按区分大小写的调用名和规范路径补齐独立函数, 不把带点号的常量、枚举和说明页误当作函数.</summary>
    [Fact]
    public async Task DiscoversOnlyCallableMPagesAndReusesExistingMemberships()
    {
        using var handler = new SourceHandler();
        using var client = new HttpClient(handler);
        var snapshot = await new DocumentationCollector(client).CollectForReviewAsync(null, default);

        var added = Assert.Single(snapshot.Entries, entry => entry.Language == "m" && entry.Slug == MSlug);
        Assert.Equal("Table.Future", added.Name);
        Assert.Equal("table-functions", added.Category);
        Assert.Null(added.GuideSlug);
        Assert.Equal("#date", Assert.Single(snapshot.Entries, entry => entry.Slug == "sharpdate").Name);
        Assert.Equal("Value.Type", Assert.Single(snapshot.Entries, entry => entry.Slug == "value-type").Name);
        // 微软目录拼作 Table.PartionKey, 分类表和实际签名均为 Table.PartitionKey.
        Assert.Equal("Table.PartitionKey", Assert.Single(snapshot.Entries, entry => entry.Slug == "table-partitionkey").Name);
        foreach (var path in new[] { FirstMMap, SecondMMap, MEn, MZh, "/en-us/powerquery-m/table-functions" })
            Assert.Single(handler.Paths, requested => requested == path);
        Assert.Single(handler.Paths, path => path == "/en-us/powerquery-m/table-partitionvalues");
        Assert.Single(handler.Paths, path => path == "/zh-cn/powerquery-m/table-partitionvalues");
        foreach (var slug in new[] { "number-pi", "joinkind-type", "m-spec-functions" })
        {
            Assert.DoesNotContain(snapshot.Entries, entry => entry.Slug == slug);
            Assert.DoesNotContain("/zh-cn/powerquery-m/" + slug, handler.Paths);
        }
    }

    /// <summary>实际 M 分片解压后超过普通页面上限, 较大地图仍应读取完整内容, 超出地图上限则拒绝采集.</summary>
    [Theory]
    [InlineData(2, true)]
    [InlineData(8, false)]
    public async Task AppliesSeparateResponseLimitToLearnMaps(int paddingMiB, bool allowed)
    {
        var xml = UrlSetStart + new string(' ', paddingMiB * 1024 * 1024)
            + "<url><loc>https://learn.microsoft.com" + MEn + "</loc></url></urlset>";
        using var client = new HttpClient(new SourceHandler(SecondMMap, xml));
        var collection = new DocumentationCollector(client).CollectForReviewAsync(null, default);
        if (allowed)
            Assert.Contains((await collection).Entries, entry => entry.Name == "Table.Future");
        else
            Assert.Equal("DOCUMENTATION_INCOMPLETE", (await Assert.ThrowsAsync<AppException>(() => collection)).Code);
    }

    /// <summary>索引中任一语言缺少可信英文分片或编号断档时拒绝采集, 不跟随不可信地址或猜测分片.</summary>
    [Theory]
    [InlineData("")]
    [InlineData(MIndexEntry)]
    [InlineData(MIndexEntry + "<sitemap><loc>https://learn.microsoft.com/_sitemaps/dax_zh-cn_1.xml</loc></sitemap>")]
    [InlineData(MIndexEntry + "<sitemap><loc>https://example.invalid/_sitemaps/dax_en-us_1.xml</loc></sitemap>")]
    [InlineData(MIndexEntry + DaxIndexEntry + "<sitemap><loc>https://learn.microsoft.com/_sitemaps/dax_en-us_3.xml</loc></sitemap>")]
    [InlineData(DaxIndexEntry)]
    [InlineData(DaxIndexEntry + "<sitemap><loc>https://learn.microsoft.com/_sitemaps/powerquery-m_zh-cn_1.xml</loc></sitemap>")]
    [InlineData(DaxIndexEntry + "<sitemap><loc>https://example.invalid/_sitemaps/powerquery-m_en-us_1.xml</loc></sitemap>")]
    [InlineData(DaxIndexEntry + MIndexEntry + "<sitemap><loc>https://learn.microsoft.com/_sitemaps/powerquery-m_en-us_3.xml</loc></sitemap>")]
    public async Task RejectsMissingOrUnsafeMapsBeforeRequestingAnyShard(string entries)
    {
        using var handler = new SourceHandler(LearnIndex, IndexStart + entries + "</sitemapindex>");
        using var client = new HttpClient(handler);
        var error = await Assert.ThrowsAsync<AppException>(() => new DocumentationCollector(client).CollectForReviewAsync(null, default));
        Assert.Equal("DOCUMENTATION_INCOMPLETE", error.Code);
        Assert.Equal(LearnIndex, Assert.Single(handler.Paths, path => path.StartsWith("/_sitemaps/", StringComparison.Ordinal)));
    }

    /// <summary>官方站点地图缺失与附加链接暂不可用分开处理, 任何一个必需来源下线均不得交付部分结果.</summary>
    [Theory]
    [InlineData(LearnIndex)]
    [InlineData(SecondDaxMap)]
    [InlineData(IndependentEn)]
    [InlineData(SecondMMap)]
    [InlineData(MEn)]
    public async Task RejectsUnavailableDiscoverySource(string path)
    {
        using var handler = new SourceHandler(path, "404");
        using var client = new HttpClient(handler);
        var error = await Assert.ThrowsAsync<AppException>(() => new DocumentationCollector(client).CollectForReviewAsync(null, default));
        Assert.Equal("DOCUMENTATION_SOURCE_UNAVAILABLE", error.Code);
        Assert.Equal(1, handler.TargetCalls);
    }

    /// <summary>附加站点超时、限流、无效响应或下线时仍完成官方采集, 沿用最后核实的链接.</summary>
    [Theory]
    [InlineData("timeout")]
    [InlineData("404")]
    [InlineData("429")]
    [InlineData("<wrong>")]
    public async Task KeepsVerifiedGuideLinksWhenOnlyGuideSitemapFails(string failure)
    {
        using var client = new HttpClient(new SourceHandler("/wp-sitemap-posts-post-1.xml", failure));
        var current = await new DocumentationCollector(client).CollectForReviewAsync(null, default);
        Assert.False(current.GuideVerified);
        Assert.All(current.Entries, entry => Assert.Null(entry.GuideSlug));
        var sum = Assert.Single(current.Entries, entry => entry.Name == "SUM");
        var previous = current with { GuideVerified = true, Entries = [sum with { GuideSlug = "last-verified" }] };
        var preserved = DocumentationCollector.PreserveGuideLinks(current, previous);
        Assert.False(preserved.GuideVerified);
        Assert.Equal("last-verified", Assert.Single(preserved.Entries, entry => entry.Slug == sum.Slug).GuideSlug);
        Assert.All(preserved.Entries.Where(entry => entry.Slug != sum.Slug), entry => Assert.Null(entry.GuideSlug));
        var verifiedRemoval = DocumentationCollector.PreserveGuideLinks(current with { GuideVerified = true }, previous);
        Assert.All(verifiedRemoval.Entries, entry => Assert.Null(entry.GuideSlug));
    }

    /// <summary>用户在读取 SQLBI 期间取消仍中止本轮官方采集; 不将取消降级为附加链接未核验.</summary>
    [Fact]
    public async Task CancelsOfficialCollectionWhileRequestingGuide()
    {
        using var cancellation = new CancellationTokenSource();
        using var handler = new SourceHandler(cancelGuide: cancellation);
        using var client = new HttpClient(handler);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new DocumentationCollector(client).CollectForReviewAsync(null, cancellation.Token));
        Assert.Equal(5, handler.Calls);
    }

    /// <summary>分类、详情或译文的单侧变化只更新对应函数的来源指纹, 其他函数仍保持原记录.</summary>
    [Theory]
    [InlineData("/en-us/dax/sum-function-dax", "# SUM\n\nRevised operation.\n\n## Syntax", "dax", "sum-function-dax", false)]
    [InlineData("/zh-cn/dax/sum-function-dax", "# SUM\n\n修订后的用途。\n\n## 语法", "dax", "sum-function-dax", true)]
    [InlineData("/zh-cn/dax/sum-function-dax", "404", "dax", "sum-function-dax", true)]
    [InlineData(IndependentEn, IndependentTitle + "Updated operation." + IndependentSyntax, "dax", IndependentSlug, false)]
    [InlineData(IndependentZh, "404", "dax", IndependentSlug, true)]
    [InlineData(IndependentZh, "---\nlocale: en-us\n---\n" + IndependentTitle + "English purpose." + IndependentSyntax, "dax", IndependentSlug, true)]
    [InlineData("/en-us/dax/aggregation-functions-dax", "| [SUM](sum-function-dax) | revised description |\n| [FUTURE](future-function-dax) | more |", "dax", "sum-function-dax", false)]
    [InlineData("/zh-cn/powerquery-m/sharptable", "# #table - PowerQuery M\n\n## 简介\n\n更新构表规则。\n\n## 示例", "m", "sharptable", true)]
    [InlineData(MEn, MDetail + "Changed operation.", "m", MSlug, false)]
    [InlineData(MZh, "404", "m", MSlug, true)]
    public async Task ChangesOnlyTheAffectedSourceFingerprint(string path, string changed, string language, string slug, bool chinese)
    {
        using var baseline = new HttpClient(new SourceHandler());
        var current = await new DocumentationCollector(baseline).CollectForReviewAsync(null, default);
        using var client = new HttpClient(new SourceHandler(path, changed));
        var updated = await new DocumentationCollector(client).CollectForReviewAsync(null, default);
        var before = Assert.Single(current.Entries, e => e.Language == language && e.Slug == slug);
        var after = Assert.Single(updated.Entries, e => e.Language == language && e.Slug == slug);
        Assert.Equal(!chinese, after.SourceHashZh == before.SourceHashZh);
        Assert.Equal(chinese, after.SourceHashEn == before.SourceHashEn);
        Assert.Equal(current.Entries.Where(entry => (entry.Language, entry.Slug) != (language, slug)),
            updated.Entries.Where(entry => (entry.Language, entry.Slug) != (language, slug)));
    }

    /// <summary>空目录、损坏的站点地图、无法核名的详情、没有函数行的分类页和超限传输均禁止产生部分快照.</summary>
    [Theory]
    [InlineData("/en-us/powerquery-m/toc.json", "{\"items\":[]}")]
    [InlineData("/en-us/dax/aggregation-functions-dax", "# New upstream layout")]
    [InlineData("/en-us/powerquery-m/table-functions", "oversize")]
    [InlineData("/en-us/powerquery-m/sharptable", "# #table - PowerQuery M\n\n## About\n\nMissing syntax for a listed function.")]
    [InlineData("/en-us/dax/sum-function-dax", "# SUM\n\n## Syntax\n\nSUM(column)")]
    [InlineData(LearnIndex, "<sitemapindex>")]
    [InlineData(SecondDaxMap, "")]
    [InlineData(SecondDaxMap, UrlSetStart + "</urlset>")]
    [InlineData(SecondDaxMap, "<!DOCTYPE urlset>" + UrlSetStart +
        "<url><loc>https://learn.microsoft.com" + IndependentEn + "</loc></url></urlset>")]
    [InlineData(SecondDaxMap, UrlSetStart + "<url><loc>https://example.invalid" + IndependentEn + "</loc></url></urlset>")]
    [InlineData(IndependentEn, IndependentTitle + "English purpose.\n\n## Syntax\n\n```dax\nINFO.OTHER ( ... )\n```")]
    [InlineData(IndependentEn, IndependentTitle + "English purpose.\n\n## Examples\n\n```dax\nINFO.NEW ( ... )\n```")]
    [InlineData(SecondMMap, UrlSetStart + "</urlset>")]
    [InlineData(SecondMMap, "<!DOCTYPE urlset>" + UrlSetStart + "<url><loc>https://learn.microsoft.com" + MEn + "</loc></url></urlset>")]
    [InlineData(SecondMMap, UrlSetStart + "<url><loc>https://example.invalid" + MEn + "</loc></url></urlset>")]
    [InlineData(MEn, MTitle + "Table.future() as table\n```\n\n## About\n\nWrong case.")]
    [InlineData(MEn, MTitle + "```\n\n## Example\n\n```\nTable.Future()\n```")]
    [InlineData(MEn, MTitle + "not a call\n```\n\n## About\n\nNo signature.")]
    public async Task RejectsIncompleteSources(string path, string value)
    {
        using var client = new HttpClient(new SourceHandler(path, value));
        var error = await Assert.ThrowsAsync<AppException>(() => new DocumentationCollector(client).CollectForReviewAsync(null, default));
        Assert.Equal("DOCUMENTATION_INCOMPLETE", error.Code);
    }

    /// <summary>请求中取消立即传播, 不会为取消重新发起请求.</summary>
    [Fact]
    public async Task CancelsPendingRequestWithoutRetry()
    {
        using var cancellation = new CancellationTokenSource();
        using var handler = new PendingHandler(cancellation);
        using var client = new HttpClient(handler);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new DocumentationCollector(client).CollectForReviewAsync(null, cancellation.Token));
        Assert.Equal(1, handler.Calls);
    }

    /// <summary>非瞬时 HTTP 错误直接终止; URL 只允许来自预设的两个来源.</summary>
    [Fact]
    public async Task DoesNotRetryMissingSource()
    {
        using var handler = new SourceHandler(FirstLearnToc, "404");
        using var client = new HttpClient(handler);
        var failure = await Assert.ThrowsAsync<AppException>(() => new DocumentationCollector(client).CollectForReviewAsync(null, default));
        Assert.Equal("DOCUMENTATION_SOURCE_UNAVAILABLE", failure.Code);
        Assert.Equal(1, handler.Calls);
    }

    /// <summary>首个 Learn 目录在收到无 Retry-After 的 429 后冷却, 恢复时继续完整采集.</summary>
    [Fact]
    public async Task RetriesFirstLearnTocAfterRateLimitWithoutRetryAfter()
    {
        using var handler = new SourceHandler(FirstLearnToc, rateLimitedResponses: 1);
        using var client = new HttpClient(handler);
        var clock = new RetryClock();
        var progress = new List<int>();
        var reportedWaits = new List<TimeSpan>();
        var pending = new DocumentationCollector(client, clock).CollectForReviewAsync(
            (completed, _) => progress.Add(completed), default, reportedWaits.Add);

        var delay = await clock.WaitForDelayAsync();
        Assert.InRange(delay.DueTime.TotalSeconds, 15, 16);
        Assert.Equal(delay.DueTime, Assert.Single(reportedWaits));
        Assert.Equal(1, handler.Calls);
        Assert.Equal([0], progress);
        clock.Advance(delay);

        var result = await pending;
        Assert.Equal(2, handler.TargetCalls);
        Assert.NotEmpty(result.Entries);
        Assert.Equal(100, progress[^1]);
    }

    /// <summary>Learn 持续限流时只发送有限请求, 报告 HTTP 429 并拒绝返回部分结果.</summary>
    [Fact]
    public async Task ReportsPersistentLearnRateLimitAfterBoundedAttempts()
    {
        using var handler = new SourceHandler(FirstLearnToc, rateLimitedResponses: 3);
        using var client = new HttpClient(handler);
        var clock = new RetryClock();
        var pending = new DocumentationCollector(client, clock).CollectForReviewAsync(null, default);

        var first = await clock.WaitForDelayAsync();
        Assert.InRange(first.DueTime.TotalSeconds, 15, 16);
        Assert.Equal(1, handler.Calls);
        clock.Advance(first);
        var second = await clock.WaitForDelayAsync();
        Assert.InRange(second.DueTime.TotalSeconds, 30, 31);
        Assert.Equal(2, handler.Calls);
        clock.Advance(second);

        var failure = await Assert.ThrowsAsync<AppException>(() => pending);
        Assert.Equal("DOCUMENTATION_SOURCE_UNAVAILABLE", failure.Code);
        Assert.Equal("Microsoft Learn 请求受到限流（HTTP 429），请稍后重试。", failure.Message);
        Assert.Equal(3, handler.Calls);
    }

    /// <summary>Learn 给出 Retry-After 时遵守其等待时间, 支持秒数与 HTTP 日期.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HonorsLearnRetryAfter(bool absoluteDate)
    {
        var clock = new RetryClock();
        var serverDelay = TimeSpan.FromSeconds(27);
        var retryAfter = absoluteDate
            ? new RetryConditionHeaderValue(clock.GetUtcNow() + serverDelay)
            : new RetryConditionHeaderValue(serverDelay);
        using var handler = new SourceHandler(FirstLearnToc, rateLimitedResponses: 1, retryAfter: retryAfter);
        using var client = new HttpClient(handler);
        var pending = new DocumentationCollector(client, clock).CollectForReviewAsync(null, default);

        var delay = await clock.WaitForDelayAsync();
        Assert.InRange(delay.DueTime, serverDelay, serverDelay + TimeSpan.FromSeconds(1));
        Assert.Equal(1, handler.Calls);
        clock.Advance(delay);

        var result = await pending;
        Assert.Equal(2, handler.TargetCalls);
        Assert.NotEmpty(result.Entries);
    }

    /// <summary>等待 Learn 冷却时可以取消, 到期后也不会再发出请求.</summary>
    [Fact]
    public async Task CancelsDuringLearnRateLimitCooldown()
    {
        using var cancellation = new CancellationTokenSource();
        using var handler = new SourceHandler(FirstLearnToc, rateLimitedResponses: 1);
        using var client = new HttpClient(handler);
        var clock = new RetryClock();
        var pending = new DocumentationCollector(client, clock).CollectForReviewAsync(null, cancellation.Token);

        var delay = await clock.WaitForDelayAsync();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        clock.Advance(delay);
        Assert.Equal(1, handler.Calls);
    }

    /// <summary>已有等待者和新请求都遵守重叠的最长冷却, 后续较短通知不能提前放行.</summary>
    [Fact]
    public async Task KeepsQueuedRequestsWaitingThroughAnExtendedCooldown()
    {
        var clock = new RetryClock();
        var cooldown = new DocumentationRequestCooldown(clock);
        cooldown.Extend(TimeSpan.FromSeconds(5));
        var first = cooldown.WaitAsync(default);
        var initialDelay = await clock.WaitForDelayAsync();
        Assert.Equal(TimeSpan.FromSeconds(5), initialDelay.DueTime);

        cooldown.Extend(TimeSpan.FromSeconds(20));
        cooldown.Extend(TimeSpan.FromSeconds(2));
        var queued = cooldown.WaitAsync(default);
        var queuedDelay = await clock.WaitForDelayAsync();
        Assert.Equal(TimeSpan.FromSeconds(20), queuedDelay.DueTime);

        clock.Advance(initialDelay);
        var remainingDelay = await clock.WaitForDelayAsync();
        Assert.Equal(TimeSpan.FromSeconds(15), remainingDelay.DueTime);
        Assert.False(first.IsCompleted);
        Assert.False(queued.IsCompleted);

        clock.Advance(queuedDelay);
        clock.Advance(remainingDelay);
        await Task.WhenAll(first, queued).WaitAsync(TimeSpan.FromSeconds(3));
    }

    /// <summary>手动推进限流等待, 同一时间轴提供 UTC 与单调时钟, 测试不执行实际休眠.</summary>
    private sealed class RetryClock : TimeProvider
    {
        private readonly Channel<RetryTimer> timers = Channel.CreateUnbounded<RetryTimer>();
        private long elapsedTicks;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => Interlocked.Read(ref elapsedTicks);
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UnixEpoch.AddTicks(GetTimestamp());

        /// <summary>接收下一次生产代码实际安排的等待; 缺少退避时测试在有限时间内失败.</summary>
        internal Task<RetryTimer> WaitForDelayAsync() =>
            timers.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(3));

        /// <summary>推进到已安排的等待结束并触发其回调; 取消的计时器不触发.</summary>
        internal void Advance(RetryTimer timer)
        {
            Interlocked.Exchange(ref elapsedTicks, Math.Max(GetTimestamp(), timer.DueTimestamp));
            timer.Fire();
        }

        /// <summary>记录待推进的单次等待, 不启动系统计时器.</summary>
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            Assert.Equal(Timeout.InfiniteTimeSpan, period);
            var timer = new RetryTimer(callback, state, dueTime, GetTimestamp() + dueTime.Ticks);
            Assert.True(timers.Writer.TryWrite(timer));
            return timer;
        }
    }

    /// <summary>限流等待对应的单次计时器; 释放后不会触发回调.</summary>
    private sealed class RetryTimer(TimerCallback callback, object? state, TimeSpan dueTime, long dueTimestamp) : ITimer
    {
        private int completed;
        internal TimeSpan DueTime => dueTime;
        internal long DueTimestamp => dueTimestamp;

        /// <summary>触发仍有效的回调一次.</summary>
        internal void Fire()
        {
            if (Interlocked.Exchange(ref completed, 1) == 0) callback(state);
        }

        /// <summary>限流等待由单次计时器表示, 不支持复用计时器.</summary>
        public bool Change(TimeSpan dueTime, TimeSpan period) => throw new NotSupportedException();

        /// <summary>取消未触发的计时器.</summary>
        public void Dispose() => Interlocked.Exchange(ref completed, 1);

        /// <summary>同步更新计时器状态并返回完成的异步释放结果.</summary>
        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }

    /// <summary>让一个已发出的模拟请求在等待响应时观察外部取消.</summary>
    private sealed class PendingHandler(CancellationTokenSource owner) : HttpMessageHandler
    {
        internal int Calls { get; private set; }

        /// <summary>收到首次请求才触发取消, 返回关联取消令牌的任务.</summary>
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            owner.Cancel();
            return Task.FromCanceled<HttpResponseMessage>(cancellationToken);
        }
    }

    /// <summary>返回顺序不同的中英文目录、跨表分类页、Learn 分片及受限的 SQLBI 站点地图.</summary>
    private sealed class SourceHandler(string? replacementPath = null, string? replacement = null, CancellationTokenSource? cancelGuide = null,
        int rateLimitedResponses = 0, RetryConditionHeaderValue? retryAfter = null) : HttpMessageHandler
    {
        private int targetCalls;
        internal ConcurrentQueue<string> Paths { get; } = new();
        internal int Calls => Paths.Count;
        internal int TargetCalls => targetCalls;

        /// <summary>只处理预期的固定来源; 可针对一个路径模拟失败响应.</summary>
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var uri = request.RequestUri!;
            Assert.True(uri.Scheme == "https" && uri.Host is "learn.microsoft.com" or "dax.guide");
            var path = uri.AbsolutePath;
            Paths.Enqueue(path);
            if (path == replacementPath)
            {
                var targetCall = Interlocked.Increment(ref targetCalls);
                if (targetCall <= rateLimitedResponses)
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.TooManyRequests) { Headers = { RetryAfter = retryAfter } });
                if (replacement == "429")
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.TooManyRequests)
                    { Headers = { RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromMinutes(2)) } });
            }
            if (uri.Host == "dax.guide" && cancelGuide is not null)
            {
                cancelGuide.Cancel();
                return Task.FromCanceled<HttpResponseMessage>(cancellationToken);
            }
            if (path == replacementPath && replacement == "timeout") return BlockUntilCancelled(cancellationToken);
            if (path == replacementPath && replacement == "404")
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            var content = path == replacementPath && replacement is not null ? replacement : path switch
            {
                "/wp-sitemap-posts-post-1.xml" => """
                    <urlset xmlns="http://www.sitemaps.org/schemas/sitemap/0.9">
                    <url><loc>https://dax.guide/sum/</loc></url><url><loc>https://example.invalid/future/</loc></url></urlset>
                    """,
                LearnIndex => "\uFEFF" + """
                    <sitemapindex xmlns="http://www.sitemaps.org/schemas/sitemap/0.9">
                      <sitemap><loc>https://learn.microsoft.com/_sitemaps/dax_zh-cn_1.xml</loc></sitemap>
                      <sitemap><loc>https://learn.microsoft.com/_sitemaps/dax_en-us_1.xml</loc></sitemap>
                      <sitemap><loc>https://learn.microsoft.com/_sitemaps/dax_en-us_2.xml</loc></sitemap>
                      <sitemap><loc>https://learn.microsoft.com/_sitemaps/powerquery-m_zh-cn_1.xml</loc></sitemap>
                      <sitemap><loc>https://learn.microsoft.com/_sitemaps/powerquery-m_en-us_1.xml</loc></sitemap>
                      <sitemap><loc>https://learn.microsoft.com/_sitemaps/powerquery-m_en-us_2.xml</loc></sitemap>
                    </sitemapindex>
                    """,
                FirstDaxMap => """
                    <urlset xmlns="http://www.sitemaps.org/schemas/sitemap/0.9">
                      <url><loc>https://learn.microsoft.com/en-us/dax/dax-overview</loc></url>
                      <url><loc>https://learn.microsoft.com/en-us/dax/sum-function-dax</loc></url>
                      <url><loc>https://learn.microsoft.com/en-us/dax/future-function-dax</loc></url>
                      <url><loc>https://learn.microsoft.com/en-us/dax/info-columns-function-dax</loc></url>
                    </urlset>
                    """,
                SecondDaxMap => "\uFEFF" + $"""
                    <urlset xmlns="http://www.sitemaps.org/schemas/sitemap/0.9">
                      <url><loc>https://learn.microsoft.com/en-us/dax/sum-function-dax</loc></url>
                      <url><loc>https://learn.microsoft.com{IndependentEn}</loc></url>
                    </urlset>
                    """,
                FirstMMap => """
                    <urlset xmlns="http://www.sitemaps.org/schemas/sitemap/0.9">
                      <url><loc>https://learn.microsoft.com/en-us/powerquery-m/</loc></url>
                      <url><loc>https://learn.microsoft.com/en-us/powerquery-m/table-functions</loc></url>
                      <url><loc>https://learn.microsoft.com/en-us/powerquery-m/table-partitionvalues</loc></url>
                      <url><loc>https://learn.microsoft.com/en-us/powerquery-m/sharptable</loc></url>
                      <url><loc>https://learn.microsoft.com/en-us/powerquery-m/sharpdate</loc></url>
                      <url><loc>https://learn.microsoft.com/en-us/powerquery-m/number-pi</loc></url>
                      <url><loc>https://learn.microsoft.com/en-us/powerquery-m/joinkind-type</loc></url>
                      <url><loc>https://learn.microsoft.com/en-us/powerquery-m/m-spec-functions</loc></url>
                      <url><loc>https://learn.microsoft.com/en-us/powerquery-m/value-type</loc></url>
                    </urlset>
                    """,
                SecondMMap => $"""
                    <urlset xmlns="http://www.sitemaps.org/schemas/sitemap/0.9">
                      <url><loc>https://learn.microsoft.com/en-us/powerquery-m/table-partitionvalues</loc></url>
                      <url><loc>https://learn.microsoft.com{MEn}</loc></url>
                    </urlset>
                    """,
                IndependentEn => IndependentTitle + "English purpose." + IndependentSyntax,
                "/en-us/dax/aggregation-functions-dax" => "| [SUM](sum-function-dax#purpose) | unlicensed text |\n| [FUTURE](future-function-dax) | more |",
                "/zh-cn/dax/aggregation-functions-dax" => "| [SUM](sum-function-dax) | 中文说明 |\n| [FUTURE](future-function-dax) | 新函数 |",
                "/en-us/dax/info-functions-dax" => "| INFO.COLUMNS | detail without hyperlink |",
                "/zh-cn/dax/info-functions-dax" => "| 函数 | 描述 |\n| --- | --- |\n| 信息列 | 无法按译名推断的说明 |",
                "/en-us/powerquery-m/table-functions" => "| [#table](sharptable) | table |\n\n## Next\n"
                    + "| [Table.PartitionValues](table-partitionvalues) | values |\n| [Table.PartitionKey](table-partitionkey) | key |",
                "/en-us/powerquery-m/binary-functions" => "| [Table.PartitionValues](table-partitionvalues) | values |",
                "/zh-cn/powerquery-m/table-functions" => "| [#table](sharptable) | 创建表 |\n| [Table.PartitionValues](table-partitionvalues) | 读取值 |",
                "/zh-cn/powerquery-m/binary-functions" => "| [Table.PartitionValues](table-partitionvalues) | 读取值 |",
                _ when path.EndsWith("/toc.json", StringComparison.Ordinal) => Toc(path),
                _ when path.StartsWith("/en-us/dax/", StringComparison.Ordinal) => "# Function\n\nEnglish purpose.\n\n## Syntax\n\n\x60\x60\x60",
                _ when path.StartsWith("/zh-cn/dax/", StringComparison.Ordinal) => "# 函数\n\n中文功能。\n\n## 语法",
                MEn => MDetail + "English purpose.",
                "/en-us/powerquery-m/sharptable" => MFunction("#table", "columns as any, rows as any", "any"),
                "/en-us/powerquery-m/sharpdate" => MFunction("#date", "year as number, month as number, day as number", "date"),
                "/en-us/powerquery-m/table-partitionvalues" => MFunction("Table.PartitionValues", "table as table", "table"),
                "/en-us/powerquery-m/table-partitionkey" => MFunction("Table.PartitionKey", "table as table", "nullable list"),
                "/en-us/powerquery-m/value-type" => MFunction("Value.Type", "value as any", "type"),
                "/en-us/powerquery-m/number-pi" => "# Number.PI - PowerQuery M\n\n## About\n\nA constant.",
                "/en-us/powerquery-m/joinkind-type" => "# JoinKind.Type - PowerQuery M\n\n## About\n\nAn enumeration.\n\n## Allowed values",
                "/en-us/powerquery-m/m-spec-functions" => "# Functions - PowerQuery M\n\n## Example\n\n```\nDemo(42)\n```",
                _ when path.StartsWith("/zh-cn/powerquery-m/", StringComparison.Ordinal) => "# 函数\n\n## 简介\n\n中文功能。\n\n## 示例",
                _ => throw new InvalidOperationException(path)
            };
            if (content == "oversize") content = new string('a', 2 * 1024 * 1024 + 1);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(content) });
        }

        /// <summary>根据 M 名称、形参和返回类型构造英文详情, 保留 # 前缀、点号和大小写.</summary>
        private static string MFunction(string name, string parameters, string result) =>
            $"# {name} - PowerQuery M\n\n## Syntax\n\n```\n{name}({parameters}) as {result}\n```\n\n## About\n\nEnglish purpose.";

        /// <summary>模拟服务器无响应, 仅在产品传入的取消令牌触发后结束请求.</summary>
        private static async Task<HttpResponseMessage> BlockUntilCancelled(CancellationToken token)
        {
            await Task.Delay(Timeout.Infinite, token);
            throw new InvalidOperationException("无限等待须由取消结束");
        }

        /// <summary>把概览放在成员后面, 中文类别反向排列, 并在函数根之前插入无关节点.</summary>
        private static string Toc(string path)
        {
            bool dax = path.Contains("/dax/", StringComparison.Ordinal);
            bool english = path.StartsWith("/en-us/", StringComparison.Ordinal);
            object Leaf(string href, string title) => new { href, toc_title = title };
            object Group(string title, string category, string name, string slug) =>
                new { toc_title = title, children = new[] { Leaf(slug, name), Leaf(category, "Overview") } };
            object[] groups = dax
                ? [Group(english ? "Aggregation" : "聚合测试", "aggregation-functions-dax", "SUM", "sum-function-dax"),
                    Group("Info", "info-functions-dax", "INFO.COLUMNS", "info-columns-function-dax")]
                : [Group("Table", "table-functions", "Table.PartionKey", "table-partitionkey"),
                    Group("Binary", "binary-functions", "Table.PartitionValues", "table-partitionvalues")];
            if (!english) Array.Reverse(groups);
            var reference = Leaf(dax ? "dax-function-reference" : "power-query-m-function-reference", "Overview");
            return JsonSerializer.Serialize(new { items = new object[] { Leaf("intro", "Wrong root"), new { children = groups.Append(reference) } } });
        }
    }
}

