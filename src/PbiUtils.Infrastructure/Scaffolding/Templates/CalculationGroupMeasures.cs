// FilePath    : pbi-utils\src\PbiUtils.Infrastructure\Scaffolding\Templates\CalculationGroupMeasures.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 核验基础度量的类型和名称, 同步计算组标记、模型引用与工具提示.

using PbiUtils.Application.Calendar.TimeIntelligence;
using PbiUtils.Application.Code.Dax;
using PbiUtils.Application.Models;
using PbiUtils.Application.Models.Configuration;
using PbiUtils.Core;
using PbiUtils.Infrastructure.Calendar.TimeIntelligence;
using PbiUtils.Infrastructure.Models;
using PbiUtils.Infrastructure.Models.Configuration;
using PbiUtils.Infrastructure.TemplateMeasures;
using TOM = Microsoft.AnalysisServices.Tabular;

namespace PbiUtils.Infrastructure.Scaffolding.Templates;

/// <summary>仅在本轮独占的模型操作上下文暂存, 任一步失败由外层放弃整批.</summary>
internal static class CalculationGroupMeasures
{
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;

    /// <summary>为选择器和提交返回同一份可用基础度量目录, 不以格式串或显示名判定数值类型.</summary>
    /// <param name="model">当前模型. 启用计算组后引擎可能把所有度量都报告为 Variant, 离线则通常为 Unknown.</param>
    /// <param name="generated">已按完整归属核验的期间输出.</param>
    /// <returns>可确认的数值度量, 跳过循环、歧义、文本和无法确定的表达式.</returns>
    internal static HashSet<TOM.Measure> NumericBases(TOM.Model model, HashSet<TOM.Measure> generated)
    {
        var all = model.Tables.SelectMany(table => table.Measures).ToLookup(value => value.Name, Names);
        var columns = model.Tables.SelectMany(table => table.Columns).Select(column => column.Name).ToHashSet(Names);
        var known = new Dictionary<TOM.Measure, bool>();
        var visiting = new HashSet<TOM.Measure>();
        return [.. all.Where(group => group.Count() == 1).Select(group => group.Single())
            .Where(value => !generated.Contains(value) && value.Table.CalculationGroup is null
                && !DwmqhyCalculationGroup.Tooltips.ContainsKey(value.Name) && Numeric(value))];

        // 上限和在途集合约束异常依赖图, 仅按实际模型身份跟进唯一的度量引用.
        bool Numeric(TOM.Measure measure)
        {
            if (known.TryGetValue(measure, out var result)) return result;
            if (string.IsNullOrWhiteSpace(measure.Expression) || visiting.Count >= 32 || !visiting.Add(measure)) return false;
            result = measure.DataType switch
            {
                TOM.DataType.Int64 or TOM.DataType.Double or TOM.DataType.Decimal => true,
                TOM.DataType.Unknown or TOM.DataType.Automatic or TOM.DataType.Variant =>
                    DaxFormatter.HasNumericResult(measure.Expression, name =>
                        !columns.Contains(name) && all[name].Count() == 1 && Numeric(all[name].Single())),
                _ => false
            };
            visiting.Remove(measure);
            known[measure] = result;
            return result;
        }
    }

