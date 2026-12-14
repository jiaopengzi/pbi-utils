// FilePath    : pbi-utils\src\PbiUtils.Infrastructure\Scaffolding\Templates\CalculationGroupMeasureName.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 按实际计算组标记维护度量名称后缀.

using PbiUtils.Application.Calendar.TimeIntelligence;
using PbiUtils.Application.Code.Dax;
using PbiUtils.Core;

namespace PbiUtils.Infrastructure.Scaffolding.Templates;

/// <summary>只处理已选基础度量中可辨认的计算组标记, 不全局替换名称中的业务文本或句点.</summary>
internal static class CalculationGroupMeasureName
{
    internal const string DefaultUnit = ".单位";
    private const StringComparison Comparison = StringComparison.Ordinal;

    /// <summary>先解析原名, 再按 Unit 和 DWMQHY 顺序组合. 同一分隔点可同时属于前一个标记的结尾和下一个的开头.</summary>
    /// <param name="name">模型中的原始度量名.</param>
    /// <param name="oldUnit">模型中的单位标记, 未识别时为空.</param>
    /// <param name="oldPeriod">模型中的期间标记, 未识别时为空.</param>
    /// <param name="unit">本次单位标记, null 保留已有单位标记.</param>
    /// <param name="period">本次期间标记, null 保留已有期间标记.</param>
    /// <returns>按字面标记得到的目标名称. 重名和长度由整批预检统一处理.</returns>
    internal static string Update(string name, string? oldUnit, string? oldPeriod, string? unit, string? period)
    {
        var currentUnit = oldUnit ?? unit;
        var currentPeriod = oldPeriod ?? period;
        var stem = name;
        string? foundUnit = null, foundPeriod = null;
        var defaultPeriodWithDot = DwmqhyCalculationGroup.DefaultMarkers.Period + ".";
        // 已经叠加的默认标记仅在可确认的双点接缝处清理. 例如 .单位.D..单位变更 和 .单位.D..新周期.
        if (period is not null && oldPeriod is not null && oldPeriod.StartsWith('.')
            && stem.EndsWith(defaultPeriodWithDot + oldPeriod, Comparison))
            stem = stem[..^(defaultPeriodWithDot.Length + oldPeriod.Length)] + oldPeriod;
        if (unit is not null && oldUnit is not null && oldUnit.StartsWith('.') && currentPeriod?.EndsWith('.') == true
            && stem.EndsWith(DefaultUnit + currentPeriod + oldUnit, Comparison))
            stem = stem[..^(DefaultUnit.Length + currentPeriod.Length + oldUnit.Length)] + oldUnit + currentPeriod;

        // 由右向左识别两组, 长标记优先. 保留用户的原始大小写及未选组, 避免把较短的新标记误当作旧标记的前缀.
        var unitLast = false;
        for (var index = 0; index < 2; index++)
        {
            var unitLength = foundUnit is null ? Match(stem, currentUnit, foundPeriod) : 0;
            var periodLength = foundPeriod is null ? Match(stem, currentPeriod, foundUnit) : 0;
            var length = Math.Max(unitLength, periodLength);
            if (length == 0 || length == stem.Length) break;
            var suffix = stem[^length..];
            stem = stem[..^length];
            if (unitLength >= periodLength)
            {
                unitLast = index == 0 && !(stem.EndsWith('.') && suffix.StartsWith('.'));
                foundUnit = suffix.Length == currentUnit!.Length ? suffix : suffix + ".";
            }
            else foundPeriod = suffix.Length == currentPeriod!.Length ? suffix : suffix + ".";
        }
        // 标记后还可有业务后缀. 同时定位两组再从右向左替换, 不在新写入的文字里继续搜索.
        var edits = new List<(int Index, int Length, string Replacement)>();
        unit = BindInterior(oldUnit, foundUnit, unit);
        period = BindInterior(oldPeriod, foundPeriod, period);
        var limit = stem.Length;
        foreach (var edit in edits.OrderByDescending(item => item.Index))
        {
            if (edit.Index + edit.Length > limit)
                throw new AppException("CONFIGURATION_AUXILIARY_CONFLICT", "两组标记在基础度量名称中重叠, 请分别核对后再改名", 3);
            stem = stem[..edit.Index] + edit.Replacement + stem[(edit.Index + edit.Length)..];
            limit = edit.Index;
        }
        return unitLast && foundPeriod is not null
            ? Add(Add(stem, foundPeriod, period), foundUnit, unit)
            : Add(Add(stem, foundUnit, unit), foundPeriod, period);

        // 尾部未命中时仅替换最后一个完整内部段, 右侧已有的点留给下一段. 返回 null 表示无需再追加.
        string? BindInterior(string? original, string? found, string? requested)
        {
            if (found is not null || requested is null || original == requested || original is not { Length: > 1 } || !original.StartsWith('.'))
                return requested;
            var segment = original.EndsWith('.') ? original[..^1] : original;
            var index = stem.LastIndexOf(segment + ".", Comparison);
            if (index < 0) return requested;
            edits.Add((index, segment.Length, requested.EndsWith('.') ? requested[..^1] : requested));
            return null;
        }
    }

    /// <summary>返回尾部实际占用的字符数, 仅在后一个标记以点开始时允许共享一个点.</summary>
    private static int Match(string text, string? marker, string? following)
    {
        if (string.IsNullOrEmpty(marker)) return 0;
        if (text.EndsWith(marker, Comparison)) return marker.Length;
        return following?.StartsWith('.') == true && marker.EndsWith('.') && text.EndsWith(marker[..^1], Comparison)
            ? marker.Length - 1 : 0;
    }

    /// <summary>未改标记保留原拼写. 与计算组 FIND 一致, 名称中已经包含完整目标标记时不重复追加.</summary>
    private static string Add(string text, string? found, string? requested)
    {
        var keep = requested is null || requested.Equals(found, Comparison);
        var marker = keep ? found : requested;
        if (marker is null || !keep && DaxLiterals.HasMeasureMarker(text, marker)) return text;
        return text.EndsWith('.') && marker.StartsWith('.') ? text + marker[1..] : text + marker;
    }
}
