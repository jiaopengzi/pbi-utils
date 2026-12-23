// FilePath    : pbi-utils\tests\PbiUtils.Cli.Tests\McpBusinessTests.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 在独占临时工程验证真实 MCP 脚手架创建、日期配置、精确摘要和过期基线拒绝.

using PbiUtils.Infrastructure.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using PbiUtils.Application.Calendar.TimeIntelligence;
using PbiUtils.Application.TemplateMeasures;
using PbiUtils.Infrastructure;
using PbiUtils.Infrastructure.Mcp;
using Xunit;

namespace PbiUtils.Cli.Tests;

/// <summary>只修改隔离测试目录中的 PBIP、函数库和导出文件, 不连接用户 Desktop 或业务数据源.</summary>
[Collection("CLI User Data")]
public sealed partial class McpBusinessTests : IDisposable
{
    private static readonly string[] UnitSelection = ["Unit"];
    private readonly string root = Path.Combine(Path.GetTempPath(), "pbi-mcp-business-" + Guid.NewGuid().ToString("N"));
    private readonly List<string> scaffoldDigests = [];

    /// <summary>创建测试专属父目录.</summary>
    public McpBusinessTests() => Directory.CreateDirectory(root);

    /// <summary>通过真实 stdio 在独占 PBIP 创建 Unit, 再授权覆盖其字面标记, 两次均从落盘定义核验三个动态格式.</summary>
    [Fact]
    public async Task UnitMarkerFlowsThroughScaffoldAndConfigurationTools()
    {
        await using var client = new McpWireClient("--allow-write");
        var created = await CreateProjectAsync(client, "UnitProject", ".amount");
        var project = created.GetProperty("projectPath").GetString()!;
        var tableFile = Directory.GetFiles(Path.GetDirectoryName(project)!, "Unit.tmdl", SearchOption.AllDirectories).Single();
        var initial = await File.ReadAllTextAsync(tableFile);
        Assert.Equal(3, initial.Split("\".amount\"", StringSplitOptions.None).Length - 1);
        var snapshot = await ToolAsync(client, "project_inspect", new { project });
        var baseline = snapshot.GetProperty("baselineId").GetString();
        const string marker = " ~$&*?\"单位 ";
        const string escaped = """FIND ( " ~$&*?""单位 ", MeasureName, 1, 0 )""";
        var catalog = await ToolAsync(client, "configuration_catalog", new { unitMarker = marker });
        var unit = catalog.GetProperty("templateQueries").EnumerateArray().Single(item => item.GetProperty("id").GetString() == "Unit");
        Assert.Equal(3, unit.GetProperty("expression").GetString()!.Split(escaped, StringSplitOptions.None).Length - 1);
        Assert.Equal("INVALID_SCAFFOLD_REQUEST", await ToolErrorAsync(client, "configuration_catalog", new { unitMarker = "  " }));
        var request = new { templateQueries = UnitSelection, unitMarker = marker, allowAuxiliaryReplacement = true };
        var plan = await ToolAsync(client, "configuration_plan", new { project, baseline, request });
        Assert.Equal(initial, await File.ReadAllTextAsync(tableFile));
        await ToolAsync(client, "configuration_apply", new { planId = plan.GetProperty("planId").GetString(), approve = plan.GetProperty("digest").GetString() });
        var replaced = await File.ReadAllTextAsync(tableFile);
        Assert.Equal(3, replaced.Split(escaped, StringSplitOptions.None).Length - 1);
        Assert.DoesNotContain("\".amount\"", replaced, StringComparison.Ordinal);
    }

