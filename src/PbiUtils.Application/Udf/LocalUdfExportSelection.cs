// FilePath    : pbi-utils\src\PbiUtils.Application\Udf\LocalUdfExportSelection.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 按目标包命名空间选择本地函数版本并验证精确依赖.

using PbiUtils.Core;

namespace PbiUtils.Application.Udf;

/// <summary>一次导出在指定包中的候选、依赖排序和包外安装前提.</summary>
public sealed record LocalUdfExportSelection(LocalUdfExportCandidate[] Candidates, LocalUdfEntry[] Functions, LocalUdfDependency[] Prerequisites)
{
    /// <summary>按命名空间和上次版本选择函数. 在同一库快照上联合核验各包, 允许预览并纠正缺失版本及依赖冲突.</summary>
    /// <param name="entries">本地函数库的全部精确版本.</param>
    /// <param name="packages">包 ID 与已锁定的函数, null 表示首次导出.</param>
    /// <param name="options">本轮显式选择和升级策略.</param>
    /// <param name="contentHash">计算函数的公开内容摘要, 检出同版本修改.</param>
    /// <param name="issues">收集禁止提交的选择问题.</param>
    /// <param name="token">选择与遍历期间检查取消.</param>
    /// <returns>按包 ID 查询的版本方案. 选项越界或命名空间重叠时拒绝.</returns>
    public static Dictionary<string, LocalUdfExportSelection> Select(LocalUdfEntry[] entries,
        Dictionary<string, LocalUdfExportPin[]?> packages, LocalUdfExportOptions? options, Func<LocalUdfEntry, string> contentHash,
        List<LocalUdfExportIssue> issues, CancellationToken token)
    {
        if (options?.IndexPosition is not (null or "append" or "prepend") || options?.Choices is { Length: > 1024 }) throw Invalid();
        var overrides = new Dictionary<(string Package, string Name), string>();
        foreach (var choice in options?.Choices ?? [])
            if (choice is null || choice.PackageId is null || choice.Name is null || choice.Version is null ||
                !overrides.TryAdd((choice.PackageId, choice.Name), choice.Version)) throw Invalid();

        var groups = entries.GroupBy(e => e.Definition.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(e => e.Definition.Version,
                Comparer<string>.Create(CompareVersion)).ToArray(), StringComparer.OrdinalIgnoreCase);
        var selected = new Dictionary<string, LocalUdfEntry>(StringComparer.OrdinalIgnoreCase);
        var owners = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var candidates = new Dictionary<string, List<LocalUdfExportCandidate>>();
        foreach (var (id, pins) in packages)
        {
            var previous = (pins ?? []).ToDictionary(p => p.Name, StringComparer.OrdinalIgnoreCase);
            var names = groups.Keys.Where(n => n.StartsWith(id + ".", StringComparison.OrdinalIgnoreCase))
                .Union(previous.Keys, StringComparer.OrdinalIgnoreCase).Order(StringComparer.Ordinal);
            var rows = candidates[id] = [];
            foreach (var name in names)
            {
                token.ThrowIfCancellationRequested();
                if (!owners.TryAdd(name, id)) throw new AppException("UDF_EXPORT_AMBIGUOUS", "同一函数匹配了多个包, 请单独选择一个包目录");
                var versions = groups.GetValueOrDefault(name) ?? [];
                var available = versions.Select(e => e.Definition.Version).ToArray();
                var stable = available.FirstOrDefault(v => !UdfValidation.IsPrerelease(v)) ?? "";
                var pin = previous.GetValueOrDefault(name);
                var old = pin?.Version ?? "";
                var version = pins is null || (options?.UpgradeStable == true && stable.Length > 0) ? stable : old;
                if (overrides.Remove((id, name), out var requested))
                {
                    if (requested != "" && requested != old && !available.Contains(requested)) throw Invalid();
                    version = requested;
                }
                var entry = versions.FirstOrDefault(e => e.Definition.Version == version);
                var status = version switch
                {
                    "" => pin is null ? "available" : "removed",
                    _ when entry is null => "missing",
                    _ when pin is null => "added",
                    _ when old != version => CompareVersion(version, old) > 0 ? "upgraded" : "downgraded",
                    _ => pin.Hash == contentHash(entry) ? "kept" : "changed"
                };
                if (entry is not null) selected.Add(name, entry);
                else if (status == "missing") issues.Add(new("missing", id, name, version));
                rows.Add(new(name, old, stable, version, available, status,
                    [.. (entry?.Definition.Dependencies ?? []).Select(d => new LocalUdfExportFunction(d.Function, d.Version))]));
            }
            if (!rows.Any(r => r.Version.Length > 0)) issues.Add(new("empty", id, "", ""));
        }
        if (overrides.Count != 0) throw Invalid();

        var library = entries.ToDictionary(e => e.Id);
        var ordered = packages.Keys.ToDictionary(id => id, _ => new List<LocalUdfEntry>());
        var requirements = packages.Keys.ToDictionary(id => id, _ => new Dictionary<string, LocalUdfDependency>(StringComparer.OrdinalIgnoreCase));
        var references = new Dictionary<string, LocalUdfDependency>(StringComparer.OrdinalIgnoreCase);
        var visiting = new HashSet<string>();
        var visited = new HashSet<string>();
        foreach (var entry in selected.Values) Visit(entry);
        return packages.Keys.ToDictionary(id => id, id => new LocalUdfExportSelection([.. candidates[id]], [.. ordered[id]],
            [.. requirements[id].Values.OrderBy(d => d.Function, StringComparer.Ordinal)]));

        // 目标包内只可引用本批次已选版本. 包外本地依赖核验指定身份, 不擅自升级至库内更新版本.
        void Visit(LocalUdfEntry entry)
        {
            token.ThrowIfCancellationRequested();
            if (visited.Contains(entry.Id)) return;
            var name = entry.Definition.Name;
            var id = owners[name];
            if (!visiting.Add(entry.Id))
            {
                issues.Add(new("cycle", id, name, ""));
                return;
            }
            if (visiting.Count > 128) throw new AppException("UDF_DEPENDENCY_LIMIT", "本地函数依赖数量超出限制");
            var declarations = entry.Definition.Dependencies;
            var names = declarations.Select(d => d.Function).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (entry.Function is null || names.Count != declarations.Length) issues.Add(new("conflict", id, name, ""));
            else
                foreach (var reference in UdfReferenceScanner.References(entry.Function.Expression).Where(r => !names.Contains(r)).Distinct())
                    issues.Add(new("dependency", id, name, reference));
            foreach (var dependency in declarations)
            {
                var function = dependency.Function;
                var detail = function + " " + dependency.Version;
                var owner = owners.GetValueOrDefault(function);
                if (references.TryGetValue(function, out var other) && other != dependency) issues.Add(new("conflict", id, name, detail));
                references[function] = dependency;
                if (dependency.Source == "local")
                {
                    if (!library.TryGetValue(dependency.PackageId, out var target) || target.Definition.Name != function ||
                        target.Definition.Version != dependency.Version || target.Baseline != dependency.Baseline ||
                        (owner is not null && selected.GetValueOrDefault(function)?.Id != target.Id))
                        issues.Add(new("dependency", id, name, detail));
                    else if (owner is not null) Visit(target);
                }
                else if (owner is not null || packages.Keys.Any(p => function.StartsWith(p + ".", StringComparison.OrdinalIgnoreCase)))
                    issues.Add(new("dependency", id, name, detail));
                if (owner != id) requirements[id][function] = dependency;
            }
            visiting.Remove(entry.Id);
            visited.Add(entry.Id);
            ordered[id].Add(entry);
        }
    }

