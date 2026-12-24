// FilePath    : pbi-utils\src\PbiUtils.Infrastructure\Udf\LocalUdfExportLayout.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 只读识别 DAX Lib 单包、多包布局, 将新包清单绑定到当前本地函数命名空间.

using PbiUtils.Application.Udf;
using PbiUtils.Core;
using PbiUtils.Infrastructure.Storage;

namespace PbiUtils.Infrastructure.Udf;

/// <summary>根包单独导出. 多包仓库将已有子包与本次新增子包合并, 子目录名只能取自经核验的本地命名空间.</summary>
internal static class LocalUdfExportLayout
{
    /// <summary>已核验的目标前缀及本次可新建的清单. 已有包的清单始终从磁盘只读加载.</summary>
    internal sealed record Target(string Prefix, LocalUdfExportManifest? Draft);

    /// <summary>确定一次预览或提交覆盖的全部包. 返回空目标时必须先提交包信息重新预览.</summary>
    /// <param name="root">经过本地路径校验的用户选择目录.</param>
    /// <param name="entries">同一份本地库快照, 既用于发现子包也用于校验创建请求.</param>
    /// <param name="options">单包或多包的初始化信息. 拒绝混用、重复、不在建议中的名称及被占用的路径.</param>
    /// <param name="token">目录探测或逐包核对时响应取消.</param>
    /// <returns>按名称稳定排序的包目录和新建时可用的命名空间.</returns>
    internal static (Target[] Targets, string[] Suggestions) Resolve(string root, LocalUdfEntry[] entries,
        LocalUdfExportOptions? options, CancellationToken token)
    {
        var single = options?.Manifest;
        var drafts = options?.Manifests;
        if (drafts is { Length: 0 or > 1024 } || single is not null && drafts is not null) throw InvalidSelection();
        var existing = PackageRoots(root, entries, token).ToArray();
        if (existing.Length != 0 && single is not null) throw LocalUdfExportService.Changed();
        if (existing is [""])
        {
            if (drafts is not null) throw LocalUdfExportService.Changed();
            return ([new("", null)], []);
        }

        // 只对共同父目录计算差集. 至少有一个现有子包时, 无需为它重新提供版本、作者和说明.
        var occupied = existing.Select(prefix => prefix[..^1]).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var suggestions = Suggestions(entries).Where(id => !occupied.Contains(id)).ToArray();
        var targets = existing.Select(prefix => new Target(prefix, null)).ToList();
        if (drafts is null)
        {
            if (existing.Length == 0 && File.Exists(Path.Combine(root, "src"))) throw LocalUdfExportService.InvalidDirectory();
            if (single is not null) targets.Add(new("", single));
            return ([.. targets], suggestions);
        }

        var selected = new Dictionary<string, LocalUdfExportManifest>(StringComparer.Ordinal);
        foreach (var draft in drafts)
        {
            token.ThrowIfCancellationRequested();
            if (draft is null || string.IsNullOrEmpty(draft.Id) || !selected.TryAdd(draft.Id, draft)) throw InvalidSelection();
            // 预览后并发创建同名包, 即使允许覆盖也不能将其当成用户确认过的旧清单.
            if (occupied.Contains(draft.Id)) throw LocalUdfExportService.Changed();
        }
        foreach (var id in suggestions)
        {
            token.ThrowIfCancellationRequested();
            if (!selected.Remove(id, out var draft)) continue;
            var directory = Path.Combine(root, id);
            UserDataStore.Check(Path.Combine(directory, LocalUdfExportSource.ManifestPath));
            if (File.Exists(directory) || File.Exists(Path.Combine(directory, "src"))) throw LocalUdfExportService.InvalidDirectory();
            targets.Add(new(id + "/", draft));
        }
        if (selected.Count != 0) throw InvalidSelection();
        return ([.. targets.OrderBy(target => target.Prefix, StringComparer.OrdinalIgnoreCase)], suggestions);
    }

    /// <summary>命名空间请求错误不回显传入的路径或无效名称.</summary>
    private static AppException InvalidSelection() => new("UDF_EXPORT_OPTIONS", "请选择 1 至 1024 个不重复的本地命名空间, 不可同时指定单包清单");

    /// <summary>提取函数最后一段之前的限定名. 去除重复版本和无效前缀, 用户仍可填写更短的共同前缀.</summary>
    /// <param name="entries">当前库快照, 与实际选择和依赖核验使用同一份数据.</param>
    /// <returns>按名称排序的可用命名空间.</returns>
    private static string[] Suggestions(LocalUdfEntry[] entries) =>
        [.. entries.Select(e => LocalUdfExportSelection.NamespaceOf(e.Definition.Name))
            .Where(id => LocalUdfExportSource.IsPackageName(id) && !SampleData.SampleOutputDirectory.IsDeviceName(id))
            .Order(StringComparer.Ordinal).Distinct(StringComparer.OrdinalIgnoreCase)];

    /// <summary>优先识别标准单包. 多包只检查本地限定名可以对应的直接子目录, 不递归遍历仓库.</summary>
    private static IEnumerable<string> PackageRoots(string root, LocalUdfEntry[] entries, CancellationToken token)
    {
        if (HasManifest(root))
        {
            yield return "";
            yield break;
        }
        var candidates = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in entries)
        {
            var name = entry.Definition.Name;
            for (var i = name.IndexOf('.'); i > 0; i = name.IndexOf('.', i + 1))
                if (name[i - 1] != '.' && !SampleData.SampleOutputDirectory.IsDeviceName(name[..i])) candidates.Add(name[..i]);
        }
        // 上次导出的包可能已经没有任何本地版本, 仍需在预览中显示缺失记录.
        foreach (var child in new DirectoryInfo(root).EnumerateDirectories())
        {
            token.ThrowIfCancellationRequested();
            if (child.Name.StartsWith('.') || child.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
            var path = Path.Combine(child.FullName, "functions.lock.json");
            UserDataStore.Check(path);
            if (File.Exists(path)) candidates.Add(child.Name);
        }
        foreach (var id in candidates)
        {
            token.ThrowIfCancellationRequested();
            if (HasManifest(Path.Combine(root, id))) yield return id + "/";
        }

        // 在探测文件是否存在之前拒绝链接, 包括缺失文件的上级目录.
        static bool HasManifest(string path)
        {
            var file = Path.Combine(path, LocalUdfExportSource.ManifestPath);
            UserDataStore.Check(file);
            if (Directory.Exists(file)) throw LocalUdfExportService.InvalidDirectory();
            return File.Exists(file);
        }
    }
}