    /// <summary>只读 MCP 目录按字面标记、日期及优先级渲染计算组, 严格拒绝缺键及无效值.</summary>
    [Fact]
    public async Task DwmqhyMarkersAreValidatedAndRenderedInMcpCatalog()
    {
        await using var client = new McpWireClient();
        var catalog = await ToolAsync(client, "configuration_catalog", new
        {
            dwmqhyMarkers = new { period = "T?*", startDate = ".start", endDate = ".end" },
            dwmqhyDate = new { table = "财务'日期", column = "日]期" },
            calculationGroupPrecedences = new Dictionary<string, int> { ["Unit"] = 0, ["DWMQHY"] = int.MaxValue }
        });
        var entries = catalog.GetProperty("templateQueries").EnumerateArray().ToDictionary(item => item.GetProperty("id").GetString()!);
        var expression = entries["DWMQHY"].GetProperty("expression").GetString()!;
        Assert.Equal(int.MaxValue, entries["DWMQHY"].GetProperty("precedence").GetInt32());
        Assert.Contains("\t\tprecedence: 2147483647\n", expression, StringComparison.Ordinal);
        Assert.Equal(0, entries["Unit"].GetProperty("precedence").GetInt32());
        Assert.Contains("\t\tprecedence: 0\n", entries["Unit"].GetProperty("expression").GetString(), StringComparison.Ordinal);
        Assert.False(entries["Hour24"].TryGetProperty("precedence", out _));
        Assert.Contains("""FIND ( "T?*", SELECTEDMEASURENAME (), 1, 0 )""", expression, StringComparison.Ordinal);
        Assert.Contains("""FIND ( ".start" & ".", MeasureName & ".", 1, 0 )""", expression, StringComparison.Ordinal);
        Assert.Contains("""FIND ( ".end" & ".", MeasureName & ".", 1, 0 )""", expression, StringComparison.Ordinal);
        Assert.Contains("'财务''日期'[日]]期]", expression, StringComparison.Ordinal);
        Assert.Equal("INVALID_ARGUMENT", await ToolErrorAsync(client, "configuration_catalog", new { dwmqhyMarkers = new { period = "T", startDate = ".start" } }));
        Assert.Equal("INVALID_SCAFFOLD_REQUEST", await ToolErrorAsync(client, "configuration_catalog",
            new { dwmqhyMarkers = new { period = "T", startDate = ".start", endDate = "　 " } }));
        Assert.Equal("INVALID_SCAFFOLD_REQUEST", await ToolErrorAsync(client, "configuration_catalog",
            new { dwmqhyMarkers = new { period = ".D.", startDate = ".日期", endDate = ".日期结束" } }));
        Assert.Equal("INVALID_ARGUMENT", await ToolErrorAsync(client, "configuration_catalog", new { dwmqhyDate = new { table = "Calendar" } }));
        Assert.Equal("INVALID_OBJECT_NAME", await ToolErrorAsync(client, "configuration_catalog", new { dwmqhyDate = new { table = "", column = "Dates" } }));
        Assert.Equal("INVALID_SCAFFOLD_REQUEST", await ToolErrorAsync(client, "configuration_catalog",
            new { calculationGroupPrecedences = new Dictionary<string, int> { ["Hour24"] = 3 } }));
        Assert.Equal("INVALID_SCAFFOLD_REQUEST", await ToolErrorAsync(client, "configuration_catalog",
            new { calculationGroupPrecedences = new Dictionary<string, int> { ["unit"] = 1 } }));
        Assert.Equal("INVALID_SCAFFOLD_REQUEST", await ToolErrorAsync(client, "configuration_catalog",
            new { calculationGroupPrecedences = new Dictionary<string, int> { ["Unit"] = -1 } }));
        Assert.Equal("INVALID_ARGUMENT", await ToolErrorAsync(client, "configuration_catalog",
            new { calculationGroupPrecedences = new Dictionary<string, string> { ["Unit"] = "1" } }));
        Assert.Equal("INVALID_ARGUMENT", await ToolErrorAsync(client, "configuration_catalog",
            new { calculationGroupPrecedences = new Dictionary<string, double> { ["Unit"] = 1.5 } }));
        var defaults = await ToolAsync(client, "configuration_catalog", new { calculationGroupPrecedences = (object?)null });
        var defaultEntries = defaults.GetProperty("templateQueries").EnumerateArray().ToDictionary(item => item.GetProperty("id").GetString()!);
        Assert.Equal(90, defaultEntries["Unit"].GetProperty("precedence").GetInt32());
        Assert.Contains("\t\tprecedence: 90\n", defaultEntries["Unit"].GetProperty("expression").GetString(), StringComparison.Ordinal);
        Assert.Equal(60, defaultEntries["DWMQHY"].GetProperty("precedence").GetInt32());
        Assert.Contains("\t\tprecedence: 60\n", defaultEntries["DWMQHY"].GetProperty("expression").GetString(), StringComparison.Ordinal);
    }

