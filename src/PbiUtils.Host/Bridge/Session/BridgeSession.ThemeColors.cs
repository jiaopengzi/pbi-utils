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
            var parsed = await Task.Run(() => ReportThemeReader.Parse(input["json"], basis, englishNames), token);
            token.ThrowIfCancellationRequested();
            return parsed;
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
            var preview = await ReportThemeReader.ReadAsync(entry, token, englishNames);
            if (!entry.Equals(await ResolveAsync(), StringComparison.OrdinalIgnoreCase))
                throw new AppException("STALE_CONFIGURATION_TARGET", "报表入口已变化, 请重新读取", 3);
            return preview;
        }
        finally { projectGate.Release(); }

        // 当前快照包含官方 Desktop Bridge 核验的文件身份. 已创建工程独立复核, 不读取无关连接.
        async Task<string> ResolveAsync()
        {
            var snapshot = !configuration.IsCreatedTargetId(target) && edits is not null && projectPath is { } path
                ? await edits.ReadAsync(path, token) : null;
            return await configuration.ResolveThemeEntryAsync(target, baseline, snapshot, token);
        }

        // 三种来源仅共用命名选项, 各自必填字段及长度上限仍由严格解析器检查.
        Dictionary<string, string> Fields(string[] required, int limit) =>
            Strings(parameters, hasLanguage ? [.. required, "namingLanguage"] : required, limit);

        static AppException Invalid() => new("VALIDATION_ERROR", "主题颜色参数无效");
    }
}
