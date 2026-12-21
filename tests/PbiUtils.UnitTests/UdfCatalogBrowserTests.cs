// FilePath    : pbi-utils\tests\PbiUtils.UnitTests\UdfCatalogBrowserTests.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 验证包级摘要分页、完整元数据搜索和按需完整包读取.

using PbiUtils.Host.Bridge.Udf;
using PbiUtils.Infrastructure.Udf.Sources;
using PbiUtils.Infrastructure.Udf.Catalog;
using System.Text.Json;
using PbiUtils.Application.Udf;
using PbiUtils.Core;
using PbiUtils.Host.Bridge;
using PbiUtils.Infrastructure.Gui;
using PbiUtils.Infrastructure.Udf;
using Xunit;

namespace PbiUtils.UnitTests;

/// <summary>使用正式快照存储和隔离目录, 不请求网络或模型.</summary>
public sealed class UdfCatalogBrowserTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "pbi-udf-browser-" + Guid.NewGuid().ToString("N"));

    /// <summary>包名、说明、作者、标签和函数均可匹配, 同包多函数命中只返回一张卡片.</summary>
    [Theory]
    [InlineData("lbo")]
    [InlineData("description-only")]
    [InlineData("Alice")]
    [InlineData("Math")]
    [InlineData("cNvN")]
    public async Task SearchReturnsWholePackageAcrossMetadataAndFunctions(string query)
    {
        Publish(Package("Lib.One", "1.0.0", "Lib.ConvertNumber", "Lib.ConvertNext") with { Metadata = new("Alice", ["Math"], "Release", null, null) });
        using var router = Router();
        var page = await router.DefaultProvider.QueryPackagesAsync(new(query), null, default);
        var row = Assert.Single(page.Items);
        Assert.Equal("Lib.One", row.Id); Assert.Equal(2, row.FunctionCount);
        Assert.Equal("Alice", row.Authors); Assert.Equal("Math", Assert.Single(row.Tags));
        Assert.Null(row.CommittedAt);
        Assert.Empty((await router.DefaultProvider.QueryPackagesAsync(new("<img"), page.Status.Baseline, default)).Items);
    }

    /// <summary>跨页和完整搜索都取包内最佳命中, 忽略未选版本, 低优先级命中不挤走函数名.</summary>
    [Fact]
    public async Task RankedSearchUsesExactVersionAndOrdersBeforePaging()
    {
        var body = Package("A.Body", "1.0.0", "Local.First");
        var description = Package("B.Description", "1.0.0", "Local.Second");
        Publish(body with { Functions = [body.Functions[0] with { Expression = "() => \"Needle\"" }] },
            description with { Functions = [description.Functions[0] with { Description = "Needle in description" }] },
            Package("Z.Names", "1.0.0", "Local.Needle", "Other.Needle"), Package("A.Body", "0.9.0", "Old.Needle"),
            Package("C.Metadata", "1.0.0", "Local.Third") with { Metadata = new("Needle", [], "", null, null) });
        using var router = Router();
        var provider = router.DefaultProvider;
        string[] expected = ["Z.Names", "B.Description", "A.Body", "C.Metadata"];
        Assert.Equal(expected, (await provider.SearchAsync(" nEeDLe ", default)).Select(item => item.Id));
        for (var offset = 0; offset < expected.Length; offset++)
        {
            var page = await provider.QueryPackagesAsync(new("Needle", offset, 1), null, default);
            Assert.Equal(expected.Length, page.Total);
            Assert.Equal(expected[offset], Assert.Single(page.Items).Id);
        }
        var historical = await provider.QueryPackagesAsync(new("Needle", PackageVersions: new Dictionary<string, string> { ["A.Body"] = "0.9.0" }), null, default);
        Assert.Equal("A.Body", historical.Items[0].Id);
    }

    /// <summary>按函数名跨历史版本分页, 不读包体, 不把同名函数合并到其他包, 变化或取消时拒绝续读.</summary>
    [Fact]
    public async Task DependencyOptionsBindEveryMatchingVersionToItsOwnPackage()
    {
        Publish(Package("Lib.One", "1.0.0", "Lib.Old", "Lib.Shared"), Package("Lib.One", "2.0.0", "Lib.New"),
            Package("Lib.Two", "1.0.0-beta", "Lib.Shared") with { Hash = new string('b', 64) });
        using var router = Router();
        var bridge = new UdfCatalogBridge(router.DefaultProvider, null);
        async Task<UdfDependencyPage> Read(string query, int offset = 0, string? catalogBaseline = null, CancellationToken token = default)
        {
            var request = JsonSerializer.SerializeToElement(new { action = "dependencyOptions", query, offset, limit = 1, catalogBaseline });
            var response = JsonSerializer.SerializeToElement(await bridge.ReadAsync(request, token), JsonSerializerOptions.Web);
            Assert.DoesNotContain("README BODY", response.GetRawText(), StringComparison.Ordinal);
            Assert.DoesNotContain("expression", response.GetRawText(), StringComparison.Ordinal);
            return response.GetProperty("dependencyPage").Deserialize<UdfDependencyPage>(JsonSerializerOptions.Web)!;
        }
        var page = await Read("sHaRe");
        Assert.Equal(2, page.Total);
        Assert.Equal(1, page.NextOffset);
        var last = await Read("sHaRe", 1, page.Status.Baseline);
        Assert.Null(last.NextOffset);
        Assert.Equal([new UdfDependencyOption("Lib.Shared", "1.0.0", "Lib.One", new string('a', 64)),
            new UdfDependencyOption("Lib.Shared", "1.0.0-beta", "Lib.Two", new string('b', 64))],
            page.Items.Concat(last.Items).OrderBy(item => item.PackageId, StringComparer.Ordinal));
        Assert.Equal("1.0.0", Assert.Single((await Read("old")).Items).Version);
        Assert.Empty((await Read("description-only")).Items);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Read("", token: new(true)));
        await Assert.ThrowsAsync<AppException>(() => Read("old", 2));
        Publish(Package("Lib.One", "2.0.0", "Lib.New"));
        Assert.Equal("UDF_CATALOG_CHANGED", (await Assert.ThrowsAsync<AppException>(() => Read("sHaRe", 1, page.Status.Baseline))).Code);
    }

    /// <summary>从归档到生产快照和只读桥接返回整包可粘贴 TMDL, TOM 能回读多行表达式、描述及精确版本注解.</summary>
    [Fact]
    public async Task ExactPackageScriptRoundTripsAllFunctions()
    {
        var bytes = GitHubUdfFixture.Package("Lib.Mixed", "1.0.0",
            [("Lib.One", "() => 1", "第一项"), ("Lib.Two", "\n\t\t(x : scalar) =>\n\t\t\t x + 1", "第二项")]);
        var package = PbiUtils.Infrastructure.Udf.Packages.DaxLibPackageReader.Read(bytes, "Lib.Mixed", "1.0.0");
        Publish(package);
        using var router = Router();
        var bridge = new UdfCatalogBridge(router.DefaultProvider, null);
        var reply = JsonSerializer.SerializeToElement(await bridge.ReadAsync(JsonSerializer.SerializeToElement(new
        { action = "tmdl", packageId = package.Id, version = package.Version }), default), JsonSerializerOptions.Web);
        Assert.Equal(package.Hash, reply.GetProperty("hash").GetString());
        var script = reply.GetProperty("tmdl").GetString()!;
        Assert.StartsWith("createOrReplace\n", script, StringComparison.Ordinal);
        var lines = script.Split('\n').Skip(1).Select(line => line.Length == 0 ? "" : line.StartsWith('\t') ? line[1..] : throw new FormatException());
        var decoded = PbiUtils.Infrastructure.Udf.Packages.DaxLibPackageReader.ParseFunctions(string.Join('\n', lines));
        Assert.Equal(package.Functions.Select(item => item.Name), decoded.Select(item => item.Name));
        foreach (var (expected, actual) in package.Functions.Zip(decoded))
        {
            Assert.Equal(expected.Expression.ReplaceLineEndings(), actual.Expression.ReplaceLineEndings());
            Assert.Equal(expected.Description, actual.Description);
            Assert.Equal(expected.Annotations, actual.Annotations);
        }
    }

    /// <summary>包摘要按 UTF8 整体预算续传, 不重复或跳过包, 不携函数正文或 README.</summary>
    [Fact]
    public async Task LargePackagePagesRespectByteBudgetAndContinueWithoutLoss()
    {
        Publish([.. Enumerable.Range(0, 80).Select(index => Package("Lib.P" + index.ToString("D3"), "1.0.0", "Lib.F" + index) with { Description = new string('长', 400) })]);
        using var router = Router();
        var ids = new List<string>();
        int? offset = 0;
        do
        {
            var page = await router.DefaultProvider.QueryPackagesAsync(new("", offset!.Value, 500), null, default);
            var bytes = JsonSerializer.SerializeToUtf8Bytes(page, JsonSerializerOptions.Web);
            Assert.True(bytes.Length <= 48 * 1024); Assert.Equal(80, page.Total); Assert.NotEmpty(page.Items);
            Assert.DoesNotContain("README BODY", System.Text.Encoding.UTF8.GetString(bytes), StringComparison.Ordinal);
            ids.AddRange(page.Items.Select(item => item.Id)); offset = page.NextOffset;
            if (offset is not null) Assert.Equal(ids.Count, offset);
        } while (offset is not null);
        Assert.Equal(80, ids.Count); Assert.Equal(80, ids.Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    /// <summary>默认使用最新稳定版, 明确选择历史或预发行版本后按该版本搜索.</summary>
    [Fact]
    public async Task ExplicitHistoricalTagWorksWithoutSelectingBetaByDefault()
    {
        Publish(Package("Lib.One", "1.0.0", "Lib.Old"), Package("Lib.One", "2.0.0", "Lib.New"), Package("Lib.One", "3.0.0-beta", "Lib.Beta"));
        using var router = Router();
        var provider = router.DefaultProvider;
        Assert.Equal("2.0.0", Assert.Single(await provider.SearchAsync("", default)).Version);
        Assert.Equal("2.0.0", Assert.Single((await provider.QueryPackagesAsync(new(""), null, default)).Items).Version);
        var page = await provider.QueryPackagesAsync(new("Old", PackageVersions: new Dictionary<string, string> { ["Lib.One"] = "1.0.0" }), null, default);
        Assert.Equal("1.0.0", Assert.Single(page.Items).Version);
        Assert.Empty((await provider.QueryPackagesAsync(new("New", PackageVersions: new Dictionary<string, string> { ["Lib.One"] = "1.0.0" }), null, default)).Items);
        var beta = await provider.QueryPackagesAsync(new("Beta", PackageVersions: new Dictionary<string, string> { ["Lib.One"] = "3.0.0-beta" }), null, default);
        Assert.Equal("3.0.0-beta", Assert.Single(beta.Items).Version);
    }

    /// <summary>只含预发行的包始终可搜索, 精确版本可以通过列表切换.</summary>
    [Fact]
    public async Task PrereleaseOnlyPackagesAppearInSearchAndAcceptAnExactTag()
    {
        Publish(Package("Lib.Beta", "1.0.0-beta", "Lib.Experimental"), Package("Lib.Beta", "2.0.0-rc", "Lib.Candidate"));
        using var router = Router();
        var provider = router.DefaultProvider;
        Assert.Equal("2.0.0-rc", Assert.Single(await provider.SearchAsync("Candidate", default)).Version);
        Assert.Equal("2.0.0-rc", Assert.Single((await provider.QueryPackagesAsync(new("Candidate"), null, default)).Items).Version);
        Assert.Equal(["1.0.0-beta", "2.0.0-rc"], (await provider.GetVersionsAsync("Lib.Beta", default)).Order(StringComparer.Ordinal));
        var exact = await provider.QueryPackagesAsync(new("Experimental", PackageVersions: new Dictionary<string, string> { ["Lib.Beta"] = "1.0.0-beta" }), null, default);
        Assert.Equal("1.0.0-beta", Assert.Single(exact.Items).Version);
    }

    /// <summary>摘要浏览不读取无关包体, 精确包详情仍对目标包做内容摘要核验并包含全部函数.</summary>
    [Fact]
    public async Task SummaryDoesNotReadUnrelatedPackageBodies()
    {
        Publish(Package("Lib.One", "1.0.0", "Lib.Alpha", "Lib.Another"), Package("Lib.Two", "1.0.0", "Lib.Beta"));
        var body = Directory.GetFiles(root, "*.json", SearchOption.AllDirectories)
            .Single(path => Path.GetFileName(path).Length == 69 && File.ReadAllText(path).Contains("\"id\":\"Lib.Two\"", StringComparison.Ordinal));
        File.WriteAllText(body, "damaged");
        using var router = Router();
        var page = await router.DefaultProvider.QueryPackagesAsync(new("Alpha"), null, default); Assert.Single(page.Items);
        var bridge = new UdfCatalogBridge(router.DefaultProvider, null);
        var detail = JsonSerializer.SerializeToElement(await bridge.ReadAsync(JsonSerializer.SerializeToElement(new
        { action = "package", packageId = "Lib.One", version = "1.0.0", catalogBaseline = page.Status.Baseline }), default), JsonSerializerOptions.Web);
        Assert.Equal(2, detail.GetProperty("package").GetProperty("functions").GetArrayLength());
        Assert.Equal("https://daxlib.org/package/Lib.One/", detail.GetProperty("package").GetProperty("officialDocumentationUrl").GetString());
        await Assert.ThrowsAsync<AppException>(() => bridge.ReadAsync(JsonSerializer.SerializeToElement(new { action = "status" }), default));
        await Assert.ThrowsAsync<AppException>(() => router.DefaultProvider.GetAsync("Lib.Two", "1.0.0", default));
    }

    /// <summary>包详情按需返回已发布图片, 普通选择不传输大字段, 相邻安装脚本动作拒绝图片开关.</summary>
    [Fact]
    public async Task ReadmeImagesAreOptInAndOffline()
    {
        const string data = "data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=";
        Publish(Package("Lib.One", "1.0.0", "Lib.Alpha") with
        {
            Readme = "![chart](chart.png)",
            ReadmeImages = new Dictionary<string, string> { ["chart.png"] = data }
        });
        using var router = Router();
        var bridge = new UdfCatalogBridge(router.DefaultProvider, null);
        async Task<JsonElement> Read(object input) => JsonSerializer.SerializeToElement(
            await bridge.ReadAsync(JsonSerializer.SerializeToElement(input), default), JsonSerializerOptions.Web).GetProperty("package");
        var plain = await Read(new { action = "package", packageId = "Lib.One", version = "1.0.0" });
        Assert.False(plain.TryGetProperty("readmeImages", out _));
        var detail = await Read(new { action = "package", packageId = "Lib.One", version = "1.0.0", includeReadmeImages = true });
        Assert.Equal(data, detail.GetProperty("readmeImages").GetProperty("chart.png").GetString());
        await Assert.ThrowsAsync<AppException>(() => Read(new { action = "tmdl", packageId = "Lib.One", version = "1.0.0", includeReadmeImages = true }));
        await Assert.ThrowsAsync<AppException>(() => Read(new { action = "package", packageId = "Lib.One", version = "1.0.0", includeReadmeImages = "true" }));
    }

    /// <summary>从仅有一张图的快照打开详情, 保留成功图片, 后续仅补缺图. 目录基线和包文件不变.</summary>
    [Fact]
    public async Task DetailFillsMissingImagesWithoutChangingCatalogOrDownloadingOtherPackages()
    {
        const string prefix = "https://raw.githubusercontent.com/owner/assets/main/";
        const string png = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=";
        var package = Package("Lib.One", "1.0.0", "Lib.Alpha") with
        {
            Readme = $"<img src=\"{prefix}first.png\">\n![chart]({prefix}second.png)\n![other]({prefix}third.png)",
            ReadmeImages = new Dictionary<string, string> { [prefix + "third.png"] = "data:image/png;base64," + png }
        };
        Publish(package, Package("Lib.Two", "1.0.0", "Lib.Beta") with { Readme = $"![other]({prefix}unrelated.png)" });
        var requests = new System.Collections.Concurrent.ConcurrentBag<string>();
        using var handler = new DetailImages(request =>
        {
            var url = request.RequestUri!.AbsoluteUri;
            requests.Add(url);
            if (url == prefix + "second.png" && requests.Count(item => item == url) == 1) return new(System.Net.HttpStatusCode.NotFound);
            return new() { Content = new ByteArrayContent(Convert.FromBase64String(png)) };
        });
        using var router = new UdfSourceProvider(root, _ => new HttpClient(handler, disposeHandler: false));
        var bridge = new UdfCatalogBridge(router.DefaultProvider, null);
        var baseline = (await router.DefaultProvider.GetStatusAsync(default)).Baseline;
        async Task<JsonElement> Read(bool images) => JsonSerializer.SerializeToElement(await bridge.ReadAsync(
            JsonSerializer.SerializeToElement(new { action = "package", packageId = package.Id, version = package.Version, includeReadmeImages = images, catalogBaseline = baseline }), default),
            JsonSerializerOptions.Web).GetProperty("package");
        Assert.False((await Read(false)).TryGetProperty("readmeImages", out _));
        Assert.Empty(requests);
        Assert.Equal(2, (await Read(true)).GetProperty("readmeImages").EnumerateObject().Count());
        Assert.Equal(3, (await Read(true)).GetProperty("readmeImages").EnumerateObject().Count());
        Assert.Equal(3, (await Read(true)).GetProperty("readmeImages").EnumerateObject().Count());
        Assert.Equal([prefix + "first.png", prefix + "second.png", prefix + "second.png"], requests.Order(StringComparer.Ordinal));
        Assert.Equal(baseline, (await router.DefaultProvider.GetStatusAsync(default)).Baseline);
        Assert.Single((await router.DefaultProvider.GetAsync(package.Id, package.Version, default)).ReadmeImages!);
        // 同一内容重新发布目录后仍使用独立缓存, 不依赖旧代中恰好附带的图片.
        Publish(package with { ReadmeImages = null });
        using var offline = Router();
        var fresh = await offline.DefaultProvider.GetAsync(package.Id, package.Version, default);
        Assert.Equal(3, (await offline.DefaultProvider.WithDocumentationAsync(fresh, "daxlib", true, default)).ReadmeImages!.Count);
    }

    /// <summary>记录实际请求目标并返回确定的图片响应, 不访问外部网络.</summary>
    private sealed class DetailImages(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(respond(request));
    }

    /// <summary>包图标按宿主身份读取, 过期目录基线和伪造图标不可复用.</summary>
    [Fact]
    public async Task IconsAndCatalogWitnessAreExact()
    {
        Publish(Package("Lib.One", "1.0.0", "Lib.Alpha", "Lib.Beta") with { Metadata = new("Author", ["Math"], "Release", null, null, "data:image/png;base64,AA==") });
        using var router = Router();
        var page = await router.DefaultProvider.QueryPackagesAsync(new(""), null, default);
        var package = Assert.Single(page.Items); Assert.NotNull(package.IconKey);
        var icon = await router.DefaultProvider.GetIconAsync("Lib.One", "1.0.0", package.IconKey!, page.Status.Baseline, default);
        Assert.Equal("data:image/png;base64,AA==", icon.DataUrl);
        await Assert.ThrowsAsync<AppException>(() => router.DefaultProvider.GetIconAsync("Lib.One", "1.0.0", new string('f', 64), page.Status.Baseline, default));
        var changed = await Assert.ThrowsAsync<AppException>(() => router.DefaultProvider.QueryPackagesAsync(new(""), new string('f', 64), default));
        Assert.Equal("UDF_CATALOG_CHANGED", changed.Code);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => router.DefaultProvider.QueryPackagesAsync(new(""), page.Status.Baseline, new(true)));
    }

    /// <summary>错误页界限不能通过取整或截断变成成功.</summary>
    [Theory]
    [InlineData(-1, 50)]
    [InlineData(0, 0)]
    [InlineData(0, 501)]
    [InlineData(1025, 50)]
    public async Task InvalidPageIsRejected(int offset, int limit)
    {
        Publish(Package("Lib.One", "1.0.0", "Lib.One")); using var router = Router();
        await Assert.ThrowsAsync<AppException>(() => router.DefaultProvider.QueryPackagesAsync(new("", offset, limit), null, default));
    }

    /// <summary>直接通过正式stage/publish构造已验证的本地目录, 不替换产品分页逻辑.</summary>
    private void Publish(params UdfPackage[] packages)
    {
        var store = new UdfCatalogSnapshotStore(root, UdfSourceDefaults.Official);
        using var gate = store.LockRefresh();
        var candidate = store.Stage(packages, new(UdfSourceDefaults.Official.BaseUrl!, null, new string('a', 40)), default);
        string? revision; using (var previous = store.Read()) revision = previous?.Revision;
        using var published = store.Publish(candidate, revision, null, default);
    }
    /// <summary>严格禁止只读目录请求创建网络客户端.</summary>
    private UdfSourceProvider Router() => new(root, _ => throw new InvalidOperationException("Unexpected network client"));
    /// <summary>完整包体包含标记说明和函数表达式, 可验证摘要未携带它们.</summary>
    private static UdfPackage Package(string id, string version, params string[] names) => new(id, version, new string('a', 64), "description-only", "README BODY", new Dictionary<string, string> { ["LICENSE"] = "License text" }, [],
        names.Select(name => new UdfFunction(name, "() => 1", "description-only", new Dictionary<string, string>())).ToArray(), DateTimeOffset.UtcNow);
    /// <summary>只删除本测试拥有的隔离根目录.</summary>
    public void Dispose() { if (Directory.Exists(root)) Directory.Delete(root, true); }
}
