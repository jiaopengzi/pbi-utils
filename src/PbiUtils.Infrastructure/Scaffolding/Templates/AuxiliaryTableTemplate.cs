// FilePath    : pbi-utils\src\PbiUtils.Infrastructure\Scaffolding\Templates\AuxiliaryTableTemplate.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 装载独立计算组 TMDL, 校验并原位合并辅助表的标准列、分区与计算项.

using System.Text;
using Microsoft.AnalysisServices.Tabular.Serialization;
using PbiUtils.Application.Calendar.TimeIntelligence;
using PbiUtils.Application.Scaffolding;
using PbiUtils.Core;
using PbiUtils.Infrastructure.Models;
using TOM = Microsoft.AnalysisServices.Tabular;

namespace PbiUtils.Infrastructure.Scaffolding.Templates;

internal static class AuxiliaryTableTemplate
{
    /// <summary>构造并解析所选计算组, 复用既有优先级或为整个批次预留新优先级.</summary>
    /// <param name="model">尚未写入本批辅助项的权威模型.</param>
    /// <param name="query">所选计算组的固定目录定义.</param>
    /// <param name="conflictCode">与当前业务入口一致的冲突代码.</param>
    /// <param name="unitMarker">Unit 的可选字面匹配标记.</param>
    /// <param name="priorities">实际和本批暂定的计算组优先级.</param>
    /// <param name="selected">本批准备替换的全部辅助项名称.</param>
    /// <param name="calendarTable">新建流程明确生成的日期表名.</param>
    /// <param name="dwmqhyMarkers">DWMQHY 的可选字面匹配标记.</param>
    /// <param name="dwmqhyDate">DWMQHY 的显式日期表及日期列.</param>
    /// <returns>已绑定日期列或字面标记的计算组表.</returns>
    /// <exception cref="AppException">模型级别不足或无法确定可用的日期列.</exception>
    internal static TOM.Table CreateCalculationGroup(TOM.Model model, ScaffoldTemplateQuery query, string conflictCode,
        string? unitMarker, HashSet<int> priorities, string[] selected, string? calendarTable, DwmqhyMarkers? dwmqhyMarkers,
        DwmqhyDate? dwmqhyDate)
    {
        if (model.Database.CompatibilityLevel < 1500)
            throw new AppException(conflictCode, $"{query.Id} 计算组要求模型兼容级别至少为 1500", 2);
        var isDwmqhy = query.Id == DwmqhyCalculationGroup.Id;
        var names = model.Tables.Select(item => item.Name).Concat(selected).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var expression = query.Expression;
        var existing = model.Tables.Find(query.Id)?.CalculationGroup;
        var priority = existing?.Precedence ?? (isDwmqhy ? DwmqhyCalculationGroup.DefaultPrecedence : 0);
        if (existing is null)
            while (!priorities.Add(priority)) priority++;
        if (isDwmqhy)
        {
            var date = ResolveDateColumn(model, selected, calendarTable, dwmqhyDate, conflictCode);
            expression = DwmqhyCalculationGroup.CreateTmdl(date.Table.Name, date.Name, names, priority, dwmqhyMarkers);
        }
        var context = MetadataSerializationContext.Create(MetadataSerializationStyle.Tmdl);
        using var reader = new StringReader(expression);
        context.ReadFromDocument("tables/" + query.Id, reader, Encoding.UTF8);
        using var template = new TOM.Database { CompatibilityLevel = 1606, Model = new TOM.Model() };
        context.UpdateModel(template.Model);
        var table = template.Model.Tables[query.Id].Clone();
        table.CalculationGroup.Precedence = priority;
        if (isDwmqhy) return table;

        // 只在解析固定 TMDL 后绑定输入, 用户标记不会作为 TMDL 结构参与解析.
        foreach (var item in table.CalculationGroup.CalculationItems)
        {
            item.Expression = Bind(item.Expression);
            if (item.FormatStringDefinition is { } format)
                format.Expression = Bind(format.Expression);
        }
        return table;

        string Bind(string expression) => ScaffoldTemplateQueries.BindCalculationExpression(expression, names, unitMarker);
    }