    /// <summary>无效选择不能被忽略或误解为移除.</summary>
    private static AppException Invalid() => new("UDF_EXPORT_OPTIONS", "导出选择无效, 请重新预览");

    /// <summary>比较已验证的精确版本. 数字段按长度再按字面比较避免整数溢出, 同优先级按完整标签稳定裁决.</summary>
    /// <param name="left">左侧精确版本.</param>
    /// <param name="right">右侧同为稳定版或同为预发行版的精确版本.</param>
    /// <returns>SemVer 升序比较值.</returns>
    private static int CompareVersion(string left, string right)
    {
        var a = left.Split('+')[0].Split('-', 2).SelectMany(part => part.Split('.')).ToArray();
        var b = right.Split('+')[0].Split('-', 2).SelectMany(part => part.Split('.')).ToArray();
        for (var i = 0; i < Math.Min(a.Length, b.Length); i++)
        {
            if (a[i] == b[i]) continue;
            var x = a[i].All(char.IsAsciiDigit);
            var y = b[i].All(char.IsAsciiDigit);
            if (x != y) return x ? -1 : 1;
            if (x && a[i].Length != b[i].Length) return a[i].Length.CompareTo(b[i].Length);
            return string.CompareOrdinal(a[i], b[i]);
        }
        if (a.Length == 3 && b.Length != 3) return 1;
        if (b.Length == 3 && a.Length != 3) return -1;
        return a.Length == b.Length ? string.CompareOrdinal(left, right) : a.Length.CompareTo(b.Length);
    }

}
