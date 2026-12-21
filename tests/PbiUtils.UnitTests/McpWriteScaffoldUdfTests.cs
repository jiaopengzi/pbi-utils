// FilePath    : pbi-utils\tests\PbiUtils.UnitTests\McpWriteScaffoldUdfTests.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 经真实 MCP 与精确确认核验 UDF 来源、本地函数和目录刷新的持久化结果, 网络仅替换 HTTP 字节.

using PbiUtils.Infrastructure.Udf.Sources;
using System.Text.Json;
using PbiUtils.Application.Udf;
using PbiUtils.Core;
using PbiUtils.Infrastructure.Udf;
using Xunit;
using static PbiUtils.UnitTests.McpWriteScaffoldFixture;

namespace PbiUtils.UnitTests;

/// <summary>真实存储与正式 Git 解析/发布运行在隔离用户目录, 不读取用户库或连接模型.</summary>
public sealed class McpWriteScaffoldUdfTests
{
    /// <summary>保存 DAXLib 下载策略不联网, 提交后通过独立存储与来源列表核验, 不修改来源身份和用户登记.</summary>
    [Fact]
    public async Task DaxLibPolicyPersistsWithoutChangingSourceIdentity()
    {
        await using var fixture = new McpWriteScaffoldFixture(_ => throw new InvalidOperationException("Saving policy must not create an HTTP client"));
        var registered = await fixture.Sources.Sources.SaveAsync("Keep", "https://github.com/example/keep", null, null, default);
        var before = Json(await fixture.Session.InvokeMcpAsync("udf.sources", Json(new { }), default) ?? throw new InvalidOperationException());
        Assert.False(before.GetProperty("preferGitHub").GetBoolean());
        foreach (var invalid in new[] { Json(new { }), Json(new { preferGitHub = "true" }), Json(new { preferGitHub = true, baseUrl = "https://example.com/other" }) })
        {
            var error = await Assert.ThrowsAsync<AppException>(() => fixture.Session.InvokeMcpAsync("udf.daxlibPolicySave", invalid, default));
            Assert.Equal("VALIDATION_ERROR", error.Code);
        }
        var enabled = await fixture.WriteAsync("udf.daxlibPolicySave", new { preferGitHub = true }, commitStarted: true);
        Assert.True(enabled.GetProperty("preferGitHub").GetBoolean());
        Assert.True(await new UdfSourceStore(fixture.UserRoot).GetDaxLibPreferGitHubAsync(default));
        var after = Json(await fixture.Session.InvokeMcpAsync("udf.sources", Json(new { }), default) ?? throw new InvalidOperationException());
        Assert.True(after.GetProperty("preferGitHub").GetBoolean());
        Assert.Equal(before.GetProperty("items").GetRawText(), after.GetProperty("items").GetRawText());
        var disabled = await fixture.WriteAsync("udf.daxlibPolicySave", new { preferGitHub = false }, commitStarted: true);
        Assert.False(disabled.GetProperty("preferGitHub").GetBoolean());
        Assert.Equal(registered, await new UdfSourceStore(fixture.UserRoot).GetAsync(registered.Id, default));
    }