    /// <summary>离线 MCP 预览校验非法优先级, 拒绝发生在本地工程或模板计划读取之前.</summary>
    [Theory]
    [InlineData("{\"Unit\":\"90test\"}")]
    [InlineData("{\"Unit\":\"90\"}")]
    [InlineData("{\"Unit\":null}")]
    [InlineData("{\"Unit\":90.5}")]
    [InlineData("{\"Unit\":2147483648}")]
    [InlineData("{\"Unit\":true}")]
    [InlineData("{\"Unit\":90,\"Unit\":95}")]
    public async Task CorePlansRejectInvalidAuxiliaryPrecedenceBeforeFilesystemAccess(string priorities)
    {
        await using var runtime = new McpBusinessRuntime(false, root, NullLoggerFactory.Instance);
        using var invalid = JsonDocument.Parse(priorities);
        var configuration = new
        {
            project = Path.Combine(root, "unavailable.pbip"),
            baseline = new string('a', 64),
            request = new { templateQueries = UnitSelection, calculationGroupPrecedences = invalid.RootElement }
        };
        var scaffold = new
        {
            output = Path.Combine(root, "unavailable-output"),
            request = new
            {
                schemaVersion = 1,
                templateId = "builtin:blank",
                templateBaseline = new string('a', 64),
                projectName = "Validation",
                locale = "zh-cn",
                templateQueries = UnitSelection,
                calculationGroupPrecedences = invalid.RootElement
            }
        };
        await AssertInvalidAsync("configuration_plan", configuration);
        await AssertInvalidAsync("scaffold_plan", scaffold);
        Assert.Empty(Directory.EnumerateFileSystemEntries(root));

        // 直接调用实际 MCP 分发器, 用户根和两个不存在的路径都限于本用例临时目录.
        async Task AssertInvalidAsync(string name, object arguments)
        {
            var result = await runtime.CallAsync(new()
            {
                Name = name,
                Arguments = JsonSerializer.SerializeToElement(arguments).Deserialize<Dictionary<string, JsonElement>>()
            }, default);
            Assert.True(result.IsError);
            Assert.Equal("INVALID_ARGUMENT", result.StructuredContent!.Value.GetProperty("error").GetProperty("code").GetString());
        }
    }

