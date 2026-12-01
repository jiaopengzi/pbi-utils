// FilePath    : pbi-utils\src\PbiUtils.Infrastructure\Calendar\ScaffoldCalendarCapabilities.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 从完整模型定义区分已管理日期表与可显式替换的兼容日期表.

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
        var annotation = table.Annotations.Find(ScaffoldCalendarWriter.OptionsAnnotation);
        if (!freshBuiltin && annotation is null && !table.Columns.Any(column => column.DataType == TOM.DataType.DateTime)) return null;
        var columns = table.Columns.OfType<TOM.DataColumn>().ToArray();
        ScaffoldCalendarColumn[] mapping = freshBuiltin
            ? [.. columns.Select(column => new ScaffoldCalendarColumn(column.Name, Semantic(column.Name)))] : [];
        var verified = freshBuiltin || annotation is not null && ModelConfigurationOwnership.IsOwned(table, table.Annotations);
        ScaffoldCalendarOptions? options = null;
        string? functionName = null;
        if (verified && !freshBuiltin)
        {
            try
            {
                var (storedOptions, columnFields, boundFunction) = ScaffoldCalendarWriter.ReadConfiguration(table);
                options = storedOptions;
                functionName = boundFunction;
                mapping = [.. columns.Select(column => new ScaffoldCalendarColumn(column.Name, columnFields[column.Name]))];
            }
            catch (AppException) { verified = false; }
        }
        var known = mapping.All(column => ScaffoldCalendarFields.All.Any(field => field.Id == column.Field)
            || !freshBuiltin && column.Field == CalendarColumnPlanner.RetiredHoliday);
        if (!verified || !known)
        {
            if (allowReplacement && CalendarTableReplacement.Read(table) is { } replacement)
                return new(table.Name, "replace", [], [new(replacement.Key.Name, "Dates")],
                    [new("Dates", "existingReference")], replacement.Key.Name, OutputColumns: [replacement.Key]);
            return new(table.Name, "existing", [], [], [], Warning: "覆盖需要日期类型的 dates 列和单一 M 导入分区");
        }
        var publicMapping = mapping.Where(column => column.Field != CalendarColumnPlanner.RetiredHoliday).ToArray();
        var required = freshBuiltin ? new HashSet<string>(StringComparer.Ordinal) { "Dates" } : CalendarColumnProtection.RequiredFields(table);
        var fields = publicMapping.Select(column => column.Field).Distinct(StringComparer.Ordinal).ToList();
        string? warning = null;
        if (mapping.Length != publicMapping.Length)
        {
            if (required.Contains(CalendarColumnPlanner.RetiredHoliday)) warning = CalendarColumnPlanner.RetiredHolidayInUse;
            else
            {
                warning = "应用日期配置将移除旧 Holiday 字段, 请先核对报表视觉对象中的引用";
                if (!fields.Contains("Description", StringComparer.Ordinal)) fields.Add("Description");
            }
        }
        var key = columns.FirstOrDefault(column => column.IsKey && mapping.Any(value => value.Name == column.Name && value.Field == "Dates"))?.Name
            ?? mapping.FirstOrDefault(column => column.Field == "Dates")?.Name;
        if (options is not null)
            options = options with
            {
                Fields = [.. publicMapping.Select(column => column.Field).Distinct(StringComparer.Ordinal).OrderBy(ScaffoldCalendarFields.OutputOrder)],
                NumberedColumns = options.NumberedColumns ?? UsesNumberedColumns(publicMapping, key),
                Workdays = ScaffoldCalendar.ValidateWorkdays(options.Workdays),
                Overrides = options.Overrides ?? []
            };
        return new(table.Name, freshBuiltin ? "new" : "existing", freshBuiltin ? [.. required] : [.. fields], publicMapping,
            required.Where(field => field != CalendarColumnPlanner.RetiredHoliday).Order(StringComparer.Ordinal)
                .Select(field => new ScaffoldCalendarLockedField(field, freshBuiltin ? "templateReference" : "existingReference")).ToArray(), key, warning, OutputColumns: columns.Select((column, index) =>
                new ModelConfigurationCalendarColumn(column.Name, column.SourceColumn, mapping[index].Field, false)).ToArray(),
            FunctionName: functionName, RequiredOutputFields: required, Options: options);
    }

    /// <summary>只接受固定目录的精确语义, 历史错误编号不参与判断.</summary>
    public static string Semantic(string name)
    {
        if (name.StartsWith('C') && name.IndexOf('_') is var index && index > 0) name = name[(index + 1)..];
        return name switch { "日期" => "Dates", "天" => "Day", "月份" => "MonthM", "年月" => "YearMonthM", "年" => "FY00", _ => name };
    }

    /// <summary>旧配置未记录编号时优先使用实物日期键, 键为业务别名时检查其他实际标准列.</summary>
    /// <param name="columns">已核验且仍受支持的实际列名及其语义.</param>
    /// <param name="dateColumn">日期键名或 null.</param>
    /// <returns>日期键采用标准编号或业务别名表含实物标准编号时为 true.</returns>
    private static bool UsesNumberedColumns(IReadOnlyList<ScaffoldCalendarColumn> columns, string? dateColumn)
    {
        if (dateColumn == "Dates") return false;
        if (dateColumn == ScaffoldCalendarFields.ColumnName("Dates", true)) return true;
        return columns.Any(column => column.Name == ScaffoldCalendarFields.ColumnName(column.Field, true)
            || column.Name == ScaffoldCalendarFields.PreviousColumnName(column.Field));
    }
}
