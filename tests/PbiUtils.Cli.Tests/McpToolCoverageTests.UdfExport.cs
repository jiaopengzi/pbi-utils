// FilePath    : pbi-utils\tests\PbiUtils.Cli.Tests\McpToolCoverageTests.UdfExport.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 在隔离应用目录交叉验证 CLI 和 MCP 的导出选择、写入确认和可靠回执.

using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using PbiUtils.Core;
using PbiUtils.Infrastructure.Commands;
using PbiUtils.Infrastructure.Execution;
using PbiUtils.Infrastructure.Mcp;
using Xunit;

namespace PbiUtils.Cli.Tests;

public sealed partial class McpToolCoverageTests
{
    /// <summary>预览与写入共用严格的清单和选择结构. 选项不能省略必填字段, 也不能夹带路径或写入授权.</summary>
    /// <param name="json">CLI 选项文件和 MCP options 使用的相同错误输入.</param>
    [Theory]
    [InlineData("{\"choices\":[{\"packageId\":\"Test.Lib\",\"name\":\"Test.Lib.One\"}]}")]
    [InlineData("{\"upgradeStable\":\"true\"}")]
    [InlineData("{\"allowRemoval\":true}")]
    [InlineData("""{"manifest":{"id":"Test.Lib","version":"1.0.0","authors":"test"}}""")]
    [InlineData("""{"manifest":{"id":"Test.Lib","version":"1.0.0","authors":"test","description":"example","directory":"other"}}""")]
    [InlineData("""{"manifests":[{"id":"Test.Lib","version":"1.0.0","authors":"test","description":"example","directory":"other"}]}""")]
    [InlineData("""{"manifests":[{"id":"Test.Lib","version":"1.0.0","description":"example"}]}""")]
    [InlineData("""{"suggestedPackageAuthors":{"Test.Lib":"test"}}""")]
    [InlineData("""{"suggestedPackageDescriptions":{"Test.Lib":"test"}}""")]
    [InlineData("""{"manifestChanges":["icon"]}""")]
    [InlineData("""{"manifest":{"id":"Test.Lib","version":"1.0.0","authors":"test","description":"example","icon":"/icon.png"}}""")]
    public async Task LocalUdfExportRejectsInvalidOptions(string json)
    {
        Directory.CreateDirectory(root);
        var user = Path.Combine(root, "user");
        var request = Path.Combine(root, "options.json");
        await File.WriteAllTextAsync(request, json);
        var rejected = await Assert.ThrowsAsync<AppException>(() => CliBusinessCommands.RunAsync(
            ["udf", "local", "export-preview", "--directory", root, "--request", "options.json"], user,
            NullLoggerFactory.Instance, default, workingDirectory: root));
        Assert.Equal("INVALID_ARGUMENT", rejected.Code);
        await using var runtime = new McpBusinessRuntime(false, user, NullLoggerFactory.Instance);
        var options = JsonSerializer.Deserialize<JsonElement>(json);
        AssertError(await CallAsync(runtime, "udf_local_export_preview", new { directory = root, options }), "INVALID_ARGUMENT");
        Assert.False(Directory.Exists(user));
    }