    /// <summary>通过实际 stdio 核对期间说明、生成项禁止再当基础度量、逐基础度量整组替换和落盘回读.</summary>
    [Fact]
    public async Task TimeIntelligencePeriodsRemainIndependentThroughMcp()
    {
        await using var client = new McpWireClient("--allow-write");
        const string sales = "Period Sales";
        const string costs = "Period Costs";
        var options = new ScaffoldPeriodOptions("Period Dates", "Dates", "Measure", [sales], ["AC"]);
        var preview = await ToolAsync(client, "period_preview", new { baseMeasure = sales, options = JsonSerializer.SerializeToElement(options, JsonSerializerOptions.Web) });
        Assert.Equal("AC：当前选择日期对应的值。", Assert.Single(preview.GetProperty("measures").EnumerateArray()).GetProperty("description").GetString());
        var created = await CreateProjectAsync(client, "PeriodProject", periods: options,
            measures: [new(sales, "1", "Uncategorized", true, "", "", true), new(costs, "2", "Uncategorized", true, "", "", true)]);
        var project = created.GetProperty("projectPath").GetString()!;
        var baseline = await ReadPeriodsAsync("Period Sales:AC");
        var derived = options with { BaseMeasures = ["Period Sales.00.AC"] };
        var derivedRequest = new { periods = JsonSerializer.SerializeToElement(derived, JsonSerializerOptions.Web) };
        Assert.Equal("SCAFFOLD_PERIOD_BINDING", await ToolErrorAsync(client, "configuration_plan", new { project, baseline, request = derivedRequest }));
        Assert.Equal(baseline, await ReadPeriodsAsync("Period Sales:AC"));
        await ApplyPeriodsAsync([costs], ["PD"]);
        baseline = await ReadPeriodsAsync("Period Costs:PD", "Period Sales:AC");
        var batch = new
        {
            periods = new { dateTable = "Period Dates", dateColumn = "Dates", measureTable = "Measure", baseMeasures = new[] { sales, costs }, templates = new[] { "PD", "WTD", "YTD" } }
        };
        Assert.Equal("CONFIGURATION_PERIOD_REMOVAL_REQUIRED", await ToolErrorAsync(client, "configuration_plan", new { project, baseline, request = batch }));
        Assert.Equal(baseline, await ReadPeriodsAsync("Period Costs:PD", "Period Sales:AC"));
        await ApplyPeriodsAsync([sales, costs], ["PD", "WTD", "YTD"], allowPeriodRemoval: true);
        baseline = await ReadPeriodsAsync("Period Costs:PD", "Period Costs:WTD", "Period Costs:YTD", "Period Sales:PD", "Period Sales:WTD", "Period Sales:YTD");
        var request = new
        {
            periods = new { dateTable = "Period Dates", dateColumn = "Dates", measureTable = "Measure", baseMeasures = new[] { sales }, templates = Array.Empty<string>() }
        };
        Assert.Equal("CONFIGURATION_PERIOD_REMOVAL_REQUIRED", await ToolErrorAsync(client, "configuration_plan", new { project, baseline, request }));
        Assert.Equal(baseline, await ReadPeriodsAsync("Period Costs:PD", "Period Costs:WTD", "Period Costs:YTD", "Period Sales:PD", "Period Sales:WTD", "Period Sales:YTD"));
        await ApplyPeriodsAsync([sales], [], allowPeriodRemoval: true);
        await ReadPeriodsAsync("Period Costs:PD", "Period Costs:WTD", "Period Costs:YTD");
        Assert.Equal(0, await client.CloseAsync());

        // 以权威离线文件检查结果并观察下一次应用使用的基线.
        async Task<string> ReadPeriodsAsync(params string[] expected)
        {
            var inspected = await ToolAsync(client, "project_inspect", new { project });
            var actual = inspected.GetProperty("model").GetProperty("periodMeasures").EnumerateArray()
                .Select(item => item.GetProperty("baseMeasure").GetString() + ":" + item.GetProperty("templateId").GetString());
            Assert.Equal(expected, actual.Order(StringComparer.Ordinal));
            return inspected.GetProperty("baselineId").GetString()!;
        }

        // 使用同一客户端准备和批准精确配置; 未经同意的请求不得进入提交.
        async Task ApplyPeriodsAsync(string[] baseMeasures, string[] templates, bool allowPeriodRemoval = false)
        {
            var periods = new { dateTable = "Period Dates", dateColumn = "Dates", measureTable = "Measure", baseMeasures, templates };
            var plan = await ToolAsync(client, "configuration_plan", new { project, baseline, request = new { periods, allowPeriodRemoval } });
            await ToolAsync(client, "configuration_apply", new { planId = plan.GetProperty("planId").GetString(), approve = plan.GetProperty("digest").GetString() });
        }
    }

