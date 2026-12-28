// FilePath    : pbi-utils\src\PbiUtils.Host\BusinessContext.Composition.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 为每个已认证客户端组合独立业务服务, 构造失败和完整排空均保持唯一资源所有者.

using PbiUtils.Windows.Models.Connected;
using PbiUtils.Windows.Desktop.Files;
using PbiUtils.Windows.Desktop.Discovery;
using PbiUtils.Windows.Connections.PowerBiService;
using PbiUtils.Infrastructure.Settings;
using PbiUtils.Infrastructure.TemplateMeasures;
using PbiUtils.Infrastructure.Projects;
using PbiUtils.Infrastructure.Models.Pbip;
using PbiUtils.Infrastructure.Models.Export;
using PbiUtils.Infrastructure.Logging;
using PbiUtils.Infrastructure.Diagnostics;
using PbiUtils.Infrastructure.Connections.PowerBiService;
using PbiUtils.Infrastructure.Connections;
using PbiUtils.Host.Bridge.Session;
using PbiUtils.Host.Bridge.Scaffolding;
using PbiUtils.Host.Bridge.Connections;
using PbiUtils.Host.Bridge.Configuration;
using PbiUtils.Application.Settings;
using PbiUtils.Application.SampleData;
using PbiUtils.Application.Models.Export;
using PbiUtils.Application.Models.Editing;
using PbiUtils.Application.Models;
using PbiUtils.Application.Logging;
using PbiUtils.Application.Diagnostics;
using PbiUtils.Application.Connections;
using Microsoft.Extensions.Logging;
using PbiUtils.Application;
using PbiUtils.Core;
using PbiUtils.Host.Bridge;
using PbiUtils.Infrastructure;
using PbiUtils.Infrastructure.Gui;
using PbiUtils.Infrastructure.Hosting;
using PbiUtils.Infrastructure.Mcp;
using PbiUtils.Infrastructure.Execution;
using PbiUtils.Infrastructure.SampleData;
using PbiUtils.Infrastructure.Scaffolding;
using PbiUtils.Infrastructure.Updates;
using PbiUtils.Windows;

using PbiUtils.Infrastructure.Scaffolding.Templates;

namespace PbiUtils.Host;

internal sealed partial class BusinessContext
{
    private PowerBiCloudClient? cloud;
    private UiDialogBroker? dialogs;
    private BridgeSession? bridge;
    private McpBusinessRuntime? mcp;