    /// <summary>来源新增、精确基线更新和删除都通过 MCP, 独立读取证明内容与同级来源保护.</summary>
    [Fact]
    public async Task SourceSaveUpdatesExactBaselineAndDeletePreservesOtherSources()
    {
        await using var fixture = new McpWriteScaffoldFixture();
        var unrelated = await fixture.Sources.Sources.SaveAsync("Keep", "https://github.com/example/keep", null, null, default);
        var originalSources = await File.ReadAllBytesAsync(Path.Combine(fixture.UserRoot, "udf", "sources.json"));
        var source = (await fixture.WriteAsync("udf.sourceSave", new { name = "MCP Source", baseUrl = "https://github.com/example/functions", protocol = "git", gitRef = "main" },
            _ => Assert.Equal(originalSources, File.ReadAllBytes(Path.Combine(fixture.UserRoot, "udf", "sources.json"))), true)).Deserialize<UdfSourceEntry>(JsonSerializerOptions.Web)!;
        Assert.StartsWith("source:", source.Id, StringComparison.Ordinal);
        Assert.Equal("MCP Source", (await new UdfSourceStore(fixture.UserRoot).GetAsync(source.Id, default)).Name);
        var updated = (await fixture.WriteAsync("udf.sourceSave", new
        {
            id = source.Id,
            baseline = source.Baseline,
            name = "MCP Renamed",
            baseUrl = source.BaseUrl,
            protocol = "git",
            gitRef = "release"
        }, commitStarted: true)).Deserialize<UdfSourceEntry>(JsonSerializerOptions.Web)!;
        Assert.Equal(source.Id, updated.Id);
        Assert.NotEqual(source.Baseline, updated.Baseline);
        var reread = await new UdfSourceStore(fixture.UserRoot).GetAsync(updated.Id, default);
        Assert.Equal(updated, reread);
        Assert.Equal("release", reread.GitRef);
        var deleted = await fixture.WriteAsync("udf.sourceDelete", new { id = updated.Id, baseline = updated.Baseline, confirm = true }, commitStarted: true);
        Assert.True(deleted.GetProperty("deleted").GetBoolean());
        var remaining = await new UdfSourceStore(fixture.UserRoot).ListAsync(default);
        Assert.DoesNotContain(remaining, item => item.Id == updated.Id);
        Assert.Equal(unrelated, Assert.Single(remaining, item => item.Id == unrelated.Id));
        Assert.Contains(remaining, item => item.Id == "daxlib");
        Assert.Contains(remaining, item => item.Id == "local");
    }

    /// <summary>本地函数新增、更新及删除均落真实 JSON, 更新保留 ID, 删除不影响另一个函数.</summary>
    [Fact]
    public async Task LocalSaveUpdatesDefinitionAndDeleteRemovesOnlyExactEntry()
    {
        await using var fixture = new McpWriteScaffoldFixture();
        var retained = await fixture.Local.CreateAsync(new(1, "Local.Keep", "1.0.0", "function 'Local.Keep' =\n\t\t() => 9", "保留", []), default);
        LocalUdfDefinition definition = new(1, "Local.McpValue", "1.0.0", "function 'Local.McpValue' =\n\t\t() => 1", "MCP 实际写入", []);
        var saved = (await fixture.WriteAsync("udf.localSave", new { definition }, commitStarted: true)).Deserialize<LocalUdfEntry>(JsonSerializerOptions.Web)!;
        var path = Path.Combine(fixture.UserRoot, "udf", "local-packages", saved.Id + ".json");
        Assert.True(File.Exists(path));
        Assert.Equal(definition.Tmdl, (await new LocalUdfStore(fixture.UserRoot).GetAsync(saved.Id, default)).Definition.Tmdl);
        var updated = (await fixture.WriteAsync("udf.localSave", new
        {
            id = saved.Id,
            baseline = saved.Baseline,
            definition = definition with { Tmdl = "function 'Local.McpValue' =\n\t\t() => 2", Description = "MCP 更新" }
        }, commitStarted: true)).Deserialize<LocalUdfEntry>(JsonSerializerOptions.Web)!;
        Assert.Equal(saved.Id, updated.Id);
        Assert.NotEqual(saved.Baseline, updated.Baseline);
        var reread = await new LocalUdfStore(fixture.UserRoot).GetAsync(updated.Id, default);
        Assert.Equal(updated.Baseline, reread.Baseline);
        Assert.Equal(updated.Definition.Tmdl, reread.Definition.Tmdl);
        Assert.Equal("() => 2", reread.Function!.Expression);
        var mcpRead = Json(await fixture.Session.InvokeMcpAsync("udf.localGet", Json(new { id = updated.Id }), default) ?? throw new InvalidOperationException());
        Assert.Equal(updated.Definition.Tmdl, mcpRead.GetProperty("definition").GetProperty("tmdl").GetString());
        var next = (await fixture.WriteAsync("udf.localSave", new
        {
            id = updated.Id,
            baseline = updated.Baseline,
            fork = true,
            definition = updated.Definition with { Version = "2.0.0" }
        }, commitStarted: true)).Deserialize<LocalUdfEntry>(JsonSerializerOptions.Web)!;
        Assert.NotEqual(updated.Id, next.Id);
        Assert.Equal(updated.Baseline, (await fixture.Local.GetAsync(updated.Id, default)).Baseline);
        Assert.Equal("2.0.0", (await fixture.Local.GetAsync(next.Id, default)).Definition.Version);
        Assert.True((await fixture.WriteAsync("udf.localDelete", new { id = next.Id, baseline = next.Baseline, confirm = true }, commitStarted: true)).GetProperty("deleted").GetBoolean());
        Assert.True((await fixture.WriteAsync("udf.localDelete", new { id = updated.Id, baseline = updated.Baseline, confirm = true }, commitStarted: true)).GetProperty("deleted").GetBoolean());
        Assert.False(File.Exists(path));
        var survivor = Assert.Single(await new LocalUdfStore(fixture.UserRoot).ListAsync(default));
        Assert.Equal(retained.Id, survivor.Id);
        Assert.Equal(retained.Baseline, survivor.Baseline);
    }

