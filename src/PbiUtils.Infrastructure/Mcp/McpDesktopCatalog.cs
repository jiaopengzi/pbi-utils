// FilePath    : pbi-utils\src\PbiUtils.Infrastructure\Mcp\McpDesktopCatalog.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 将现有桌面业务契约映射为固定 MCP 工具, 区分读取与需要启动写权限的副作用.

using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;
using PbiUtils.Infrastructure.Execution;

namespace PbiUtils.Infrastructure.Mcp;

/// <summary>桌面工具的固定身份、权限及真实业务参数结构.</summary>
public sealed record McpDesktopOperation(string Method, string Description, bool ReadOnly, JsonElement InputSchema);

/// <summary>显式业务白名单, 不开放弹窗答复、凭据输入、页面几何或宿主销毁控制通道.</summary>
public static class McpDesktopCatalog
{
    internal const string SampleScaffoldHelp = " Sample data adds the demo's missing calendar, Unit, DWMQHY and required DAX functions to the new project. Explicit date and group settings take precedence. Adding functions requires output compatibility level 1702 or higher.";
    internal const string LocalIconHelp = "Optional metadata.iconDataUrl accepts a PNG base64 data URL for this function. It is saved locally as /icon.png and can supply the package icon on export.";
    internal const string MarkerHelp = " A marker starting but not ending with a dot must end at a dot or the end of the name. For example, .D matches Sales.D and Sales.D.Unit but not Sales.Data.";
    internal const string AuxiliaryMeasuresHelp = " For selected groups, request.calculationGroupBaseMeasures maps Unit and/or DWMQHY to arrays of numeric measure names (isCalculationGroupBase=true). This replaces matching suffixes or adds missing markers in that order, sharing a dot at marker boundaries. Review model.auxiliarySettings.markerDifferences before setting request.reconcileMarkerGroups to replace observed suffixes on the selected measures with the requested markers. Check report references. DWMQHY also writes four tooltip measures in request.dwmqhyFolder (default DWMQHY).";
    internal const string AuxiliaryPrecedenceHelp = "calculationGroupPrecedences accepts integer priorities from 0 to 2147483647 for Unit and/or DWMQHY. Omitted priorities preserve existing values or allocate available defaults starting at 90 for Unit and 60 for DWMQHY. Priorities in the resulting model must be distinct.";
    private static readonly string[] DirectoryFields = ["path"];
    private static readonly string[] RemoteAddressFields = ["server", "database"];
    private static readonly Dictionary<string, McpDesktopOperation> Operations = Load();
    public static IReadOnlyList<McpDesktopOperation> All { get; } = Operations.Values.OrderBy(item => item.Method, StringComparer.Ordinal).ToArray();

    /// <summary>核心版和桌面版图片工具使用同一草稿上传契约.</summary>
    internal static McpDesktopOperation LocalUdfImageUpload => Operations["udf.localImageSave"];
    internal static McpDesktopOperation LocalUdfImageDiscard => Operations["udf.localImageDiscard"];

    /// <summary>从桌面保存契约读取本地 UDF 标签的写入约束, 供核心 MCP 保存工具复用.</summary>
    internal static JsonElement LocalUdfSaveTags => Operations["udf.localSave"].InputSchema.GetProperty("properties").GetProperty("definition")
        .GetProperty("properties").GetProperty("metadata").GetProperty("properties").GetProperty("tags");

    /// <summary>核心工具与桌面工具复用辅助计算组优先级的参数值域和固定键名.</summary>
    internal static JsonElement AuxiliaryPrecedences => Operations["configuration.apply"].InputSchema.GetProperty("$defs").GetProperty("calculationGroupPrecedences");

    /// <summary>查询固定方法; 未声明方法不能经 IPC 执行.</summary>
    public static bool TryGet(string method, out McpDesktopOperation operation) => Operations.TryGetValue(method, out operation!);