    /// <summary>当前连接独占账号、目标、草稿、计划及编辑服务; 全局协调由宿主另行注入.</summary>
    private void Compose(string userData, LoggingRuntime logging, IBusinessHostMcpConnections? mcpConnections)
    {
        var logs = logging.Factory;
        ChangeWorkspace? pendingWorkspace = null;
        ModelEditService? pendingEdits = null;
        ScaffoldRuntime? pendingScaffold = null;
        try
        {
            cloud = new PowerBiCloudClient(logger: logs.CreateLogger<PowerBiCloudClient>());
            var workspace = pendingWorkspace = new ChangeWorkspace(logger: logs.CreateLogger<ChangeWorkspace>());
            var reader = new ConnectedModelReader(new ProjectReader(), cloud,
                new PowerBiSchemaReader(logger: logs.CreateLogger<PowerBiSchemaReader>()), logs.CreateLogger<ConnectedModelReader>(), workspace,
                gui is null ? null : gui.BeginFocusAsync, confirmReportSave: gui is null ? null : ConfirmReportSaveAsync);
            var edits = pendingEdits = new ModelEditService(reader, reader, logs.CreateLogger<ModelEditService>());
            var connections = new ModelConnectionService(reader, logs.CreateLogger<ModelConnectionService>(), new DesktopModelFileOpener(logs.CreateLogger<DesktopModelFileOpener>()));
            var scaffold = pendingScaffold = new ScaffoldRuntime(userData, logs);
            var inspector = new ScaffoldTemplateInspector(scaffold.Catalog, userData);
            var uiSettings = new UiSettingsService(new LocalUiSettingsStore(userData), logs.CreateLogger<UiSettingsService>());
            dialogs = new UiDialogBroker(Send, () => gui is not null);
            bridge = new BridgeSession(new OriginPolicy(false, null), new DoctorService(new RuntimeEnvironment(powerBiSupported: true), logs.CreateLogger<DoctorService>()),
                Send, registration.Options.WebViewVersion ?? "-",
                powerBi: new PowerBiService(new LocalPowerBiReader(), TimeProvider.System, logs.CreateLogger<PowerBiService>()),
                projects: new ProjectService(edits, logs.CreateLogger<ProjectService>()), selectProject: gui is null ? null : gui.SelectProjectAsync,
                ownedWorkspace: workspace, recentProjects: new LocalRecentProjects(userData, logs.CreateLogger<LocalRecentProjects>()), connections: connections,
                remoteForm: new RemoteConnectionForm(new LocalRemoteConnectionStore(userData, logs.CreateLogger<LocalRemoteConnectionStore>()), logs.CreateLogger<RemoteConnectionForm>()),
                cloudConnection: new PowerBiServiceConnection(cloud, logs.CreateLogger<PowerBiServiceConnection>(), new LocalPowerBiLoginStore(userData, logs.CreateLogger<LocalPowerBiLoginStore>()), new LocalPowerBiRecentModelStore(userData, logs.CreateLogger<LocalPowerBiRecentModelStore>())),
                logging: new LoggingService(logging, logs.CreateLogger<LoggingService>()), openLogDirectory: token => OpenDirectoryAsync(logging.DirectoryPath, token),
                logger: logs.CreateLogger<BridgeSession>(), edits: edits,
                samples: new SampleDataService(new SampleDataAdapter(logs.CreateLogger<SampleDataAdapter>()), logs.CreateLogger<SampleDataService>(), new LocalSampleDataCache(userData)),
                chooseSampleDirectory: gui is null ? null : gui.SelectSampleAsync, confirmSample: ConfirmSampleAsync, openSampleDirectory: OpenDirectoryAsync,
                uiSettings: uiSettings, dialogs: dialogs,
                scaffold: new ScaffoldBridge(scaffold.Catalog, scaffold.Service, userData, SelectScaffoldAsync, OpenDirectoryAsync,
                    scaffold.Packages, scaffold.Local, inspector.InspectAsync, scaffold.Dispose, scaffold.Sources, inspector.PreviewCalendarAsync,
                    (path, identity, token) => OpenDirectoryAsync(HostPlatformActions.CreatedDirectory(path, identity), token),
                    (path, identity, token) => HostPlatformActions.OpenCreatedDesktopAsync(path, identity, connections, token),
                    udfExport: gui is null ? null : new(scaffold.Local, scaffold.Resolver),
                    chooseUdfDirectory: gui is null ? null : token => gui.SelectUdfDirectoryAsync(uiSettings.Read().Locale, token)),
                configuration: new ModelConfigurationBridge(new ProjectReader(), workspace, scaffold.Configuration,
                    HostPlatformActions.VerifyCreatedConfigurationAsync, ConfirmUpgradeAsync, reader, ConfirmCalendarReplacementAsync, ConfirmAuxiliaryReplacementAsync,
                    new LocalTemplateMeasurePreferencesStore(userData)),
                tableExports: new ModelTableExportService(reader, reader, new ModelTableFileWriter()), chooseTableExportFile: gui is null ? null : gui.SelectExportAsync,
                tableStatistics: reader, exportLocations: new LocalModelExportLocationStore(userData), openExportDirectory: OpenDirectoryAsync,
                updateLearningView: gui is null ? null : gui.UpdateLearningAsync, closeLearningView: gui is null ? null : gui.CloseLearningAsync, openLearningSite: gui is null ? HostPlatformActions.OpenLearningSiteAsync : gui.OpenLearningAsync,
                mcpJournal: new ExecutionJournal(userData), checkUserDataReset: ValidateResetAsync, scheduleUserDataReset: ScheduleReset,
                mcpConnections: mcpConnections, productUpdates: ProductUpdateFactory.Create(userData),
                openUpdateLink: gui is null ? null : HostPlatformActions.OpenUpdateLinkAsync,
                externalToolTarget: gui is null ? null : registration.Options.ExternalToolTarget,
                documentation: new(), chooseDocumentationDirectory: gui is null ? null : gui.SelectDocumentationAsync,
                resolveDesktopThemes: reader.ResolveDesktopThemesAsync);
            pendingWorkspace = null;
            pendingEdits = null;
            pendingScaffold = null;
            if (registration.Options.Kind == "mcp") mcp = new McpBusinessRuntime(registration.Options.AllowWrite, userData, logs, desktopContext: this);
        }
        catch
        {
            pendingScaffold?.Dispose();
            pendingEdits?.Dispose();
            pendingWorkspace?.Dispose();
            throw;
        }
    }

