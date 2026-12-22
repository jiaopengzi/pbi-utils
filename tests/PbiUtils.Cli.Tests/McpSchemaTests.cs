// FilePath    : pbi-utils\tests\PbiUtils.Cli.Tests\McpSchemaTests.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 验证 MCP 发布 schema 的参数域、条件禁止及真实只读输入边界.

using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol.Protocol;
using PbiUtils.Cli.Mcp;
using PbiUtils.Infrastructure.Mcp;
using Xunit;

namespace PbiUtils.Cli.Tests;

/// <summary>仅使用隔离应用目录和本地格式化, 不连接或修改模型.</summary>
public sealed class McpSchemaTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "pbi-mcp-schema-" + Guid.NewGuid().ToString("N"));

    /// <summary>并集转换不得覆盖已有组合约束, 本地引用路径、额外字段开关和业务字面 JSON 保持不变.</summary>
    [Fact]
    public void CompositionReferencesAndLiteralDataRemainUnchanged()
    {
        using var source = JsonDocument.Parse("""
            {
                "type": ["object", "null"],
                "anyOf": [{"required": ["item"]}, {"type": "null"}],
                "allOf": [{"not": {"const": false}}],
                "$defs": {"nullable": {"type": ["string", "null"]}, "blocked": false},
                "properties": {
                    "item": {"$ref": "#/$defs/nullable"},
                    "blocked": {"$ref": "#/$defs/blocked"},
                    "type": {"enum": [false, {"type": ["integer", "null"]}]},
                    "free": true
                },
                "additionalProperties": false,
                "default": {"type": ["integer", "null"], "properties": {"forbidden": false}},
                "examples": [false, {"anyOf": [true]}]
            }
            """);
        var original = source.RootElement;
        var result = McpInputSchema.CreatePortable(original);
        foreach (var key in new[] { "anyOf", "default", "examples" })
            Assert.True(JsonNode.DeepEquals(JsonNode.Parse(original.GetProperty(key).GetRawText()), JsonNode.Parse(result.GetProperty(key).GetRawText())));
        Assert.Equal(2, result.GetProperty("allOf").GetArrayLength());
        Assert.False(result.GetProperty("allOf")[0].GetProperty("not").GetProperty("const").GetBoolean());
        Assert.Equal(["object", "null"], Types(result.GetProperty("allOf")[1]));
        Assert.Equal("#/$defs/nullable", result.GetProperty("properties").GetProperty("item").GetProperty("$ref").GetString());
        Assert.Equal("#/$defs/blocked", result.GetProperty("properties").GetProperty("blocked").GetProperty("$ref").GetString());
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(original.GetProperty("properties").GetProperty("type").GetRawText()), JsonNode.Parse(result.GetProperty("properties").GetProperty("type").GetRawText())));
        Assert.False(result.GetProperty("additionalProperties").GetBoolean());
        Assert.Equal(["null", "boolean", "object", "array", "number", "string"], Types(result.GetProperty("properties").GetProperty("free")));
        Assert.Empty(result.GetProperty("$defs").GetProperty("blocked").GetProperty("not").EnumerateObject());
        Assert.Equal(JsonValueKind.False, original.GetProperty("$defs").GetProperty("blocked").ValueKind);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(result.GetRawText()), JsonNode.Parse(McpInputSchema.CreatePortable(result).GetRawText())));
    }

    /// <summary>数组、条件和属性名等标准子 schema 位置都保留恒真/恒假含义, 不遗留裸 schema 布尔值.</summary>
    [Theory]
    [InlineData("items")]
    [InlineData("contains")]
    [InlineData("propertyNames")]
    [InlineData("if")]
    [InlineData("then")]
    [InlineData("else")]
    [InlineData("contentSchema")]
    public void BooleanSubschemasRemainAlwaysFalse(string keyword)
    {
        var original = JsonSerializer.SerializeToElement(new Dictionary<string, object> { [keyword] = false });
        var result = McpInputSchema.CreatePortable(original);
        Assert.Empty(result.GetProperty(keyword).GetProperty("not").EnumerateObject());
    }

    /// <summary>生成器的数字字符串及可空数组通过显式并集公开, 必填项和额外字段限制保持.</summary>
    [Fact]
    public async Task GeneratedSchemasPreserveNumericStringsNullAndRequiredFields()
    {
        await using var runtime = new McpBusinessRuntime(false, root, NullLoggerFactory.Instance);
        var schema = runtime.Tools.Single(tool => tool.Name == "calendar_preview").InputSchema;
        var options = schema.GetProperty("properties").GetProperty("options").GetProperty("properties");
        Assert.Equal(["string", "integer"], Types(options.GetProperty("startYear")));
        Assert.Equal(["array", "null"], Types(options.GetProperty("workdays")));
        Assert.Equal(["string", "integer"], Types(options.GetProperty("workdays").GetProperty("items")));
        foreach (var name in new[] { "format_m", "format_dax", "format_tmdl" })
        {
            var tool = runtime.Tools.Single(tool => tool.Name == name);
            var format = tool.InputSchema;
            Assert.True(tool.Annotations!.ReadOnlyHint);
            Assert.False(format.GetProperty("additionalProperties").GetBoolean());
            var property = Assert.Single(format.GetProperty("properties").EnumerateObject());
            Assert.Equal("text", property.Name);
            Assert.Equal(1, property.Value.GetProperty("minLength").GetInt32());
            Assert.Equal(16000, property.Value.GetProperty("maxLength").GetInt32());
            Assert.Equal(["text"], format.GetProperty("required").EnumerateArray().Select(item => item.GetString()));
        }
    }

    /// <summary>条件禁止字段仍为恒假 schema, 任意 JSON 草稿基础域保持完整, 原 bridge 契约不被修改.</summary>
    [Fact]
    public async Task DesktopSchemasPreserveForbiddenFieldsAndAnyJsonDraftValue()
    {
        var original = McpDesktopCatalog.All.Single(operation => operation.Method == "scaffold.updateDraft").InputSchema.GetRawText();
        await using var runtime = new McpBusinessRuntime(false, root, NullLoggerFactory.Instance);
        var udf = runtime.Tools.Single(tool => tool.Name == "desktop_udf_catalog").InputSchema.GetProperty("properties").GetProperty("parameters");
        Assert.False(udf.GetProperty("properties").TryGetProperty("includePrerelease", out _));
        var forbidden = udf.GetProperty("allOf")[0].GetProperty("then").GetProperty("properties").GetProperty("query");
        Assert.Equal(JsonValueKind.Object, forbidden.ValueKind);
        Assert.Empty(forbidden.GetProperty("not").EnumerateObject());
        var draft = runtime.Tools.Single(tool => tool.Name == "desktop_scaffold_updateDraft").InputSchema;
        Assert.Equal(["null", "boolean", "object", "array", "number", "string"], Types(draft.GetProperty("properties").GetProperty("parameters").GetProperty("properties").GetProperty("value")));
        Assert.Equal(original, McpDesktopCatalog.All.Single(operation => operation.Method == "scaffold.updateDraft").InputSchema.GetRawText());
        Assert.False(runtime.Tools.Single(tool => tool.Name == "desktop_scaffold_updateDraft").Annotations!.ReadOnlyHint);
    }

    /// <summary>核心和桌面图片入口都公开必填草稿及目标函数版本, 并保留来源配对约束.</summary>
    [Fact]
    public async Task LocalImageToolsPublishTheSameDraftAndSourceContract()
    {
        await using var runtime = new McpBusinessRuntime(false, root, NullLoggerFactory.Instance);
        var core = runtime.Tools.Single(tool => tool.Name == "udf_local_image_save").InputSchema;
        var desktop = runtime.Tools.Single(tool => tool.Name == "desktop_udf_localImageSave").InputSchema.GetProperty("properties").GetProperty("parameters");
        Assert.True(JsonElement.DeepEquals(core, desktop));
        Assert.Equal(["dataUrl", "draftId", "name", "version"], core.GetProperty("required").EnumerateArray().Select(item => item.GetString()));
        var dependent = core.GetProperty("dependentRequired");
        Assert.Equal("baseline", Assert.Single(dependent.GetProperty("id").EnumerateArray()).GetString());
        Assert.Equal("id", Assert.Single(dependent.GetProperty("baseline").EnumerateArray()).GetString());
        Assert.Equal("boolean", core.GetProperty("properties").GetProperty("requireExistingDraft").GetProperty("type").GetString());
        var discard = runtime.Tools.Single(tool => tool.Name == "udf_local_image_discard").InputSchema;
        var desktopDiscard = runtime.Tools.Single(tool => tool.Name == "desktop_udf_localImageDiscard").InputSchema.GetProperty("properties").GetProperty("parameters");
        Assert.True(JsonElement.DeepEquals(discard, desktopDiscard));
        Assert.Equal("draftId", Assert.Single(discard.GetProperty("required").EnumerateArray()).GetString());
        Assert.True(JsonElement.DeepEquals(dependent, discard.GetProperty("dependentRequired")));
    }

    /// <summary>桌面与核心 UDF 写入工具均说明两个 Markdown 字段和相同的标签分隔符约束.</summary>
    [Fact]
    public async Task LocalUdfSaveToolsPublishTheSameTagsPattern()
    {
        await using var runtime = new McpBusinessRuntime(false, root, NullLoggerFactory.Instance);
        var desktopParams = runtime.Tools.Single(tool => tool.Name == "desktop_udf_localSave").InputSchema
            .GetProperty("properties").GetProperty("parameters");
        var desktopTags = Metadata(desktopParams).GetProperty("tags");
        Assert.Equal("^[^，]*$", desktopTags.GetProperty("pattern").GetString());
        Assert.False(string.IsNullOrWhiteSpace(desktopTags.GetProperty("description").GetString()));
        foreach (var name in new[] { "udf_local_create", "udf_local_update" })
        {
            var tags = Metadata(runtime.Tools.Single(tool => tool.Name == name).InputSchema).GetProperty("tags");
            Assert.True(JsonElement.DeepEquals(desktopTags.GetProperty("pattern"), tags.GetProperty("pattern")));
            Assert.False(string.IsNullOrWhiteSpace(tags.GetProperty("description").GetString()));
        }

        // 从各工具实际公开的参数 schema 核验清单字段, 不与函数 README 混用.
        static JsonElement Metadata(JsonElement schema)
        {
            var fields = schema.GetProperty("properties").GetProperty("definition").GetProperty("properties").GetProperty("metadata").GetProperty("properties");
            foreach (var field in new[] { "description", "releaseNotes" })
                Assert.Contains("Markdown", fields.GetProperty(field).GetProperty("description").GetString());
            return fields;
        }
    }

    /// <summary>发现仅公开当前期间选项, 创建与修改工程时仍可设置辅助 Unit 计算组的匹配标记.</summary>
    [Fact]
    public async Task PeriodSchemasOnlyExposeCurrentOptions()
    {
        await using var runtime = new McpBusinessRuntime(false, root, NullLoggerFactory.Instance);
        var draft = runtime.Tools.Single(tool => tool.Name == "desktop_scaffold_updateDraft").InputSchema
            .GetProperty("properties").GetProperty("parameters");
        var draftPeriods = draft.GetProperty("allOf").EnumerateArray()
            .Single(rule => rule.GetProperty("if").GetProperty("properties").GetProperty("section").GetProperty("const").GetString() == "periods")
            .GetProperty("then").GetProperty("properties").GetProperty("value");
        var configuration = Properties("desktop_configuration_apply").GetProperty("parameters").GetProperty("properties")
            .GetProperty("request").GetProperty("properties");
        Assert.Equal("boolean", configuration.GetProperty("allowReportSave").GetProperty("type").GetString());
        var scaffold = Properties("scaffold_plan").GetProperty("request").GetProperty("properties");
        var offlineConfiguration = Properties("configuration_plan").GetProperty("request").GetProperty("properties");
        var preview = Properties("period_preview").GetProperty("options");
        foreach (var options in new[] { draftPeriods, configuration.GetProperty("periods"), scaffold.GetProperty("periods"), offlineConfiguration.GetProperty("periods"), preview })
        {
            Assert.False(options.GetProperty("additionalProperties").GetBoolean());
            Assert.Equal(["baseMeasures", "dateColumn", "dateTable", "folder", "measureTable", "numberDigits", "percentDigits", "templates"],
                options.GetProperty("properties").EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal));
        }
        foreach (var request in new[] { configuration, scaffold, offlineConfiguration })
            Assert.True(request.TryGetProperty("unitMarker", out _));

        // 从各工具的实际发现结果读取顶层参数结构, 不使用测试夹具复制 schema.
        JsonElement Properties(string name) => runtime.Tools.Single(tool => tool.Name == name).InputSchema.GetProperty("properties");
    }

    /// <summary>发布表示变化不放宽实际反序列化, null/缺字段/未知字段/错类型仍拒绝; 失败后正常调用可继续.</summary>
    [Theory]
    [InlineData("{}")]
    [InlineData("{\"text\":null}")]
    [InlineData("{\"text\":42}")]
    [InlineData("{\"text\":\"1\",\"allowWrite\":true}")]
    [InlineData("{\"text\":\"1\",\"language\":\"dax\"}")]
    public async Task InvalidInputsRemainRejectedAndDoNotEnableWrites(string json)
    {
        await using var runtime = new McpBusinessRuntime(false, root, NullLoggerFactory.Instance);
        var invalid = await runtime.CallAsync(new CallToolRequestParams { Name = "format_dax", Arguments = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json) }, CancellationToken.None);
        Assert.True(invalid.IsError);
        Assert.Equal("INVALID_ARGUMENT", invalid.StructuredContent!.Value.GetProperty("error").GetProperty("code").GetString());
        var denied = await runtime.CallAsync(new CallToolRequestParams { Name = "desktop_model_edit", Arguments = new Dictionary<string, JsonElement>() }, CancellationToken.None);
        Assert.Equal("MCP_WRITE_DISABLED", denied.StructuredContent!.Value.GetProperty("error").GetProperty("code").GetString());
        var valid = await runtime.CallAsync(new CallToolRequestParams { Name = "format_dax", Arguments = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>("{\"text\":\"SUM(Sales[Amount])\"}") }, CancellationToken.None);
        Assert.False(valid.IsError);
        Assert.Equal("SUM ( Sales[Amount] )", valid.StructuredContent!.Value.GetProperty("text").GetString());
    }

    /// <summary>读取发布的单类型并集; 缺少公开类型由断言报告.</summary>
    private static IEnumerable<string?> Types(JsonElement schema) => schema.GetProperty("anyOf").EnumerateArray().Select(branch => branch.GetProperty("type").GetString());

    /// <summary>仅回收本用例独占临时目录, 不触碰实际用户配置或模型文件.</summary>
    public void Dispose()
    {
        if (Directory.Exists(root)) Directory.Delete(root, true);
    }
}
