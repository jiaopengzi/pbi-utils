// FilePath    : pbi-utils\tests\PbiUtils.UnitTests\LocalUdfManifestTests.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 本地单函数 TMDL、清单、安装脚本与独立存储目录的真实文件回归.

using PbiUtils.Application.Udf;
using PbiUtils.Core;
using PbiUtils.Infrastructure.Udf;
using Xunit;

namespace PbiUtils.UnitTests;

/// <summary>只在独立用户根读写, 用真实 TOM 解析结果核对导入内容.</summary>
public sealed class LocalUdfManifestTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "pbi-local-manifest-" + Guid.NewGuid().ToString("N"));
    private const string Icon = "data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=";
    private static readonly LocalUdfDefinition Definition = new(1, "Local.Example", "1.0.0-rc.1+build.01",
        "/// Model description\r\nfunction 'Local.Example' =\r\n\t\t() => 1\r\n\tannotation ExampleKey = Original\r\n",
        "# 独立文档\r\n\r\n说明", [], new("A, B", "包摘要", "Example, Test", "首次发布", "https://example.org/", "https://example.org/source", Icon));

    /// <summary>原始定义与清单逐字段回读, 导入只使用解析出的模型说明和注解, 清单变动独立使旧基线失效.</summary>
    [Fact]
    public async Task RoundTripKeepsManifestReadmeAndModelMetadataSeparate()
    {
        var prior = Path.Combine(root, "udf", "local");
        Directory.CreateDirectory(prior);
        var oldFile = Path.Combine(prior, Guid.NewGuid().ToString("N") + ".json");
        await File.WriteAllTextAsync(oldFile, "untouched");
        var store = new LocalUdfStore(root);
        var created = await store.CreateAsync(Definition, default);
        var read = Assert.Single(await new LocalUdfStore(root).ListAsync(default));
        Assert.Equal(created.Id, read.Id);
        Assert.Equal(created.Baseline, read.Baseline);
        Assert.NotNull(read.UpdatedAt);
        Assert.Equivalent(Definition with { Metadata = Definition.Metadata! with { Icon = "/icon.png" } }, read.Definition, strict: true);
        Assert.Equal("Model description", read.Function!.Description);
        Assert.Equal("Original", read.Function.Annotations["ExampleKey"]);
        Assert.Equal("() => 1", read.Function.Expression);
        Assert.Null(read.InstallTmdl);
        var script = LocalUdfStore.WithInstallTmdl(read).InstallTmdl!;
        Assert.StartsWith("createOrReplace\n", script, StringComparison.Ordinal);
        Assert.Contains("Model description", script, StringComparison.Ordinal);
        Assert.Contains("annotation ExampleKey = Original", script, StringComparison.Ordinal);
        Assert.DoesNotContain("独立文档", script, StringComparison.Ordinal);
        var edited = Definition with { Metadata = Definition.Metadata! with { Tags = "Updated", IconDataUrl = null } };
        var updated = await store.UpdateAsync(read.Id, read.Baseline, edited, default);
        Assert.NotEqual(read.Baseline, updated.Baseline);
        Assert.Equal("UDF_BASELINE_CHANGED", (await Assert.ThrowsAsync<AppException>(() => store.DeleteAsync(read.Id, read.Baseline, default))).Code);
        Assert.Equal(edited.Metadata, (await store.GetAsync(read.Id, default)).Definition.Metadata);
        Assert.Equal("untouched", await File.ReadAllTextAsync(oldFile));
    }

    /// <summary>名称不一致、多个函数或错误输入均在提交前失败, 不能覆盖已保存的有效内容.</summary>
    [Theory]
    [InlineData("() => 1")]
    [InlineData("function 'Local.Other' = () => 1")]
    [InlineData("function 'local.example' = () => 1")]
    [InlineData("function 'Local.Example' = () => 1\nfunction 'Local.Other' = () => 2")]
    [InlineData("createOrReplace\n\tfunction 'Local.Example' = () => 1")]
    public async Task RejectsInvalidFunctionDocument(string tmdl)
    {
        var store = new LocalUdfStore(root);
        var saved = await store.CreateAsync(Definition, default);
        var commits = 0;
        var error = await Assert.ThrowsAsync<AppException>(() => store.UpdateAsync(saved.Id, saved.Baseline,
            Definition with { Tmdl = tmdl }, default, () => commits++));
        Assert.Equal("UDF_DEFINITION_INVALID", error.Code);
        Assert.Equal(0, commits);
        Assert.Equal(saved.Baseline, (await store.GetAsync(saved.Id, default)).Baseline);
    }

    /// <summary>清单字段上限、URL 类型及本地 PNG 内容由宿主独立核验.</summary>
    [Fact]
    public async Task RejectsInvalidMetadataBeforeWriting()
    {
        var store = new LocalUdfStore(root);
        var valid = Definition.Metadata!;
        foreach (var invalid in new[]
        {
            valid with { Authors = new string('a', 129) }, valid with { Description = new string('a', 301) },
            valid with { Tags = new string('a', 129) }, valid with { ReleaseNotes = new string('a', 1001) },
            valid with { ProjectUrl = "file:///example" }, valid with { RepositoryUrl = "https://example.org/" + new string('a', 256) },
            valid with { IconDataUrl = "https://example.org/icon.png" }, valid with { IconDataUrl = "data:image/png;base64,AA==" }
        })
        {
            var error = await Assert.ThrowsAsync<AppException>(() => store.CreateAsync(Definition with { Metadata = invalid }, default));
            Assert.Equal("UDF_METADATA_INVALID", error.Code);
        }
        Assert.Empty(await store.ListAsync(default));
    }

    /// <summary>清理本测试唯一的临时用户根.</summary>
    public void Dispose()
    {
        if (Directory.Exists(root)) Directory.Delete(root, true);
    }
}