    /// <summary>目录归属在后台核验, GUI 只执行已验证目标的系统打开.</summary>
    private Task OpenDirectoryAsync(string path, CancellationToken token) => HostPlatformActions.OpenDirectoryAsync(path, gui, token);

    /// <summary>没有所属 GUI 的请求不能唤起任意其他窗口作为选择器.</summary>
    private Task<string?> SelectScaffoldAsync(CancellationToken token) => gui is not null ? gui.SelectScaffoldAsync(token)
        : Task.FromException<string?>(new AppException("MCP_INTERACTION_REQUIRED", "此操作需要在桌面端选择目录", 3));

    /// <summary>保留样例覆盖/清空的具体确认, 不新增通用写入弹窗.</summary>
    private async Task<bool> ConfirmSampleAsync(string action, string directory, CancellationToken token)
    {
        var prefix = action == "clear" ? "sampleClear" : "sampleOverwrite";
        var answer = await dialogs!.ShowAsync(new("confirm", "hostDialog." + prefix + "Title", "hostDialog." + prefix + "Message", new { directory }), token);
        token.ThrowIfCancellationRequested();
        return answer.Action == "confirm";
    }

    /// <summary>GUI 保留兼容级别升级的独立确认, 精确目标仍由原配置用例校验.</summary>
    private async Task<bool> ConfirmUpgradeAsync(ProjectSnapshot project, int compatibility, CancellationToken token)
    {
        var answer = await dialogs!.ShowAsync(new("confirm", "configuration.upgradeTitle", "configuration.upgradeMessage",
            new { from = project.Model.CompatibilityLevel, to = compatibility }), token);
        token.ThrowIfCancellationRequested();
        return answer.Action == "confirm";
    }

    /// <summary>显示替换现有日期数据来源的独立确认, 只允许回答当前弹窗.</summary>
    /// <param name="table">宿主目标快照中的精确表名, 仅用于展示.</param>
    /// <param name="removeCount">本次明确选择解除的关系数.</param>
    /// <param name="replaceCount">本次明确选择更换端点的关系数.</param>
    /// <param name="token">本次应用请求的取消令牌.</param>
    /// <returns>本次弹窗明确确认时为 true.</returns>
    /// <exception cref="OperationCanceledException">等待确认期间原请求取消.</exception>
    private async Task<bool> ConfirmCalendarReplacementAsync(string table, int removeCount, int replaceCount, CancellationToken token)
    {
        var answer = await dialogs!.ShowAsync(new("confirm", "configuration.calendarReplaceTitle",
            removeCount + replaceCount == 0 ? "configuration.calendarReplaceMessage" : "configuration.calendarRelationsConfirm", new { table, removeCount, replaceCount }), token);
        token.ThrowIfCancellationRequested();
        return answer.Action == "confirm";
    }

    /// <summary>向 GUI 列出本次覆盖的全部同名辅助对象. 仅接受当前确认, 取消请求时传播取消.</summary>
    /// <param name="names">宿主从当前权威模型和精确选择中核实的冲突名称.</param>
    /// <param name="token">当前请求取消令牌.</param>
    /// <returns>用户明确确认覆盖时返回 true.</returns>
    private async Task<bool> ConfirmAuxiliaryReplacementAsync(string[] names, CancellationToken token)
    {
        var answer = await dialogs!.ShowAsync(new("confirm", "configuration.auxiliaryReplaceTitle", "configuration.auxiliaryReplaceMessage",
            Data: new { names }), token);
        token.ThrowIfCancellationRequested();
        return answer.Action == "confirm";
    }

    /// <summary>仅在本批度量值变更需要改写报表引用时, 单独确认由 Desktop 保存整个工程并重载报表.</summary>
    /// <param name="path">当前 Desktop 绑定的工程路径, 只展示给所属 GUI.</param>
    /// <param name="count">本次确认范围内需要修改的报表定义文件数.</param>
    /// <param name="token">本次模型提交前的取消令牌.</param>
    /// <returns>只接受当前弹窗的一次明确确认, 关闭或拒绝返回 false.</returns>
    /// <exception cref="OperationCanceledException">等待确认时请求取消, 不进入提交.</exception>
    private async Task<bool> ConfirmReportSaveAsync(string path, int count, CancellationToken token)
    {
        var answer = await dialogs!.ShowAsync(new("confirm", "hostDialog.reportSaveTitle", "hostDialog.reportSaveMessage", new { path, count }), token);
        token.ThrowIfCancellationRequested();
        return answer.Action == "confirm";
    }
}
