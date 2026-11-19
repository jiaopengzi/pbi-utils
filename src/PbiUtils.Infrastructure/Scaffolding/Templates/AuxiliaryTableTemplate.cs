// FilePath    : pbi-utils\src\PbiUtils.Infrastructure\Scaffolding\Templates\AuxiliaryTableTemplate.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 装载独立计算组 TMDL, 校验并原位合并辅助表的标准列、分区与计算项.

using System.Text;
using Microsoft.AnalysisServices.Tabular.Serialization;
using PbiUtils.Application.Scaffolding;
using PbiUtils.Core;
using PbiUtils.Infrastructure.TemplateMeasures;
using TOM = Microsoft.AnalysisServices.Tabular;

namespace PbiUtils.Infrastructure.Scaffolding.Templates;

internal static class AuxiliaryTableTemplate
{
    /// <summary>返回辅助项目录及按指定度量名称标记展开的 Unit TMDL, 空白或控制字符由共享选择校验拒绝.</summary>
    internal static IReadOnlyList<ScaffoldTemplateQuery> PreviewCatalog(string? unitMarker)
    {
        if (unitMarker is null) return ScaffoldTemplateQueries.All;
        ScaffoldTemplateQueries.ValidateSelection(null, null, unitMarker);
        return ScaffoldTemplateQueries.All.Select(query => query.Id == "Unit"
            ? query with { Expression = BindUnitMarker(query.Expression, unitMarker) } : query).ToArray();
    }

    /// <summary>仅替换固定模板内的 Unit 搜索调用, 先转义 SEARCH 的通配符再编码 DAX 文本; 百分比检测保留原文.</summary>
    private static string BindUnitMarker(string template, string? marker)
    {
        if (marker is null) return template;
        var literal = ScaffoldTemplateMeasures.Literal(marker.Replace("~", "~~", StringComparison.Ordinal)
            .Replace("*", "~*", StringComparison.Ordinal).Replace("?", "~?", StringComparison.Ordinal));
        return template.Replace("""SEARCH ( ".unit", MeasureName, 1, 0 )""", $"SEARCH ( {literal}, MeasureName, 1, 0 )", StringComparison.Ordinal);
    }

    /// <summary>解析固定 TMDL 后才将标记绑定到计算项的 DAX, 避让模型名称和优先级冲突.</summary>
    internal static TOM.Table CreateCalculationGroup(TOM.Model model, ScaffoldTemplateQuery query, string conflictCode, string? unitMarker)
    {
        if (model.Database.CompatibilityLevel < 1500)
            throw new AppException(conflictCode, "Unit 计算组要求模型兼容级别至少为 1500", 2);
        var context = MetadataSerializationContext.Create(MetadataSerializationStyle.Tmdl);
        using var reader = new StringReader(query.Expression);
        context.ReadFromDocument("tables/" + query.Id, reader, Encoding.UTF8);
        using var template = new TOM.Database { CompatibilityLevel = 1606, Model = new TOM.Model() };
        context.UpdateModel(template.Model);
        var table = template.Model.Tables[query.Id].Clone();
        var names = model.Tables.Select(item => item.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var priorities = model.Tables.Where(item => item.CalculationGroup is not null)
            .Select(item => item.CalculationGroup.Precedence).ToHashSet();
        var priority = 0;
        while (priorities.Contains(priority)) priority++;
        table.CalculationGroup.Precedence = priority;
        // 只在解析固定 TMDL 后绑定输入, 用户标记不会作为 TMDL 结构参与解析.
        foreach (var item in table.CalculationGroup.CalculationItems)
        {
            item.Expression = Bind(item.Expression);
            if (item.FormatStringDefinition is { } format)
                format.Expression = Bind(format.Expression);
        }
        return table;

        string Bind(string expression) => ScaffoldTemplateQueries.BindCalculationExpression(BindUnitMarker(expression, unitMarker), names);
    }

    /// <summary>整表覆盖时原位复用同名数据列、分区、计算项. 预检已确认删除成员没有存活的外部引用.</summary>
    internal static void Merge(TOM.Table target, TOM.Table source, AuxiliaryLineage lineage)
    {
        var removed = target.Columns.Where(column => column is not TOM.RowNumberColumn &&
            (column is not TOM.DataColumn || !source.Columns.ContainsName(column.Name))).ToHashSet();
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
        foreach (var original in source.Columns.OfType<TOM.DataColumn>())
        {
            if (target.Columns.Find(original.Name) is TOM.DataColumn column)
            {
                column.DataType = original.DataType;
                column.SourceColumn = original.SourceColumn;
            }
            else
            {
                var added = (TOM.DataColumn)original.Clone();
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
