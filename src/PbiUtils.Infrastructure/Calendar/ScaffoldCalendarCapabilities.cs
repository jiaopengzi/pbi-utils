// FilePath    : pbi-utils\src\PbiUtils.Infrastructure\Calendar\ScaffoldCalendarCapabilities.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 从完整模型定义区分已管理日期表与可显式替换的兼容日期表.

using System.Text.Json;
using PbiUtils.Application.Scaffolding;
using PbiUtils.Core;
using TOM = Microsoft.AnalysisServices.Tabular;

using PbiUtils.Infrastructure.Models.Configuration;

using PbiUtils.Application.Calendar;
using PbiUtils.Application.Models.Configuration;

namespace PbiUtils.Infrastructure.Calendar;

/// <summary>能力供展示和冻结映射, 写入前仍独立核实当前模型、分区、列及权限.</summary>
public static class ScaffoldCalendarCapabilities
{
    /// <summary>由完整 TOM 定义返回生成表、可替换日期表或结构不受支持的展示能力.</summary>
    public static ScaffoldCalendarCapability? Describe(TOM.Table table, bool freshBuiltin = false, bool allowReplacement = true)
    {
        var annotation = table.Annotations.Find("PbiUtils.Configuration.Calendar.v1");
        if (!freshBuiltin && annotation is null && !table.Columns.Any(column => column.DataType == TOM.DataType.DateTime)) return null;
        var columns = table.Columns.OfType<TOM.DataColumn>().ToArray();
        var mapping = columns.Select(column => new ScaffoldCalendarColumn(column.Name, Semantic(column.Name))).ToArray();
        var verified = freshBuiltin || annotation is not null && ModelConfigurationOwnership.IsOwned(table, table.Annotations) && KnownVersion(annotation.Value);
        if (verified && !freshBuiltin)
        {
            try
            {
                _ = ScaffoldCalendarWriter.ReadOptions(table);
                var sourceMapping = ScaffoldCalendarWriter.ReadMapping(table);
                mapping = [.. columns.Select(column => new ScaffoldCalendarColumn(column.Name,
                    sourceMapping.Single(value => value.Name == column.SourceColumn).Field))];
            }
            catch (AppException) { verified = false; }
        }
        var known = mapping.All(column => ScaffoldCalendarFields.All.Any(field => field.Id == column.Field)
            || !freshBuiltin && column.Field == ScaffoldCalendarWriter.RetiredHoliday);
        if (!verified || !known)
        {
            if (allowReplacement && CalendarTableReplacement.Read(table) is { } replacement)
                return new(table.Name, "replace", [], replacement.Columns.Select(column => new ScaffoldCalendarColumn(column.Name, column.Field)).ToArray(),
                    replacement.Columns.Select(column => column.Field).Distinct(StringComparer.Ordinal)
                        .Select(field => new ScaffoldCalendarLockedField(field, "existingReference")).ToArray(), replacement.DateColumn,
                    OutputColumns: replacement.Columns);
            return new(table.Name, "existing", [], [], [], Warning: "已有表的日期键、列或分区无法在替换时保留");
        }
        var publicMapping = mapping.Where(column => column.Field != ScaffoldCalendarWriter.RetiredHoliday).ToArray();
        var required = freshBuiltin ? new HashSet<string>(StringComparer.Ordinal) { "Dates" } : CalendarColumnProtection.RequiredFields(table);
        var fields = publicMapping.Select(column => column.Field).Distinct(StringComparer.Ordinal).ToList();
        string? warning = null;
        if (mapping.Length != publicMapping.Length)
        {
            if (required.Contains(ScaffoldCalendarWriter.RetiredHoliday)) warning = ScaffoldCalendarWriter.RetiredHolidayInUse;
            else
            {
                warning = "应用日期配置将移除旧 Holiday 字段, 请先核对报表视觉对象中的引用";
                if (!fields.Contains("Description", StringComparer.Ordinal)) fields.Add("Description");
            }
        }
        var key = columns.FirstOrDefault(column => column.IsKey && mapping.Any(value => value.Name == column.Name && value.Field == "Dates"))?.Name
            ?? mapping.FirstOrDefault(column => column.Field == "Dates")?.Name;
        return new(table.Name, freshBuiltin ? "new" : "existing", freshBuiltin ? [.. required] : [.. fields], publicMapping,
            required.Where(field => field != ScaffoldCalendarWriter.RetiredHoliday).Order(StringComparer.Ordinal)
                .Select(field => new ScaffoldCalendarLockedField(field, freshBuiltin ? "templateReference" : "existingReference")).ToArray(), key, warning, OutputColumns: columns.Select((column, index) =>
                new ModelConfigurationCalendarColumn(column.Name, column.SourceColumn, mapping[index].Field, false)).ToArray(),
            FunctionName: freshBuiltin ? null : ScaffoldCalendarWriter.FunctionBinding(table)?.FunctionName, RequiredOutputFields: required);
    }

    /// <summary>只接受固定目录的精确语义, 历史错误编号不参与判断.</summary>
    public static string Semantic(string name)
    {
        if (name.StartsWith('C') && name.IndexOf('_') is var index && index > 0) name = name[(index + 1)..];
        return name switch { "日期" => "Dates", "天" => "Day", "月份" => "MonthM", "年月" => "YearMonthM", "年" => "FY00", _ => name };
    }

    /// <summary>未知或损坏选项不能赋予编辑能力.</summary>
    private static bool KnownVersion(string value)
    {
        try
        {
            using var document = JsonDocument.Parse(value, new JsonDocumentOptions { MaxDepth = 16 });
            var root = document.RootElement;
            return (root.TryGetProperty("SchemaVersion", out var version) || root.TryGetProperty("schemaVersion", out version))
                && version.TryGetInt32(out var number) && number == 3;
        }
        catch (JsonException) { return false; }
    }
}
