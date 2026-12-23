// FilePath    : pbi-utils\tests\PbiUtils.Cli.Tests\McpBusinessTests.UdfExport.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 通过隔离的真实 CLI、MCP stdio 和后台验证 DAX Lib 导出选择与独立权限.

using System.Text.Json;
using Xunit;

namespace PbiUtils.Cli.Tests;

public sealed partial class McpBusinessTests
{
    /// <summary>CLI 明确选择预发行版并在原说明前置索引, MCP 复核锁定后升级, 两端均需独立确认移除.</summary>
    [Fact]
    public async Task LocalUdfExportUsesReviewedVersionsAndRemovalConsent()
    {
        const string packageId = "Test.Export";
        const string pinned = "Test.Export.Pinned";
        const string other = "Test.Export.Other";
        const string added = "Test.Export.Added";
        var directory = Path.Combine(root, "导出目录");
        var readme = Path.Combine(directory, "src/README.md");
        var functions = Path.Combine(directory, "src/lib/functions.tmdl");
        var docs = Path.Combine(directory, "docs/functions");
        Directory.CreateDirectory(Path.Combine(directory, "src/lib"));
        await File.WriteAllTextAsync(Path.Combine(directory, "src/manifest.daxlib"),
            """{"id":"Test.Export","version":"1.0.0","authors":"test","description":"test","readme":"/README.md"}""");
        await File.WriteAllTextAsync(readme, "作者说明");
        var request = Path.Combine(root, "选项.json");
        var entries = new List<JsonElement>();
        await using var client = new McpWireClient("--allow-write");
        try
        {
            await CreateAsync(pinned, "1.0.0-rc.1", 11);
            await CreateAsync(pinned, "2.0.0", 22);
            await CreateAsync(other, "1.0.0", 33);
            var choices = new[] { new { packageId, name = pinned, version = "1.0.0-rc.1" } };
            await File.WriteAllTextAsync(request, JsonSerializer.Serialize(new { upgradeStable = true, choices, indexPosition = "prepend" }));
            await CliAsync("export-preview", "INVALID_ARGUMENT", "--allow-removal");
            var initial = await CliAsync("export-preview");
            Assert.Empty(initial.GetProperty("issues").EnumerateArray());
            Assert.Equal("prepend", Assert.Single(initial.GetProperty("packages").EnumerateArray()).GetProperty("indexMode").GetString());
            var digest = initial.GetProperty("digest").GetString()!;
            await CliAsync("export", null, "--digest", digest, "--allow-overwrite");
            Assert.Contains("=> 11", await File.ReadAllTextAsync(functions));
            Assert.EndsWith("作者说明", (await File.ReadAllTextAsync(readme)).TrimEnd());

            await CreateAsync(added, "1.0.0", 44);
            var locked = await ToolAsync(client, "udf_local_export_preview", new { directory });
            var package = Assert.Single(locked.GetProperty("packages").EnumerateArray());
            var current = package.GetProperty("functions").EnumerateArray().ToDictionary(f => f.GetProperty("name").GetString()!);
            Assert.Equal("1.0.0-rc.1", current[pinned].GetProperty("version").GetString());
            Assert.DoesNotContain(added, current.Keys);
            var candidate = Assert.Single(package.GetProperty("candidates").EnumerateArray(), item => item.GetProperty("name").GetString() == pinned);
            Assert.Equal("2.0.0", candidate.GetProperty("latestStable").GetString());
            Assert.Contains(pinned, package.GetProperty("indexMarkdown").GetString());

            var options = new { upgradeStable = true, choices = new[] { new { packageId, name = other, version = "" } } };
            var upgrade = await ToolAsync(client, "udf_local_export_preview", new { directory, options });
            Assert.Equal($"docs/functions/{other}.md", Assert.Single(upgrade.GetProperty("removedFiles").EnumerateArray()).GetString());
            var write = new { directory, options, digest = upgrade.GetProperty("digest"), allowOverwrite = true, allowRemoval = true };
            await using (var reader = new McpWireClient())
            {
                var preview = await ToolAsync(reader, "udf_local_export_preview", new { directory, options });
                Assert.Empty(preview.GetProperty("issues").EnumerateArray());
                Assert.Equal("MCP_WRITE_DISABLED", await ToolErrorAsync(reader, "udf_local_export", write with { digest = preview.GetProperty("digest") }));
            }
            Assert.Equal("UDF_EXPORT_CHANGED", await ToolErrorAsync(client, "udf_local_export", write with { digest = locked.GetProperty("digest") }));
            Assert.Equal("UDF_EXPORT_OVERWRITE_REQUIRED", await ToolErrorAsync(client, "udf_local_export", write with { allowOverwrite = false }));
            Assert.Equal("UDF_EXPORT_REMOVAL_REQUIRED", await ToolErrorAsync(client, "udf_local_export", write with { allowRemoval = false }));
            Assert.True(File.Exists(Path.Combine(docs, other + ".md")));
            await ToolAsync(client, "udf_local_export", write);
            Assert.False(File.Exists(Path.Combine(docs, other + ".md")));
            var upgraded = await File.ReadAllTextAsync(functions);
            Assert.Contains("=> 22", upgraded);
            Assert.Contains(added, upgraded);
            Assert.DoesNotContain(other, upgraded);
            Assert.EndsWith("作者说明", (await File.ReadAllTextAsync(readme)).TrimEnd());

            await File.WriteAllTextAsync(request, JsonSerializer.Serialize(new { choices = new[] { new { packageId, name = pinned, version = "" } } }));
            var removal = await CliAsync("export-preview");
            digest = removal.GetProperty("digest").GetString()!;
            await CliAsync("export", "UDF_EXPORT_REMOVAL_REQUIRED", "--digest", digest, "--allow-overwrite");
            Assert.Equal(upgraded, await File.ReadAllTextAsync(functions));
            await CliAsync("export", null, "--digest", digest, "--allow-overwrite", "--allow-removal");
            Assert.False(File.Exists(Path.Combine(docs, pinned + ".md")));
            Assert.True(File.Exists(Path.Combine(docs, added + ".md")));
        }
        finally
        {
            foreach (var entry in entries)
                await ToolAsync(client, "udf_local_delete", new { id = entry.GetProperty("id"), baseline = entry.GetProperty("baseline"), confirm = true });
        }

        // 仅登记本用例通过协议创建的确切身份和基线, 删除失败须使测试失败.
        async Task CreateAsync(string name, string version, int body)
        {
            var definition = new
            {
                schemaVersion = 1,
                name,
                version,
                tmdl = $"function '{name}' = () => {body}",
                description = name + " " + version,
                dependencies = Array.Empty<object>()
            };
            entries.Add(await ToolAsync(client, "udf_local_create", new { definition }));
        }

        // 使用和全局帮助一致的参数, 逐次核对进程退出码和 JSON 业务结果.
        async Task<JsonElement> CliAsync(string action, string? expectedError = null, params string[] flags)
        {
            var (code, output, _) = await CliTests.Run(CliTests.Executable,
                ["udf", "local", action, "--directory", directory, "--request", request, "--json", .. flags]);
            var response = JsonSerializer.Deserialize<JsonElement>(output);
            if (expectedError is null)
            {
                Assert.Equal(0, code);
                Assert.True(response.GetProperty("ok").GetBoolean(), output);
                return response.GetProperty("data");
            }
            Assert.NotEqual(0, code);
            Assert.False(response.GetProperty("ok").GetBoolean(), output);
            Assert.Equal(expectedError, response.GetProperty("error").GetProperty("code").GetString());
            return response;
        }
    }
}
