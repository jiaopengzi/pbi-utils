// FilePath    : pbi-utils\src\PbiUtils.Host\Bridge\Protocol\BridgeMethods.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 集中声明实际桥接方法, 契约测试核对分发与 schema 不漂移.

namespace PbiUtils.Host.Bridge.Protocol;

/// <summary>桥接会话内固定的业务分发职责. 取消由会话控制通道单独裁决.</summary>
internal enum BridgeDomain
{
    Settings, Cancellation, McpConnections, Updates, Documentation, Learning, Connections, Model, Sample, Scaffolding
}

/// <summary>每个第一方方法在这里声明其精确名称和负责分发的领域.</summary>
public static class BridgeMethods
{
    // 按协议目录的原顺序保存. 重复键在初始化时失败, 禁止按前缀匹配或动态注册.
    private static readonly OrderedDictionary<string, BridgeDomain> Routes = new(StringComparer.Ordinal)
    {
        { "ui.settings", BridgeDomain.Settings },
        { "ui.saveSettings", BridgeDomain.Settings },
        { "ui.dialogRespond", BridgeDomain.Settings },
        { "logging.settings", BridgeDomain.Settings },
        { "logging.save", BridgeDomain.Settings },
        { "logging.openDirectory", BridgeDomain.Settings },
        { "app.info", BridgeDomain.Settings },
        { "mcp.configuration", BridgeDomain.Settings },
        { "app.resetUserData", BridgeDomain.Settings },
        { "doctor", BridgeDomain.Settings },
        { "request.cancel", BridgeDomain.Cancellation },
        { "mcp.connections", BridgeDomain.McpConnections },
        { "mcp.disconnect", BridgeDomain.McpConnections },
        { "mcp.setAdmission", BridgeDomain.McpConnections },
        { "updates.status", BridgeDomain.Updates },
        { "updates.save", BridgeDomain.Updates },
        { "updates.check", BridgeDomain.Updates },
        { "updates.open", BridgeDomain.Updates },
        { "documentation.query", BridgeDomain.Documentation },
        { "documentation.export", BridgeDomain.Documentation },
        { "learning.update", BridgeDomain.Learning },
        { "learning.close", BridgeDomain.Learning },
        { "learning.open", BridgeDomain.Learning },
        { "powerbi.instances", BridgeDomain.Connections },
        { "powerbi.serviceStatus", BridgeDomain.Connections },
        { "powerbi.serviceSignIn", BridgeDomain.Connections },
        { "powerbi.serviceDeleteLogin", BridgeDomain.Connections },
        { "powerbi.serviceSignOut", BridgeDomain.Connections },
        { "powerbi.serviceModels", BridgeDomain.Connections },
        { "powerbi.serviceModelSummary", BridgeDomain.Connections },
        { "powerbi.serviceRecentModels", BridgeDomain.Connections },
        { "powerbi.serviceDeleteRecentModel", BridgeDomain.Connections },
        { "remote.form", BridgeDomain.Connections },
        { "remote.mutate", BridgeDomain.Connections },
        { "project.disconnect", BridgeDomain.Connections },
        { "project.connectLocal", BridgeDomain.Connections },
        { "project.connectExternalTool", BridgeDomain.Connections },
        { "project.connectRemote", BridgeDomain.Connections },
        { "project.connectService", BridgeDomain.Connections },
        { "format_m", BridgeDomain.Model },
        { "format_dax", BridgeDomain.Model },
        { "format_tmdl", BridgeDomain.Model },
        { "dax.format", BridgeDomain.Model },
        { "model.formatMeasures", BridgeDomain.Model },
        { "model.udfLint", BridgeDomain.Model },
        { "model.exportTables", BridgeDomain.Model },
        { "model.tableStatistics", BridgeDomain.Model },
        { "model.exportLocation", BridgeDomain.Model },
        { "model.openExportDirectory", BridgeDomain.Model },
        { "model.edit", BridgeDomain.Model },
        { "model.save", BridgeDomain.Model },
        { "model.discard", BridgeDomain.Model },
        { "project.recent", BridgeDomain.Connections },
        { "project.openRecent", BridgeDomain.Connections },
        { "project.deleteRecent", BridgeDomain.Connections },
        { "project.openPath", BridgeDomain.Connections },
        { "project.open", BridgeDomain.Connections },
        { "project.inspect", BridgeDomain.Connections },
        { "sample.status", BridgeDomain.Sample },
        { "sample.chooseDirectory", BridgeDomain.Sample },
        { "sample.generate", BridgeDomain.Sample },
        { "sample.verifyTimeIntelligence", BridgeDomain.Sample },
        { "sample.clear", BridgeDomain.Sample },
        { "sample.openDirectory", BridgeDomain.Sample },
        { "scaffold.templates", BridgeDomain.Scaffolding },
        { "scaffold.templateDetails", BridgeDomain.Scaffolding },
        { "scaffold.chooseOutput", BridgeDomain.Scaffolding },
        { "scaffold.openTemplates", BridgeDomain.Scaffolding },
        { "scaffold.openDirectory", BridgeDomain.Scaffolding },
        { "scaffold.openDesktop", BridgeDomain.Scaffolding },
        { "scaffold.updateDraft", BridgeDomain.Scaffolding },
        { "scaffold.preview", BridgeDomain.Scaffolding },
        { "scaffold.create", BridgeDomain.Scaffolding },
        { "scaffold.discard", BridgeDomain.Scaffolding },
        { "configuration.context", BridgeDomain.Scaffolding },
        { "configuration.themeColors", BridgeDomain.Scaffolding },
        { "configuration.apply", BridgeDomain.Scaffolding },
        { "configuration.complete", BridgeDomain.Scaffolding },
        { "configuration.discard", BridgeDomain.Scaffolding },
        { "calendar.parseWorkdays", BridgeDomain.Scaffolding },
        { "calendar.preview", BridgeDomain.Scaffolding },
        { "udf.catalog", BridgeDomain.Scaffolding },
        { "udf.catalogRefresh", BridgeDomain.Scaffolding },
        { "udf.sources", BridgeDomain.Scaffolding },
        { "udf.daxlibPolicySave", BridgeDomain.Scaffolding },
        { "udf.sourceSave", BridgeDomain.Scaffolding },
        { "udf.sourceDelete", BridgeDomain.Scaffolding },
        { "udf.localList", BridgeDomain.Scaffolding },
        { "udf.localGet", BridgeDomain.Scaffolding },
        { "udf.localExportPreview", BridgeDomain.Scaffolding },
        { "udf.localExport", BridgeDomain.Scaffolding },
        { "udf.localSave", BridgeDomain.Scaffolding },
        { "udf.localImageSave", BridgeDomain.Scaffolding },
        { "udf.localImageDiscard", BridgeDomain.Scaffolding },
        { "udf.localDelete", BridgeDomain.Scaffolding },
    };

    /// <summary>按注册顺序提供完整的只读方法目录.</summary>
    public static IReadOnlyList<string> All => Routes.Keys;

    /// <summary>以与日志白名单相同的精确名称匹配规则定位分发领域.</summary>
    /// <param name="method">已从请求信封读取的方法名.</param>
    /// <returns>方法的固定处理领域. 未注册名称返回空.</returns>
    internal static BridgeDomain? Resolve(string method) => Routes.TryGetValue(method, out var domain) ? domain : null;
}