    /// <summary>通过真实 stdio 验证移除的期间字段分别返回参数错误, 同一请求去除旧字段后可正常预览.</summary>
    [Fact]
    public async Task PeriodPreviewRejectsRemovedOptionsThroughMcp()
    {
        await using var client = new McpWireClient();
        const string sales = "Sales.单位";
        var options = new Dictionary<string, object>
        {
            ["dateTable"] = "Calendar",
            ["dateColumn"] = "Dates",
            ["measureTable"] = "Measure",
            ["baseMeasures"] = new[] { sales },
            ["templates"] = new[] { "AC", "DOD.%" }
        };
        var request = new { baseMeasure = sales, options };
        options.Add("enableUnitMarker", true);
        Assert.Equal("INVALID_ARGUMENT", await ToolErrorAsync(client, "period_preview", request));
        options.Remove("enableUnitMarker");
        options.Add("unitMarker", ".amount");
        Assert.Equal("INVALID_ARGUMENT", await ToolErrorAsync(client, "period_preview", request));
        options.Remove("unitMarker");
        var result = await ToolAsync(client, "period_preview", request);
        Assert.Equal(["Sales.00.AC.单位", "Sales.03.DOD.%"],
            result.GetProperty("measures").EnumerateArray().Select(measure => measure.GetProperty("name").GetString()));
        Assert.Equal(0, await client.CloseAsync());
    }

    /// <summary>同后台其他客户端即使取得摘要也不能采用或丢弃本客户端预览, 原客户端仍可正常发布.</summary>
    [Fact]
    public async Task ScaffoldPlansBelongToThePreparingClient()
    {
        await using var owner = new McpWireClient("--allow-write");
        await using var other = new McpWireClient("--allow-write");
        var templates = await ToolAsync(owner, "scaffold_templates", new { });
        var template = templates.GetProperty("templates").EnumerateArray().Single(value => value.GetProperty("id").GetString() == "builtin:blank");
        var request = new { schemaVersion = 1, templateId = "builtin:blank", templateBaseline = template.GetProperty("baseline").GetString(), projectName = "OwnedPlan", locale = "zh-cn" };
        var output = Path.Combine(root, "OwnedPlan");
        var plan = await ToolAsync(owner, "scaffold_plan", new { request, output });
        var approve = plan.GetProperty("digest").GetString()!;
        scaffoldDigests.Add(approve);
        Assert.Equal("PLAN_NOT_FOUND", await ToolErrorAsync(other, "scaffold_create", new { request, output, approve }));
        Assert.Equal("INVALID_SCAFFOLD_PLAN", await ToolErrorAsync(other, "scaffold_discard", new { digest = approve }));
        Assert.Equal("INVALID_SCAFFOLD_PLAN", await ToolErrorAsync(owner, "scaffold_discard", new { digest = new string('0', 64) }));
        Assert.False(Directory.Exists(output));
        var created = await ToolAsync(owner, "scaffold_create", new { request, output, approve });
        Assert.True(created.GetProperty("projectCreated").GetBoolean());
    }