    /// <summary>空目录须先完成清单预览. 已有包不能作为新包重新初始化, 仅显式确认可重写所有无变化的受管文件.</summary>
    [Fact]
    public async Task LocalUdfExportCreatesManifestOnlyFromACompletedPreview()
    {
        var directory = Directory.CreateDirectory(Path.Combine(root, "new-package")).FullName;
        var user = Path.Combine(root, "user");
        await using var runtime = new McpBusinessRuntime(true, user, NullLoggerFactory.Instance);
        var definition = new
        {
            schemaVersion = 1,
            name = "Test.Lib.X",
            version = "1.0.0",
            tmdl = "function 'Test.Lib.X' = () => 42",
            description = "示例函数",
            dependencies = Array.Empty<object>()
        };
        Success(await CallAsync(runtime, "udf_local_create", new { definition }));
        var prompt = Success(await CallAsync(runtime, "udf_local_export_preview", new { directory }));
        Assert.True(prompt.GetProperty("needsManifest").GetBoolean());
        AssertError(await CallAsync(runtime, "udf_local_export", new { directory, digest = prompt.GetProperty("digest") }), "UDF_EXPORT_MANIFEST");
        var manifest = new { id = "Test.Lib", version = "2.0.0", authors = "test", description = "新包" };
        var mixed = new { manifest, manifests = new[] { manifest } };
        AssertError(await CallAsync(runtime, "udf_local_export_preview", new { directory, options = mixed }), "UDF_EXPORT_OPTIONS");
        var request = Path.Combine(root, "mixed.json");
        await File.WriteAllTextAsync(request, JsonSerializer.Serialize(mixed));
        var rejected = await Assert.ThrowsAsync<AppException>(() => CliBusinessCommands.RunAsync(
            ["udf", "local", "export-preview", "--directory", directory, "--request", request], user, NullLoggerFactory.Instance, default));
        Assert.Equal("UDF_EXPORT_OPTIONS", rejected.Code);
        var subfolder = Success(await CallAsync(runtime, "udf_local_export_preview", new { directory, options = new { mixed.manifests } }));
        Assert.Contains("Test.Lib/src/manifest.daxlib", subfolder.GetProperty("files").EnumerateArray().Select(file => file.GetString()));
        var options = new { manifest };
        var ready = Success(await CallAsync(runtime, "udf_local_export_preview", new { directory, options }));
        Assert.False(ready.GetProperty("needsManifest").GetBoolean());
        Assert.Empty(ready.GetProperty("overwriteFiles").EnumerateArray());
        Assert.Contains("CHANGELOG.md", ready.GetProperty("files").EnumerateArray().Select(file => file.GetString()));
        var write = new { directory, options, digest = ready.GetProperty("digest") };
        await using (var reader = new McpBusinessRuntime(false, user, NullLoggerFactory.Instance))
            AssertError(await CallAsync(reader, "udf_local_export", write), "MCP_WRITE_DISABLED");
        Assert.Empty(Directory.EnumerateFileSystemEntries(directory));
        Success(await CallAsync(runtime, "udf_local_export", write));
        var path = Path.Combine(directory, "src/manifest.daxlib");
        var text = await File.ReadAllTextAsync(path);
        Assert.Equal(manifest.version, JsonSerializer.Deserialize<JsonElement>(text).GetProperty("version").GetString());
        Assert.Contains(definition.name, await File.ReadAllTextAsync(Path.Combine(directory, "src/lib/functions.tmdl")));
        AssertError(await CallAsync(runtime, "udf_local_export", new { directory, options, write.digest, allowOverwrite = true }), "UDF_EXPORT_CHANGED");
        Assert.Equal(text, await File.ReadAllTextAsync(path));

        // 既有更新日志不属于重写范围. 为全部文件设置确定的旧时间, 检查提交动作以及内容是否保持不变.
        var changelog = Path.Combine(directory, "CHANGELOG.md");
        Assert.True(File.Exists(changelog));
        await File.WriteAllTextAsync(changelog, "手工维护的更新日志");
        var stamp = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var before = Directory.GetFiles(directory, "*", SearchOption.AllDirectories).ToDictionary(file => file, File.ReadAllBytes);
        foreach (var file in before.Keys) File.SetLastWriteTimeUtc(file, stamp);
        var same = Success(await CallAsync(runtime, "udf_local_export_preview", new { directory }));
        Assert.True(JsonElement.DeepEquals(same.GetProperty("files"), same.GetProperty("unchangedFiles")));
        Assert.Empty(same.GetProperty("overwriteFiles").EnumerateArray());
        Assert.Empty(Assert.Single(same.GetProperty("packages").EnumerateArray()).GetProperty("manifestChanges").EnumerateArray());
        var files = same.GetProperty("files").EnumerateArray().Select(file => file.GetString()).ToArray();
        Assert.Contains("src/manifest.daxlib", files);
        Assert.Contains("manifest.lock.json", files);
        Assert.DoesNotContain("CHANGELOG.md", files);
        Success(await CallAsync(runtime, "udf_local_export", new { directory, digest = same.GetProperty("digest") }));
        foreach (var file in before.Keys) Assert.Equal(stamp, File.GetLastWriteTimeUtc(file));

        var fresh = await CliBusinessCommands.RunAsync(["udf", "local", "export-preview", "--directory", directory], user, NullLoggerFactory.Instance, default);
        var digest = JsonSerializer.SerializeToElement(fresh, JsonSerializerOptions.Web).GetProperty("digest").GetString()!;
        await CliBusinessCommands.RunAsync(["udf", "local", "export", "--directory", directory, "--digest", digest, "--allow-overwrite"],
            user, NullLoggerFactory.Instance, default);
        foreach (var (file, bytes) in before)
        {
            Assert.Equal(bytes, await File.ReadAllBytesAsync(file));
            if (file == changelog) Assert.Equal(stamp, File.GetLastWriteTimeUtc(file));
            else Assert.NotEqual(stamp, File.GetLastWriteTimeUtc(file));
        }
    }

