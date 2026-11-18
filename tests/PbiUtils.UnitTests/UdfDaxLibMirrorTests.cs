// FilePath    : pbi-utils\tests\PbiUtils.UnitTests\UdfDaxLibMirrorTests.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 验证内置 DAXLib 的镜像回退、真实追溯、缓存及取消边界.

using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using PbiUtils.Application.Logging;
using PbiUtils.Application.Udf;
using PbiUtils.Core;
using PbiUtils.Infrastructure.Logging;
using PbiUtils.Infrastructure.Udf.Catalog;
using PbiUtils.Infrastructure.Udf.Sources;
using Xunit;

namespace PbiUtils.UnitTests;

/// <summary>通过受控 HTTP 传输更新独占临时目录, 不请求真实来源或修改用户数据.</summary>
public sealed class UdfDaxLibMirrorTests : IDisposable
{
    private const string MirrorUrl = "https://gitee.com/jiaopengzi/daxlib-mirror";
    private readonly string root = Path.Combine(Path.GetTempPath(), "pbi-udf-mirror-" + Guid.NewGuid().ToString("N"));

    /// <summary>全新配置直接获取 Gitee, GitHub 即使可用也不应收到请求.</summary>
    [Fact]
    public async Task DefaultRefreshOnlyRequestsGitee()
    {
        var github = GitHubUdfFixture.Catalog();
        var mirror = new GitSmartUdfFixture();
        var requests = new List<string>();
        using var router = Router(request =>
        {
            var host = request.RequestUri!.Host;
            requests.Add(host);
            return host == "gitee.com" ? mirror.Respond(request) : github.Respond(request);
        });

        var progress = new CatalogProgress();
        var status = await router.DefaultProvider.RefreshAsync(progress, default);

        Assert.True(status.UsedMirror);
        Assert.False(status.FellBackToMirror);
        Assert.Equal(4, requests.Count);
        Assert.All(requests, host => Assert.Equal("gitee.com", host));
        Assert.Contains(progress.Updates, value => value.Stage == "git.gitee");
        Assert.DoesNotContain(progress.Updates, value => value.Stage == "git.mirror");
    }

    /// <summary>GitHub 不可用时仅提交一次完整镜像目录, 重开后按内置来源离线读取并保留实际仓库追溯.</summary>
    [Fact]
    public async Task GitHubUnavailablePublishesMirrorInBuiltinCatalog()
    {
        var mirror = new GitSmartUdfFixture();
        var requests = new List<Uri>();
        using var router = Router(request =>
        {
            var uri = request.RequestUri!;
            requests.Add(uri);
            return uri.Host == "gitee.com" ? mirror.Respond(request) : new(HttpStatusCode.ServiceUnavailable);
        });

        await router.Sources.SaveDaxLibPreferGitHubAsync(true, default);
        var commits = 0;
        var status = await router.DefaultProvider.RefreshAsync(null, default, () => commits++);

        Assert.True(status.Initialized);
        Assert.True(status.UsedMirror);
        Assert.True(status.FellBackToMirror);
        Assert.Equal(1, commits);
        Assert.Equal("api.github.com", requests[0].Host);
        Assert.All(requests.Skip(1), uri => Assert.StartsWith(MirrorUrl + "/", uri.AbsoluteUri, StringComparison.Ordinal));
        Assert.Equal(4, mirror.Requests.Count);
        using var snapshot = new UdfCatalogSnapshotStore(root, UdfSourceDefaults.Official).Read()!;
        Assert.Equal(new UdfRepositoryRevision(MirrorUrl, "main", mirror.Commit), snapshot.Repository);

        using var reopened = Router(_ => throw new InvalidOperationException("Unexpected network"));
        var provider = Assert.IsType<IUdfCatalogProvider>(await reopened.GetProviderAsync("daxlib", null, default), exactMatch: false);
        Assert.Equal(status with { FellBackToMirror = false }, await provider.GetStatusAsync(default));
        var package = await provider.GetAsync("Example.One", "1.0.0", default);
        Assert.True(package.FromCache);
        Assert.Equal("Example.Helper", Assert.Single(package.Functions).Name);
    }

