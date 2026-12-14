// FilePath    : pbi-utils\src\PbiUtils.Infrastructure\Scaffolding\Templates\CalculationMarkerDifferences.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 将计算组实际公式标记与同一快照的数值度量后缀进行核对.

using PbiUtils.Application.Code.Dax;
using PbiUtils.Application.Models;
using PbiUtils.Application.Scaffolding;

namespace PbiUtils.Infrastructure.Scaffolding.Templates;

/// <summary>只提出候选, 不按出现次数替用户选择标记. 原始计算项和度量名都来自提交前的模型.</summary>
internal static class CalculationMarkerDifferences
{
    private const StringComparison Comparison = StringComparison.Ordinal;

    /// <summary>按计算组和候选标记返回需核对的名称. 有另一组作为定位依据时支持单项变更, 无定位依据时要求重复结构.</summary>
    /// <param name="names">已核实的数值基础度量名称, 不包括工具提示和受管期间输出.</param>
    /// <param name="unit">当前 Unit 动态格式中的标记, 未识别为 null.</param>
    /// <param name="period">当前 DWMQHY 的期间标记, 未识别为 null.</param>
    /// <returns>仅提供可分辨的点分隔后缀. 不把业务名内部的文本和百分比当成标记.</returns>
    internal static IReadOnlyList<CalculationMarkerDifference> Read(IEnumerable<string> names, string? unit, string? period)
    {
        if (unit is null && period is null) return [];
        var candidates = new List<(string Group, string Marker, string Name, bool Anchored)>();
        foreach (var name in names)
        {
            if (unit is not null && period is not null)
            {
                var join = unit.EndsWith('.') && period.StartsWith('.') ? unit[..^1] : unit;
                if (name.EndsWith(join + period, Comparison) || name.EndsWith(unit + period, Comparison)) continue;
                if (name.EndsWith(period, Comparison))
                {
                    var prefix = name[..^period.Length];
                    if (unit.StartsWith('.') && !prefix.EndsWith('.') && LastSegment(prefix) is { } replacement)
                        Add("Unit", unit, replacement + (unit.EndsWith('.') && period.StartsWith('.') ? "." : ""), name, true);
                    continue;
                }
                if (name.EndsWith(unit, Comparison)) continue;
                // 另一组仍在时以它的边界切分, 即使新标记包含旧标记也能识别.
                if (!period.StartsWith('.') || LastSegment(name) is not { } actual) continue;
                var stem = name[..^actual.Length];
                if (join.Length > 0 && stem.Length > join.Length && stem.EndsWith(join, Comparison))
                {
                    Add("DWMQHY", period, actual, name, true);
                    continue;
                }
                // 两组同时手改时仅提示重复出现的完整双标记, 不猜单个业务名称的结构.
                if (!unit.StartsWith('.') || !actual.EndsWith('.') || LastSegment(stem) is not { } first) continue;
                Add("Unit", unit, first + (unit.EndsWith('.') ? "." : ""), name, false);
                Add("DWMQHY", period, actual, name, false);
            }
            else if ((unit ?? period) is { } configured && configured.StartsWith('.') && LastSegment(name) is { } single
                && single.EndsWith('.') == configured.EndsWith('.') && !name.EndsWith(configured, Comparison))
                Add(unit is null ? "DWMQHY" : "Unit", configured, single, name, false);
        }

        return [.. candidates.GroupBy(item => (item.Group, item.Marker))
            .Where(group => group.Count() > 1 || group.Any(item => item.Anchored))
            .Select(group => new CalculationMarkerDifference(group.Key.Group, group.Key.Marker,
                [.. group.Select(item => item.Name).Order(StringComparer.OrdinalIgnoreCase)]))
            .OrderBy(item => item.Group, StringComparer.Ordinal).ThenBy(item => item.Marker, StringComparer.Ordinal)];

        // 不能把疑似后缀作为已确认的旧规则. 只有明确选中并确认的名称才参与后续替换.
        void Add(string group, string configured, string candidate, string name, bool anchored)
        {
            if (!DaxLiterals.HasMeasureMarker(name, configured) && ScaffoldTemplateQueries.IsValidUnitMarker(candidate))
                candidates.Add((group, candidate, name, anchored));
        }
    }

    /// <summary>保留末段原始拼写和尾点, 跳过空段、百分比、纯数字及整个名称.</summary>
    private static string? LastSegment(string text)
    {
        var end = text.EndsWith('.') ? text.Length - 1 : text.Length;
        if (end < 3) return null;
        var dot = text.LastIndexOf('.', end - 1);
        return dot > 0 && dot + 1 < end && text[(dot + 1)..end].Any(char.IsLetter) ? text[dot..] : null;
    }
}