    /// <summary>按 Unit、DWMQHY 顺序合并所选名称, 校验冲突后原位改名并同步可确认的引用.</summary>
    /// <param name="model">本次操作绑定的权威 TOM 对象.</param>
    /// <param name="request">已经通过共享结构校验的辅助表配置.</param>
    /// <param name="token">预检和逐表达式取消, 不向引擎提交.</param>
    /// <exception cref="AppException">选择已失效、非数值、目标重名或依赖不明确.</exception>
    internal static void Tag(TOM.Model model, ModelConfigurationRequest request, CancellationToken token)
    {
        if (request.CalculationGroupBaseMeasures is not { Count: > 0 } selection) return;
        var measures = model.Tables.SelectMany(table => table.Measures).ToArray();
        var existing = measures.ToLookup(measure => measure.Name, Names);
        var periods = ScaffoldPeriodMeasures.ReadOwned(model);
        var eligible = NumericBases(model, [.. periods.Select(item => item.Measure)]);
        // 在替换计算组之前读取实际生效的旧标记, 两个组始终以同一个原名称计算最终结果.
        var previous = AuxiliarySettingsReader.Read(model, eligible);
        var differences = previous?.MarkerDifferences ?? [];
        var confirmed = (request.ReconcileMarkerGroups ?? []).ToHashSet(StringComparer.Ordinal);
        var observed = differences.SelectMany(item => item.Measures.Select(name => (name, item)))
            .ToLookup(value => value.name, value => value.item, Names);
        var markers = request.DwmqhyMarkers ?? DwmqhyCalculationGroup.DefaultMarkers;
        var renames = new Dictionary<string, (TOM.Measure Measure, string Name)>(Names);
        var reserved = measures.Select(measure => measure.Name).Concat(DwmqhyCalculationGroup.Tooltips.Keys)
            .Concat(model.Tables.SelectMany(table => table.Columns).Select(column => column.Name)).ToHashSet(Names);
        var unit = (selection.GetValueOrDefault("Unit") ?? []).ToHashSet(Names);
        var period = (selection.GetValueOrDefault("DWMQHY") ?? []).ToHashSet(Names);
        foreach (var name in unit.Union(period, Names))
        {
            token.ThrowIfCancellationRequested();
            if (existing[name].Count() != 1 || existing[name].First() is not { } measure
                || !eligible.Contains(measure) || request.TemplateQueries!.Contains(measure.Table.Name, Names))
                throw new AppException("CONFIGURATION_AUXILIARY_CONFLICT", "请选择可核实的数值型基础度量值, 排除期间输出和待替换表中的度量值", 3);
            var oldUnit = previous?.UnitMarker;
            var oldPeriod = previous?.DwmqhyMarkers?.Period;
            // 只用本次原始模型重新推导的标记, 请求不能指定任意待删除的字符串.
            foreach (var difference in observed[name])
            {
                var selected = difference.Group == "Unit" ? unit.Contains(name) : period.Contains(name);
                if (selected && !confirmed.Contains(difference.Group))
                    throw new AppException("CONFIGURATION_AUXILIARY_CONFLICT", "基础度量值名称与计算组标记不一致, 请先核对标记", 3);
                if (difference.Group == "Unit") oldUnit = difference.Marker;
                else oldPeriod = difference.Marker;
            }
            var next = CalculationGroupMeasureName.Update(measure.Name, oldUnit, oldPeriod,
                unit.Contains(name) ? request.UnitMarker ?? CalculationGroupMeasureName.DefaultUnit : null,
                period.Contains(name) ? markers.Period : null);
            if (next == measure.Name) continue;
            // 标记区分大小写, 模型对象标识仍忽略大小写. 仅改自身拼写不占用新名称.
            if (!Names.Equals(measure.Name, ModelNames.Validate(next)) && !reserved.Add(next))
                throw new AppException("CONFIGURATION_AUXILIARY_CONFLICT", "基础度量值打标后与已有名称冲突", 3);
            renames.Add(measure.Name, (measure, next));
        }
        if (renames.Count == 0) return;
        var options = ScaffoldPeriodConfiguration.Read(model, periods);
        var ownedTables = model.Tables.Where(table => ModelConfigurationOwnership.IsOwned(table, table.Annotations)).ToArray();
        var ownedMeasures = measures.Where(value => ModelConfigurationOwnership.IsOwned(value, value.Annotations)).ToArray();
        var ownedFunctions = model.Functions.Where(value => ModelConfigurationOwnership.IsOwned(value, value.Annotations)).ToArray();
        Rewrite(model, renames, token);
        foreach (var output in periods)
            if (renames.TryGetValue(output.BaseMeasure, out var binding)) ScaffoldPeriodMeasures.RebindBase(output, binding.Name);
        if (options is not null && options.BaseMeasures.Any(renames.ContainsKey))
            ScaffoldPeriodConfiguration.Write(model, options with
            {
                BaseMeasures = [.. options.BaseMeasures.Select(name => renames.TryGetValue(name, out var binding) ? binding.Name : name)]
            });
        foreach (var (measure, name) in renames.Values) measure.Name = name;
        // 只延续改名前仍有效的生成归属, 用户对象保留原有 lineage 和元数据.
        foreach (var value in ownedMeasures.Where(value => !ModelConfigurationOwnership.IsOwned(value, value.Annotations)))
            ModelConfigurationOwnership.Mark(value, value.Annotations);
        foreach (var value in ownedFunctions.Where(value => !ModelConfigurationOwnership.IsOwned(value, value.Annotations)))
            ModelConfigurationOwnership.Mark(value, value.Annotations);
        foreach (var table in ownedTables.Where(value => !ModelConfigurationOwnership.IsOwned(value, value.Annotations)))
            ModelConfigurationOwnership.Mark(table, table.Annotations, includeChildren: false);
    }