    /// <summary>非法格式与合法未知摘要必须明确拒绝, 不以 discarded=false 伪装成成功或访问其他计划.</summary>
    [Theory]
    [InlineData("")]
    [InlineData("wrong")]
    [InlineData("../other")]
    [InlineData("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
    [InlineData("gggggggggggggggggggggggggggggggggggggggggggggggggggggggggggggggg")]
    [InlineData("0000000000000000000000000000000000000000000000000000000000000000")]
    public async Task DiscardRejectsInvalidOrUnknownDigestBeforePlanAccess(string digest)
    {
        await using var runtime = new McpBusinessRuntime(false, root, NullLoggerFactory.Instance);
        var result = await runtime.CallAsync(new() { Name = "scaffold_discard", Arguments = new Dictionary<string, JsonElement> { ["digest"] = JsonSerializer.SerializeToElement(digest) } }, default);
        Assert.True(result.IsError);
        Assert.Equal("INVALID_SCAFFOLD_PLAN", result.StructuredContent!.Value.GetProperty("error").GetProperty("code").GetString());
        Assert.Empty(Directory.EnumerateFileSystemEntries(root));
    }

    /// <summary>真实 MCP 进程在隔离工程内应用年份缩写及自定义覆盖; 错摘要和重复提交不得写入.</summary>
    [Fact]
    public async Task CreatesProjectAndAppliesCalendarWithExactOneTimePlan()
    {
        await using var client = new McpWireClient("--allow-write");
        await client.DiscoverAsync();
        var created = await CreateProjectAsync(client, "CalendarProject");
        var project = created.GetProperty("projectPath").GetString()!;
        var before = await ToolAsync(client, "project_inspect", new { project });
        var baseline = before.GetProperty("baselineId").GetString()!;
        var calendar = new
        {
            kind = "full",
            startYear = 2024,
            endYear = 2025,
            tableName = "McpCalendar",
            fields = new[] { "Dates", "Year", "Status", "Description", "YearShort" },
            numberedColumns = false,
            overrides = new[] { new { date = "2024-01-01", status = "假期", description = "Team break" } }
        };
        var plan = await ToolAsync(client, "configuration_plan", new { project, baseline, request = new { calendar } });
        var unchanged = await ToolAsync(client, "project_inspect", new { project });
        Assert.Equal(baseline, unchanged.GetProperty("baselineId").GetString());
        var planId = plan.GetProperty("planId").GetString()!;
        var approve = plan.GetProperty("digest").GetString()!;
        var wrong = await ToolErrorAsync(client, "configuration_apply", new { planId, approve = "wrong" });
        Assert.Equal("APPROVAL_MISMATCH", wrong);
        await ToolAsync(client, "configuration_apply", new { planId, approve });
        var after = await ToolAsync(client, "project_inspect", new { project });
        Assert.NotEqual(baseline, after.GetProperty("baselineId").GetString());
        var dates = after.GetProperty("model").GetProperty("tables").EnumerateArray().Single(table => table.GetProperty("name").GetString() == "McpCalendar");
        Assert.Equal(["Dates", "Year", "YearShort", "Status", "Description"], dates.GetProperty("columns").EnumerateArray().Select(column => column.GetProperty("name").GetString()));
        var tableFile = Directory.GetFiles(Path.GetDirectoryName(project)!, "McpCalendar.tmdl", SearchOption.AllDirectories).Single();
        var definition = await File.ReadAllTextAsync(tableFile);
        Assert.Matches(@"(?m)^\s*column YearShort\r?\n(?:\s+[^\r\n]+\r?\n)*?\s+formatString: 00\s*$", definition);
        Assert.Contains("Status = \"假期\", Description = \"Team break\"", definition, StringComparison.Ordinal);
        Assert.Equal("PLAN_NOT_FOUND", await ToolErrorAsync(client, "configuration_apply", new { planId, approve }));
        Assert.Equal(0, await client.CloseAsync());
    }

    /// <summary>预览完成后用户改变原文件时禁止覆盖; 失败计划也不能再次应用.</summary>
    [Fact]
    public async Task ConfigurationRejectsExternalChangesAndConsumesFailedPlan()
    {
        await using var client = new McpWireClient("--allow-write");
        await client.DiscoverAsync();
        var created = await CreateProjectAsync(client, "StaleProject");
        var project = created.GetProperty("projectPath").GetString()!;
        var before = await ToolAsync(client, "project_inspect", new { project });
        var plan = await ToolAsync(client, "configuration_plan", new { project, baseline = before.GetProperty("baselineId").GetString(), request = new { calendar = new { kind = "simple", startYear = 2024, endYear = 2025, tableName = "McpCalendar" } } });
        var planId = plan.GetProperty("planId").GetString()!;
        var approve = plan.GetProperty("digest").GetString()!;
        var modelFile = Directory.GetFiles(root, "model.tmdl", SearchOption.AllDirectories).Single();
        var concurrentContent = await File.ReadAllTextAsync(modelFile) + "\nannotation McpConcurrentTest = user-edit\n";
        await File.WriteAllTextAsync(modelFile, concurrentContent);
        Assert.Equal("STALE_BASELINE", await ToolErrorAsync(client, "configuration_apply", new { planId, approve }));
        Assert.Equal(concurrentContent, await File.ReadAllTextAsync(modelFile));
        Assert.Equal("PLAN_NOT_FOUND", await ToolErrorAsync(client, "configuration_apply", new { planId, approve }));
    }

    /// <summary>通过同一协议发现模板、预览并创建无外部数据源访问的工程, 可指定 Unit、度量和期间.</summary>
    private async Task<JsonElement> CreateProjectAsync(McpWireClient client, string name, string? unitMarker = null,
        ScaffoldPeriodOptions? periods = null, TemplateMeasureDefinition[]? measures = null)
    {
        var templates = await ToolAsync(client, "scaffold_templates", new { });
        var template = templates.GetProperty("templates").EnumerateArray().Single(value => value.GetProperty("id").GetString() == "builtin:blank");
        var request = new
        {
            schemaVersion = 1,
            templateId = "builtin:blank",
            templateBaseline = template.GetProperty("baseline").GetString(),
            projectName = name,
            locale = "zh-cn",
            calendar = periods is null ? null : new { kind = "simple", startYear = 2024, endYear = 2024, tableName = periods.DateTable, numberedColumns = false },
            periods = JsonSerializer.SerializeToElement(periods, JsonSerializerOptions.Web),
            measures = JsonSerializer.SerializeToElement(measures, JsonSerializerOptions.Web),
            templateQueries = unitMarker is null ? null : UnitSelection,
            unitMarker
        };
        var output = Path.Combine(root, name);
        var plan = await ToolAsync(client, "scaffold_plan", new { request, output });
        Assert.False(Directory.Exists(output));
        var approve = plan.GetProperty("digest").GetString()!;
        scaffoldDigests.Add(approve);
        var created = await ToolAsync(client, "scaffold_create", new { request, output, approve });
        Assert.True(created.GetProperty("projectCreated").GetBoolean());
        Assert.True(created.GetProperty("verified").GetBoolean());
        return created;
    }

    /// <summary>要求完整工具成功并返回可独立保留的结构化数据.</summary>
    private static async Task<JsonElement> ToolAsync(McpWireClient client, string name, object arguments)
    {
        var response = await client.RequestAsync("tools/call", new { name, arguments });
        Assert.True(response.TryGetProperty("result", out var result), response.ToString());
        Assert.False(result.GetProperty("isError").GetBoolean(), result.ToString());
        return result.GetProperty("structuredContent").Clone();
    }

    /// <summary>要求工具业务错误并读取稳定错误码, 不忽略协议失败.</summary>
    private static async Task<string?> ToolErrorAsync(McpWireClient client, string name, object arguments)
    {
        var response = await client.RequestAsync("tools/call", new { name, arguments });
        var result = response.GetProperty("result");
        Assert.True(result.GetProperty("isError").GetBoolean(), result.ToString());
        return result.GetProperty("structuredContent").GetProperty("error").GetProperty("code").GetString();
    }

    /// <summary>仅清理测试登记的脚手架回执和独占临时根, 不枚举或清空其他用户数据.</summary>
    public void Dispose()
    {
        foreach (var digest in scaffoldDigests)
        {
            var path = Path.Combine(RuntimeEnvironment.UserDataDirectory(), "scaffold", "plans", digest + ".json");
            if (!File.Exists(path)) continue;
            using var document = JsonDocument.Parse(File.ReadAllBytes(path));
            var output = document.RootElement.GetProperty("plan").GetProperty("outputPath").GetString()!;
            if (!output.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) continue;
            File.Delete(path);
            var lease = Path.ChangeExtension(path, ".lock");
            if (File.Exists(lease)) File.Delete(lease);
        }
        if (Directory.Exists(root)) Directory.Delete(root, true);
    }
}
