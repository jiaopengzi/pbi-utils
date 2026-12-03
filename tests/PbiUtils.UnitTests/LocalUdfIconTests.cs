// FilePath    : pbi-utils\tests\PbiUtils.UnitTests\LocalUdfIconTests.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 验证本地自包含静态 SVG 图标的真实存储、大小、结构和拒绝边界.

using System.Text;
using System.Text.Json;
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
    private const string Prefix = "data:image/svg+xml;base64,";
    private const string Open = """<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 1024 1024">""";
    private const string Shape = """<circle cx="8" cy="8" r="6" fill="#234"/>""";

    /// <summary>生成含图标的完整本地定义, 不依赖宿主以外的输入预处理.</summary>
    private static LocalUdfDefinition Definition(string icon) =>
        new(1, "Local.Icon", "1.0.0", "function 'Local.Icon' = () => 1", "", [], new("", "", "", IconDataUrl: icon));

    /// <summary>把测试 SVG 原文转成与选择器一致的 UTF-8 数据地址.</summary>
    private static string Data(string svg) => Prefix + Convert.ToBase64String(Encoding.UTF8.GetBytes(svg));

    /// <summary>CLI 接收恰好达到字节上限的渐变矢量图, 列表和重开保持原内容. 多一个字节时拒绝覆盖.</summary>
    [Fact]
    public async Task CliRoundTripsBoundedVectorAndPreservesItOnOverflow()
    {
        Directory.CreateDirectory(root);
        const string svg = """
            <?xml version="1.0" encoding="UTF-8"?>
            <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 1024 1024">
              <title>版本图标</title>
              <defs><linearGradient id="shade" x1="0%" x2="100%">
                <stop offset="0" stop-color="#fff"/><stop offset="100%" stop-color="rgb(20,30,40)"/>
              </linearGradient></defs>
              <g transform="translate(1 2)" fill="url(#shade)">
                <path d="M0 0L100 0L50 100Z" stroke="currentColor" stroke-width="2"/>
              </g>
            </svg>
            """;
        var exact = svg + new string(' ', 16 * 1024 - Encoding.UTF8.GetByteCount(svg));
        var request = Path.Combine(root, "request.json");
        await File.WriteAllTextAsync(request, JsonSerializer.Serialize(Definition(Data(exact)), JsonSerializerOptions.Web));
        var result = await CliBusinessCommands.RunAsync(["udf", "local", "create", "--request", request], root, NullLoggerFactory.Instance, default);
        var saved = Assert.IsType<LocalUdfEntry>(result);
        var store = new LocalUdfStore(root);
        Assert.Equal(Data(exact), Assert.Single(await store.ListAsync(default)).Definition.Metadata!.IconDataUrl);
        var failure = await Assert.ThrowsAsync<AppException>(() => store.UpdateAsync(saved.Id, saved.Baseline, Definition(Data(exact + " ")), default));
        Assert.Equal("UDF_METADATA_INVALID", failure.Code);
        Assert.Equal(saved.Baseline, (await store.GetAsync(saved.Id, default)).Baseline);
    }

    /// <summary>显式像素尺寸也可独立确定画布, 包含 BOM 的 UTF-8 正常读取.</summary>
    [Fact]
    public async Task AcceptsPixelDimensionsWithoutViewBox()
    {
        var icon = Data("\ufeff<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"512px\" height=\"20\">" + Shape + "</svg>");
        var saved = await new LocalUdfStore(root).CreateAsync(Definition(icon), default);
        Assert.Equal(icon, saved.Definition.Metadata!.IconDataUrl);
    }

    /// <summary>非静态、外部资源、无效尺寸及错误编码均在写入回执之前拒绝.</summary>
    [Fact]
    public async Task InvalidIconsNeverReachCommit()
    {
        var store = new LocalUdfStore(root);
        var commits = 0;
        var valid = Open + Shape + "</svg>";
        string[] invalid =
        [
            Data("<!DOCTYPE svg>" + valid), Data("<?xml-stylesheet?>" + valid), Data(Open + "<script/>" + Shape + "</svg>"),
            Data(Open + "<foreignObject/>" + Shape + "</svg>"), Data(Open + "<animate/>" + Shape + "</svg>"),
            Data(Open + "<g onclick=\"\"/>" + Shape + "</svg>"), Data(Open + "<image href=\"https://example.org/icon.png\"/>" + Shape + "</svg>"),
            Data(Open + "<g style=\"fill:url(#paint)\"/>" + Shape + "</svg>"), Data(Open + "<g fill=\"url(https://example.org/)\"/>" + Shape + "</svg>"),
            Data(Open + "<g fill=\"url(#missing)\"/>" + Shape + "</svg>"), Data(Open + Shape), Data("<svg>" + Shape + "</svg>"),
            Data(valid.Replace("viewBox", "width=\"513\" height=\"1\" viewBox", StringComparison.Ordinal)),
            Data(valid.Replace("1024 1024", "0 1", StringComparison.Ordinal)), Data(valid.Replace("1024 1024", "1 Infinity", StringComparison.Ordinal)),
            Data("<?xml version=\"1.0\" encoding=\"UTF-16\"?>" + valid), Prefix + "/w==", Prefix + "invalid",
            Data(valid).Replace("image/svg+xml", "image/png", StringComparison.Ordinal)
        ];
        foreach (var icon in invalid)
        {
            var failure = await Assert.ThrowsAsync<AppException>(() => store.CreateAsync(Definition(icon), default, () => commits++));
            Assert.Equal("UDF_METADATA_INVALID", failure.Code);
        }
        Assert.Equal(0, commits);
        Assert.Empty(await store.ListAsync(default));
    }

    /// <summary>清理本用例创建的隔离目录.</summary>
    public void Dispose()
    {
        if (Directory.Exists(root)) Directory.Delete(root, true);
    }
}