    /// <summary>仅改写模型内有明确绑定的引用. 保留字符串和注释, 未知槽位、虚拟列或名称歧义拒绝整批.</summary>
    private static void Rewrite(TOM.Model model, Dictionary<string, (TOM.Measure Measure, string Name)> renames, CancellationToken token)
    {
        var columns = model.Tables.SelectMany(table => table.Columns).Select(column => column.Name).ToHashSet(Names);
        ModelDaxExpressions.Visit(model, (expression, set) =>
        {
            token.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(expression) || !expression.Contains('[')) return;
            if (!DaxFormatter.TryReadMeasureReferences(expression, out var references, token)) throw Blocked();
            if (!references.Any(item => renames.ContainsKey(item.Name))) return;
            if (references.Any(item => item.Table is null && renames.ContainsKey(item.Name))
                && (!DaxFormatter.TryReadFunctionCalls(expression, out var calls, token)
                    || calls.Overlaps(["ADDCOLUMNS", "SELECTCOLUMNS", "ROW", "DATATABLE", "SUMMARIZE", "SUMMARIZECOLUMNS", "GROUPBY", "SUBSTITUTEWITHINDEX"])))
                throw Blocked();
            var updated = ModelDaxExpressions.ReplaceReferences(expression, references, (table, member) =>
            {
                if (!renames.TryGetValue(member, out var target)) return null;
                if (table is not null) return Names.Equals(table, target.Measure.Table.Name) ? target.Name : null;
                if (columns.Contains(member)) throw Blocked();
                return target.Name;
            }, token);
            if (updated != expression) set(updated);
        });
        // 复用完整定义扫描确认没有遗留的旧名称引用, 包括未知 SDK 槽位和语言元数据.
        // 仅改大小写时原标识仍绑定同一对象, 不把已更新的同名引用当作悬空引用.
        var removed = renames.Values.Where(item => !Names.Equals(item.Measure.Name, item.Name)).Select(item => item.Measure).ToArray();
        try { ScaffoldPeriodProtection.RequireUnreferenced(model, removed); }
        catch (AppException error) when (error.Code == "CONFIGURATION_PERIOD_REFERENCED") { throw Blocked(); }

        static AppException Blocked() => new("CONFIGURATION_AUXILIARY_CONFLICT", "无法安全同步基础度量值引用, 请先处理依赖后重试", 3);
    }

    /// <summary>写入四个固定工具提示, 新增放入 Measure, 已确认的同名度量原位更新.</summary>
    /// <param name="model">已暂存 DWMQHY 的本次模型.</param>
    /// <param name="allowOverwrite">本次目标和基线的显式覆盖确认.</param>
    /// <param name="folder">显示文件夹, 默认 DWMQHY.</param>
    /// <exception cref="AppException">未获覆盖确认或目标有歧义.</exception>
    internal static void WriteTooltips(TOM.Model model, bool allowOverwrite, string? folder = null)
    {
        var existing = model.Tables.SelectMany(table => table.Measures).ToLookup(measure => measure.Name, Names);
        var owned = new HashSet<TOM.Table>();
        foreach (var (name, expression) in DwmqhyCalculationGroup.Tooltips)
        {
            if (existing[name].Any() && !allowOverwrite)
                throw new AppException("CONFIGURATION_AUXILIARY_REPLACEMENT_APPROVAL_REQUIRED", "需要确认覆写已有工具提示度量值", 3);
            if (existing[name].Count() > 1) throw Conflict();
            var measure = existing[name].SingleOrDefault();
            var table = measure?.Table ?? ScaffoldTemplateMeasures.EnsureMeasureTable(model);
            if (table.CalculationGroup is not null || table.Columns.ContainsName(name)) throw Conflict();
            if (ModelConfigurationOwnership.IsOwned(table, table.Annotations)) owned.Add(table);
            if (measure is null)
            {
                measure = new TOM.Measure { Name = name };
                ModelConfigurationOwnership.AssignNewMeasureLineage(measure, table);
                table.Measures.Add(measure);
            }
            measure.Expression = DaxFormatter.FormatMeasure(expression);
            measure.DisplayFolder = folder ?? DwmqhyCalculationGroup.Id;
            measure.IsHidden = false;
            measure.DataCategory = null;
            ModelConfigurationOwnership.Mark(measure, measure.Annotations);
        }
        foreach (var table in owned) ModelConfigurationOwnership.Mark(table, table.Annotations, includeChildren: false);

        static AppException Conflict() => new("CONFIGURATION_AUXILIARY_CONFLICT", "工具提示度量值与已有模型对象冲突", 3);
    }
}