    /// <summary>验证隔离仓库的预览、覆盖和回执. 过期摘要、未确认覆盖及未满足的依赖均在提交前拒绝.</summary>
    [Fact]
    public async Task LocalUdfExportChecksDigestOverwriteAndReceipts()
    {
        var repository = Path.Combine(root, "DAX Lib 仓库");
        var directory = Path.Combine(repository, "Test.Lib");
        var user = Path.Combine(root, "user");
        var src = Path.Combine(directory, "src");
        var manifest = Path.Combine(src, "manifest.daxlib");
        var functions = Path.Combine(src, "lib", "functions.tmdl");
        var readme = Path.Combine(src, "README.md");
        Directory.CreateDirectory(Path.Combine(src, "lib"));
        const string metadata = """{"id":"Test.Lib","version":"1.0.0","authors":"test","description":"test","readme":"/README.md"}""";
        await File.WriteAllTextAsync(manifest, metadata);
        await File.WriteAllTextAsync(functions, "function 'Test.Lib.Old' = () => 0");
        await using var runtime = new McpBusinessRuntime(true, user, NullLoggerFactory.Instance);
        var definition = new
        {
            schemaVersion = 1,
            name = "Test.Lib.Example",
            version = "1.0.0",
            tmdl = "function 'Test.Lib.Example' = () => 42",
            description = "示例返回 42",
            dependencies = Array.Empty<object>()
        };
        var entry = Success(await CallAsync(runtime, "udf_local_create", new { definition }));
        var dependency = new
        {
            source = "local",
            packageId = entry.GetProperty("id"),
            baseline = entry.GetProperty("baseline"),
            definition.version,
            function = definition.name
        };
        var caller = definition with
        {
            name = "Test.Library.Other",
            tmdl = "function 'Test.Library.Other' = () => Test.Lib.Example ()",
            dependencies = [dependency]
        };
        Success(await CallAsync(runtime, "udf_local_create", new { definition = caller }));
        var preview = Success(await CallAsync(runtime, "udf_local_export_preview", new { directory }));
        Assert.Empty(preview.GetProperty("suggestedPackageIds").EnumerateArray());
        var package = Assert.Single(preview.GetProperty("packages").EnumerateArray());
        Assert.Equal("Test.Lib", package.GetProperty("packageId").GetString());
        Assert.Equal(definition.name, Assert.Single(package.GetProperty("functions").EnumerateArray()).GetProperty("name").GetString());
        Assert.Equal("src/lib/functions.tmdl", Assert.Single(preview.GetProperty("overwriteFiles").EnumerateArray()).GetString());
        Assert.False(File.Exists(readme));
        var digest = preview.GetProperty("digest").GetString()!;
        AssertError(await CallAsync(runtime, "udf_local_export", new { directory, digest }), "UDF_EXPORT_OVERWRITE_REQUIRED");
        Assert.Equal("function 'Test.Lib.Old' = () => 0", await File.ReadAllTextAsync(functions));
        await File.WriteAllTextAsync(functions, "function 'Test.Lib.Updated' = () => 1");
        AssertError(await CallAsync(runtime, "udf_local_export", new { directory, digest, allowOverwrite = true }), "UDF_EXPORT_CHANGED");
        Assert.Equal("function 'Test.Lib.Updated' = () => 1", await File.ReadAllTextAsync(functions));
        Assert.False(File.Exists(readme));
        var fresh = Success(await CallAsync(runtime, "udf_local_export_preview", new { directory }));
        Success(await CallAsync(runtime, "udf_local_export", new { directory, digest = fresh.GetProperty("digest"), allowOverwrite = true }));
        var exported = await File.ReadAllTextAsync(functions);
        Assert.Contains(definition.name, exported);
        Assert.DoesNotContain(caller.name, exported);
        Assert.Contains("__PLACEHOLDER_PACKAGE_ID__", exported);
        Assert.Contains("__PLACEHOLDER_PACKAGE_VERSION__", exported);
        Assert.Contains(definition.name, await File.ReadAllTextAsync(readme));
        Assert.Contains(definition.description, await File.ReadAllTextAsync(Path.Combine(directory, "docs/functions/Test.Lib.Example.md")));
        Assert.True(File.Exists(Path.Combine(directory, "functions.lock.json")));

        // CLI 选择两个包的共同父目录. 相似前缀的调用方需单独发布并声明依赖.
        var second = Path.Combine(repository, "Test.Library", "src");
        Directory.CreateDirectory(Path.Combine(second, "lib"));
        await File.WriteAllTextAsync(Path.Combine(second, "manifest.daxlib"), metadata.Replace("Test.Lib", "Test.Library"));
        var callerReadme = Path.Combine(second, "README.md");
        await File.WriteAllTextAsync(callerReadme, "手工编辑");
        var plan = await CliBusinessCommands.RunAsync(["udf", "local", "export-preview", "--directory", repository], user, NullLoggerFactory.Instance, default);
        var cli = JsonSerializer.SerializeToElement(plan, JsonSerializerOptions.Web);
        var callerPackage = cli.GetProperty("packages").EnumerateArray().Single(p => p.GetProperty("packageId").GetString() == "Test.Library");
        Assert.Equal(["Test.Lib", "Test.Library"], callerPackage.GetProperty("installationOrder").EnumerateArray()
            .Select(step => step.GetProperty("packageId").GetString()));
        var both = Success(await CallAsync(runtime, "udf_local_export_preview", new { directory = repository }));
        Assert.Equal(cli.GetProperty("digest").GetString(), both.GetProperty("digest").GetString());
        Assert.True(both.GetProperty("packages").EnumerateArray().Single(p => p.GetProperty("packageId").GetString() == "Test.Lib")
            .GetProperty("candidates")[0].GetProperty("autoIncluded").GetBoolean());
        Assert.Equal(definition.name, Assert.Single(callerPackage.GetProperty("prerequisites").EnumerateArray()).GetProperty("name").GetString());
        Assert.Contains("Test.Lib/src/lib/functions.tmdl", cli.GetProperty("unchangedFiles").EnumerateArray().Select(file => file.GetString()));
        Assert.Equal("Test.Library/src/README.md", Assert.Single(cli.GetProperty("overwriteFiles").EnumerateArray()).GetString());
        string[] args = ["udf", "local", "export", "--directory", repository, "--digest", cli.GetProperty("digest").GetString()!];
        var denied = await Assert.ThrowsAsync<AppException>(() => CliBusinessCommands.RunAsync(args, user, NullLoggerFactory.Instance, default));
        Assert.Equal("UDF_EXPORT_OVERWRITE_REQUIRED", denied.Code);
        Assert.Equal("手工编辑", await File.ReadAllTextAsync(callerReadme));
        var callerFile = Path.Combine(second, "lib", "functions.tmdl");
        Assert.False(File.Exists(callerFile));
        await CliBusinessCommands.RunAsync([.. args, "--allow-overwrite"], user, NullLoggerFactory.Instance, default);
        Assert.Contains(caller.name, await File.ReadAllTextAsync(callerFile));
        Assert.Equal(exported, await File.ReadAllTextAsync(functions));
        Assert.StartsWith("手工编辑", await File.ReadAllTextAsync(callerReadme));
        Assert.Equal(metadata, await File.ReadAllTextAsync(manifest));

        // 同一包内明确排除被引用函数, 预览仍列出冲突并允许修正, 写入则必须拒绝.
        var nested = caller with { name = "Test.Lib.Nested", tmdl = "function 'Test.Lib.Nested' = () => Test.Lib.Example ()" };
        Success(await CallAsync(runtime, "udf_local_create", new { definition = nested }));
        var options = new
        {
            upgradeStable = true,
            choices = new[] { new { packageId = "Test.Lib", definition.name, version = "" } }
        };
        var blocked = Success(await CallAsync(runtime, "udf_local_export_preview", new { directory, options }));
        var issue = Assert.Single(blocked.GetProperty("issues").EnumerateArray());
        Assert.Equal("excluded", issue.GetProperty("code").GetString());
        Assert.Equal(nested.name, issue.GetProperty("name").GetString());
        Assert.Contains(definition.name, issue.GetProperty("detail").GetString());
        AssertError(await CallAsync(runtime, "udf_local_export", new
        {
            directory,
            options,
            digest = blocked.GetProperty("digest"),
            allowOverwrite = true,
            allowRemoval = true
        }), "UDF_EXPORT_SELECTION");
        Assert.Equal(exported, await File.ReadAllTextAsync(functions));
        var records = new ExecutionJournal(user).List().Select(item => item.Record).Where(record => record.Method == "udf_local_export").ToArray();
        Assert.Equal(2, records.Count(record => record is { State: "completed", CommitStarted: true }));
        Assert.Equal(4, records.Count(record => record is { State: "not_committed", CommitStarted: false }));
    }
}
