// FilePath    : pbi-utils\src\PbiUtils.Host\Bridge\Session\BridgeSession.ThemeColors.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 只读预览主题度量值, 区分独立输入与宿主绑定的报表.

using System.Text.Json;
using PbiUtils.Application.TemplateMeasures;
using PbiUtils.Core;
using PbiUtils.Infrastructure.TemplateMeasures;
using static PbiUtils.Host.Bridge.Protocol.BridgeRequestParameters;

namespace PbiUtils.Host.Bridge.Session;

public sealed partial class BridgeSession
{
    /// <summary>解析互斥的默认、主题正文或模型请求. 仅模型分支持有会话门闩, 不接收任何文件路径.</summary>
    /// <param name="parameters">已拒绝重复字段的请求对象.</param>
    /// <param name="flight">本请求的连接代际及取消状态.</param>
    /// <returns>可供用户审阅和合并的完整模板项, 不持久化草稿或修改模型.</returns>
    /// <exception cref="AppException">输入无效、目标忙或已变化、报表不可用或主题无效.</exception>
    private async Task<ThemeMeasurePreview> PreviewThemeColorsAsync(JsonElement parameters, Flight flight)
    {
        var token = flight.Cancellation.Token;
        token.ThrowIfCancellationRequested();
        if (!parameters.TryGetProperty("kind", out var kind) || kind.ValueKind != JsonValueKind.String) throw Invalid();
        var hasLanguage = parameters.TryGetProperty("namingLanguage", out var language);
        if (hasLanguage && (language.ValueKind != JsonValueKind.String || language.GetString() is not ("zh" or "en"))) throw Invalid();
        var englishNames = hasLanguage && language.GetString() == "en";
        var source = kind.GetString();
        if (source == "defaults")
        {
            Fields(["kind"], 16);
            return await ReportThemeReader.ReadAsync(null, token, englishNames);
        }
        if (source == "json")
        {
            var input = Fields(parameters.TryGetProperty("baseTheme", out _)
                ? ["kind", "json", "baseTheme"] : ["kind", "json"], 524288);
            var basis = input.GetValueOrDefault("baseTheme");
            if (basis is not (null or "fluent2" or "classic2026" or "classic2018") || input["json"].Length == 0) throw Invalid();
            var handle = DesktopHandle();
            var lookedUp = false;
            var parsed = await Task.Run(() => ReportThemeReader.ParseAsync(input["json"], basis, englishNames,
                resolveDesktopThemes is null ? null : ResolveImportAsync, token), token);
            token.ThrowIfCancellationRequested();
            if (lookedUp && handle != DesktopHandle())
                throw new AppException("STALE_CONNECTION", "连接已改变, 请确认当前连接后重试", 3);
            return parsed;

            // 导入本身不持有模型门闩. 仅实际依赖安装资源时才检查连接切换, 禁止返回前一实例的补色.
            string? DesktopHandle()
            {
                lock (sync) return connectionKind == "desktop" ? projectPath : null;
            }

            Task<string?> ResolveImportAsync(CancellationToken cancellation)
            {
                lookedUp = true;
                return resolveDesktopThemes!(handle, cancellation);
            }
        }
        if (source != "model") throw Invalid();

        var model = Fields(["kind", "targetId", "baselineId"], 128);
        var target = model["targetId"];
        var baseline = model["baselineId"];
        if (target.Length is 0 or > 64 || baseline.Length == 0) throw Invalid();
        if (configuration is null) throw new AppException("UNSUPPORTED", "当前宿主未提供共享模型配置", 3);
        if (!await projectGate.WaitAsync(0, token)) throw new AppException("BUSY", "模型操作正在执行", 3);
        try
        {
            lock (sync) RequireConnectionRevision(flight);
            var entry = await ResolveAsync();
            var preview = await ReportThemeReader.ReadAsync(entry.Path, token, englishNames, ThemesFor(entry.Handle));
            var current = await ResolveAsync();
            if (!entry.Path.Equals(current.Path, StringComparison.OrdinalIgnoreCase)
                || entry.Handle != current.Handle || entry.InstanceId != current.InstanceId)
                throw new AppException("STALE_CONFIGURATION_TARGET", "报表入口已变化, 请重新读取", 3);
            return preview;
        }
        finally { projectGate.Release(); }

        // 当前快照包含官方 Desktop Bridge 核验的文件身份. 已创建工程独立复核, 不读取无关连接.
        async Task<(string Path, string? Handle, string? InstanceId)> ResolveAsync()
        {
            var snapshot = !configuration.IsCreatedTargetId(target) && edits is not null && projectPath is { } path
                ? await edits.ReadAsync(path, token) : null;
            var entry = await configuration.ResolveThemeEntryAsync(target, baseline, snapshot, token);
            return snapshot?.Connection is { Kind: "desktop" } desktop
                ? (entry, snapshot.ProjectPath, desktop.InstanceId) : (entry, null, null);
        }

        // 只向读取器提供绑定本次目标的目录解析能力. 新建或离线工程不借用另一个已连接模型的安装.
        Func<CancellationToken, Task<string?>>? ThemesFor(string? handle) =>
            resolveDesktopThemes is null ? null : cancellation => resolveDesktopThemes(handle, cancellation);

        // 三种来源仅共用命名选项, 各自必填字段及长度上限仍由严格解析器检查.
        Dictionary<string, string> Fields(string[] required, int limit) =>
            Strings(parameters, hasLanguage ? [.. required, "namingLanguage"] : required, limit);

        static AppException Invalid() => new("VALIDATION_ERROR", "主题颜色参数无效");
    }
}