    /// <summary>从权威模型复核显式绑定, 缺省才检查固定默认日期及新建当次生成的日期键.</summary>
    /// <param name="model">本次目标模型, 已含新建流程生成的日期表.</param>
    /// <param name="selected">本批辅助项名称, 将替换的表不能用作日期来源.</param>
    /// <param name="calendarTable">新建时显式生成的日期表名.</param>
    /// <param name="requested">显式绑定的表名和列名, 保留模型回读的实际名称.</param>
    /// <param name="conflictCode">当前入口的冲突代码.</param>
    /// <returns>已核实类型的实际模型日期列.</returns>
    /// <exception cref="AppException">显式绑定缺失或类型不符, 或无法提供默认日期列.</exception>
    private static TOM.Column ResolveDateColumn(TOM.Model model, string[] selected, string? calendarTable, DwmqhyDate? requested,
        string conflictCode)
    {
        if (requested is not null)
            return FindDate(requested.Table, requested.Column) ?? throw new AppException(conflictCode,
                "DWMQHY 所选日期表或日期列不存在, 或所选列不是日期类型, 请重新选择", 2);
        var conventional = FindDate(DwmqhyCalculationGroup.DefaultDateTable, DwmqhyCalculationGroup.DefaultDateColumn);
        if (conventional is not null) return conventional;
        var generated = calendarTable is null ? null : FindEligibleTable(calendarTable)?.Columns.FirstOrDefault(
            column => column.IsKey && column.DataType == TOM.DataType.DateTime);
        return generated ?? throw new AppException(conflictCode, "DWMQHY 需要可用的日期列, 请选择日期表和日期列", 2);

        TOM.Table? FindEligibleTable(string name)
        {
            var table = model.Tables.Find(name);
            return table is not null && !TomModelMetadata.ExcludeFromDateSelection(table)
                && !selected.Contains(table.Name, StringComparer.OrdinalIgnoreCase) ? table : null;
        }

        TOM.Column? FindDate(string tableName, string columnName) =>
            FindEligibleTable(tableName)?.Columns.Find(columnName) is { DataType: TOM.DataType.DateTime } date ? date : null;
    }

    /// <summary>判断模板能否在原绑定上更新同名数据列或计算列.</summary>
    internal static bool CanReuseColumn(TOM.Column column, TOM.Column? template) =>
        column is TOM.DataColumn && template is TOM.DataColumn || column is TOM.CalculatedColumn && template is TOM.CalculatedColumn;

    /// <summary>整表覆盖时原位复用同名同类列、分区、计算项. 预检已确认删除成员没有存活的外部引用.</summary>
    internal static void Merge(TOM.Table target, TOM.Table source, AuxiliaryLineage lineage)
    {
        var removed = target.Columns.Where(column => column is not TOM.RowNumberColumn &&
            !CanReuseColumn(column, source.Columns.Find(column.Name))).ToHashSet();
        foreach (var hierarchy in target.Hierarchies.Where(value => value.Levels.Any(level => removed.Contains(level.Column))).ToArray())
            target.Hierarchies.Remove(hierarchy);
        foreach (var column in target.Columns.Where(column => column.SortByColumn is not null && removed.Contains(column.SortByColumn)))
            column.SortByColumn = null;
        foreach (var column in removed) target.Columns.Remove(column);
        foreach (var measure in target.Measures.Where(measure => source.Columns.ContainsName(measure.Name)).ToArray()) target.Measures.Remove(measure);

        target.RefreshPolicy = null;
        var wasGroup = target.CalculationGroup is not null;
        var isGroup = source.CalculationGroup is not null;
        if (target.Partitions.Count != 1 || !(isGroup ? target.Partitions[0].Source is TOM.CalculationGroupSource
            : target.Partitions[0].Source is TOM.MPartitionSource)) target.Partitions.Clear();
        if (wasGroup != isGroup) target.CalculationGroup = isGroup ? new TOM.CalculationGroup { Precedence = source.CalculationGroup!.Precedence } : null;
        foreach (var original in source.Columns)
        {
            var existing = target.Columns.Find(original.Name);
            if (existing is TOM.DataColumn data && original is TOM.DataColumn sourceData)
            {
                data.DataType = sourceData.DataType;
                data.SourceColumn = sourceData.SourceColumn;
            }
            else if (existing is TOM.CalculatedColumn calculated && original is TOM.CalculatedColumn sourceCalculated)
            {
                calculated.DataType = sourceCalculated.DataType;
                calculated.Expression = sourceCalculated.Expression;
            }
            else
            {
                var added = original.Clone();
                added.SortByColumn = null;
                added.LineageTag = lineage.Reserve(added.LineageTag, target.Name + "/" + added.Name);
                target.Columns.Add(added);
            }
        }
        foreach (var original in source.Columns)
        {
            var column = target.Columns[original.Name];
            column.SortByColumn = original.SortByColumn is { } sort ? target.Columns[sort.Name] : null;
            column.FormatString = original.FormatString;
            column.IsHidden = original.IsHidden;
            column.SummarizeBy = original.SummarizeBy;
        }
        if (source.CalculationGroup is null) return;
        if (target.Partitions.Count == 0) target.Partitions.Add(source.Partitions[0].Clone());
        var items = target.CalculationGroup!.CalculationItems;
        foreach (var obsolete in items.Where(item => !source.CalculationGroup.CalculationItems.ContainsName(item.Name)).ToArray()) items.Remove(obsolete);
        foreach (var original in source.CalculationGroup.CalculationItems)
        {
            if (items.Find(original.Name) is { } existing)
            {
                existing.Expression = original.Expression;
                existing.Ordinal = original.Ordinal;
                if (existing.FormatStringDefinition is { } prior && original.FormatStringDefinition is { } next)
                    prior.Expression = next.Expression;
                else existing.FormatStringDefinition = original.FormatStringDefinition?.Clone();
            }
            else items.Add(original.Clone());
        }
    }
}