    /// <summary>在真实滚动日志中核验回退诊断、请求关联与敏感字段过滤.</summary>
    /// <param name="level">本次独立日志运行时的最低级别.</param>
    [Theory]
    [InlineData("Information")]
    [InlineData("Debug")]
    public async Task RefreshWritesSafeCorrelatedDebugDiagnostics(string level)
    {
        const string privateUrl = "https://private.example.test/repository?secret=token";
        const string privatePayload = "PRIVATE_UDF_RESPONSE";
        var mirror = new GitSmartUdfFixture();
        using (var runtime = new LoggingRuntime(root, "test"))
        {
            runtime.Save(level, default);
            using var router = Router(request => request.RequestUri!.Host == "gitee.com"
                ? mirror.Respond(request)
                : new(HttpStatusCode.ServiceUnavailable)
                {
                    Headers = { Location = new Uri(privateUrl) },
                    Content = new StringContent(privatePayload)
                }, runtime.Factory.CreateLogger<UdfSourceProvider>());
            await router.Sources.SaveDaxLibPreferGitHubAsync(true, default);
            using var request = BusinessLog.Begin(runtime.Factory.CreateLogger("UdfRequestTest"), "Test.UdfRequest", root: true);
            var status = await router.DefaultProvider.RefreshAsync(null, default);
            Assert.True(status.FellBackToMirror);
            request.Complete();
        }

        var records = ReadLoggedEvents();
        var content = string.Join('\n', records.Select(item => item.GetRawText()));
        Assert.DoesNotContain(new Uri(privateUrl).Host, content, StringComparison.Ordinal);
        Assert.DoesNotContain(privatePayload, content, StringComparison.Ordinal);
        Assert.DoesNotContain(MirrorUrl, content, StringComparison.Ordinal);
        var diagnostics = records.Where(item => EventName(item).StartsWith("Udf", StringComparison.Ordinal)).ToArray();
        if (level == "Information")
        {
            Assert.Empty(diagnostics);
            return;
        }

        var requestEvent = Assert.Single(records, item => EventName(item) == "BusinessStarted"
            && item.GetProperty("Operation").GetString() == "Test.UdfRequest");
        var policy = Assert.Single(diagnostics, item => EventName(item) == "UdfRefreshPolicy");
        Assert.Equal("GitHubFirst", policy.GetProperty("Policy").GetString());
        Assert.NotEqual(requestEvent.GetProperty("OperationId").GetString(), policy.GetProperty("OperationId").GetString());
        Assert.Collection(diagnostics.Where(item => EventName(item) == "UdfRepositoryAttempt"),
            attempt => Assert.Equal("DaxLibGitHub", attempt.GetProperty("Repository").GetString()),
            attempt => Assert.Equal("DaxLibGitee", attempt.GetProperty("Repository").GetString()));
        var fallback = Assert.Single(diagnostics, item => EventName(item) == "UdfRepositoryFallback");
        Assert.Equal("UDF_GIT_HTTP_FAILED", fallback.GetProperty("ErrorCode").GetString());
        Assert.Contains(diagnostics, item => EventName(item) == "UdfHttpHeaders"
            && item.GetProperty("Stage").GetString() == "GitHubMetadata" && item.GetProperty("StatusCode").GetInt32() == 503);
        Assert.Contains(diagnostics, item => EventName(item) == "UdfHttpFinished" && item.GetProperty("ReceivedBytes").GetInt64() > 0
            && !string.IsNullOrWhiteSpace(item.GetProperty("Outcome").GetString()));
        Assert.Contains(diagnostics, item => EventName(item) == "UdfCatalogStage" && item.GetProperty("Stage").GetString() == "PublishingCache");
        Assert.All(diagnostics, item =>
        {
            Assert.Equal("Debug", item.GetProperty("@l").GetString());
            Assert.Equal(requestEvent.GetProperty("RequestId").GetString(), item.GetProperty("RequestId").GetString());
            Assert.Equal(requestEvent.GetProperty("OperationId").GetString(), item.GetProperty("ParentOperationId").GetString());
            Assert.Equal(policy.GetProperty("OperationId").GetString(), item.GetProperty("OperationId").GetString());
        });
    }

    /// <summary>GitHub 归档已经开始传输却停止给出数据时, 应先结束该请求并从镜像完整发布.</summary>
    [Fact]
    public async Task StalledGitHubArchiveUsesMirrorBeforeCallerDeadline()
    {
        var github = GitHubUdfFixture.Catalog();
        var mirror = new GitSmartUdfFixture();
        using var archive = new StalledArchive();
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(35));
        using (var runtime = new LoggingRuntime(root, "test"))
        {
            runtime.Save("Debug", default);
            using var router = Router(request => request.RequestUri!.Host switch
            {
                "codeload.github.com" => PartialZip(archive),
                "gitee.com" => mirror.Respond(request),
                _ => github.Respond(request)
            }, runtime.Factory.CreateLogger<UdfSourceProvider>());
            var progress = new CatalogProgress();
            var commits = 0;
            await router.Sources.SaveDaxLibPreferGitHubAsync(true, default);

            var status = await router.DefaultProvider.RefreshAsync(progress, cancellation.Token, () => commits++);

            Assert.True(archive.WaitedForMore);
            Assert.True(status.UsedMirror);
            Assert.True(status.FellBackToMirror);
            Assert.Equal(1, commits);
            Assert.Equal(4, mirror.Requests.Count);
            var downloaded = progress.Updates.FindIndex(value => value.Stage == "git.archive" && value.Completed > 0 && value.Completed < value.Total);
            Assert.True(downloaded >= 0);
            Assert.True(progress.Updates.FindIndex(value => value.Stage == "git.mirror") > downloaded);
        }