    /// <summary>桌面 MCP 暂存超过普通桥接预算的 PNG, 保存草稿后将编号图片绑定到精确函数版本.</summary>
    [Fact]
    public async Task LocalReadmeImageSavesThroughBoundedDesktopTool()
    {
        await using var fixture = new McpWriteScaffoldFixture();
        var image = UdfPackageMetadataTests.Png(1, 1, 96 * 1024);
        var dataUrl = "data:image/png;base64," + Convert.ToBase64String(image);
        var draftId = Guid.NewGuid().ToString("N");
        const string name = "Local.Doc";
        const string version = "1.0.0-preview.1+build.1";
        const string path = "images/Local.Doc-1.0.0-preview.1+build.1/001.png";
        var result = await fixture.WriteAsync("udf.localImageSave", new { dataUrl, draftId, name, version }, commitStarted: true);
        Assert.Equal(path, result.GetProperty("path").GetString());
        LocalUdfDefinition definition = new(1, name, version, "function 'Local.Doc' = () => 1", $"![]({path})", []) { ImageDraftId = draftId };
        var saved = await fixture.WriteAsync("udf.localSave", new { definition }, commitStarted: true);
        Assert.False(saved.GetProperty("definition").TryGetProperty("imageDraftId", out _));
        var created = saved.Deserialize<LocalUdfEntry>(JsonSerializerOptions.Web)!;
        var library = Path.Combine(fixture.UserRoot, "udf", "local-packages");
        var committedImage = Assert.Single(Directory.EnumerateFiles(library, "001.png", SearchOption.AllDirectories),
            file => ("/" + Path.GetRelativePath(library, file).Replace('\\', '/')).EndsWith("/" + path, StringComparison.Ordinal));
        Assert.Equal(image, await File.ReadAllBytesAsync(committedImage));
        var detail = Json((await fixture.Session.InvokeMcpAsync("udf.localGet", Json(new { id = created.Id, includeReadmeImages = true }), default))!);
        Assert.Equal(dataUrl, detail.GetProperty("readmeImages").GetProperty(path).GetString());
        var ordinary = Json((await fixture.Session.InvokeMcpAsync("udf.localGet", Json(new { id = created.Id }), default))!);
        Assert.False(ordinary.TryGetProperty("readmeImages", out _));
        var mapped = Json((await fixture.Session.InvokeMcpAsync("udf.localGet", Json(new
        {
            id = created.Id,
            includeReadmeImagePaths = true,
            imageOffset = 1
        }), default))!);
        Assert.False(mapped.TryGetProperty("readmeImages", out _));
        Assert.Equal("001.png", mapped.GetProperty("readmeImagePaths").GetProperty(path).GetString());
        var abandoned = Guid.NewGuid().ToString("N");
        await fixture.WriteAsync("udf.localImageSave", new
        {
            dataUrl,
            draftId = abandoned,
            name,
            version,
            id = created.Id,
            baseline = created.Baseline
        }, commitStarted: true);
        var discarded = await fixture.WriteAsync("udf.localImageDiscard", new { draftId = abandoned, id = created.Id, baseline = created.Baseline },
            commitStarted: true);
        Assert.True(discarded.GetProperty("discarded").GetBoolean());
        Assert.False(Directory.Exists(Path.Combine(library, ".image-drafts", abandoned)));
        Assert.Equal(image, await File.ReadAllBytesAsync(committedImage));
    }

