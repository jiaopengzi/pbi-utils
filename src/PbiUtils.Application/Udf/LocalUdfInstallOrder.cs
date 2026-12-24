// FilePath    : pbi-utils\src\PbiUtils.Application\Udf\LocalUdfInstallOrder.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 把已解析的函数依赖按发布包归组, 生成各目标独立的安装顺序.

namespace PbiUtils.Application.Udf;

/// <summary>按实际安装单元排序. 整包安装还要包含同包其他成员的依赖, 并可能形成函数级不存在的包循环.</summary>
public static class LocalUdfInstallOrder
{
    /// <summary>节点身份只在本轮计算中使用. 对外只提供公开来源类别、包名、版本与函数名.</summary>
    private sealed record Unit(LocalUdfInstallStep Step, LocalUdfEntry[] Members, UdfPackageLock? Remote = null);

    /// <summary>在共享解析器验证的快照上生成逐包安装顺序, 不访问目录或重新选择版本.</summary>
    /// <param name="packageVersions">目标清单中的发布包版本, 独立于各成员函数的版本.</param>
    /// <param name="members">本批次各包按函数依赖排好的完整成员.</param>
    /// <param name="entries">同一快照的本地函数, 用于查询包外精确条目.</param>
    /// <param name="resolution">共享解析器返回的完整函数和来源隔离的远端包锁.</param>
    /// <param name="issues">仅记录公开身份, 安装单元循环或身份无法确认时阻止导出.</param>
    /// <param name="token">逐节点和函数检查取消, 取消直接向调用方传播.</param>
    /// <returns>每包先列依赖再列自身, 出错的包不生成部分顺序.</returns>
    public static Dictionary<string, LocalUdfInstallStep[]> Build(Dictionary<string, string> packageVersions,
        Dictionary<string, LocalUdfEntry[]> members, LocalUdfEntry[] entries, UdfResolution resolution,
        List<LocalUdfExportIssue> issues, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var roots = members.ToDictionary(p => p.Key, p => new Unit(
            new("local", p.Key, packageVersions[p.Key], [.. p.Value.Select(e => e.Definition.Name)]), p.Value));
        var owners = roots.Values.SelectMany(unit => unit.Members.Select(e => (e.Id, Unit: unit))).ToDictionary(p => p.Id, p => p.Unit);
        var library = entries.ToDictionary(e => e.Id);
        var packages = resolution.Packages.ToDictionary(p => Key(p.Source, p.Id), p => new Unit(
            new(p.Source == "daxlib" ? "daxlib" : "custom", p.Id, p.Version,
                [.. p.SelectedFunctions.Concat(p.DependencyFunctions).Order(StringComparer.Ordinal)]), [], p), StringComparer.OrdinalIgnoreCase);
        var functions = resolution.Functions.Where(f => f.Source != "local").ToDictionary(f => f.Function.Name, StringComparer.OrdinalIgnoreCase);
        var references = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
        return roots.ToDictionary(p => p.Key, p => ForPackage(p.Key, p.Value));

        // 来源 ID 和包名均不允许分隔符. 仅在内部使用真实来源联结, 不能用公开的 custom 合并多个来源.
        static string Key(string source, string id) => source + "|" + id;

        // 不同目标可能使用同一远端包的不同函数. 先收集本目标全部路径, 最后才裁剪函数列表.
        LocalUdfInstallStep[] ForPackage(string id, Unit root)
        {
            var path = new List<Unit>();
            var visited = new HashSet<Unit>();
            var ordered = new List<LocalUdfInstallStep>();
            var required = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var custom = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (root.Members.Length == 0 || !Visit(root)) return [];
            return [.. ordered.Select(step => step.Source == "local" ? step :
                step with { Functions = [.. step.Functions.Where(required.Contains)] })];

            // 只把当前路径上的重复节点判为循环. 其他路径重复访问已排好的安装单元时直接复用.
            bool Visit(Unit unit)
            {
                token.ThrowIfCancellationRequested();
                if (visited.Contains(unit)) return true;
                var start = path.IndexOf(unit);
                if (start >= 0)
                {
                    var cycle = path.Skip(start).Append(unit).Select(u => u.Step.PackageId ?? u.Step.Functions[0]);
                    issues.Add(new("packageCycle", id, "", string.Join(" → ", cycle)));
                    return false;
                }
                path.Add(unit);
                if (unit.Remote is { } remote)
                {
                    if (unit.Step.Source == "custom" && !custom.TryAdd(remote.Id, remote.Source) && custom[remote.Id] != remote.Source)
                    {
                        issues.Add(new("conflict", id, "", remote.Id + " " + remote.Version));
                        return false;
                    }
                    // 即使本次函数没有引用包中的成员, 声明的整包依赖仍必须在安装步骤中出现.
                    foreach (var dependency in remote.Dependencies)
                        if (!VisitRemote(remote.Source, dependency.Id, dependency.Version)) return false;
                }
                foreach (var member in unit.Members)
                {
                    token.ThrowIfCancellationRequested();
                    foreach (var dependency in member.Definition.Dependencies)
                    {
                        if (dependency.Source == "local")
                        {
                            if (!library.TryGetValue(dependency.PackageId, out var target) ||
                                target.Definition.Version != dependency.Version || target.Definition.Name != dependency.Function)
                            {
                                issues.Add(new("dependency", id, member.Definition.Name, dependency.Function + " " + dependency.Version));
                                return false;
                            }
                            // 包外本地函数没有已知的发布清单, 只能标注函数版本, 不从限定名猜包号.
                            if (!owners.TryGetValue(target.Id, out var owner))
                            {
                                owner = new(new("local", null, dependency.Version, [dependency.Function]), [target]);
                                owners.Add(target.Id, owner);
                            }
                            if (owner != unit && !Visit(owner)) return false;
                        }
                        else
                        {
                            IncludeFunction(dependency.Function);
                            if (!VisitRemote(dependency.Source, dependency.PackageId, dependency.Version)) return false;
                        }
                    }
                }
                path.RemoveAt(path.Count - 1);
                visited.Add(unit);
                ordered.Add(unit.Step);
                return true;
            }

            // 远端依赖只接受同源且精确版本匹配的包锁, 缺失时不输出内部来源标识.
            bool VisitRemote(string source, string packageId, string version)
            {
                if (packages.TryGetValue(Key(source, packageId), out var unit) && unit.Step.Version == version) return Visit(unit);
                issues.Add(new("dependency", id, "", packageId + " " + version));
                return false;
            }

            // 共享解析器已验证调用关系与来源. 缓存实际使用的远端引用, 避免每个目标重扫相同的表达式.
            void IncludeFunction(string name)
            {
                token.ThrowIfCancellationRequested();
                if (!required.Add(name) || !functions.TryGetValue(name, out var function)) return;
                if (!references.TryGetValue(name, out var names))
                {
                    names = UdfReferenceScanner.References(function.Function.Expression);
                    references.Add(name, names);
                }
                foreach (var reference in names) IncludeFunction(reference);
            }
        }
    }
}
