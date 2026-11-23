// FilePath    : pbi-utils\src\PbiUtils.Infrastructure\Calendar\CalendarTableReplacement.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 核对日期表覆盖目标和受影响的关系, 只从本次字段配置确定非键列.

using PbiUtils.Application.Calendar;
using PbiUtils.Application.Models.Configuration;
using PbiUtils.Core;
using TOM = Microsoft.AnalysisServices.Tabular;

namespace PbiUtils.Infrastructure.Calendar;

/// <summary>首次覆盖仅绑定日期键和已验证函数, 其他输出由本次字段配置决定.</summary>
internal sealed record CalendarTableReplacement(ModelConfigurationCalendarColumn Key, ModelConfigurationCalendarFunction? Binding)
{
    /// <summary>从单一 M 导入分区识别 dates 键; 已生成函数也接受其标准编号键. 不读取旧业务列的语义.</summary>
    internal static CalendarTableReplacement? Read(TOM.Table table)
    {
        if (table.RefreshPolicy is not null || !CalendarProgramPlanner.HasSingleImportPartition(table)) return null;
        var binding = ScaffoldCalendarWriter.ReadReplacementBinding(table);
        var key = table.Columns.Find("Dates") as TOM.DataColumn;
        if (key is null && binding is not null)
            key = table.Columns.Find(ScaffoldCalendarFields.ColumnName("Dates", true)) as TOM.DataColumn;
        if (key?.DataType != TOM.DataType.DateTime) return null;
        return new(new(key.Name, key.Name, "Dates", false), binding);
    }

    /// <summary>替换确认仅适用于本次明确的已有日期表目标.</summary>
    internal static AppException ApprovalRequired() => new("CONFIGURATION_CALENDAR_REPLACEMENT_REQUIRED", "替换已有日期表需要确认本次操作", 3);
}
