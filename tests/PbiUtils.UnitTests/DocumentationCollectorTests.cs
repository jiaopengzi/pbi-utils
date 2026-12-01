// FilePath    : pbi-utils\tests\PbiUtils.UnitTests\DocumentationCollectorTests.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 验证官方双语目录与用途指纹、待审简介、可取消的受限网络读取和完整性拒绝.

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

    /// <summary>附加站点超时、限流、无效响应或下线时仍完成官方采集, 沿用最后核实的链接.</summary>
    [Theory]
    [InlineData("timeout")]
    [InlineData("404")]
    [InlineData("429")]
    [InlineData("<wrong>")]
    public async Task KeepsVerifiedGuideLinksWhenOnlySitemapFails(string failure)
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
    [InlineData("/en-us/dax/aggregation-functions-dax", "| [SUM](sum-function-dax) | revised description |\n| [FUTURE](future-function-dax) | more |", "dax", "sum-function-dax", false)]
    [InlineData("/zh-cn/powerquery-m/sharptable", "# M\n\n## 简介\n\n更新构表规则。\n\n## 示例", "m", "sharptable", true)]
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

    /// <summary>空目录、没有函数行的分类页和超限传输均禁止产生部分快照.</summary>
    [Theory]
    [InlineData("/en-us/powerquery-m/toc.json", "{\"items\":[]}")]
    [InlineData("/en-us/dax/aggregation-functions-dax", "# New upstream layout")]
    [InlineData("/en-us/powerquery-m/table-functions", "oversize")]
    [InlineData("/en-us/dax/sum-function-dax", "# SUM\n\n## Syntax\n\nSUM(column)")]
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

    /// <summary>返回顺序不同的中英文目录、跨表分类页及受限的 SQLBI 站点地图.</summary>
    private sealed class SourceHandler(string? replacementPath = null, string? replacement = null, CancellationTokenSource? cancelGuide = null,
        int rateLimitedResponses = 0, RetryConditionHeaderValue? retryAfter = null) : HttpMessageHandler
    {
        private int calls;
        private int targetCalls;
        internal int Calls => calls;
        internal int TargetCalls => targetCalls;

        /// <summary>只处理预期的固定来源; 可针对一个路径模拟失败响应.</summary>
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Interlocked.Increment(ref calls);
            var uri = request.RequestUri!;
            Assert.True(uri.Scheme == "https" && uri.Host is "learn.microsoft.com" or "dax.guide");
            var path = uri.AbsolutePath;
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
                "/en-us/dax/aggregation-functions-dax" => "| [SUM](sum-function-dax#purpose) | unlicensed text |\n| [FUTURE](future-function-dax) | more |",
                "/zh-cn/dax/aggregation-functions-dax" => "| [SUM](sum-function-dax) | 中文说明 |\n| [FUTURE](future-function-dax) | 新函数 |",
                "/en-us/dax/info-functions-dax" => "| INFO.COLUMNS | detail without hyperlink |",
                "/zh-cn/dax/info-functions-dax" => "| 函数 | 描述 |\n| --- | --- |\n| 信息列 | 无法按译名推断的说明 |",
                "/en-us/powerquery-m/table-functions" => "| [#table](sharptable) | table |\n\n## Next\n| [Table.PartitionValues](table-partitionvalues) | values |",
                "/en-us/powerquery-m/binary-functions" => "| [Table.PartitionValues](table-partitionvalues) | values |",
                "/zh-cn/powerquery-m/table-functions" => "| [#table](sharptable) | 创建表 |\n| [Table.PartitionValues](table-partitionvalues) | 读取值 |",
                "/zh-cn/powerquery-m/binary-functions" => "| [Table.PartitionValues](table-partitionvalues) | 读取值 |",
                _ when path.EndsWith("/toc.json", StringComparison.Ordinal) => Toc(path),
                _ when path.StartsWith("/en-us/dax/", StringComparison.Ordinal) => "# Function\n\nEnglish purpose.\n\n## Syntax\n\n\x60\x60\x60",
                _ when path.StartsWith("/zh-cn/dax/", StringComparison.Ordinal) => "# 函数\n\n中文功能。\n\n## 语法",
                _ when path.StartsWith("/en-us/powerquery-m/", StringComparison.Ordinal) => "# M\n\n## Syntax\n\nM()\n\n## About\n\nEnglish purpose.\n\n## Example",
                _ when path.StartsWith("/zh-cn/powerquery-m/", StringComparison.Ordinal) => "# M\n\n## 语法\n\nM()\n\n## 简介\n\n中文功能。\n\n## 示例",
                _ => throw new InvalidOperationException(path)
            };
            if (content == "oversize") content = new string('a', 2 * 1024 * 1024 + 1);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(content) });
        }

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
                : [Group("Table", "table-functions", "#table", "sharptable"),
                    Group("Binary", "binary-functions", "Table.PartitionValues", "table-partitionvalues")];
            if (!english) Array.Reverse(groups);
            var reference = Leaf(dax ? "dax-function-reference" : "power-query-m-function-reference", "Overview");
            return JsonSerializer.Serialize(new { items = new object[] { Leaf("intro", "Wrong root"), new { children = groups.Append(reference) } } });
        }
    }
}

