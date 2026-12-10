// FilePath    : pbi-utils\src\PbiUtils.Infrastructure\TemplateMeasures\ReportThemeReader.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 仅从当前报表绑定的 PBIR 资源或显式提供的主题 JSON 预览颜色模板.

using System.Text.Json;
using PbiUtils.Application.TemplateMeasures;
using PbiUtils.Core;
using PbiUtils.Infrastructure.Storage;

namespace PbiUtils.Infrastructure.TemplateMeasures;

/// <summary>只读解析主题. 不扫描相邻报表, 不解析 PBIX, 不把文件路径或源 JSON 放入错误消息.</summary>
public static class ReportThemeReader
{
    private static readonly JsonDocumentOptions Options = new() { AllowDuplicateProperties = false };

    /// <summary>解析用户提供的主题 JSON. 显式选择的基础主题优先, 否则识别文件声明.
    /// 按 englishNames 生成中文或英文模板和补缺项, 无效输入统一报告 INVALID_THEME_JSON.</summary>
    public static ThemeMeasurePreview Parse(string json, string? baseTheme = null, bool englishNames = false)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(json) || json.Length > 512 * 1024
                || baseTheme is not (null or "fluent2" or "classic2026" or "classic2018")) throw new JsonException();
            using var document = JsonDocument.Parse(json.TrimStart('\uFEFF'), Options);
            var theme = document.RootElement;
            if (baseTheme is null && theme.TryGetProperty("baseTheme", out var declared))
                baseTheme = Identifier(declared);
            var palette = new ThemeMeasurePalette();
            var known = palette.ApplyBase(baseTheme);
            // 单独导入 Desktop 自带的基础文件时只有 name. 仅识别已核实的资源名,
            // 普通自定义主题的显示名不作为基础主题返回.
            if (baseTheme is null && theme.TryGetProperty("name", out var title) && title.GetString() is { } resource
                && (resource.StartsWith("CY", StringComparison.Ordinal) || resource.StartsWith("Fluent2-", StringComparison.Ordinal))
                && palette.ApplyBase(resource))
            {
                baseTheme = resource;
                known = true;
            }
            if (!palette.Overlay(theme) && !known) throw new JsonException();
            return palette.Preview("json", baseTheme, englishNames);
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or ArgumentException)
        {
            throw new AppException("INVALID_THEME_JSON", "请提供有效的 Power BI 主题 JSON 和十六进制颜色", 2);
        }
    }

    /// <summary>空入口及已知 PBIX 使用产品默认值, 不读取 PBIX 内容. 其余入口按绑定读取基础主题并叠加自定义资源,
    /// 返回预览. 取消向上传播, 无法唯一定位或读取时报 THEME_UNAVAILABLE.</summary>
    public static async Task<ThemeMeasurePreview> ReadAsync(string? projectPath, CancellationToken token, bool englishNames = false)
    {
        token.ThrowIfCancellationRequested();
        var palette = new ThemeMeasurePalette();
        if (projectPath is null || Path.GetExtension(projectPath).Equals(".pbix", StringComparison.OrdinalIgnoreCase))
            return palette.Preview("defaults", null, englishNames);
        try
        {
            var report = await ResolveReportAsync(projectPath, token).ConfigureAwait(false);
            using var definition = await ReadJsonAsync(Path.Combine(report, "definition", "report.json"), token).ConfigureAwait(false);
            var root = definition.RootElement;
            var themes = root.GetProperty("themeCollection");
            var packages = root.GetProperty("resourcePackages");
            var basis = themes.GetProperty("baseTheme");
            var name = Identifier(basis.GetProperty("name"));
            palette.ApplyBase(name);
            using var baseFile = await ResourceAsync(report, packages, basis, "BaseTheme", token).ConfigureAwait(false);
            palette.Overlay(baseFile.RootElement);
            if (themes.TryGetProperty("customTheme", out var custom))
            {
                using var overlay = await ResourceAsync(report, packages, custom, "CustomTheme", token).ConfigureAwait(false);
                palette.Overlay(overlay.RootElement);
            }
            token.ThrowIfCancellationRequested();
            return palette.Preview("report", name, englishNames);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException
            or InvalidOperationException or ArgumentException or NotSupportedException or KeyNotFoundException or AppException)
        {
            throw new AppException("THEME_UNAVAILABLE", "无法读取当前报表的主题, 请保存 PBIP 或导入导出的主题 JSON", 3);
        }
    }

    /// <summary>接受本机明确绑定的 PBIP、唯一入口目录、报表目录或 definition.pbir.
    /// 不从独立语义模型或文件名推断报表, 歧义和不安全路径均失败.</summary>
    private static async Task<string> ResolveReportAsync(string path, CancellationToken token)
    {
        if (!Path.IsPathFullyQualified(path) || path[1] != ':' || path.AsSpan(2).Contains(':')) throw new IOException();
        var entry = Path.GetFullPath(path);
        UserDataStore.Check(entry);
        string report;
        if (Directory.Exists(entry) && File.Exists(Path.Combine(entry, "definition.pbir"))) report = entry;
        else if (Path.GetFileName(entry).Equals("definition.pbir", StringComparison.OrdinalIgnoreCase))
            report = Path.GetDirectoryName(entry)!;
        else
        {
            if (Directory.Exists(entry)) entry = Directory.EnumerateFiles(entry, "*.pbip").Single();
            if (!Path.GetExtension(entry).Equals(".pbip", StringComparison.OrdinalIgnoreCase)) throw new IOException();
            using var project = await ReadJsonAsync(entry, token).ConfigureAwait(false);
            var artifact = project.RootElement.GetProperty("artifacts").EnumerateArray().Single();
            report = Child(Path.GetDirectoryName(entry)!, artifact.GetProperty("report").GetProperty("path").GetString());
        }
        var binding = Path.Combine(report, "definition.pbir");
        UserDataStore.Check(binding);
        if (!File.Exists(binding)) throw new IOException();
        return report;
    }

    /// <summary>按清单中的包类型、资源类型与名称精确匹配唯一活动资源, 不按目录顺序挑文件.</summary>
    private static Task<JsonDocument> ResourceAsync(string report, JsonElement packages, JsonElement reference,
        string kind, CancellationToken token)
    {
        var type = reference.GetProperty("type").GetString();
        if (type is not ("SharedResources" or "RegisteredResources")) throw new JsonException();
        var name = Identifier(reference.GetProperty("name"));
        var package = packages.EnumerateArray().Single(item => item.GetProperty("type").GetString() == type);
        var folder = package.GetProperty("name").GetString();
        if (folder != type) throw new JsonException();
        var resource = package.GetProperty("items").EnumerateArray().Single(item =>
            item.GetProperty("type").GetString() == kind && item.GetProperty("name").GetString() == name);
        var file = Child(Path.Combine(report, "StaticResources", type), resource.GetProperty("path").GetString());
        if (!Path.GetExtension(file).Equals(".json", StringComparison.OrdinalIgnoreCase)) throw new JsonException();
        return ReadJsonAsync(file, token);
    }

    /// <summary>仅允许包或工程内相对路径. 拒绝绝对路径、替代数据流和越界路径.</summary>
    private static string Child(string root, string? relative)
    {
        if (string.IsNullOrWhiteSpace(relative) || Path.IsPathRooted(relative) || relative.Contains(':')) throw new IOException();
        var full = Path.GetFullPath(relative, root);
        var local = Path.GetRelativePath(root, full);
        if (Path.IsPathRooted(local) || local == ".." || local.StartsWith("..\\", StringComparison.Ordinal)) throw new IOException();
        return full;
    }

    /// <summary>校验用于展示和资源匹配的主题标识, 拒绝空白、超长和控制字符.</summary>
    private static string Identifier(JsonElement value)
    {
        var name = value.GetString();
        if (string.IsNullOrWhiteSpace(name) || name.Length > 512 || name.Any(char.IsControl)) throw new JsonException();
        return name;
    }

    /// <summary>按工程读取上限解析单个 JSON, 拒绝链接、并发写和重复键. 调用方释放返回文档.</summary>
    private static async Task<JsonDocument> ReadJsonAsync(string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        UserDataStore.Check(path);
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, true);
        if (stream.Length > 8 * 1024 * 1024) throw new IOException();
        return await JsonDocument.ParseAsync(stream, Options, token).ConfigureAwait(false);
    }
}
