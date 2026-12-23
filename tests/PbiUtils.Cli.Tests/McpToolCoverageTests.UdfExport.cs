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
    /// <summary>预览与写入共用严格的选择结构. 选项不能用缺少版本代替排除, 也不能夹带写入授权.</summary>
    /// <param name="json">CLI 选项文件和 MCP options 使用的相同错误输入.</param>
    [Theory]
    [InlineData("{\"choices\":[{\"packageId\":\"Test.Lib\",\"name\":\"Test.Lib.One\"}]}")]
    [InlineData("{\"upgradeStable\":\"true\"}")]
    [InlineData("{\"allowRemoval\":true}")]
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
        Assert.Equal("dependency", issue.GetProperty("code").GetString());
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