        var records = ReadLoggedEvents();
        var idle = Assert.Single(records, item => EventName(item) == "UdfArchiveIdleTimeout");
        Assert.Equal(2L, idle.GetProperty("ReceivedBytes").GetInt64());
        Assert.Equal(15000, idle.GetProperty("TimeoutMs").GetInt32());
        Assert.Equal("Debug", idle.GetProperty("@l").GetString());
        var finished = Assert.Single(records, item => EventName(item) == "UdfHttpFinished" && item.GetProperty("Stage").GetString() == "GitHubArchive");
        Assert.Equal("Interrupted", finished.GetProperty("Outcome").GetString());
        Assert.Equal(2L, finished.GetProperty("ReceivedBytes").GetInt64());
        var fallback = Assert.Single(records, item => EventName(item) == "UdfRepositoryFallback");
        Assert.Equal("UDF_GIT_TIMEOUT", fallback.GetProperty("ErrorCode").GetString());
    }

    /// <summary>GitHub 偏好重开仍有效; GitHub 正常时直接发布, 改回 Gitee 后只访问镜像.</summary>
    [Fact]
    public async Task SavedPreferenceChoosesGitHubThenReturnsToGiteeOnly()
    {
        var mirror = new GitSmartUdfFixture();
        using (var router = Router(request => request.RequestUri!.Host == "gitee.com"
            ? mirror.Respond(request) : new(HttpStatusCode.ServiceUnavailable)))
        {
            Assert.False(await router.Sources.GetDaxLibPreferGitHubAsync(default));
            Assert.True((await router.DefaultProvider.RefreshAsync(null, default)).UsedMirror);
            Assert.True(await router.Sources.SaveDaxLibPreferGitHubAsync(true, default));
        }

        var fixture = GitHubUdfFixture.Catalog();
        using var reopened = Router(request =>
        {
            Assert.NotEqual("gitee.com", request.RequestUri!.Host);
            return fixture.Respond(request);
        });
        Assert.True(await reopened.Sources.GetDaxLibPreferGitHubAsync(default));
        var before = await reopened.DefaultProvider.GetStatusAsync(default);
        Assert.True(before.UsedMirror);

        var refreshed = await reopened.DefaultProvider.RefreshAsync(null, default);
        Assert.False(refreshed.UsedMirror);
        Assert.False(refreshed.FellBackToMirror);
        using (var snapshot = new UdfCatalogSnapshotStore(root, UdfSourceDefaults.Official).Read()!)
            Assert.Equal(new UdfRepositoryRevision(UdfSourceDefaults.Official.BaseUrl!, null, fixture.Commit), snapshot.Repository);
        Assert.False(await reopened.Sources.SaveDaxLibPreferGitHubAsync(false, default));

        using var selectedGitee = Router(request =>
        {
            Assert.Equal("gitee.com", request.RequestUri!.Host);
            return new(HttpStatusCode.ServiceUnavailable);
        });
        Assert.False(await selectedGitee.Sources.GetDaxLibPreferGitHubAsync(default));
        var error = await Assert.ThrowsAsync<AppException>(() => selectedGitee.DefaultProvider.RefreshAsync(null, default));
        Assert.Equal("UDF_GIT_HTTP_FAILED", error.Code);
        Assert.Equal(refreshed, await selectedGitee.DefaultProvider.GetStatusAsync(default));
    }

    /// <summary>两个仓库均不可用时报告失败, 保持旧指针和整个缓存, 不进入发布回调.</summary>
    [Fact]
    public async Task BothRepositoriesUnavailablePreservesPublishedCatalog()
    {
        var fixture = GitHubUdfFixture.Catalog();
        var failedHosts = new List<string>();
        var unavailable = false;
        using var router = Router(request =>
        {
            if (!unavailable) return fixture.Respond(request);
            failedHosts.Add(request.RequestUri!.Host);
            return new(HttpStatusCode.ServiceUnavailable);
        });
        await router.Sources.SaveDaxLibPreferGitHubAsync(true, default);
        var before = await router.DefaultProvider.RefreshAsync(null, default);
        var pointer = Assert.Single(Directory.GetFiles(root, "current.json", SearchOption.AllDirectories));
        var original = File.ReadAllBytes(pointer);
        unavailable = true;
        var commits = 0;

        await Assert.ThrowsAsync<AppException>(() => router.DefaultProvider.RefreshAsync(null, default, () => commits++));

        Assert.Collection(failedHosts, host => Assert.Equal("api.github.com", host), host => Assert.Equal("gitee.com", host));
        Assert.Equal(0, commits);
        Assert.Equal(original, File.ReadAllBytes(pointer));
        Assert.Equal(before, await router.DefaultProvider.GetStatusAsync(default));
    }

    /// <summary>调用方在等候后续 GitHub ZIP 字节时取消, 本次更新停止且不启动镜像.</summary>
    [Fact]
    public async Task CancellationDuringGitHubDownloadNeverStartsMirror()
    {
        using var cancellation = new CancellationTokenSource();
        var github = GitHubUdfFixture.Catalog();
        using var archive = new StalledArchive(cancellation.Cancel);
        using var router = Router(request =>
        {
            Assert.NotEqual("gitee.com", request.RequestUri!.Host);
            return request.RequestUri.Host == "codeload.github.com" ? PartialZip(archive) : github.Respond(request);
        });

        await router.Sources.SaveDaxLibPreferGitHubAsync(true, default);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => router.DefaultProvider.RefreshAsync(null, cancellation.Token));
        Assert.True(archive.WaitedForMore);
        Assert.False((await router.DefaultProvider.GetStatusAsync(default)).Initialized);
    }

    /// <summary>同为 GitHub 的第三方登记不采用 DAXLib 镜像, 自定义失败继续返回其原始错误.</summary>
    [Fact]
    public async Task CustomGitHubSourceNeverUsesDaxLibMirror()
    {
        using var router = Router(request =>
        {
            Assert.Equal("api.github.com", request.RequestUri!.Host);
            Assert.Equal("/repos/example/functions", request.RequestUri!.AbsolutePath);
            return new(HttpStatusCode.ServiceUnavailable);
        });
        var source = await router.Sources.SaveAsync("Team", "https://github.com/example/functions", null, null, default);
        var provider = Assert.IsType<IUdfCatalogProvider>(await router.GetProviderAsync(source.Id, source.Baseline, default), exactMatch: false);
        var error = await Assert.ThrowsAsync<AppException>(() => provider.RefreshAsync(null, default));
        Assert.Equal("UDF_GIT_HTTP_FAILED", error.Code);
    }

    /// <summary>仅替代网络响应, 保留正式刷新、Git 解析及存储路径.</summary>
    private UdfSourceProvider Router(Func<HttpRequestMessage, HttpResponseMessage> respond, ILogger? logger = null) =>
        new(root, _ => new HttpClient(new Handler(respond)), logger: logger);

    /// <summary>读取本次隔离运行时生成的真实滚动日志, 调用方先关闭文件写入.</summary>
    private JsonElement[] ReadLoggedEvents() => [.. Directory.EnumerateFiles(Path.Combine(root, "logs"), "*.clef")
        .SelectMany(File.ReadAllLines).Select(line => JsonSerializer.Deserialize<JsonElement>(line))];

    /// <summary>从结构化事件标识取固定事件名, 无事件标识的其他记录不参与筛选.</summary>
    private static string EventName(JsonElement item) => item.TryGetProperty("EventId", out var id) && id.TryGetProperty("Name", out var name)
        ? name.GetString() ?? "" : "";

    /// <summary>清理当前用例自己创建的目录.</summary>
    public void Dispose()
    {
        if (Directory.Exists(root)) Directory.Delete(root, true);
    }

    /// <summary>返回声明比实际首块更长的 ZIP 响应, 用相同响应复现停传与人工取消.</summary>
    private static HttpResponseMessage PartialZip(StalledArchive archive) => new(HttpStatusCode.OK)
    {
        Content = new StreamContent(archive) { Headers = { ContentType = new("application/zip"), ContentLength = 4 } }
    };

    /// <summary>先给出部分 ZIP 签名数据, 再等待真实读取令牌取消; 等待回调可发出调用方取消.</summary>
    private sealed class StalledArchive(Action? onWait = null) : MemoryStream([0x50, 0x4B])
    {
        public bool WaitedForMore { get; private set; }

        /// <summary>首块读完后保持响应未结束, 直到传输或调用方截止.</summary>
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var count = await base.ReadAsync(buffer, cancellationToken);
            if (count > 0) return count;
            WaitedForMore = true;
            onWait?.Invoke();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return 0;
        }
    }

    /// <summary>同步收集真实更新阶段, 按报告顺序验证下载与回退.</summary>
    private sealed class CatalogProgress : IProgress<UdfCatalogProgress>
    {
        public List<UdfCatalogProgress> Updates { get; } = [];

        /// <summary>记录当前请求的阶段及已完成量.</summary>
        public void Report(UdfCatalogProgress value) => Updates.Add(value);
    }

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        /// <summary>请求进入夹具前检查调用方取消, 无真实网络连接.</summary>
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(respond(request));
        }
    }
}
