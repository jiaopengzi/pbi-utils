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
    /// <summary>精确安装步骤, 最后一项为目标包自身.</summary>
    public LocalUdfInstallStep[] InstallationOrder { get; init; } = [];

    /// <summary>本次确认后仍应跳过的函数名指纹. 未主动选择的纯预发行函数不计入排除项.</summary>
    public string[] ExcludedNameHashes { get; init; } = [];

    /// <summary>取完整函数名中最后一个点之前的命名空间. 无限定名时不建议自动建包.</summary>
    /// <param name="name">本地函数名或待向上查找的包名.</param>
    /// <returns>去除末段的名称, 无父级时返回空串.</returns>
    public static string NamespaceOf(string name)
    {
        var dot = name.LastIndexOf('.');
        return dot > 0 ? name[..dot] : "";
    }

    /// <summary>返回函数名匹配的最长命名空间, 无归属时返回空串.
    /// 多包仓库保留未勾选的候选边界, 避免把跳过的子包合并进已选的父包.</summary>
    private static string Owner(string name, HashSet<string> namespaces)
    {
        var id = NamespaceOf(name);
        while (id.Length > 0 && !namespaces.Contains(id)) id = NamespaceOf(id);
        return id;
    }

    /// <summary>先按用户选择确定导出范围, 然后通过模型和新建共用的解析器验证整个闭包. 错误方案仅供修正选择.</summary>
    /// <param name="available">同一持锁快照的全部本地条目与有序版本.</param>
    /// <param name="packages">逐包的上次选择与显式排除项, 首次导出时两者均为空.</param>
    /// <param name="packageVersions">用户维护的清单版本, 独立于函数版本.</param>
    /// <param name="suggestions">多包仓库待新建的命名空间, 包括用户本次跳过的包. 单包传空数组.</param>
    /// <param name="options">单项明确选择优先于默认值和自动推导.</param>
    /// <param name="contentHash">只核验上次公开导出内容, 不代替依赖签名.</param>
    /// <param name="resolver">与模型编辑和新建共用的精确版本解析器.</param>
    /// <param name="issues">可修正的冲突, 非空时不能提交.</param>
    /// <param name="token">选择、验证和安装顺序计算期间的取消令牌.</param>
    /// <returns>逐包候选和实际解析结果. 无效选项、非法目录与无法安全继续的异常原样传播.</returns>
    public static async Task<(Dictionary<string, LocalUdfExportSelection> Selections, UdfResolution Resolution)> SelectAsync(
        LocalUdfExportVersions available, Dictionary<string, LocalUdfExportHistory> packages, Dictionary<string, string> packageVersions,
        string[] suggestions, LocalUdfExportOptions? options, Func<LocalUdfEntry, string> contentHash, UdfDependencyResolver resolver,
        List<LocalUdfExportIssue> issues, CancellationToken token)
    {
        if (options?.IndexPosition is not (null or "append" or "prepend") || options?.Choices is { Length: > 1024 }) throw Invalid();
        var overrides = new Dictionary<(string Package, string Name), string>();
        foreach (var choice in options?.Choices ?? [])
            if (choice is null || choice.PackageId is null || choice.Name is null || choice.Version is null ||
                !overrides.TryAdd((choice.PackageId, choice.Name), choice.Version)) throw Invalid();

        var entries = available.Entries;
        var groups = available.Groups;
        var packageIds = packages.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var namespaces = packageIds.Concat(suggestions).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var candidates = groups.Keys.ToLookup(name => Owner(name, namespaces), StringComparer.OrdinalIgnoreCase);
        var rows = new Dictionary<string, Row>(StringComparer.OrdinalIgnoreCase);
        foreach (var (id, history) in packages)
        {
            var previous = history.Pins.ToDictionary(p => p.Name, StringComparer.OrdinalIgnoreCase);
            var names = candidates[id].Union(previous.Keys, StringComparer.OrdinalIgnoreCase).Order(StringComparer.Ordinal);
            foreach (var name in names)
            {
                token.ThrowIfCancellationRequested();
                var versions = groups.GetValueOrDefault(name) ?? [];
                var stable = LocalUdfExportVersions.LatestStable(versions)?.Definition.Version ?? "";
                var pin = previous.GetValueOrDefault(name);
                var preferred = history.Preferred(name, pin, stable, options?.UpgradeStable == true);
                if (overrides.Remove((id, name), out var requested) && requested != "" && requested != pin?.Version &&
                    !versions.Any(e => e.Definition.Version == requested)) throw Invalid();
                if (!rows.TryAdd(name, new(id, name, versions, pin, stable, preferred, requested)))
                    throw new AppException("UDF_EXPORT_AMBIGUOUS", "同一函数匹配了多个包, 请单独选择一个包目录");
            }
        }
        if (overrides.Count != 0) throw Invalid();
        var library = entries.ToDictionary(e => e.Id);
        ApplyRequirements(rows, library, packageIds, issues, token);
        var selected = rows.Values.Select(r => r.Entry).OfType<LocalUdfEntry>().ToArray();
        foreach (var row in rows.Values.Where(r => r.Version != "" && r.Entry is null))
            issues.Add(new("missing", row.Package, row.Name, row.Version));
        // 初始化单包时, 无匹配函数需要修改包名, 有候选但未选版本时才提示选择函数.
        if (options?.Manifest is { } manifest && rows.Count == 0)
            issues.Add(new("noMatchingFunctions", manifest.Id, "", ""));
        if (issues.Count == 0)
            foreach (var id in packages.Keys)
                if (!rows.Values.Any(r => r.Package == id && r.Version != "")) issues.Add(new("empty", id, "", ""));

        UdfResolution resolution = new([], []);
        if (issues.Count == 0)
        {
            var roots = selected.Select(e => new UdfSelection("local", e.Id, e.Definition.Version, [e.Definition.Name], e.Baseline)).ToArray();
            try { resolution = await resolver.ResolveExportAsync(library, roots, token).ConfigureAwait(false); }
            catch (AppException error) when (IssueCode(error) is not null)
            {
                var edge = error.Details as UdfDependencyResolver.DependencyEdge;
                var name = edge?.Caller ?? "";
                var detail = string.Join(" ", new[] { edge?.Package, edge?.Target, edge?.Version }.Where(s => !string.IsNullOrEmpty(s)));
                issues.Add(new(IssueCode(error)!, rows.GetValueOrDefault(name)?.Package ?? "", name, detail));
            }
        }

        // 函数写入顺序只取自已验证的依赖闭包. 包外本地函数和外部包都不会被复制到本包.
        LocalUdfEntry[] ordered = issues.Count > 0 ? selected :
            [.. resolution.Functions.Where(f => f.Source == "local").Select(f => library[f.PackageId])];
        var members = packages.Keys.ToDictionary(id => id, id =>
            ordered.Where(e => rows.GetValueOrDefault(e.Definition.Name)?.Package == id).ToArray());
        var orders = issues.Count == 0 ? LocalUdfInstallOrder.Build(packageVersions, members, entries, resolution, issues, token) : [];
        var selections = packages.Keys.ToDictionary(id => id, id => new LocalUdfExportSelection(
            [.. rows.Values.Where(row => row.Package == id).Select(row => row.Candidate(contentHash))],
            members[id], [.. members[id].SelectMany(e => e.Definition.Dependencies)
                .Where(d => rows.GetValueOrDefault(d.Function)?.Package != id)
                .DistinctBy(d => d.Function, StringComparer.OrdinalIgnoreCase).OrderBy(d => d.Function, StringComparer.Ordinal)])
        {
            InstallationOrder = orders.GetValueOrDefault(id) ?? [],
            ExcludedNameHashes = Exclusions(packages[id], rows.Values.Where(row => row.Package == id))
        });
        return (selections, resolution);
    }

    /// <summary>只记录显式排除. 已确认重新选用的函数包括自动补齐的依赖, 均应恢复正常版本锁定.</summary>
    /// <param name="history">该包的上次选择. 即使函数暂时不在本地库中也保留其排除记录.</param>
    /// <param name="rows">同一包完成依赖解析后的全部候选.</param>
    /// <returns>按固定顺序写入锁文件的排除项指纹.</returns>
    private static string[] Exclusions(LocalUdfExportHistory history, IEnumerable<Row> rows)
    {
        var excluded = history.ExcludedNameHashes.ToHashSet(StringComparer.Ordinal);
        foreach (var row in rows)
        {
            if (row.Requested == "") excluded.Add(LocalUdfExportHistory.NameHash(row.Name));
            else if (excluded.Count > 0 && row.Version != "") excluded.Remove(LocalUdfExportHistory.NameHash(row.Name));
        }
        return [.. excluded.Order(StringComparer.Ordinal)];
    }

    /// <summary>先展开用户明确选择, 再从没有其他调用方的默认函数展开. 被替换的默认版本不参与下游约束.</summary>
    private static void ApplyRequirements(Dictionary<string, Row> rows, Dictionary<string, LocalUdfEntry> library,
        HashSet<string> packageIds, List<LocalUdfExportIssue> issues, CancellationToken token)
    {
        var expanded = new HashSet<string>();
        var demands = new Dictionary<string, LocalUdfDependency>(StringComparer.OrdinalIgnoreCase);
        var pending = new Queue<LocalUdfEntry>();
        var remaining = new HashSet<Row>();
        foreach (var row in rows.Values)
        {
            if (row.Entry is not { } entry) continue;
            if (row.Requested is not null) pending.Enqueue(entry);
            else remaining.Add(row);
        }
        while (true)
        {
            while (pending.TryDequeue(out var entry))
            {
                token.ThrowIfCancellationRequested();
                if (!expanded.Add(entry.Id)) continue;
                var caller = entry.Definition.Name;
                var owner = rows.GetValueOrDefault(caller)?.Package ?? "";
                foreach (var d in entry.Definition.Dependencies)
                {
                    var detail = d.Function + " " + d.Version;
                    var target = rows.GetValueOrDefault(d.Function);
                    if (d.Source != "local")
                    {
                        // 相同命名空间允许来自不同包. 只有实际的同名成员或包身份才冲突.
                        if (packageIds.Contains(d.PackageId) || target is { Entry: not null })
                            issues.Add(new("sourceConflict", owner, caller, detail));
                        continue;
                    }
                    if (!library.TryGetValue(d.PackageId, out var local) || local.Definition.Name != d.Function || local.Definition.Version != d.Version)
                    {
                        issues.Add(new("missingDependency", owner, caller, detail));
                        continue;
                    }
                    if (!demands.TryAdd(d.Function, d) && demands[d.Function].PackageId != d.PackageId)
                    {
                        issues.Add(new("versionConflict", owner, caller, detail + " / " + demands[d.Function].Version));
                        continue;
                    }
                    if (target is not null)
                    {
                        if (target.Requested is { } requested && requested != d.Version)
                        {
                            issues.Add(new(requested == "" ? "excluded" : "versionConflict", owner, caller,
                                requested == "" ? detail : detail + " / " + requested));
                            continue;
                        }
                        remaining.Remove(target);
                        target.Version = d.Version;
                        target.AutoIncluded = target.Requested is null;
                    }
                    pending.Enqueue(local);
                }
            }
            if (remaining.Count == 0) return;

            // 只确定默认选择的优先级. 经过包外函数、预发行版和未勾选行的传递引用也必须先让位给调用方.
            var referenced = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var seen = new HashSet<string>();
            var probes = new Queue<LocalUdfEntry>(remaining.Select(row => row.Entry!));
            while (probes.TryDequeue(out var entry))
            {
                token.ThrowIfCancellationRequested();
                if (!seen.Add(entry.Id)) continue;
                foreach (var d in entry.Definition.Dependencies)
                {
                    if (d.Source != "local" || !library.TryGetValue(d.PackageId, out var local)) continue;
                    referenced.Add(d.Function);
                    if (!expanded.Contains(local.Id)) probes.Enqueue(local);
                }
            }
            var roots = remaining.Where(r => !referenced.Contains(r.Name)).OrderBy(r => r.Name, StringComparer.Ordinal).ToArray();
            // 不同默认版本可能互相要求其他版本. 用稳定名称打破选择平局, 实际循环由共享解析器判断.
            if (roots.Length == 0) roots = [remaining.MinBy(r => r.Name, StringComparer.Ordinal)!];
            foreach (var root in roots)
            {
                remaining.Remove(root);
                pending.Enqueue(root.Entry!);
            }
        }
    }

    /// <summary>映射可通过用户选择或更新来源修正的错误. 取消、损坏及 I/O 失败继续向上传播.</summary>
    private static string? IssueCode(AppException error) => error.Code switch
    {
        "UDF_BASELINE_CHANGED" or "UDF_BASELINE_REQUIRED" => "dependencyChanged",
        "UDF_LOCAL_NOT_FOUND" => "missingDependency",
        "UDF_PACKAGE_CHANGED" => "externalChanged",
        "UDF_CATALOG_UNINITIALIZED" or "UDF_CATALOG_UPDATE_REQUIRED" => "catalogMissing",
        "UDF_CATALOG_CHANGED" or "UDF_SOURCE_CHANGED" => "catalogChanged",
        "UDF_PACKAGE_MISSING" or "UDF_FUNCTION_MISSING" or "UDF_SOURCE_MISSING" => "externalMissing",
        "UDF_DEPENDENCY_UNKNOWN" when error.Details is UdfDependencyResolver.DependencyEdge { Package: not null } => "externalMissing",
        "UDF_DEPENDENCY_UNKNOWN" => "unknownReference",
        "UDF_VERSION_CONFLICT" => "versionConflict",
        "UDF_NAME_CONFLICT" => "sourceConflict",
        "UDF_DEPENDENCY_INVALID" => "conflict",
        "UDF_DEPENDENCY_CYCLE" => "cycle",
        _ => null
    };

    /// <summary>仅在单次选择推导期间维护可变版本. 返回的候选不含本地路径和内部身份.</summary>
    private sealed class Row(string package, string name, LocalUdfEntry[] versions, LocalUdfExportPin? pin,
        string stable, string preferred, string? requested)
    {
        internal string Package => package;
        internal string Name => name;
        internal string? Requested => requested;
        internal string Version { get; set; } = requested ?? preferred;
        internal bool AutoIncluded { get; set; }
        internal LocalUdfEntry? Entry => versions.FirstOrDefault(e => e.Definition.Version == Version);

        /// <summary>计算本次选定版本与已导出版本的差异, 并标注自动加入的行.</summary>
        internal LocalUdfExportCandidate Candidate(Func<LocalUdfEntry, string> contentHash)
        {
            var old = pin?.Version ?? "";
            var entry = Entry;
            var status = Version switch
            {
                "" => pin is null ? "available" : "removed",
                _ when entry is null => "missing",
                _ when pin is null => "added",
                _ when old != Version => LocalUdfExportVersions.CompareVersion(Version, old) > 0 ? "upgraded" : "downgraded",
                _ => pin.Hash == contentHash(entry) ? "kept" : "changed"
            };
            return new(name, old, stable, Version, [.. versions.Select(e => e.Definition.Version)], status,
                [.. (entry?.Definition.Dependencies ?? []).Select(d => new LocalUdfExportFunction(d.Function, d.Version))], AutoIncluded);
        }
    }

    /// <summary>无效选择不能被忽略或误解为移除.</summary>
    private static AppException Invalid() => new("UDF_EXPORT_OPTIONS", "导出选择无效, 请重新预览");
}
