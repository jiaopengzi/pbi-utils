// FilePath    : pbi-utils\tests\PbiUtils.Cli.Tests\McpToolCoverageTests.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 用显式全工具用例验证发现完整性、只读业务和服务端权限, 文件写入限独占临时目录.

using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol.Protocol;
using PbiUtils.Cli.Mcp;
using PbiUtils.Infrastructure.Commands;
using PbiUtils.Infrastructure.Mcp;
using Xunit;

namespace PbiUtils.Cli.Tests;

/// <summary>自动门禁不启动桌面; 桌面业务同一清单由 mcp-background-smoke -AllTools 通过真实 IPC 验收.</summary>
public sealed partial class McpToolCoverageTests : IDisposable
{
    private static readonly string[] Categories = ["success", "write-denied", "input-rejected", "prerequisite-rejected"];
    private readonly string root = Path.Combine(Path.GetTempPath(), "pbi-mcp-coverage-" + Guid.NewGuid().ToString("N"));

    /// <summary>同一工程上各计划独立持有 Config, 丢弃、到期及错误摘要不会破坏其他客户端或同一客户端的有效计划.</summary>
    [Fact]
    public async Task ConfigAssetsSurviveOtherPlansBeingDiscardedOrExpiring()
    {
        var clock = new PlanClock();
        var user = Path.Combine(root, "user");
        await using var owner = new McpBusinessRuntime(true, user, NullLoggerFactory.Instance, planClock: clock);
        await using var other = new McpBusinessRuntime(true, user, NullLoggerFactory.Instance);
        var fixture = await CreateFixtureAsync();
        var project = Path.Combine(fixture, "test.pbip");
        var config = Path.Combine(fixture, "pbi-utils", "config.json");
        var baseline = Success(await CallAsync(owner, "project_inspect", new { project })).GetProperty("baselineId").GetString();
        var request = new
        {
            measuresMode = "config",
            measures = new[] { new { name = "Caption", value = "Frozen", dataCategory = "Uncategorized", enabled = true, description = "", displayFolder = "" } }
        };
        var input = new { project, baseline, request };
        var expires = Success(await CallAsync(owner, "configuration_plan", input));
        clock.Now += TimeSpan.FromMinutes(1);
        var discarded = Success(await CallAsync(owner, "configuration_plan", input));
        var active = Success(await CallAsync(owner, "configuration_plan", input));
        var activeId = active.GetProperty("planId").GetString();
        var approved = new { planId = activeId, approve = active.GetProperty("digest").GetString() };
        Assert.False(Success(await CallAsync(other, "configuration_discard", new { id = activeId })).GetProperty("discarded").GetBoolean());
        AssertError(await CallAsync(other, "configuration_apply", approved), "PLAN_NOT_FOUND");
        Assert.True(Success(await CallAsync(owner, "configuration_discard", new { id = discarded.GetProperty("planId") })).GetProperty("discarded").GetBoolean());
        AssertError(await CallAsync(owner, "configuration_apply", new { planId = discarded.GetProperty("planId"), approve = discarded.GetProperty("digest") }), "PLAN_NOT_FOUND");
        AssertError(await CallAsync(owner, "configuration_apply", new { planId = activeId, approve = "wrong" }), "APPROVAL_MISMATCH");
        clock.Now = expires.GetProperty("expiresAt").GetDateTimeOffset();
        AssertError(await CallAsync(owner, "configuration_apply", new { planId = expires.GetProperty("planId"), approve = expires.GetProperty("digest") }), "PLAN_EXPIRED");
        Assert.False(File.Exists(config));
        Assert.Equal(baseline, Success(await CallAsync(other, "project_inspect", new { project })).GetProperty("baselineId").GetString());
        Success(await CallAsync(owner, "configuration_apply", approved));
        using var stored = JsonDocument.Parse(await File.ReadAllBytesAsync(config));
        var row = Assert.Single(stored.RootElement.GetProperty("MeasureTemplates").EnumerateArray());
        Assert.Equal("Caption", row.GetProperty("name").GetString());
        Assert.Equal("Frozen", row.GetProperty("value").GetString());
        AssertError(await CallAsync(owner, "configuration_apply", approved), "PLAN_NOT_FOUND");
    }

