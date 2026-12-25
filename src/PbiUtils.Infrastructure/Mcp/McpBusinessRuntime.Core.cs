// FilePath    : pbi-utils\src\PbiUtils.Infrastructure\Mcp\McpBusinessRuntime.Core.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 将现有 CLI/共享用例注册为类型化 MCP 工具, 不执行 shell 或构造临时请求文件.

using System.Text.Json.Nodes;
using PbiUtils.Infrastructure.Models.Pbip;
using PbiUtils.Infrastructure.Diagnostics;
using PbiUtils.Application.Models;
using PbiUtils.Application.Diagnostics;
using PbiUtils.Application.Code;
using PbiUtils.Application;
using PbiUtils.Application.Scaffolding;
using PbiUtils.Application.Udf;
using PbiUtils.Application.Updates;
using PbiUtils.Core;
using PbiUtils.Infrastructure;
using PbiUtils.Infrastructure.Scaffolding;

using PbiUtils.Application.Calendar.TimeIntelligence;
using PbiUtils.Application.Calendar;
using PbiUtils.Infrastructure.Scaffolding.Templates;

namespace PbiUtils.Infrastructure.Mcp;

public sealed partial class McpBusinessRuntime
{
    /// <summary>固定业务白名单与写入标记; 预览不改项目, 联网更新必须显式调用.</summary>
    private void RegisterCoreTools()
    {
        Register<EmptyInput>("server_info", "Report the exact pbi-utils release tag, startup write permission and transport. No credentials or AI provider are needed.", false,
            (_, _) => Task.FromResult<object>(new { version = Product.ReleaseTag, allowWrite = AllowWrite, transport = "stdio", offlineConfiguration = "PBIP", maxInputBytes = 4 * 1024 * 1024 }));
        Register<EmptyInput>("doctor", "Inspect the local pbi-utils runtime without modifying models or opening Power BI.", false,
            (_, token) => Task.FromResult<object>(new DoctorService(new RuntimeEnvironment()).Execute(token)));
        Register<UpdateCheckInput>("updates_check", "Check stable and prerelease product releases from github or gitee. Manual checks default to github. automatic=true defaults to the saved source and respects the automatic-check preference and 24-hour interval. Returns checkedNow and the result with exact release tags and bounded notes. Caches results without changing preferences. Network failure is a tool error.", false,
            async (input, token) =>
            {
                var source = input.Source ?? (input.Automatic ? productUpdates.Read().Settings.Source : "github");
                return await productUpdates.CheckAsync(source, input.Automatic, token);
            }, openWorld: true);
        Register<UpdateReleasePageInput>("updates_release_page", "Get the official product releases URL for github, gitee or the saved source when omitted. Works without a previous check or network access. The client can present the URL to the user.", false,
            (input, _) =>
            {
                var source = input.Source ?? productUpdates.Read().Settings.Source;
                return Task.FromResult<object>(new { source, url = ProductUpdatePolicy.ReleasesLink(source) });
            });
        Register<ProjectInput>("project_inspect", "Read a specific local PBIP project, full baseline, model metadata and report pages. Does not execute DAX/M or refresh data sources.", false,
            async (input, token) => await InspectAsync(input.Project, token));
        Register<ProjectInput>("model_inspect", "Read local PBIP model metadata, including relationships, roles with table filters and column permissions, and the complete baseline.", false,
            async (input, token) => { var value = await InspectAsync(input.Project, token); return new { value.ProjectId, value.BaselineId, value.Model, value.Warnings }; });
        Register<ProjectInput>("measure_list", "List measures from a local PBIP project, including expressions and formatting.", false,
            async (input, token) => { var value = await InspectAsync(input.Project, token); return new { value.ProjectId, value.BaselineId, value.Model.Measures, value.Warnings }; });
        Register<ProjectInput>("report_inspect", "Read report pages and visual metadata from a local PBIP project.", false,
            async (input, token) => { var value = await InspectAsync(input.Project, token); return new { value.ProjectId, value.BaselineId, value.ReportFormat, value.Pages, value.Warnings }; });
        Register<ProjectInput>("udf_list", "Read installed functions and compatibility level from a local PBIP project.", false,
            async (input, token) => { var value = await InspectAsync(input.Project, token); return new { value.ProjectId, value.BaselineId, value.Model.CompatibilityLevel, value.Model.Functions, value.Warnings }; });
        foreach (var operation in CodeFormatting.All)
        {
            Register<FormatInput>(operation.Name, $"Format {operation.DisplayName} locally. Returns formatted text without executing it.", false,
                (input, token) => Task.FromResult<object>(operation.Format(input.Text, token)),
                describeParameters: properties =>
                {
                    properties["text"]!["minLength"] = 1;
                    properties["text"]!["maxLength"] = CodeFormatting.MaximumTextLength;
                });
        }
        Register<EmptyInput>("scaffold_templates", "List built-in and user PBIP templates with the exact template IDs and baselines required by scaffold_plan.", false,
            async (_, token) => new { templates = await scaffold.Catalog.ListAsync(token) });
        Register<TemplateInput>("scaffold_template_inspect", "Read actual template tables, date capabilities and default roles using the template ID and baseline.", false,
            async (input, token) => await new ScaffoldTemplateInspector(scaffold.Catalog, userRoot).InspectAsync(input.TemplateId, input.TemplateBaseline, token));
        Register<ConfigurationCatalogInput>("configuration_catalog", "List date fields, time-intelligence templates and auxiliary definitions for scaffold and configuration tools. DWMQHY is a single calculation group with 51 period items. Optional dwmqhyDate sets the table and column for the DWMQHY TMDL preview, defaulting to Calendar[Dates]. Optional dwmqhyMarkers sets the literal measure-name markers period, startDate and endDate. Defaults are .D, .开始日期 and .结束日期. No two markers may be equal or contain one another. Matching is case-sensitive. Optional unitMarker previews the Unit calculation group TMDL using that measure-name marker (default .单位)." + McpDesktopCatalog.MarkerHelp + " Optional calculationGroupPrecedences sets integer priorities from 0 to 2147483647 for the Unit and DWMQHY TMDL previews.", false,
            (input, _) => Task.FromResult<object>(new { calendarFields = ScaffoldCalendarFields.All, recommendedFields = ScaffoldCalendarFields.Recommended, simpleFields = ScaffoldCalendarFields.Simple, periodTemplates = ScaffoldTimeIntelligence.Templates, templateQueries = ScaffoldTemplateQueries.PreviewCatalog(input.UnitMarker, input.DwmqhyMarkers, input.DwmqhyDate, input.CalculationGroupPrecedences) }),
            describeParameters: DescribeAuxiliaryPrecedences);
        Register<CalendarInput>("calendar_preview", "Compile a Power Query calendar function and invocation without changing a model. Select fields such as YearShort for two-digit years. Each override has date, status and description; status must be 工作日, 周末, 补班, 调休 or 假期.", false,
            (input, token) => Task.FromResult<object>(ScaffoldCalendarM.Compile(input.Options, ScaffoldCalendarFields.Resolve(input.Options), input.Locale, cancellationToken: token)));
        Register<PeriodInput>("period_preview", "Generate time-intelligence DAX, names, descriptions and display folders without changing a model. Names start with the base measure, followed by the period number and ID. The base measure's .单位 marker moves after the period ID for numeric outputs. Percentage templates and measures with a base .% marker use one trailing .%, for example Sales.03.DOD.%. Display folders omit the inherited markers.", false,
            (input, token) => { token.ThrowIfCancellationRequested(); return Task.FromResult<object>(new { measures = ScaffoldTimeIntelligence.Generate(input.BaseMeasure, input.Options, input.ReservedTableNames) }); });
        Register<ScaffoldInput>("scaffold_plan", "Preview a new PBIP project from this explicit request without saving desktop template preferences. Obtain templateId/templateBaseline with scaffold_templates. request supports calendar, time intelligence, measures, sample data, UDFs and auxiliary queries." + McpDesktopCatalog.SampleScaffoldHelp + " Select DWMQHY in request.templateQueries to customize it. Set request.dwmqhyDate with the table and date column from the resulting model to choose a custom binding. Optional request.dwmqhyMarkers sets period, startDate and endDate. Defaults are .D, .开始日期 and .结束日期. No two markers may be equal or contain one another. Matching is case-sensitive. For Unit, request.unitMarker sets the measure-name marker (default .单位)." + McpDesktopCatalog.MarkerHelp + " Review returned digest before creating. In the request, " + McpDesktopCatalog.AuxiliaryPrecedenceHelp, false,
            async (input, token) => await PrepareScaffoldAsync(input, token),
            describeParameters: properties => DescribeAuxiliaryPrecedences(properties["request"]!["properties"]!));
        Register<ScaffoldCreateInput>("scaffold_create", "Create the previously reviewed new project using the identical request/output and exact approve digest from scaffold_plan. Requires startup --allow-write. Never overwrites an existing target.", true,
            async (input, token) => await CreateScaffoldAsync(input, token),
            describeParameters: properties => DescribeAuxiliaryPrecedences(properties["request"]!["properties"]!));
        Register<DigestInput>("scaffold_discard", "Discard this server's uncommitted scaffold preview and its temporary preparation files. Never deletes a created project.", false,
            async (input, token) => new { discarded = await DiscardScaffoldAsync(input.Digest, token) });
        Register<ConfigurationInput>("configuration_plan", "Preview template measures, auxiliary tables, calendar, time intelligence, sample data or UDF installation in a local PBIP using the current baseline from project_inspect. Inspect model.periodMeasures first. request.periods sets the exact periods for every selected base measure. Verified time-intelligence outputs cannot be selected as base measures. Removing existing periods requires request.allowPeriodRemoval=true. Multiple bases require at least one period. Use request.templateQueries for auxiliary IDs from configuration_catalog. DWMQHY defaults to Calendar[Dates] when available. Select DWMQHY and provide request.dwmqhyDate with table and column to bind another DateTime column. Optional request.dwmqhyMarkers sets period, startDate and endDate. Defaults are .D, .开始日期 and .结束日期. No two markers may be equal or contain one another. Matching is case-sensitive. For Unit, request.unitMarker sets the measure-name marker (default .单位)." + McpDesktopCatalog.MarkerHelp + " In the auxiliary request, " + McpDesktopCatalog.AuxiliaryPrecedenceHelp + McpDesktopCatalog.AuxiliaryMeasuresHelp + " Overwriting selected same-name objects requires request.allowAuxiliaryReplacement=true. To plan replacement of a date table whose generated origin cannot be verified, set request.allowCalendarReplacement to true for that calendar request. Keep the dates key and overwrite the other columns with the selection. Review affected relationships using the current model calendar preview. Use request.calendarRelationships with one exact name and action per conflict: remove, or replace with fromColumn and/or toColumn from that endpoint's preview candidates. The changes are applied with the date table. No target writes occur. Review the returned planId and digest before configuration_apply.", false,
            async (input, token) => await PrepareConfigurationAsync(input, token),
            describeParameters: properties => DescribeAuxiliaryPrecedences(properties["request"]!["properties"]!));
        Register<PlanApplyInput>("configuration_apply", "Apply one exact configuration plan once to its bound local PBIP. Requires startup --allow-write and approve equal to its digest. Rejects changed sources/baselines. Does not refresh external data or save a live Desktop engine.", true,
            async (input, token) => await ApplyConfigurationAsync(input, token));
        Register<IdInput>("configuration_discard", "Release an uncommitted configuration plan without changing its PBIP project.", false,
            (input, _) => Task.FromResult<object>(new { discarded = DiscardConfiguration(input.Id) }));
        Register<OutputInput>("sample_inspect", "Inspect sample table statistics without writing files. coveredThrough is the latest order, inventory or target end date; lastFactDate is the latest order date.", false,
            async (input, token) => { RequirePath(input.Output); return await sample.GetAsync(input.Output, token); });
        Register<SampleInput>("sample_generate", "Generate the existing eleven-table sample dataset and PBIP. Requires --allow-write; overwrite defaults false and must be explicitly true to replace known generated output.", true,
            async (input, token) => { RequirePath(input.Output); return await sample.GenerateAsync(input.Output, input.Options, input.Overwrite, beginCommit: CommitLocalWrite, cancellationToken: token); });
        Register<OutputInput>("sample_verify_time_intelligence", "Create an independent time intelligence verification PBIP under output/TimeIntelligence. Existing files or directories at that name are preserved. Returns projectPath. Requires --allow-write.", true,
            async (input, token) => { RequirePath(input.Output); return await sample.VerifyTimeIntelligenceAsync(input.Output, CommitLocalWrite, token); });
        Register<SampleAppendInput>("sample_append", "Append a non-overlapping window with at least one open store. Customer registration must not precede birth. To continue forward, start after sample_inspect.coveredThrough. Requires --allow-write.", true,
            async (input, token) => { RequirePath(input.Output); return await sample.IncrementAsync(input.Output, input.Options, beginCommit: CommitLocalWrite, cancellationToken: token); });
        Register<SampleClearInput>("sample_clear", "Delete the fixed eleven generated CSV files and the whole pbip child directory from the selected sample output. Retains the root and unrelated files. Requires --allow-write and confirm=true.", true,
            async (input, token) => { RequireConfirmation(input.Confirm); RequirePath(input.Output); return await sample.ClearAsync(input.Output, CommitLocalWrite, token); });
        RegisterUdfTools();
    }

