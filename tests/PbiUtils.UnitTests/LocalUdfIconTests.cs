// FilePath    : pbi-utils\tests\PbiUtils.UnitTests\LocalUdfIconTests.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 验证本地 PNG 包图标的真实存储、默认路径和拒绝边界.

using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging.Abstractions;
using PbiUtils.Application.Udf;
using PbiUtils.Core;
using PbiUtils.Infrastructure.Commands;
using PbiUtils.Infrastructure.Udf;
using Xunit;

namespace PbiUtils.UnitTests;

/// <summary>每个用例使用独立用户根, 经真实保存与回读核验图标.</summary>
public sealed class LocalUdfIconTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "pbi-local-icon-" + Guid.NewGuid().ToString("N"));
    private const string PngPrefix = "data:image/png;base64,";
    private const string SvgPrefix = "data:image/svg+xml;base64,";

    /// <summary>生成含图标的完整本地定义, 不依赖宿主以外的输入预处理.</summary>
    private static LocalUdfDefinition Definition(string icon) =>
        new(1, "Local.Icon", "1.0.0", "function 'Local.Icon' = () => 1", "", [], new("", "", "", IconDataUrl: icon));

    /// <summary>CLI 接收超过此前像素和文件限制的 PNG, 按默认路径原样保存. 无效 PNG 无法覆盖.</summary>
    [Fact]
    public async Task CliRoundTripsLargePngAtDefaultPath()
    {
        Directory.CreateDirectory(root);
        var png = UdfPackageMetadataTests.Png(2048, 513, 300 * 1024);
        var icon = PngPrefix + Convert.ToBase64String(png);
        var request = Path.Combine(root, "request.json");
        await File.WriteAllTextAsync(request, JsonSerializer.Serialize(Definition(icon), JsonSerializerOptions.Web));
        var result = await CliBusinessCommands.RunAsync(["udf", "local", "create", "--request", request], root, NullLoggerFactory.Instance, default);
        var saved = Assert.IsType<LocalUdfEntry>(result);
        var store = new LocalUdfStore(root);
        var reopened = await store.GetAsync(saved.Id, default);
        Assert.Equal(icon, reopened.Definition.Metadata!.IconDataUrl);
        using var savedJson = JsonDocument.Parse(await File.ReadAllBytesAsync(SavedPath(saved)));
        Assert.Equal("/icon.png", savedJson.RootElement.GetProperty("definition").GetProperty("metadata").GetProperty("icon").GetString());
        var failure = await Assert.ThrowsAsync<AppException>(() => store.UpdateAsync(saved.Id, saved.Baseline, Definition(PngPrefix + "invalid"), default));
        Assert.Equal("UDF_METADATA_INVALID", failure.Code);
        Assert.Equal(saved.Baseline, (await store.GetAsync(saved.Id, default)).Baseline);
    }

    /// <summary>SVG、伪装的 PNG、截断图片和错误编码均在写入回执之前拒绝.</summary>
    [Fact]
    public async Task InvalidIconsNeverReachCommit()
    {
        var store = new LocalUdfStore(root);
        var commits = 0;
        var svg = Convert.ToBase64String("""<svg xmlns="http://www.w3.org/2000/svg" width="16" height="16"><rect width="16" height="16"/></svg>"""u8);
        var png = UdfPackageMetadataTests.Png(1, 1);
        string[] invalid =
        [
            SvgPrefix + svg, PngPrefix + svg, PngPrefix + "/w==", PngPrefix + "invalid",
            PngPrefix + Convert.ToBase64String(png[..^12]), PngPrefix + Convert.ToBase64String(png) + "\r\n"
        ];
        foreach (var icon in invalid)
        {
            var failure = await Assert.ThrowsAsync<AppException>(() => store.CreateAsync(Definition(icon), default, () => commits++));
            Assert.Equal("UDF_METADATA_INVALID", failure.Code);
        }
        Assert.Equal(0, commits);
        Assert.Empty(await store.ListAsync(default));
    }

    /// <summary>旧图标内容不能阻止列表和编辑, 也不能由宿主再次作为图片返回.</summary>
    [Fact]
    public async Task ReplacesObsoleteIconWithAnimatedPng()
    {
        var store = new LocalUdfStore(root);
        var saved = await store.CreateAsync(Definition(""), default);
        var file = SavedPath(saved);
        var json = JsonNode.Parse(await File.ReadAllTextAsync(file))!;
        json["definition"]!["metadata"]!["iconDataUrl"] = SvgPrefix + Convert.ToBase64String(
            """<svg xmlns="http://www.w3.org/2000/svg" width="16" height="16"><rect width="16" height="16"/></svg>"""u8);
        await File.WriteAllTextAsync(file, json.ToJsonString());
        var current = Assert.Single(await store.ListAsync(default));
        Assert.Null(current.Definition.Metadata!.IconDataUrl);
        Assert.NotEqual(saved.Baseline, current.Baseline);

        var animated = PngPrefix + Convert.ToBase64String(UdfPackageMetadataTests.Png(1, 1, animated: true));
        var updated = await store.UpdateAsync(current.Id, current.Baseline, Definition(animated), default);
        Assert.Equal(animated, updated.Definition.Metadata!.IconDataUrl);
        Assert.Equal("/icon.png", updated.Definition.Metadata.Icon);
    }

    /// <summary>大图不使列表响应超出预览预算, 精确读取继续返回相同基线和原图字节.</summary>
    [Fact]
    public async Task ListDefersLargeIconToExactRead()
    {
        var store = new LocalUdfStore(root);
        var icon = PngPrefix + Convert.ToBase64String(UdfPackageMetadataTests.Png(1, 1, 1600 * 1024));
        var saved = await store.CreateAsync(Definition(icon), default);
        var listed = Assert.Single(await store.ListAsync(default));
        Assert.Equal(saved.Baseline, listed.Baseline);
        Assert.Equal("/icon.png", listed.Definition.Metadata!.Icon);
        Assert.Null(listed.Definition.Metadata.IconDataUrl);
        Assert.Equal(icon, (await store.GetAsync(saved.Id, default)).Definition.Metadata!.IconDataUrl);
    }

    /// <summary>定位测试创建的本地函数文件, 供核对真实持久化内容.</summary>
    private string SavedPath(LocalUdfEntry entry) => Path.Combine(root, "udf", "local-packages", entry.Id + ".json");

    /// <summary>清理本用例创建的隔离目录.</summary>
    public void Dispose()
    {
        if (Directory.Exists(root)) Directory.Delete(root, true);
    }
}