    /// <summary>以确定的 UTC 时刻触达本客户端计划过期边界, 不修改系统时钟.</summary>
    private sealed class PlanClock : TimeProvider
    {
        internal DateTimeOffset Now { get; set; } = DateTimeOffset.UnixEpoch;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    /// <summary>从仓库机器契约读取显式用例; 未找到仓库或 JSON 无效时让测试失败.</summary>
    public static TheoryData<string, string> Cases()
    {
        var data = new TheoryData<string, string>();
        foreach (var item in ReadCases()) data.Add(item.GetProperty("name").GetString()!, item.GetRawText());
        return data;
    }

    /// <summary>返回独立 JSON 用例, 文档关闭后内容继续有效.</summary>
    internal static JsonElement[] ReadCases()
    {
        using var document = JsonDocument.Parse(File.ReadAllBytes(Contract("mcp-tool-cases.json")));
        return [.. document.RootElement.GetProperty("cases").EnumerateArray().Select(item => item.Clone())];
    }

    /// <summary>新增、移除、重名工具和权限变化必须更新人工维护的用例, 不从产品标记推导测试预期.</summary>
    [Fact]
    public async Task ManifestExactlyMatchesDiscoveryAndPermissions()
    {
        await using var runtime = new McpBusinessRuntime(false, root, NullLoggerFactory.Instance);
        var cases = ReadCases();
        Assert.Equal(cases.Length, cases.Select(item => item.GetProperty("name").GetString()).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(runtime.Tools.Select(tool => tool.Name).Order(StringComparer.Ordinal), cases.Select(item => item.GetProperty("name").GetString()).Order(StringComparer.Ordinal));
        foreach (var item in cases)
        {
            var tool = runtime.Tools.Single(tool => tool.Name == item.GetProperty("name").GetString());
            Assert.Equal(item.GetProperty("readOnly").GetBoolean(), tool.Annotations!.ReadOnlyHint);
            Assert.Contains(item.GetProperty("category").GetString(), Categories);
            Assert.False(string.IsNullOrWhiteSpace(item.GetProperty("note").GetString()));
            if (item.GetProperty("category").GetString() == "success")
            {
                Assert.Empty(item.GetProperty("errorCode").GetString()!);
                Assert.True(item.GetProperty("resultKind").GetString() == "array" || item.GetProperty("fields").GetArrayLength() > 0);
            }
            else Assert.NotEmpty(item.GetProperty("errorCode").GetString()!);
        }
    }

    /// <summary>每个实际写工具必须关联独立正向用例; 执行脚本进一步核验 TRX 中的精确方法和理论展开.</summary>
    [Fact]
    public async Task PositiveWriteManifestExactlyMatchesWritableDiscovery()
    {
        await using var runtime = new McpBusinessRuntime(false, root, NullLoggerFactory.Instance);
        using var document = JsonDocument.Parse(File.ReadAllBytes(Contract("mcp-write-cases.json")));
        var cases = document.RootElement.GetProperty("cases").EnumerateArray().ToArray();
        var names = cases.Select(item => item.GetProperty("name").GetString()).ToArray();
        Assert.Equal(names.Length, names.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(runtime.Tools.Where(tool => tool.Annotations!.ReadOnlyHint != true).Select(tool => tool.Name).Order(StringComparer.Ordinal), names.Order(StringComparer.Ordinal));
        foreach (var item in cases)
        {
            Assert.False(item.GetProperty("readOnly").GetBoolean());
            Assert.NotEmpty(item.GetProperty("testMethod").GetString()!);
            Assert.NotEmpty(item.GetProperty("expectedCases").EnumerateArray());
            Assert.NotEmpty(item.GetProperty("assertions").EnumerateArray());
            foreach (var assertion in item.GetProperty("assertions").EnumerateArray()) Assert.NotEmpty(assertion.GetString()!);
            Assert.NotEmpty(item.GetProperty("validationLevel").GetString()!);
        }
    }

    /// <summary>每工具独立呈现结果; 核心执行真实读取, 桌面验证包装拒绝, 全部写入口验证无法从参数提权.</summary>
    [Theory]
    [MemberData(nameof(Cases))]
    public async Task EveryToolHasAnExecutableSafetyCase(string name, string caseJson)
    {
        var item = JsonSerializer.Deserialize<JsonElement>(caseJson);
        await using var runtime = new McpBusinessRuntime(false, Path.Combine(root, "user"), NullLoggerFactory.Instance);
        var fixtureRoot = await CreateFixtureAsync();
        var before = Directory.GetFiles(fixtureRoot, "*", SearchOption.AllDirectories).ToDictionary(path => path, File.ReadAllText);
        var arguments = item.GetProperty("arguments").Deserialize<Dictionary<string, JsonElement>>()!;
        if (arguments.TryGetValue("templateBaseline", out var templateBaseline) && templateBaseline.GetString() == "$templateBaseline")
        {
            var templates = Success(await CallAsync(runtime, "scaffold_templates", new { })).GetProperty("templates");
            arguments["templateBaseline"] = templates.EnumerateArray().Single(template => template.GetProperty("id").GetString() == "builtin:blank").GetProperty("baseline");
        }
        foreach (var key in arguments.Keys.ToArray())
        {
            if (arguments[key].ValueKind != JsonValueKind.String) continue;
            if (arguments[key].GetString() == "$fixture") arguments[key] = JsonSerializer.SerializeToElement(Path.Combine(fixtureRoot, "test.pbip"));
            if (arguments[key].GetString() == "$empty") arguments[key] = JsonSerializer.SerializeToElement(Path.Combine(root, "empty"));
        }
        var expected = item.GetProperty("errorCode").GetString();
        if (name.StartsWith("desktop_", StringComparison.Ordinal) && item.GetProperty("readOnly").GetBoolean())
        {
            arguments = new() { ["unexpected"] = JsonSerializer.SerializeToElement(true) };
            expected = "INVALID_ARGUMENT";
        }
        var result = await CallAsync(runtime, name, arguments);
        if (!string.IsNullOrEmpty(expected)) AssertError(result, expected);
        else
        {
            Assert.False(result.IsError, result.StructuredContent.ToString());
            Assert.NotNull(result.StructuredContent);
            var value = result.StructuredContent.Value;
            Assert.Equal(item.GetProperty("resultKind").GetString() == "array" ? JsonValueKind.Array : JsonValueKind.Object, value.ValueKind);
            foreach (var field in item.GetProperty("fields").EnumerateArray())
                Assert.True(value.TryGetProperty(field.GetString()!, out _), $"{name}: missing {field}");
            foreach (var field in item.GetProperty("equals").EnumerateObject())
                Assert.True(JsonNode.DeepEquals(JsonNode.Parse(field.Value.GetRawText()), JsonNode.Parse(value.GetProperty(field.Name).GetRawText())), $"{name}: incorrect {field.Name}");
            foreach (var field in item.GetProperty("nonEmpty").EnumerateArray())
            {
                var content = value.GetProperty(field.GetString()!);
                Assert.True(content.ValueKind == JsonValueKind.Array ? content.GetArrayLength() > 0 : !string.IsNullOrWhiteSpace(content.GetString()));
            }
            if (name == "measure_list")
            {
                var measure = Assert.Single(value.GetProperty("measures").EnumerateArray());
                Assert.Equal("Amount", measure.GetProperty("name").GetString());
                Assert.Equal("Sales", measure.GetProperty("table").GetString());
                Assert.Equal("1", measure.GetProperty("expression").GetString());
            }
        }
        if (!item.GetProperty("readOnly").GetBoolean())
        {
            arguments["allowWrite"] = JsonSerializer.SerializeToElement(true);
            arguments["confirm"] = JsonSerializer.SerializeToElement(true);
            AssertError(await CallAsync(runtime, name, arguments), "MCP_WRITE_DISABLED");
            Assert.False(Directory.Exists(Path.Combine(root, "user")));
        }
        Assert.Equal(before.Count, Directory.GetFiles(fixtureRoot, "*", SearchOption.AllDirectories).Length);
        foreach (var (path, content) in before) Assert.Equal(content, await File.ReadAllTextAsync(path));
    }

    /// <summary>本地函数完整 CRUD 使用隔离库, 过期基线和缺少删除确认不能改变已保存内容.</summary>
    [Fact]
    public async Task LocalUdfLifecyclePreservesBaselineAndDeleteConfirmation()
    {
        await using var runtime = new McpBusinessRuntime(true, root, NullLoggerFactory.Instance);
        const string iconDataUrl = "data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=";
        var definition = new
        {
            schemaVersion = 1,
            name = "Local.McpCoverage",
            version = "1.0.0",
            tmdl = "function 'Local.McpCoverage' =\n\t\t() => 1",
            description = "test",
            dependencies = Array.Empty<object>(),
            metadata = new { authors = "", description = "", tags = "", iconDataUrl }
        };
        var created = Success(await CallAsync(runtime, "udf_local_create", new { definition }));
        var id = created.GetProperty("id").GetString();
        var baseline = created.GetProperty("baseline").GetString();
        var updatedDefinition = definition with { tmdl = "function 'Local.McpCoverage' =\n\t\t() => 2" };
        AssertError(await CallAsync(runtime, "udf_local_update", new { id, baseline = new string('0', 64), definition = updatedDefinition }), "UDF_BASELINE_CHANGED");
        var updated = Success(await CallAsync(runtime, "udf_local_update", new { id, baseline, definition = updatedDefinition }));
        var nextBaseline = updated.GetProperty("baseline").GetString();
        Assert.NotEqual(baseline, nextBaseline);
        AssertError(await CallAsync(runtime, "udf_local_delete", new { id, baseline = nextBaseline }), "CONFIRMATION_REQUIRED");
        var read = Success(await CallAsync(runtime, "udf_local_show", new { id }));
        Assert.Equal(updatedDefinition.tmdl, read.GetProperty("definition").GetProperty("tmdl").GetString());
        Assert.Equal(iconDataUrl, read.GetProperty("definition").GetProperty("metadata").GetProperty("iconDataUrl").GetString());
        Assert.Equal("/icon.png", read.GetProperty("definition").GetProperty("metadata").GetProperty("icon").GetString());
        Assert.StartsWith("createOrReplace\n", read.GetProperty("installTmdl").GetString(), StringComparison.Ordinal);
        Assert.Contains("Local.McpCoverage", read.GetProperty("installTmdl").GetString(), StringComparison.Ordinal);
        var versionRequest = new { id, baseline = nextBaseline, definition = updatedDefinition with { version = "2.0.0" }, fork = true };
        AssertError(await CallAsync(runtime, "udf_local_update", versionRequest with { fork = false }), "UDF_LOCAL_VERSION_IMMUTABLE");
        AssertError(await CallAsync(runtime, "udf_local_update", versionRequest with { definition = updatedDefinition }), "UDF_LOCAL_FORK_VERSION_REQUIRED");
        var version = Success(await CallAsync(runtime, "udf_local_update", versionRequest));
        var versionId = version.GetProperty("id").GetString();
        Assert.NotEqual(id, versionId);
        AssertError(await CallAsync(runtime, "udf_local_update", versionRequest), "UDF_LOCAL_VERSION_EXISTS");
        var old = Success(await CallAsync(runtime, "udf_local_show", new { id }));
        Assert.Equal(nextBaseline, old.GetProperty("baseline").GetString());
        Assert.Equal("1.0.0", old.GetProperty("definition").GetProperty("version").GetString());
        Success(await CallAsync(runtime, "udf_local_delete", new { id = versionId, baseline = version.GetProperty("baseline").GetString(), confirm = true }));
        AssertError(await CallAsync(runtime, "udf_local_delete", new { id, baseline, confirm = true }), "UDF_BASELINE_CHANGED");
        Success(await CallAsync(runtime, "udf_local_delete", new { id, baseline = nextBaseline, confirm = true }));
        Assert.Empty(Success(await CallAsync(runtime, "udf_local_list", new { })).GetProperty("items").EnumerateArray());
    }

    /// <summary>核心 MCP 和普通 CLI 共用同一个草稿的编号, 图片随函数提交后可经普通 CLI 回读.</summary>
    [Fact]
    public async Task LocalUdfImageUploadSharesCliAndMcpStorage()
    {
        const string png = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=";
        const string dataUrl = "data:image/png;base64," + png;
        const string name = "Local.McpImages";
        const string version = "1.0.0";
        const string path = "images/Local.McpImages-1.0.0/001.png";
        const string secondPath = "images/Local.McpImages-1.0.0/002.png";
        await using var runtime = new McpBusinessRuntime(true, root, NullLoggerFactory.Instance);
        var draftId = Guid.NewGuid().ToString("N");
        AssertError(await CallAsync(runtime, "udf_local_image_save", new { dataUrl, name, version }), "INVALID_ARGUMENT");
        AssertError(await CallAsync(runtime, "udf_local_image_save", new { dataUrl, draftId, name }), "INVALID_ARGUMENT");
        var upload = new { dataUrl, draftId, name, version };
        AssertError(await CallAsync(runtime, "udf_local_image_save", upload with { dataUrl = "data:image/png;base64,YQ==" }), "UDF_LOCAL_IMAGE_INVALID");
        var stored = Success(await CallAsync(runtime, "udf_local_image_save", upload));
        Assert.Equal(path, stored.GetProperty("path").GetString());
        var request = Path.Combine(root, "image.json");
        await File.WriteAllTextAsync(request, JsonSerializer.Serialize(upload));
        var result = await CliBusinessCommands.RunAsync(["udf", "local", "image-save", "--request", request], root, NullLoggerFactory.Instance, default);
        Assert.Equal(secondPath, JsonSerializer.SerializeToElement(result, JsonSerializerOptions.Web).GetProperty("path").GetString());
        var definition = new
        {
            schemaVersion = 1,
            name,
            version,
            tmdl = "function 'Local.McpImages' = () => 1",
            description = $"![]({path})\n![]({secondPath})",
            dependencies = Array.Empty<object>(),
            imageDraftId = draftId
        };
        var saved = Success(await CallAsync(runtime, "udf_local_create", new { definition }));
        var id = saved.GetProperty("id").GetString()!;
        var shown = await CliBusinessCommands.RunAsync(["udf", "local", "show", "--id", id], root, NullLoggerFactory.Instance, default);
        var images = JsonSerializer.SerializeToElement(shown, JsonSerializerOptions.Web).GetProperty("readmeImages");
        Assert.Equal(dataUrl, images.GetProperty(path).GetString());
        Assert.Equal(dataUrl, images.GetProperty(secondPath).GetString());
        var secondPage = Success(await CallAsync(runtime, "udf_local_show", new { id, imageOffset = 1, includeReadmeImagePaths = true }));
        Assert.Equal(saved.GetProperty("baseline").GetString(), secondPage.GetProperty("baseline").GetString());
        Assert.Equal(secondPath, Assert.Single(secondPage.GetProperty("readmeImages").EnumerateObject()).Name);
        Assert.Equal("001.png", secondPage.GetProperty("readmeImagePaths").GetProperty(path).GetString());
        var cliPage = await CliBusinessCommands.RunAsync(["udf", "local", "show", "--id", id, "--image-offset", "1", "--readme-image-paths"],
            root, NullLoggerFactory.Instance, default);
        Assert.Equal(secondPath, Assert.Single(JsonSerializer.SerializeToElement(cliPage, JsonSerializerOptions.Web)
            .GetProperty("readmeImages").EnumerateObject()).Name);
        var abandoned = Guid.NewGuid().ToString("N");
        Success(await CallAsync(runtime, "udf_local_image_save", upload with { draftId = abandoned, version = "2.0.0" }));
        Assert.True(Success(await CallAsync(runtime, "udf_local_image_discard", new { draftId = abandoned })).GetProperty("discarded").GetBoolean());
        Assert.False(Directory.Exists(Path.Combine(root, "udf", "local-packages", ".image-drafts", abandoned)));
        await File.WriteAllTextAsync(request, JsonSerializer.Serialize(new { draftId = abandoned }));
        var repeated = await CliBusinessCommands.RunAsync(["udf", "local", "image-discard", "--request", request], root, NullLoggerFactory.Instance, default);
        Assert.False(JsonSerializer.SerializeToElement(repeated, JsonSerializerOptions.Web).GetProperty("discarded").GetBoolean());
        Assert.Equal(2, Success(await CallAsync(runtime, "udf_local_show", new { id })).GetProperty("readmeImages").EnumerateObject().Count());
    }

    /// <summary>登记来源不联网; 更新保持 ID, 旧基线与缺少确认均不能删除配置.</summary>
    [Fact]
    public async Task SourceLifecycleRequiresCurrentBaselineAndConfirmation()
    {
        await using var runtime = new McpBusinessRuntime(true, root, NullLoggerFactory.Instance);
        const string baseUrl = "https://github.com/example/functions";
        var created = Success(await CallAsync(runtime, "udf_source_save", new { name = "Test", baseUrl }));
        var id = created.GetProperty("id").GetString();
        var baseline = created.GetProperty("baseline").GetString();
        var updated = Success(await CallAsync(runtime, "udf_source_save", new { id, baseline, name = "Renamed", baseUrl }));
        Assert.Equal(id, updated.GetProperty("id").GetString());
        var current = updated.GetProperty("baseline").GetString();
        Assert.NotEqual(baseline, current);
        AssertError(await CallAsync(runtime, "udf_source_delete", new { id, baseline = current }), "CONFIRMATION_REQUIRED");
        AssertError(await CallAsync(runtime, "udf_source_delete", new { id, baseline, confirm = true }), "UDF_SOURCE_CHANGED");
        Success(await CallAsync(runtime, "udf_source_delete", new { id, baseline = current, confirm = true }));
        Assert.DoesNotContain(Success(await CallAsync(runtime, "udf_sources", new { })).GetProperty("sources").EnumerateArray(), source => source.GetProperty("id").GetString() == id);
    }

    /// <summary>示例生成、增量和清理限临时目录; 删除需要独立确认并保留无关文件.</summary>
    [Fact]
    public async Task SampleLifecyclePreservesUnrelatedFilesAndRequiresConfirmation()
    {
        await using var runtime = new McpBusinessRuntime(true, Path.Combine(root, "user"), NullLoggerFactory.Instance);
        var output = Path.Combine(root, "sample");
        var options = new { locale = "en-us", productCount = 1, storeCount = 1, inventoryCycle = 5, startDate = "2024-01-01", endDate = "2024-03-02", seed = 42 };
        Success(await CallAsync(runtime, "sample_generate", new { output, options }));
        Assert.True(Success(await CallAsync(runtime, "sample_inspect", new { output })).GetProperty("hasData").GetBoolean());
        Success(await CallAsync(runtime, "sample_append", new { output, options = options with { startDate = "2024-04-01", endDate = "2024-06-01" } }));
        var retained = Path.Combine(output, "keep.txt");
        await File.WriteAllTextAsync(retained, "unrelated");
        AssertError(await CallAsync(runtime, "sample_clear", new { output }), "CONFIRMATION_REQUIRED");
        Assert.True(Success(await CallAsync(runtime, "sample_inspect", new { output })).GetProperty("hasData").GetBoolean());
        Success(await CallAsync(runtime, "sample_clear", new { output, confirm = true }));
        Assert.False(Success(await CallAsync(runtime, "sample_inspect", new { output })).GetProperty("hasData").GetBoolean());
        Assert.Equal("unrelated", await File.ReadAllTextAsync(retained));
    }

    /// <summary>以明确的本地目录调用写工具并回读项目. 重复生成失败, 该目录中的编辑保持原样.</summary>
    [Fact]
    public async Task VerificationProjectPublishesOnceAndRefusesExistingOutput()
    {
        await using var runtime = new McpBusinessRuntime(true, Path.Combine(root, "user"), NullLoggerFactory.Instance);
        var output = Path.Combine(root, "examples");
        var result = Success(await CallAsync(runtime, "sample_verify_time_intelligence", new { output }));
        var project = Path.Combine(output, "TimeIntelligence", "TimeIntelligence.pbip");
        Assert.Equal(project, result.GetProperty("projectPath").GetString());
        Assert.True(File.Exists(project));
        await File.WriteAllTextAsync(project, "edited project");
        AssertError(await CallAsync(runtime, "sample_verify_time_intelligence", new { output }), "OUTPUT_EXISTS");
        Assert.Equal("edited project", await File.ReadAllTextAsync(project));
    }

    /// <summary>将固定 PBIP JSON 夹具写入测试独占目录, 返回目录; I/O 失败直接使测试失败.</summary>
    private async Task<string> CreateFixtureAsync()
    {
        var fixtureRoot = Path.Combine(root, "fixture");
        var files = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(File.ReadAllBytes(Contract("mcp-fixture.json")))!;
        foreach (var (relative, content) in files)
        {
            var path = Path.Combine(fixtureRoot, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllTextAsync(path, content.GetRawText());
        }
        return fixtureRoot;
    }

    /// <summary>只调用运行时公开分发边界, 让参数序列化和授权与产品一致.</summary>
    private static ValueTask<CallToolResult> CallAsync(McpBusinessRuntime runtime, string name, object arguments) => runtime.CallAsync(new CallToolRequestParams
    {
        Name = name,
        Arguments = JsonSerializer.SerializeToElement(arguments).Deserialize<Dictionary<string, JsonElement>>()
    }, CancellationToken.None);

    /// <summary>验证业务成功后取结构化内容, 任何失败保留原始测试诊断.</summary>
    private static JsonElement Success(CallToolResult result)
    {
        Assert.False(result.IsError, result.StructuredContent.ToString());
        return result.StructuredContent!.Value;
    }

    /// <summary>负向用例必须匹配明确错误码, 不将任意异常视为通过.</summary>
    private static void AssertError(CallToolResult result, string code)
    {
        Assert.True(result.IsError, result.StructuredContent.ToString());
        Assert.Equal(code, result.StructuredContent!.Value.GetProperty("error").GetProperty("code").GetString());
    }

    /// <summary>从测试程序集向上寻找当前仓库契约, 不读取个人历史证据.</summary>
    private static string Contract(string name)
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            var path = Path.Combine(directory.FullName, "tests", "contracts", name);
            if (File.Exists(path)) return path;
        }
        throw new FileNotFoundException("MCP test contract not found", name);
    }

    /// <summary>仅删除测试独占的随机临时根, 不触碰真实应用目录或用户模型.</summary>
    public void Dispose()
    {
        if (Directory.Exists(root)) Directory.Delete(root, true);
    }
}
