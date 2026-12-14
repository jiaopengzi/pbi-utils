// FilePath    : pbi-utils\src\PbiUtils.Infrastructure\Scaffolding\Templates\AuxiliarySettingsReader.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 从当前模型的辅助对象读取查询分组、计算组标记与日期列.

using PbiUtils.Application.Calendar.TimeIntelligence;
using PbiUtils.Application.Code.Dax;
using PbiUtils.Application.Models;
using PbiUtils.Application.Scaffolding;
using PbiUtils.Core;
using TOM = Microsoft.AnalysisServices.Tabular;

namespace PbiUtils.Infrastructure.Scaffolding.Templates;

/// <summary>仅投影固定目录的可识别配置, 不用同名对象推断模板归属或写入权限.</summary>
internal static class AuxiliarySettingsReader
{
    /// <summary>从单一 M 分区、命名查询和模板计算项读取当前值. 保留显式空分组.</summary>
    /// <param name="model">当前权威只读快照所属的模型.</param>
    /// <param name="eligible">同一模型中核验通过的数值度量集合.</param>
    /// <returns>无可识别的设置时返回 null, 同名对象仍由 ExistingAuxiliaryIds 展示.</returns>
    internal static AuxiliarySettings? Read(TOM.Model model, IEnumerable<TOM.Measure> eligible)
    {
        var groups = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var query in ScaffoldTemplateQueries.All)
        {
            if (query.Kind == "table" && model.Tables.Find(query.Id) is { Partitions.Count: 1 } table
                && table.Partitions[0].Source is TOM.MPartitionSource)
                groups[query.Id] = table.Partitions[0].QueryGroup?.Folder ?? "";
            if (query.Kind == "query" && model.Expressions.Find(query.Id) is { Kind: TOM.ExpressionKind.M } expression)
                groups[query.Id] = expression.QueryGroup?.Folder ?? "";
        }

        var unit = model.Tables.Find("Unit")?.CalculationGroup?.CalculationItems.Find("万")?.FormatStringDefinition?.Expression;
        var unitMarker = DaxFormatter.MeasureNamePatterns(unit) is [var marker, ".%"] ? marker : null;
        var current = model.Tables.Find(DwmqhyCalculationGroup.Id)?.CalculationGroup?.CalculationItems.Find("AC")?.Expression;
        DwmqhyMarkers? markers = null;
        DwmqhyDate? date = null;
        if (current is not null && DaxFormatter.MeasureNamePatterns(current) is [var period, var start, var end])
        {
            var candidate = new DwmqhyMarkers(period, start, end);
            try
            {
                ScaffoldTemplateQueries.ValidateSelection([DwmqhyCalculationGroup.Id], null, null, candidate);
                markers = candidate;
            }
            catch (AppException) { /* 手写计算项可能不符合模板约束, 仍展示同名对象和其他可识别设置. */ }
            if (DaxFormatter.TryReadMeasureReferences(current, out var references)
                && references.Distinct().ToArray() is [{ Table: { } name, Name: var field }]
                && model.Tables.Find(name)?.Columns.Find(field) is { DataType: TOM.DataType.DateTime } column)
                date = new(column.Table.Name, column.Name);
        }
        return groups.Count == 0 && unitMarker is null && markers is null && date is null
            ? null : new(groups, unitMarker, markers, date)
            {
                MarkerDifferences = CalculationMarkerDifferences.Read(eligible.Select(item => item.Name), unitMarker, markers?.Period)
            };
    }
}
