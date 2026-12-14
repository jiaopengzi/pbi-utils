// FilePath    : pbi-utils\tests\PbiUtils.UnitTests\EmbeddedJsonTests.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 核实随包契约与离线文档无损还原, 避免压缩资源过期或重复内嵌.

using System.IO.Compression;
using PbiUtils.Infrastructure.Documentation;
using Xunit;

namespace PbiUtils.UnitTests;

/// <summary>检查实际编译资源与仓库原文逐字节一致.</summary>
public sealed class EmbeddedJsonTests
{
    /// <summary>按逻辑名称解压资源并对照指定源文件, 压缩失败或原文重复嵌入时失败.</summary>
    [Theory]
    [InlineData("PbiUtils.Mcp.DesktopBridgeSchema", "contracts/bridge.schema.json")]
    [InlineData("PbiUtils.Documentation/catalog.json", "src/PbiUtils.Infrastructure/Documentation/catalog.json")]
    public void CompressedResourceMatchesSource(string name, string path)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "AGENTS.md"))) root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllBytes(Path.Combine(root.FullName, path));
        var assembly = typeof(DocumentationService).Assembly;
        Assert.DoesNotContain(name, assembly.GetManifestResourceNames());
        using var compressed = assembly.GetManifestResourceStream(name + ".br");
        Assert.NotNull(compressed);
        Assert.True(compressed.Length < source.Length);
        using var reader = new BrotliStream(compressed, CompressionMode.Decompress);
        using var output = new MemoryStream();
        reader.CopyTo(output);
        Assert.Equal(source, output.ToArray());
    }
}
