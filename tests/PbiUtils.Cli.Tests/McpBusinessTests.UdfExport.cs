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
    /// <summary>CLI 导出预发行版, MCP 保留旧版并自动选择新增稳定函数. 两端核验排除、批量升级、独立移除确认和增量添加子包.</summary>
    [Fact]
    public async Task LocalUdfExportUsesReviewedVersionsAndRemovalConsent()
    {
        const string packageId = "Test.Export";
        const string pinned = "Test.Export.Pinned";
        const string other = "Test.Export.Other";
        const string added = "Test.Export.Added";
        const string prerelease = "Test.Export.PreviewOnly";
        var directory = Path.Combine(root, "导出目录");
        var readme = Path.Combine(directory, "src/README.md");
        var functions = Path.Combine(directory, "src/lib/functions.tmdl");
        var docs = Path.Combine(directory, "docs/functions");
        var manifestPath = Path.Combine(directory, "src/manifest.daxlib");
        Directory.CreateDirectory(Path.Combine(directory, "src"));
        await File.WriteAllTextAsync(readme, "作者说明");
        var request = Path.Combine(root, "选项.json");
        var entries = new List<JsonElement>();
        await using var client = new McpWireClient("--allow-write");
        try
        {
            await CreateAsync(pinned, "1.0.0-rc.1", 11);
            await CreateAsync(pinned, "2.0.0", 22, summary: "固定函数摘要");
            await CreateAsync(other, "1.0.0", 33, summary: "其他函数摘要");
            var choices = new[] { new { packageId, name = pinned, version = "1.0.0-rc.1" } };
            await File.WriteAllTextAsync(request, "{}");
            var empty = await CliAsync("export-preview");
            Assert.True(empty.GetProperty("needsManifest").GetBoolean());
            Assert.Equal(packageId, Assert.Single(empty.GetProperty("suggestedPackageIds").EnumerateArray()).GetString());
            Assert.Empty(empty.GetProperty("suggestedPackageAuthors").EnumerateObject());
            Assert.Empty(empty.GetProperty("suggestedPackageDescriptions").EnumerateObject());
            Assert.False(File.Exists(manifestPath));
            var manifest = new { id = packageId, version = "1.0.0", authors = "示例作者", description = "函数库示例" };
            var initialize = new { manifest, upgradeStable = true, choices, indexPosition = "prepend" };
            await File.WriteAllTextAsync(request, JsonSerializer.Serialize(initialize));
            await CliAsync("export-preview", "INVALID_ARGUMENT", "--allow-removal");
            var initial = await CliAsync("export-preview");
            Assert.False(initial.GetProperty("needsManifest").GetBoolean());
            Assert.Contains("src/manifest.daxlib", initial.GetProperty("files").EnumerateArray().Select(file => file.GetString()));
            Assert.Empty(initial.GetProperty("issues").EnumerateArray());
            Assert.Equal("prepend", Assert.Single(initial.GetProperty("packages").EnumerateArray()).GetProperty("indexMode").GetString());
            var digest = initial.GetProperty("digest").GetString()!;
            var reviewed = await ToolAsync(client, "udf_local_export_preview", new { directory, options = initialize });
            Assert.Equal(digest, reviewed.GetProperty("digest").GetString());
            Assert.Equal("UDF_EXPORT_CHANGED", await ToolErrorAsync(client, "udf_local_export", new
            {
                directory,
                options = initialize with { manifest = manifest with { authors = "其他作者" } },
                digest,
                allowOverwrite = true
            }));
            Assert.False(File.Exists(manifestPath));
            Assert.False(Directory.Exists(Path.Combine(directory, "src/lib")));
            Assert.Equal("作者说明", await File.ReadAllTextAsync(readme));
            await CliAsync("export", null, "--digest", digest, "--allow-overwrite");
            var originalManifest = await File.ReadAllTextAsync(manifestPath);
            var saved = JsonSerializer.Deserialize<JsonElement>(originalManifest);
            Assert.Equal(manifest.authors, saved.GetProperty("authors").GetString());
            Assert.Equal(manifest.description, saved.GetProperty("description").GetString());
            Assert.Contains("=> 11", await File.ReadAllTextAsync(functions));
            Assert.EndsWith("作者说明", (await File.ReadAllTextAsync(readme)).TrimEnd());

            // 同名新版本不会改动上次选择. 新函数优先取最新稳定版, 只有预发行版的函数须显式选择.
            await CreateAsync(other, "2.0.0", 34);
            await CreateAsync(added, "1.0.0", 44);
            await CreateAsync(added, "1.1.0", 45);
            await CreateAsync(added, "2.0.0-beta", 46);
            await CreateAsync(prerelease, "1.0.0-beta", 47);
            var locked = await ToolAsync(client, "udf_local_export_preview", new { directory });
            var package = Assert.Single(locked.GetProperty("packages").EnumerateArray());
            var current = package.GetProperty("functions").EnumerateArray().ToDictionary(f => f.GetProperty("name").GetString()!);
            Assert.Equal("1.0.0-rc.1", current[pinned].GetProperty("version").GetString());
            Assert.Equal("1.0.0", current[other].GetProperty("version").GetString());
            Assert.Equal("1.1.0", current[added].GetProperty("version").GetString());
            Assert.DoesNotContain(prerelease, current.Keys);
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
            Assert.Contains("=> 45", upgraded);
            Assert.DoesNotContain(prerelease, upgraded);
            Assert.DoesNotContain(other, upgraded);
            Assert.EndsWith("作者说明", (await File.ReadAllTextAsync(readme)).TrimEnd());

            await File.WriteAllTextAsync(request, JsonSerializer.Serialize(new { choices = new[] { new { packageId, name = pinned, version = "" } } }));
            var removal = await CliAsync("export-preview");
            Assert.Equal(added, Assert.Single(removal.GetProperty("packages")[0].GetProperty("functions").EnumerateArray()).GetProperty("name").GetString());
            digest = removal.GetProperty("digest").GetString()!;
            await CliAsync("export", "UDF_EXPORT_REMOVAL_REQUIRED", "--digest", digest, "--allow-overwrite");
            Assert.Equal(upgraded, await File.ReadAllTextAsync(functions));
            await CliAsync("export", null, "--digest", digest, "--allow-overwrite", "--allow-removal");
            Assert.False(File.Exists(Path.Combine(docs, pinned + ".md")));
            Assert.True(File.Exists(Path.Combine(docs, added + ".md")));
            Assert.Equal(originalManifest, await File.ReadAllTextAsync(manifestPath));
            // 两次导出分别排除其他函数. 默认同时保留这两次排除, 显式批量升级可重新纳入它们.
            var retained = await ToolAsync(client, "udf_local_export_preview", new { directory });
            Assert.Equal(added, Assert.Single(retained.GetProperty("packages")[0].GetProperty("functions").EnumerateArray()).GetProperty("name").GetString());
            await File.WriteAllTextAsync(request, JsonSerializer.Serialize(new { upgradeStable = true }));
            var allStable = await CliAsync("export-preview");
            var versions = allStable.GetProperty("packages")[0].GetProperty("functions").EnumerateArray()
                .ToDictionary(item => item.GetProperty("name").GetString()!, item => item.GetProperty("version").GetString());
            Assert.Equal("2.0.0", versions[pinned]);
            Assert.Equal("2.0.0", versions[other]);
            Assert.Equal("1.1.0", versions[added]);
            Assert.DoesNotContain(prerelease, versions.Keys);
            await VerifyNamespaceExportAsync();
        }
        finally
        {
            foreach (var entry in entries)
                await ToolAsync(client, "udf_local_delete", new { id = entry.GetProperty("id"), baseline = entry.GetProperty("baseline"), confirm = true });
        }

        // 仅登记本用例通过协议创建的确切身份和基线, 删除失败须使测试失败.
        async Task CreateAsync(string name, string version, int body, string authors = "", string summary = "", object? metadata = null)
        {
            var definition = new
            {
                schemaVersion = 1,
                name,
                version,
                tmdl = $"function '{name}' = () => {body}",
                description = name + " " + version,
                dependencies = Array.Empty<object>(),
                metadata = metadata ?? new { authors, description = summary, tags = "" }
            };
            entries.Add(await ToolAsync(client, "udf_local_create", new { definition }));
        }

        // 同名函数存在多个版本时预填最新稳定版的作者和摘要, 多函数包不预填说明. 最终清单采用本次填写的值.
        async Task VerifyNamespaceExportAsync()
        {
            await CreateAsync("Test.Color.Primary", "1.0.0", 55, "配色函数作者", "  返回主色\r\n用于图表  ");
            await CreateAsync("Test.Color.Primary", "2.0.0-beta", 56, "预发行作者", "预发行摘要");
            var cliRoot = Directory.CreateDirectory(Path.Combine(root, "cli")).FullName;
            var mcpRoot = Directory.CreateDirectory(Path.Combine(root, "mcp")).FullName;
            await File.WriteAllTextAsync(request, "{}");
            var cliPrompt = await ExportAsync(cliRoot, "export-preview");
            var prompt = await ToolAsync(client, "udf_local_export_preview", new { directory = mcpRoot });
            Assert.Equal(["Test.Color", packageId], prompt.GetProperty("suggestedPackageIds").EnumerateArray().Select(id => id.GetString()));
            foreach (var initial in new[] { cliPrompt, prompt })
            {
                var author = Assert.Single(initial.GetProperty("suggestedPackageAuthors").EnumerateObject());
                Assert.Equal("Test.Color", author.Name);
                Assert.Equal("配色函数作者", author.Value.GetString());
                var description = Assert.Single(initial.GetProperty("suggestedPackageDescriptions").EnumerateObject());
                Assert.Equal("Test.Color", description.Name);
                Assert.Equal("返回主色 用于图表", description.Value.GetString());
            }
            var manifests = new[]
            {
                new { id = packageId, version = "1.0.0", authors = "作者甲", description = "示例" },
                new { id = "Test.Color", version = "2.0.0", authors = "作者乙", description = "配色" }
            };
            var options = new { manifests };
            await File.WriteAllTextAsync(request, JsonSerializer.Serialize(options));
            var cli = await ExportAsync(cliRoot, "export-preview");
            var preview = await ToolAsync(client, "udf_local_export_preview", new { directory = mcpRoot, options });
            Assert.True(JsonElement.DeepEquals(cli.GetProperty("packages"), preview.GetProperty("packages")));
            Assert.Equal(2, preview.GetProperty("packages").GetArrayLength());
            Assert.Empty(Directory.EnumerateFileSystemEntries(cliRoot));
            Assert.Empty(Directory.EnumerateFileSystemEntries(mcpRoot));
            await ExportAsync(cliRoot, "export", null, "--digest", cli.GetProperty("digest").GetString()!);
            await ToolAsync(client, "udf_local_export", new { directory = mcpRoot, options, digest = preview.GetProperty("digest") });
            foreach (var target in new[] { cliRoot, mcpRoot })
            {
                Assert.False(Directory.Exists(Path.Combine(target, "src")));
                Assert.False(File.Exists(Path.Combine(target, "functions.lock.json")));
                foreach (var item in manifests)
                {
                    var src = Path.Combine(target, item.id, "src");
                    var saved = JsonSerializer.Deserialize<JsonElement>(await File.ReadAllTextAsync(Path.Combine(src, "manifest.daxlib")));
                    Assert.Equal(item.id, saved.GetProperty("id").GetString());
                    Assert.Equal(item.authors, saved.GetProperty("authors").GetString());
                    Assert.Equal(item.description, saved.GetProperty("description").GetString());
                    Assert.Equal(item.version, saved.GetProperty("version").GetString());
                    Assert.False(saved.TryGetProperty("projectUrl", out _));
                    Assert.False(saved.TryGetProperty("repositoryUrl", out _));
                    Assert.Contains(item.id + ".", await File.ReadAllTextAsync(Path.Combine(src, "lib/functions.tmdl")));
                }
            }
            await VerifyAdditionalPackageAsync(cliRoot, mcpRoot);
        }

        // 重新预览两个已存在子包的目录, 只填写新包清单, 确认后原两包的清单应逐字节不变.
        async Task VerifyAdditionalPackageAsync(string cliRoot, string mcpRoot)
        {
            var original = new[] { cliRoot, mcpRoot }
                .SelectMany(target => Directory.GetFiles(target, "manifest.daxlib", SearchOption.AllDirectories))
                .ToDictionary(path => path, File.ReadAllBytes);
            const string png = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=";
            var metadata = new
            {
                authors = "日期函数作者",
                description = "返回当天日期",
                tags = "Date",
                releaseNotes = "首次提供当天日期",
                repositoryUrl = "https://example.org/dates",
                iconDataUrl = "data:image/png;base64," + png
            };
            await CreateAsync("Test.Date.Today", "1.0.0", 66, metadata: metadata);
            await File.WriteAllTextAsync(request, "{}");
            var priorCli = await ExportAsync(cliRoot, "export-preview");
            var priorMcp = await ToolAsync(client, "udf_local_export_preview", new { directory = mcpRoot });
            var date = new { id = "Test.Date", version = "3.0.0", authors = "作者丙", description = "日期" };
            foreach (var prior in new[] { priorCli, priorMcp })
            {
                Assert.False(prior.GetProperty("needsManifest").GetBoolean());
                Assert.Equal(2, prior.GetProperty("packages").GetArrayLength());
                Assert.Equal(date.id, Assert.Single(prior.GetProperty("suggestedPackageIds").EnumerateArray()).GetString());
                var author = Assert.Single(prior.GetProperty("suggestedPackageAuthors").EnumerateObject());
                Assert.Equal(date.id, author.Name);
                Assert.Equal("日期函数作者", author.Value.GetString());
                var description = Assert.Single(prior.GetProperty("suggestedPackageDescriptions").EnumerateObject());
                Assert.Equal(date.id, description.Name);
                Assert.Equal("返回当天日期", description.Value.GetString());
            }
            var options = new { manifests = new[] { date } };
            Assert.Equal("UDF_EXPORT_CHANGED", await ToolErrorAsync(client, "udf_local_export_preview",
                new { directory = mcpRoot, options = new { manifest = date } }));
            Assert.Equal("UDF_EXPORT_CHANGED", await ToolErrorAsync(client, "udf_local_export_preview",
                new { directory = mcpRoot, options = new { manifests = new[] { date with { id = packageId } } } }));
            await File.WriteAllTextAsync(request, JsonSerializer.Serialize(options));
            var cli = await ExportAsync(cliRoot, "export-preview");
            var mcp = await ToolAsync(client, "udf_local_export_preview", new { directory = mcpRoot, options });
            Assert.True(JsonElement.DeepEquals(cli.GetProperty("packages"), mcp.GetProperty("packages")));
            Assert.Equal(3, mcp.GetProperty("packages").GetArrayLength());
            var addedPackage = Assert.Single(mcp.GetProperty("packages").EnumerateArray(), package => package.GetProperty("packageId").GetString() == date.id);
            var changes = addedPackage.GetProperty("manifestChanges").EnumerateArray().Select(field => field.GetString()).ToArray();
            foreach (var field in new[] { "tags", "releaseNotes", "projectUrl", "repositoryUrl", "icon" }) Assert.Contains(field, changes);
            Assert.True(JsonElement.DeepEquals(cli.GetProperty("files"), mcp.GetProperty("files")));
            var files = cli.GetProperty("files").EnumerateArray().Select(file => file.GetString()).ToArray();
            foreach (var path in new[] { "src/manifest.daxlib", "src/icon.png", "manifest.lock.json", "CHANGELOG.md" })
                Assert.Contains(date.id + "/" + path, files);
            Assert.Equal(date.id, Assert.Single(mcp.GetProperty("suggestedPackageIds").EnumerateArray()).GetString());
            Assert.Equal("UDF_EXPORT_CHANGED", await ToolErrorAsync(client, "udf_local_export",
                new { directory = mcpRoot, options, digest = priorMcp.GetProperty("digest") }));
            Assert.False(Directory.Exists(Path.Combine(mcpRoot, date.id)));
            await ExportAsync(cliRoot, "export", null, "--digest", cli.GetProperty("digest").GetString()!);
            await ToolAsync(client, "udf_local_export", new { directory = mcpRoot, options, digest = mcp.GetProperty("digest") });
            foreach (var target in new[] { cliRoot, mcpRoot })
            {
                var src = Path.Combine(target, date.id, "src");
                var saved = JsonSerializer.Deserialize<JsonElement>(await File.ReadAllTextAsync(Path.Combine(src, "manifest.daxlib")));
                Assert.Equal(date.id, saved.GetProperty("id").GetString());
                Assert.Equal(date.authors, saved.GetProperty("authors").GetString());
                Assert.Equal(date.description, saved.GetProperty("description").GetString());
                Assert.Equal(metadata.tags, saved.GetProperty("tags").GetString());
                Assert.Contains(metadata.releaseNotes, saved.GetProperty("releaseNotes").GetString());
                Assert.Equal(metadata.repositoryUrl, saved.GetProperty("repositoryUrl").GetString());
                Assert.Equal(metadata.repositoryUrl, saved.GetProperty("projectUrl").GetString());
                Assert.Equal("/icon.png", saved.GetProperty("icon").GetString());
                Assert.Equal(Convert.FromBase64String(png), await File.ReadAllBytesAsync(Path.Combine(src, "icon.png")));
                Assert.True(File.Exists(Path.Combine(target, date.id, "manifest.lock.json")));
                Assert.True(File.Exists(Path.Combine(target, date.id, "CHANGELOG.md")));
                Assert.Contains("Test.Date.Today", await File.ReadAllTextAsync(Path.Combine(src, "lib/functions.tmdl")));
            }
            foreach (var (path, bytes) in original) Assert.Equal(bytes, await File.ReadAllBytesAsync(path));
        }

        // 同一单包内的所有版本选择都复用最初的根目录.
        Task<JsonElement> CliAsync(string action, string? expectedError = null, params string[] flags)
            => ExportAsync(directory, action, expectedError, flags);

        // 使用和全局帮助一致的参数, 逐次核对进程退出码和 JSON 业务结果.
        async Task<JsonElement> ExportAsync(string target, string action, string? expectedError = null, params string[] flags)
        {
            var (code, output, _) = await CliTests.Run(CliTests.Executable,
                ["udf", "local", action, "--directory", target, "--request", request, "--json", .. flags]);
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