    /// <summary>解压编译嵌入的权威机器契约, 资源损坏或缺少声明时启动失败.</summary>
    private static Dictionary<string, McpDesktopOperation> Load()
    {
        using var stream = typeof(McpDesktopCatalog).Assembly.GetManifestResourceStream("PbiUtils.Mcp.DesktopBridgeSchema.br")
            ?? throw new InvalidOperationException("MCP desktop contract missing");
        using var json = new BrotliStream(stream, CompressionMode.Decompress);
        using var document = JsonDocument.Parse(json);
        var schemas = document.RootElement.GetProperty("allOf").EnumerateArray().ToDictionary(
            rule => rule.GetProperty("if").GetProperty("properties").GetProperty("method").GetProperty("const").GetString()!,
            rule => rule.GetProperty("then").GetProperty("properties").GetProperty("params").Clone(), StringComparer.Ordinal);
        var definitions = document.RootElement.GetProperty("$defs");
        // CLI 单独发布参数 schema, 保留辅助表参数引用所需的定义.
        foreach (var method in new[] { "scaffold.updateDraft", "configuration.apply" })
        {
            var parameters = JsonNode.Parse(schemas[method].GetRawText())!;
            parameters["$defs"] = JsonSerializer.SerializeToNode(new
            {
                unitMarker = definitions.GetProperty("unitMarker"),
                dwmqhyMarkers = definitions.GetProperty("dwmqhyMarkers"),
                dwmqhyDate = definitions.GetProperty("dwmqhyDate"),
                calculationGroupPrecedences = definitions.GetProperty("calculationGroupPrecedences")
            });
            schemas[method] = JsonSerializer.SerializeToElement(parameters);
        }
        Dictionary<string, McpDesktopOperation> result = new(StringComparer.Ordinal);
        void Add(string method, string description, JsonElement? inputSchema = null)
        {
            if (!BusinessOperationCatalog.TryGet(method, out var business)) throw new InvalidOperationException("Business operation metadata missing");
            result.Add(method, new(method, description, !business.HasSideEffects, inputSchema ?? schemas[method]));
        }

        Add("doctor", "Read the desktop runtime diagnostic.");
        Add("app.info", "Read product and platform information.");
        Add("mcp.configuration", "Read the installed local MCP client configuration.");
        Add("ui.settings", "Read language, editor and display preferences.");
        Add("ui.saveSettings", "Save application language, editor and display preferences.");
        Add("logging.settings", "Read business logging preferences.");
        Add("updates.status", "Read saved product update preferences and the selected source's most recent check without network access.");
        Add("updates.save", "Save the specified product update preferences. Provide automaticCheck, source (github or gitee), or both. Other preferences retain their current values.");
        Add("logging.save", "Save business logging level.");
        Add("logging.openDirectory", "Open the application log directory on this computer.");
        Add("documentation.query", "Search the bundled DAX or Power Query M function catalog. Omit group for all entries or use a returned group key. View is category or alpha; pagination uses offset and limit.");
        var documentationExport = System.Text.Json.Nodes.JsonNode.Parse(schemas["documentation.export"].GetRawText())!;
        documentationExport["required"] = new System.Text.Json.Nodes.JsonArray("outputPath");
        documentationExport["properties"] = JsonSerializer.SerializeToNode(new
        {
            outputPath = new { type = "string", minLength = 3, maxLength = 2048 },
            allowOverwrite = new { type = "boolean" }
        });
        Add("documentation.export", "Generate the four standalone HTML pages for DAX and Power Query M in the absolute local output directory (its parent must exist). Replacing existing documentation pages requires allowOverwrite=true.", JsonSerializer.SerializeToElement(documentationExport));
        Add("learning.open", "Open the pbi-utils author's website in the system browser.");
        Add("powerbi.instances", "Discover running local Power BI Desktop instances and their verified report paths. Set reuseRecentDetails to reuse matching model details for up to 15 seconds. Each call enumerates current instances.");
        Add("powerbi.serviceStatus", "Read Power BI Service sign-in status.");
        Add("powerbi.serviceSignIn", "Explicitly start Microsoft sign-in in the system browser; this is the only authentication interaction and does not open the pbi-utils window. Credentials stay in Microsoft login.");
        Add("powerbi.serviceDeleteLogin", "Delete a saved Service login record.");
        Add("powerbi.serviceSignOut", "Sign out of Service and disconnect its active model.");
        Add("powerbi.serviceModels", "List models available to the existing Service account.");
        Add("powerbi.serviceModelSummary", "Read the selected Service model summary using its catalog handle without switching the current model.");
        Add("powerbi.serviceRecentModels", "Read account-scoped recent Service models.");
        Add("powerbi.serviceDeleteRecentModel", "Remove a recent Service model record, without deleting the remote model.");
        Add("remote.form", "Read the remote connection form identity. Enter passwords only in the pbi-utils application.");
        Add("remote.mutate", "Delete one saved remote connection record or clear its saved password. Never returns credentials or deletes the remote model.");
        // MCP 仅允许当前 Windows 身份直连 SSAS, 不公开凭据、表单身份或最近记录存储开关.
        var remoteConnection = JsonSerializer.SerializeToElement(new
        {
            type = "object",
            additionalProperties = false,
            required = RemoteAddressFields,
            properties = new { server = new { type = "string", minLength = 1, maxLength = 1024 }, database = new { type = "string", minLength = 1, maxLength = 200 } }
        });
        Add("project.connectRemote", "Connect directly to SSAS with server and database using only the current Windows identity. No credentials, local form or saved connection changes; remote models remain read-only. Startup write permission is required.", inputSchema: remoteConnection);
        var localConnection = System.Text.Json.Nodes.JsonNode.Parse(schemas["project.connectLocal"].GetRawText())!;
        localConnection["required"] = new System.Text.Json.Nodes.JsonArray("processId", "instanceId");
        Add("project.connectLocal", "Connect to the exact discovered Desktop instance using its processId and instanceId; rejects replaced instances. Startup write permission is required, without additional confirmation.",
            JsonSerializer.SerializeToElement(localConnection));
        Add("project.openPath", "Open or reuse an exact local PBIP/PBIX path through the verified Desktop file workflow. Rejects network, device and link paths; does not modify model contents. Startup write permission is required, without a file picker or additional confirmation.");
        Add("project.connectService", "Connect to an available Service model for read-only use.");
        Add("project.disconnect", "Disconnect the current application model with startup write permission and no additional confirmation.");
        Add("project.recent", "List recent local Power BI project records.");
        Add("project.openRecent", "Open a saved recent project using the normal Desktop connection workflow.");
        Add("project.deleteRecent", "Remove a recent project record without deleting its files.");
        Add("project.inspect", "Read the current connected project and authoritative model snapshot.");
        Add("dax.format", "Format DAX locally with the existing formatter, preserving tokens and calculation semantics.");
        Add("model.formatMeasures", "Preview local DAX formatting for selected existing measures at the exact current projectId and baselineId. Supply targets as an array of table/name pairs or null for all measures; the optional targetMask represents a compact partial selection. Empty expressions are skipped. To save, pass the same parameter object as the JSON value of desktop_model_edit with operation=measure.format and property=items.");
        Add("model.udfLint", "Validate the supported UDF structure without changing the model.");
        Add("model.tableStatistics", "Read available storage statistics and row counts for the current model. Power BI Service counts use exact queries under the current account's security context. Does not refresh data.");
        Add("model.exportLocation", "Read the latest successfully used model export directory.");
        var export = System.Text.Json.Nodes.JsonNode.Parse(schemas["model.exportTables"].GetRawText())!;
        export["required"]!.AsArray().Add("outputPath");
        export["properties"]!["outputPath"] = JsonSerializer.SerializeToNode(new { type = "string", minLength = 1, maxLength = 2048 });
        export["properties"]!["allowOverwrite"] = JsonSerializer.SerializeToNode(new { type = "boolean" });
        export["allOf"]!.AsArray().Add(JsonSerializer.SerializeToNode(new
        {
            @if = new { properties = new { format = new { @const = "csv" }, tables = new { minItems = 2 } } },
            then = new { properties = new { allowOverwrite = new { @const = false } } }
        }));
        Add("model.exportTables", "Export selected tables at the exact local absolute outputPath. For XLSX or one CSV, specify a file of that format. Replacing an existing file requires allowOverwrite=true. For multiple CSVs, specify a new directory in an existing parent. Existing directories cannot be replaced.", JsonSerializer.SerializeToElement(export));
        Add("model.openExportDirectory", "Open the existing verified model export directory.");
        Add("model.edit", "Edit the current writable model. Use table.set with objectName=table name, property=description and empty table. For measure.batch set property=items and value to JSON with baselineId and items (action, table, name and changed fields). For measure.format set property=items and value to the same JSON parameters used for desktop_model_formatMeasures; the host verifies the baseline and saves all formatted measures in one operation. For table.deleteBatch or udf.deleteUnused supply objectName=selection, property=items, an empty table and a JSON string value with projectId, baselineId and the exact tables or names array. table.deleteBatch also removes incident relationships and rejects surviving dependencies or unverifiable references. Check report usage separately. All deletions require confirm=true, including delete items inside measure.batch. Obtain identifiers from desktop_project_inspect; use configuration.apply for calendar, period and UDF installation.", McpModelEdit.Schema(schemas["model.edit"]));
        Add("model.save", "Complete an existing supported pending save without replaying model modifications.");
        Add("model.discard", "Discard only uncommitted application edits after rereading the authoritative model.");
        Add("sample.status", "Read sample table statistics and coveredThrough, the last covered date across orders, inventory and target end dates.");
        var directorySchema = JsonSerializer.SerializeToElement(new
        {
            type = "object",
            additionalProperties = false,
            required = DirectoryFields,
            properties = new { path = new { type = "string", minLength = 3, maxLength = 2048 } }
        });
        var sampleDirectorySchema = System.Text.Json.Nodes.JsonNode.Parse(schemas["sample.chooseDirectory"].GetRawText())!;
        sampleDirectorySchema["required"]!.AsArray().Add("path");
        sampleDirectorySchema["properties"]!["path"] = System.Text.Json.Nodes.JsonNode.Parse(directorySchema.GetProperty("properties").GetProperty("path").GetRawText());
        Add("sample.chooseDirectory", "Bind an explicit local output path to this client. Omit purpose for retail samples or set purpose=timeIntelligence for the independent verification project.", JsonSerializer.SerializeToElement(sampleDirectorySchema));
        Add("sample.generate", "Generate or append the sample dataset. Incremental dates must overlap store operations and exclude existing coverage. Explicit mode and atomic publication apply.");
        Add("sample.verifyTimeIntelligence", "First bind a path with sample.chooseDirectory using purpose=timeIntelligence in this client. Create the independent verification PBIP in its TimeIntelligence child. Fails if the child exists. Returns projectPath.");
        Add("sample.clear", "Clear only the application-owned sample outputs using the explicit clear operation and verified output ownership.");
        Add("sample.openDirectory", "Open this client's retail directory by default. Set purpose=timeIntelligence to open its separately selected verification output directory.");
        Add("scaffold.templates", "List built-in and user PBIP templates.");
        Add("scaffold.templateDetails", "Read selected template fields, measures and available configuration.");
        Add("scaffold.chooseOutput", "Bind an existing local parent directory for new PBIP projects to this client.", directorySchema);
        Add("scaffold.openTemplates", "Open the user template directory.");
        Add("scaffold.openDirectory", "Open the successfully created PBIP directory.");
        Add("scaffold.openDesktop", "Open the created PBIP through the existing Power BI Desktop workflow.");
        Add("scaffold.updateDraft", "Update the new-project draft using the existing validated template/calendar/UDF configuration. For section periods, select base measures outside the verified time-intelligence outputs in the template. Generated names inherit .单位 or .% from the base measure. Percentage templates use .%. For section base, value.unitMarker defaults to .单位 for Unit." + MarkerHelp + " For DWMQHY, value.dwmqhyDate sets the table and date column. value.dwmqhyMarkers sets the literal measure-name markers period, startDate and endDate. Defaults are .D, .开始日期 and .结束日期. No two markers may be equal or contain one another. Matching is case-sensitive. In section base, " + AuxiliaryPrecedenceHelp);
        Add("scaffold.preview", "Freeze the complete current draft. Only ordinary measures are remembered for future projects. Fixed theme names from scaffold.templates are excluded automatically. Pass projectOnlyMeasureIndexes (unique zero-based indexes in the final measures list) for renamed theme rows or other project-only rows. This never removes rows from the plan." + SampleScaffoldHelp);
        Add("scaffold.create", "Create the previously previewed PBIP, preserving baseline, ownership, file transaction and exact-plan validation.");
        Add("scaffold.discard", "Discard the application new-project draft, without deleting created projects.");
        Add("configuration.context", "Read the current model configuration including templates, calendar, time intelligence and UDF context.");
        Add("configuration.themeColors", "Preview 15 editable color measures without writing. Use kind=defaults, kind=json with exported theme text and optional baseTheme, or kind=model with targetId and project.baselineId from desktop_configuration_context in this session. The model option reads the saved local PBIP report or returns defaults for a verified PBIX. Missing PBIP or JSON colors can inherit from the exact base theme version installed with Desktop. No installation path is accepted. Optional namingLanguage selects zh (default, 主题 / 颜色.1) or en (Theme / Color.1) for names, descriptions and folder. alternateMeasures contains the same colors in the other language, in matching order. Review defaulted names, merge measures into your draft, then use the existing scaffold or configuration workflow.");
        Add("configuration.apply", "Apply configuration to the exact current model and baseline. Apply the exact requested periods to each selected base measure. Verified time-intelligence outputs cannot be selected as base measures. Removing existing periods requires request.allowPeriodRemoval=true. Multiple bases require at least one period. Generated names inherit .单位 or .% from the base measure. Percentage templates use .%. Section auxiliary accepts request.templateQueries from configuration_catalog and optional templateQueryGroups for M items. Select DWMQHY and use request.dwmqhyDate with table and column from the model when choosing a date column. The default is Calendar[Dates] when available. Optional request.dwmqhyMarkers sets the literal measure-name markers period, startDate and endDate. Defaults are .D, .开始日期 and .结束日期. No two markers may be equal or contain one another. Matching is case-sensitive. For Unit, request.unitMarker sets the measure-name marker (default .单位)." + MarkerHelp + " In the auxiliary request, " + AuxiliaryPrecedenceHelp + AuxiliaryMeasuresHelp + " Overwriting selected existing helpers requires request.allowAuxiliaryReplacement=true. If renamed or moved measures are used by the current enhanced PBIP report, obtain approval and set request.allowReportSave=true to let Desktop save the whole project and synchronize its report. Resolve unsaved edits first. To replace an existing date table whose generated origin cannot be verified, set request.allowCalendarReplacement to true for that calendar request. Keep the dates key and overwrite the other columns with the selection. Review affected relationships using the current model calendar preview. Use request.calendarRelationships with one exact name and action per conflict: remove, or replace with fromColumn and/or toColumn from that endpoint's preview candidates. The changes are applied with the date table. Startup write permission and compatibility-upgrade checks still apply.");
        Add("configuration.complete", "Complete supported pending configuration save stages without replaying model changes.");
        Add("configuration.discard", "Discard uncommitted model configuration after authoritative reread.");
        Add("calendar.parseWorkdays", "Parse and validate custom calendar overrides in CSV/TSV with date, status and description columns. Status must be 工作日, 周末, 补班, 调休 or 假期.");
        Add("calendar.preview", "Preview the date table function and invocation for the exact template or model baseline. For a model replacement, relationshipConflicts includes both endpoints, the full date field catalog and the original relationship definitionTmdl for backup. Newly chosen endpoint fields are included in the date table output.");
        Add("udf.catalog", "Search cached UDF packages by function name, description or DAX. Use action dependencyOptions with optional query to find full function names and exact versions across cached packages. Use dependencyPage.nextOffset as offset and status.baseline as catalogBaseline to continue. Combine the selected item with source and any sourceBaseline for a local dependency. Use action package for details including officialDocumentationUrl for DAXLib. includeReadmeImages can download missing supported images for the requested package. Use action tmdl with packageId and version to read a Power BI createOrReplace script for that exact package.");
        Add("udf.catalogRefresh", "Explicitly refresh the selected UDF source over the network. DAXLib defaults to Gitee. The GitHub preference tries GitHub first, with Gitee fallback on eligible network or access failures. usedMirror identifies Gitee content. fellBackToMirror identifies a fallback in this refresh. A failed refresh retains the current snapshot.");
        Add("udf.sources", "Read configured UDF sources, their baselines, and the saved DAXLib GitHub preference.");
        Add("udf.daxlibPolicySave", "Save the DAXLib download preference. Set preferGitHub to true to try GitHub before Gitee fallback, or false to use Gitee directly. Applies to subsequent explicit refreshes.");
        Add("udf.sourceSave", "Create or update a UDF source with its exact configuration baseline.");
        Add("udf.sourceDelete", "Delete a UDF source after baseline validation.");
        Add("udf.localList", "List stored local UDF definitions. Reuse metadata.authors or use the entry id as packageId and its baseline, definition.name and definition.version for a local dependency.");
        Add("udf.localGet", "Read a local UDF and its exact baseline. Set includeReadmeImages to return the first PNG batch, imageOffset to continue at readmeImageNextOffset for the same baseline, or includeReadmeImagePaths to map verified links to their saved PNG file names.");
        Add("udf.localImageSave", "Upload a static PNG to a local UDF draft. Provide a 32-digit lowercase hexadecimal draftId, the target function name and its exact version. When editing or forking, also provide the source id and baseline. Set requireExistingDraft when continuing an existing draft. Use the returned images/<name>-<version>/001.png style path in Markdown and pass the draftId as definition.imageDraftId when saving. Requires --allow-write.");
        Add("udf.localImageDiscard", "Discard staged local UDF Markdown images for the exact draftId and its original source id/baseline, if supplied on upload. Requires --allow-write.");
        Add("udf.localSave", "Save a local TMDL UDF. Edits require the source ID and baseline. Editing or renaming keeps the version and ID. Set fork=true with a different exact version to preserve the source and create a new ID. Conflicting versions are rejected. Use the returned ID and baseline. " + LocalIconHelp);
        Add("udf.localDelete", "Delete a local UDF after exact baseline validation.");
        return result;
    }
}