    /// <summary>默认内置来源直连 Gitee, 自定义来源精确连接其 GitHub 仓库, 两者经 MCP 原子发布且缓存回读不联网.</summary>
    /// <param name="custom">是否先经 MCP 建立自定义仓库及其配置基线.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CatalogRefreshParsesTransportAndPersistsReopenableSnapshot(bool custom)
    {
        var github = custom ? GitHubUdfFixture.Catalog() : null;
        var gitee = custom ? null : new GitSmartUdfFixture();
        List<Uri> requests = [];
        await using var fixture = new McpWriteScaffoldFixture(_ => new HttpClient(new Handler(request =>
        {
            Assert.Null(request.Headers.Authorization);
            Assert.False(request.Headers.Contains("Cookie"));
            requests.Add(request.RequestUri!);
            return github is null ? gitee!.Respond(request) : github.Respond(request);
        })));
        var source = custom
            ? (await fixture.WriteAsync("udf.sourceSave", new { name = "MCP Refresh", baseUrl = "https://github.com/example/library" }, commitStarted: true)).Deserialize<UdfSourceEntry>(JsonSerializerOptions.Web)!
            : UdfSourceDefaults.Official;
        var parameters = custom ? Json(new { source = source.Id, sourceBaseline = source.Baseline }) : Json(new { });
        var status = (await fixture.WriteAsync("udf.catalogRefresh", parameters, _ =>
        {
            Assert.Empty(requests);
            Assert.False(Directory.Exists(fixture.UserRoot) && Directory.GetFiles(fixture.UserRoot, "current.json", SearchOption.AllDirectories).Length > 0);
        }, true)).Deserialize<UdfCatalogStatus>(JsonSerializerOptions.Web)!;
        Assert.True(status.Initialized);
        Assert.False(string.IsNullOrWhiteSpace(status.Baseline));
        Assert.NotEmpty(requests);
        var repositoryHost = custom ? "github.com" : "gitee.com";
        Assert.Contains(requests, uri => uri.Host == repositoryHost && uri.AbsolutePath.EndsWith("/git-upload-pack", StringComparison.Ordinal));
        if (!custom) Assert.All(requests, uri => Assert.Equal("gitee.com", uri.Host));
        Assert.Equal(!custom, status.UsedMirror);
        Assert.Single(Directory.GetFiles(fixture.UserRoot, "current.json", SearchOption.AllDirectories));
        using var independent = new UdfSourceProvider(fixture.UserRoot, _ => throw new InvalidOperationException("Cached read must not create HTTP client"));
        var provider = Assert.IsType<IUdfCatalogProvider>(await independent.GetProviderAsync(source.Id, source.Baseline, default), exactMatch: false);
        Assert.Equal(status, await provider.GetStatusAsync(default));
        IReadOnlyList<string> versions = custom ? ["1.0.0", "2.0.0"] : ["1.0.0"];
        Assert.Equal(versions, await provider.GetVersionsAsync("Example.One", default));
        var package = await provider.GetAsync("Example.One", "1.0.0", default);
        Assert.NotEmpty(package.Functions);
        Assert.Equal(custom ? DateTimeOffset.FromUnixTimeSeconds(1700000000) : DateTimeOffset.UnixEpoch, package.CommittedAt);
        var count = requests.Count;
        var browser = Json(await fixture.Session.InvokeMcpAsync("udf.catalog", Json(new { action = "status", source = source.Id, sourceBaseline = source.Baseline }), default)
            ?? throw new InvalidOperationException());
        Assert.Equal(status.Baseline, browser.GetProperty("status").GetProperty("baseline").GetString());
        var options = Json(await fixture.Session.InvokeMcpAsync("udf.catalog", Json(new
        {
            action = "dependencyOptions",
            source = source.Id,
            sourceBaseline = source.Baseline,
            catalogBaseline = status.Baseline
        }), default) ?? throw new InvalidOperationException()).GetProperty("dependencyPage").Deserialize<UdfDependencyPage>(JsonSerializerOptions.Web)!;
        Assert.Contains(new UdfDependencyOption(package.Functions[0].Name, package.Version, package.Id, package.Hash), options.Items);
        Assert.Equal(count, requests.Count);
    }

    /// <summary>仅替代远端 HTTP 响应, 取消与正式传输、校验和、历史解析继续生效.</summary>
    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        /// <summary>传递原请求并检查取消, 不合成目录或业务成功对象.</summary>
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(respond(request));
        }
    }
}
