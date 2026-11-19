// FilePath    : pbi-utils\src\PbiUtils.Infrastructure\Calendar\CalendarTableReplacement.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 核对显式替换日期表的可写分区、键和现有列映射, 不从旧标记继承权限.

using PbiUtils.Application.Calendar;
using PbiUtils.Application.Models.Configuration;
using PbiUtils.Core;
using TOM = Microsoft.AnalysisServices.Tabular;

namespace PbiUtils.Infrastructure.Calendar;

/// <summary>首次替换保留已核实的列与引用, 是否允许写入由调用方的精确请求决定.</summary>
internal sealed record CalendarTableReplacement(string DateColumn, IReadOnlyList<ModelConfigurationCalendarColumn> Columns,
    ModelConfigurationCalendarFunction? Binding)
{
    /// <summary>根据实际日期键、导入分区及相容列推导可替换范围; 普通表和无法保留的结构返回 null.</summary>
    internal static CalendarTableReplacement? Read(TOM.Table table)
    {
        if (table.RefreshPolicy is not null || !CalendarProgramPlanner.HasSingleImportPartition(table)
            || table.Columns.Any(column => column is not (TOM.DataColumn or TOM.CalculatedColumn or TOM.RowNumberColumn))) return null;

        var imported = table.Columns.OfType<TOM.DataColumn>().ToArray();
        var dateColumns = imported.Where(column => column.DataType == TOM.DataType.DateTime).ToArray();
        var keys = table.Columns.Where(column => column is not TOM.RowNumberColumn && column.IsKey).ToArray();
        var namedDates = dateColumns.Where(column => CalendarField(column)?.Id == "Dates").ToArray();
        var dateColumn = keys.Length switch
        {
            1 when keys[0] is TOM.DataColumn key && key.DataType == TOM.DataType.DateTime => key,
            0 when namedDates.Length == 1 => namedDates[0],
            0 when table.DataCategory == "Time" && dateColumns.Length == 1 => dateColumns[0],
            _ => null
        };
        if (dateColumn is null) return null;

        var binding = ScaffoldCalendarWriter.ReadReplacementBinding(table);
        IReadOnlyList<ModelConfigurationCalendarColumn>? known = null;
        if (binding is not null)
        {
            // 仅在独立核实的函数存在时尝试读取原列别名; 无效文档不能赋予列语义或写入权.
            try { known = ScaffoldCalendarWriter.CaptureOutput(table, new HashSet<string>(StringComparer.Ordinal)).Columns; }
            catch (AppException) { }
        }

        var mapping = new List<ModelConfigurationCalendarColumn>(imported.Length);
        var sourceNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var column in imported)
        {
            var field = column == dateColumn ? "Dates" : known?.SingleOrDefault(value => value.Name == column.Name)?.Field ?? CalendarField(column)?.Id;
            if (field is null or ScaffoldCalendarWriter.RetiredHoliday || string.IsNullOrWhiteSpace(column.SourceColumn)
                || !sourceNames.Add(column.SourceColumn)) return null;
            mapping.Add(new(column.Name, column.SourceColumn, field, false));
        }
        return new(dateColumn.Name, mapping, binding);
    }

    /// <summary>按实际源列和显示列的标准字段语义与类型匹配; 同时命中不同语义时拒绝猜测.</summary>
    private static ScaffoldCalendarField? CalendarField(TOM.DataColumn column)
    {
        var source = Semantic(column.SourceColumn);
        var name = Semantic(column.Name);
        var fields = ScaffoldCalendarFields.All.Where(field => field.DataType == column.DataType.ToString()
            && (field.Id.Equals(source, StringComparison.OrdinalIgnoreCase) || field.Id.Equals(name, StringComparison.OrdinalIgnoreCase))).ToArray();
        return fields.Length == 1 ? fields[0] : null;
    }

    /// <summary>日期键常见别名与原字段编号均归一到固定生成字段, 保留实际名称和类型.</summary>
    private static string Semantic(string name)
    {
        if (name.Length > 4 && name[0] == 'C' && char.IsAsciiDigit(name[1]) && char.IsAsciiDigit(name[2]) && name[3] == '_')
            name = name[4..];
        return name switch
        {
            "日期" => "Dates",
            "天" => "Day",
            "月份" => "MonthM",
            "年月" => "YearMonthM",
            "年" => "FY00",
            _ when name.Equals("Date", StringComparison.OrdinalIgnoreCase) => "Dates",
            _ => name
        };
    }

    /// <summary>替换确认仅适用于本次明确的已有日期表目标.</summary>
    internal static AppException ApprovalRequired() => new("CONFIGURATION_CALENDAR_REPLACEMENT_REQUIRED", "替换已有日期表需要确认本次操作", 3);
}