    /// <summary>复用桌面计算组优先级及当前模型专属的基础度量和工具提示参数约束.</summary>
    /// <param name="properties">优先级参数所属对象的属性 schema.</param>
    private static void DescribeAuxiliaryPrecedences(JsonNode properties)
    {
        properties["calculationGroupPrecedences"] = JsonNode.Parse(McpDesktopCatalog.AuxiliaryPrecedences.GetRawText());
        if (properties["calculationGroupBaseMeasures"] is null || !McpDesktopCatalog.TryGet("configuration.apply", out var operation)) return;
        var request = operation.InputSchema.GetProperty("properties").GetProperty("request").GetProperty("properties");
        foreach (var key in new[] { "calculationGroupBaseMeasures", "reconcileMarkerGroups", "dwmqhyFolder" })
            properties[key] = JsonNode.Parse(request.GetProperty(key).GetRawText());
    }

    /// <summary>仅允许绝对本地 PBIP 入口; ProjectReader 继续执行完整目录及链接边界检查.</summary>
    private static async Task<ProjectSnapshot> InspectAsync(string path, CancellationToken token)
    {
        RequirePath(path);
        if (!Path.GetExtension(path).Equals(".pbip", StringComparison.OrdinalIgnoreCase)) throw new AppException("PBIP_REQUIRED", "需要具体本地 PBIP 入口", 3);
        return await new ProjectService(new ProjectReader()).InspectAsync(path, token).ConfigureAwait(false);
    }

    /// <summary>拒绝相对、网络、设备和超限路径, 不依赖第三方客户端的工作目录.</summary>
    private static void RequirePath(string? path)
    {
        if (path?.Length > 2048) throw new AppException("INVALID_ARGUMENT", "业务路径超过 2048 字符");
        McpLocalPath.Resolve(path);
    }

    /// <summary>独立删除风险参数不能由启动写权限替代.</summary>
    private static void RequireConfirmation(bool confirmed)
    {
        if (!confirmed) throw new AppException("CONFIRMATION_REQUIRED", "此删除操作需要明确 confirm=true", 3);
    }
}
