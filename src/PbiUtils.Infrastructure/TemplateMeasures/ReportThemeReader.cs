// FilePath    : pbi-utils\src\PbiUtils.Infrastructure\TemplateMeasures\ReportThemeReader.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 从当前 PBIR 或导入的主题 JSON 读取颜色, 按实际版本从已核验的 Desktop 安装资源补缺.

using System.Text.Json;
using System.Text.RegularExpressions;
using PbiUtils.Application.TemplateMeasures;
using PbiUtils.Core;
using PbiUtils.Infrastructure.Storage;

namespace PbiUtils.Infrastructure.TemplateMeasures;

/// <summary>只读解析主题. 不扫描相邻报表, 不解析 PBIX, 不把文件路径或源 JSON 放入错误消息.</summary>
public static partial class ReportThemeReader
{
    private static readonly JsonDocumentOptions Options = new() { AllowDuplicateProperties = false };

    /// <summary>解析用户提供的主题 JSON. 手选配色优先于文件声明, 声明精确版本时按需查询安装目录.
    /// 按 englishNames 生成两组模板和补缺项, 取消向上传播, 无效输入统一报告 INVALID_THEME_JSON.</summary>
    public static async Task<ThemeMeasurePreview> ParseAsync(string json, string? baseTheme = null, bool englishNames = false,
        Func<CancellationToken, Task<string?>>? resolveDesktopThemes = null, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            if (string.IsNullOrWhiteSpace(json) || json.Length > 512 * 1024
                || baseTheme is not (null or "fluent2" or "classic2026" or "classic2018")) throw new JsonException();
            using var document = JsonDocument.Parse(json.TrimStart('\uFEFF'), Options);
            var theme = document.RootElement;
            if (baseTheme is null && theme.TryGetProperty("baseTheme", out var declared))
                baseTheme = Identifier(declared);
            // 独立基础文件可能只有 name. 普通自定义主题的显示名不作为安装文件名.
            if (baseTheme is null && theme.TryGetProperty("name", out var title) && title.GetString() is { } resource
                && resource.Length <= 128 && VersionedTitle().IsMatch(resource))
                baseTheme = resource;
            var palette = new ThemeMeasurePalette();
            palette.Overlay(theme);
            await FillBaseAsync(palette, baseTheme, resolveDesktopThemes, token).ConfigureAwait(false);
            if (!palette.HasColors) throw new JsonException();
            return palette.Preview("json", baseTheme, englishNames);
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or ArgumentException)
        {
            throw new AppException("INVALID_THEME_JSON", "请提供有效的 Power BI 主题 JSON 和十六进制颜色", 2);
        }
    }

    /// <summary>空入口及已知 PBIX 使用产品默认值, 不读取 PBIX 内容. 其余入口按绑定叠加报表颜色,
    /// 仅在缺色时通过宿主定位共享主题目录. 返回预览, 取消向上传播, 绑定无效或无配色时报 THEME_UNAVAILABLE.</summary>
    public static async Task<ThemeMeasurePreview> ReadAsync(string? projectPath, CancellationToken token, bool englishNames = false,
        Func<CancellationToken, Task<string?>>? resolveDesktopThemes = null)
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
            await OverlayResourceAsync(report, packages, basis, "BaseTheme", palette, token).ConfigureAwait(false);
            if (themes.TryGetProperty("customTheme", out var custom))
                await OverlayResourceAsync(report, packages, custom, "CustomTheme", palette, token).ConfigureAwait(false);
            var shared = basis.GetProperty("type").GetString() == "SharedResources";
            await FillBaseAsync(palette, name, shared ? resolveDesktopThemes : null, token).ConfigureAwait(false);
            if (!palette.HasColors) throw new JsonException();
            return palette.Preview("report", name, englishNames);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException
            or InvalidOperationException or ArgumentException or NotSupportedException or KeyNotFoundException or AppException)
        {
            throw new AppException("THEME_UNAVAILABLE", "无法读取当前报表的主题, 请保存 PBIP 或导入导出的主题 JSON", 3);
        }
    }

    /// <summary>仅在导入文件没有明确基础主题声明时识别版本式标题, 不限定年份或系列.</summary>
    [GeneratedRegex(@"\A(?:[A-Za-z0-9_-]+-)?CY[0-9]+SU[0-9]+\z")]
    private static partial Regex VersionedTitle();

    /// <summary>显式资源标识不依赖版本格式. 只允许单个安全文件名, 排除目录、扩展名、设备名和手选配色选项.</summary>
    private static bool IsResourceName(string name) => name.Length is > 0 and <= 128
        && name is not ("fluent2" or "classic2026" or "classic2018")
        && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_')
        && !DeviceName().IsMatch(name);

    /// <summary>拒绝 Windows 保留设备名, 防止 JSON 扩展名被系统忽略.</summary>
    [GeneratedRegex(@"\A(?:CON|PRN|AUX|NUL|COM[0-9]|LPT[0-9])\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DeviceName();

    /// <summary>报表和导入共用同一补色顺序. 只查精确同名安装资源, 缺项再使用已核实的备用色板.
    /// 安装目录由受信宿主按需提供, 查询和文件读取均传播取消.</summary>
    private static async Task FillBaseAsync(ThemeMeasurePalette palette, string? name,
        Func<CancellationToken, Task<string?>>? resolveDesktopThemes, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (palette.IsComplete || name is null) return;
        if (resolveDesktopThemes is not null && IsResourceName(name))
        {
            var directory = await resolveDesktopThemes(token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (directory is not null)
            {
                var installed = await ReadInstalledAsync(directory, name, token).ConfigureAwait(false);
                if (installed is not null) palette.FillMissing(installed);
            }
        }
        token.ThrowIfCancellationRequested();
        if (palette.IsComplete) return;
        var fallback = new ThemeMeasurePalette();
        if (fallback.ApplyBase(name)) palette.FillMissing(fallback);
    }

    /// <summary>从已核验的本机目录只读加载一份基础主题. 以文件名匹配版本, 早期资源内部 name 可能是另一版本或显示名.
    /// 安装缺失、文件被占用或损坏时整份弃用, 不泄漏部分颜色或文件路径. 报表自身资源仍须严格校验.</summary>
    private static async Task<ThemeMeasurePalette?> ReadInstalledAsync(string directory, string name, CancellationToken token)
    {
        if (!Path.IsPathFullyQualified(directory) || directory[1] != ':' || directory.AsSpan(2).Contains(':')) return null;
        try
        {
            using var file = await ReadJsonAsync(Child(directory, name + ".json"), token).ConfigureAwait(false);
            var installed = new ThemeMeasurePalette();
            installed.Overlay(file.RootElement);
            return installed;
        }
        catch (AppException error) when (error.Code == "UNSAFE_USER_DATA_PATH") { return null; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException
            or InvalidOperationException or ArgumentException or NotSupportedException)
        { return null; }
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

    /// <summary>按清单中的包类型、资源类型与名称唯一匹配活动引用, 将文件中明确的颜色叠加到本次色板.
    /// 仅共享基础主题可省略本地文件, 无效绑定、损坏文件及取消仍向上传播.</summary>
    private static async Task OverlayResourceAsync(string report, JsonElement packages, JsonElement reference,
        string kind, ThemeMeasurePalette palette, CancellationToken token)
    {
        var type = reference.GetProperty("type").GetString();
        if (type is not ("SharedResources" or "RegisteredResources")) throw new JsonException();
        var name = Identifier(reference.GetProperty("name"));
        var package = packages.EnumerateArray().Single(item => item.GetProperty("type").GetString() == type);
        var folder = package.GetProperty("name").GetString();
        if (folder != type) throw new JsonException();
        var resource = package.GetProperty("items").EnumerateArray().Single(item =>
            item.GetProperty("type").GetString() == kind && item.GetProperty("name").GetString() == name);
        var relative = resource.GetProperty("path").GetString();
        var file = Child(Path.Combine(report, "StaticResources", type), relative);
        if (!Path.GetExtension(file).Equals(".json", StringComparison.OrdinalIgnoreCase)) throw new JsonException();
        try
        {
            using var document = await ReadJsonAsync(file, token).ConfigureAwait(false);
            palette.Overlay(document.RootElement);
        }
        catch (IOException error) when (error is FileNotFoundException or DirectoryNotFoundException
            && kind == "BaseTheme" && type == "SharedResources"
            && Path.GetFileNameWithoutExtension(file) == name && relative?.Replace('\\', '/') == $"BaseThemes/{name}.json")
        {
            // 部分 Desktop 版本仅在清单中引用内置基础主题. 先读完自定义资源, 仍有缺项再查安装目录.
            token.ThrowIfCancellationRequested();
        }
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
