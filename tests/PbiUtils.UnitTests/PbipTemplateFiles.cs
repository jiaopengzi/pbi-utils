// FilePath    : pbi-utils\tests\PbiUtils.UnitTests\PbipTemplateFiles.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 按本轮程序集内的 PBIP 资源核对输出文件集合与原样复制的内容.

using PbiUtils.Infrastructure.SampleData;
using Xunit;

namespace PbiUtils.UnitTests;

/// <summary>从实际程序集枚举模板, 不依赖工作区中的 Desktop 缓存或某次保存的文件清单.</summary>
internal static class PbipTemplateFiles
{
    /// <summary>核对全部相对路径和未改写文件的字节, 缺失, 多余或误改资源时按文件报告断言失败.</summary>
    /// <param name="prefix">程序集内以斜杠结尾的模板目录前缀.</param>
    /// <param name="outputDirectory">本次生成的 PBIP 根目录.</param>
    /// <param name="rewrittenFiles">由调用方另行验证改写语义的模板相对路径, 仍须同时存在于模板和输出中.</param>
    internal static void AssertMatches(string prefix, string outputDirectory, params string[] rewrittenFiles)
    {
        var assembly = typeof(SampleDataAdapter).Assembly;
        var resources = assembly.GetManifestResourceNames()
            .Where(name => name.Replace('\\', '/').StartsWith(prefix, StringComparison.Ordinal))
            .ToDictionary(name => name[prefix.Length..].Replace('\\', '/'), StringComparer.Ordinal);
        Assert.NotEmpty(resources);
        var output = Directory.EnumerateFiles(outputDirectory, "*", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(outputDirectory, path).Replace('\\', '/'));
        Assert.Equal(resources.Keys.Order(StringComparer.Ordinal), output.Order(StringComparer.Ordinal));
        Assert.All(rewrittenFiles, path => Assert.Contains(path, resources.Keys));
        Assert.All(resources.Keys.Except(rewrittenFiles, StringComparer.Ordinal), path =>
        {
            using var stream = assembly.GetManifestResourceStream(resources[path]);
            Assert.NotNull(stream);
            using var expected = new MemoryStream();
            stream.CopyTo(expected);
            Assert.Equal(expected.ToArray(), File.ReadAllBytes(Path.Combine(outputDirectory, path)));
        });
    }
}
