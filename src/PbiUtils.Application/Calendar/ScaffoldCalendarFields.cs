// FilePath    : pbi-utils\src\PbiUtils.Application\Calendar\ScaffoldCalendarFields.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 日期字段语义、当前输出顺序与快捷选集.

using System.Globalization;
using PbiUtils.Core;

namespace PbiUtils.Application.Calendar;

/// <summary>稳定日期字段定义, 排序辅助列只在同时输出时绑定.</summary>
public sealed record ScaffoldCalendarField(string Id, int Number, string DataType, string Group, string Description, string? SortBy, bool RequiresLunar);

/// <summary>日期字段目录不依赖界面语言或调用者可变集合.</summary>
public static class ScaffoldCalendarFields
{
    // 保留内部数据定义顺序和旧目录位次; 对外编号从当前输出顺序派生.
    private static readonly string[] Ids =
    [
        "Dates", "Day", "WeekDay", "WeekCNS1", "WeekCNS3", "WeekENS1", "WeekENS3", "WeekEN", "WeekIndex", "WeekNumber", "Week", "YearWeek",
        "Month", "MonthM", "MonthCN", "MonthENS3", "MonthEN", "YearMonthM", "YearMonthUS", "YearMonth", "Quarter", "QuarterQ", "YearQuarterQ", "YearQuarter",
        "HalfOfYearCN", "HalfOfYearEN", "YearHalf", "Year", "FY00", "FY", "StartOfWeek", "StartOfMonth", "StartOfQuarter", "StartOfHalfYear", "StartOfYear",
        "EndOfWeek", "EndOfMonth", "EndOfQuarter", "EndOfHalfYear", "EndOfYear", "DayOfWeek", "DayOfMonth", "DayOfQuarter", "DayOfHalfYear", "DayOfYear",
        "DaysOfWeek", "DaysOfMonth", "DaysOfQuarter", "DaysOfHalfYear", "DaysOfYear", "ProgressOfWeek", "ProgressOfMonth", "ProgressOfQuarter", "ProgressOfHalfYear", "ProgressOfYear",
        "Description", "Animal", "LunarDateCN", "LunarMonthCN", "LunarDate", "LunarMonth", "LunarYear", "Status",
        "YearWeekShort", "YearMonthMShort", "YearMonthShort", "YearQuarterQShort", "YearQuarterShort", "YearHalfShort", "YearShort", "LunarYearShort"
    ];
    private static readonly string[] Descriptions =
    [
        "公历日期", "月内日号", "星期序号（周一为0）", "中文星期简写", "中文星期", "英文星期首字母", "英文星期缩写", "英文星期", "自1900年起周序号", "年内周数", "周数标签", "年周标签",
        "月份序号", "月份标签", "中文月份", "英文月份缩写", "英文月份", "年月标签", "英文年月", "年月排序键", "季度序号", "季度标签", "年季度标签", "年季度排序键",
        "中文半年", "半年标签", "年半年标签", "公历年份", "两位年标签", "财年标识", "周首日", "月首日", "季首日", "半年首日", "年首日",
        "周末日", "月末日", "季末日", "半年末日", "年末日", "周内第几天", "月内第几天", "季内第几天", "半年内第几天", "年内第几天",
        "每周天数", "本月天数", "本季天数", "本半年天数", "本年天数", "本周进度", "本月进度", "本季进度", "本半年进度", "本年进度",
        "逐日自定义描述", "生肖", "中文农历日", "中文农历月（含闰月）", "农历日号", "农历月份", "农历年份", "日期状态",
        "两位年周标签", "两位年月标签", "两位年月排序键", "两位年季度标签", "两位年季度排序键", "两位年半年标签", "两位公历年", "两位农历年"
    ];

    private static readonly Dictionary<string, string> FullYearFields = new(StringComparer.Ordinal)
    {
        ["YearWeekShort"] = "YearWeek",
        ["YearMonthMShort"] = "YearMonthM",
        ["YearMonthShort"] = "YearMonth",
        ["YearQuarterQShort"] = "YearQuarterQ",
        ["YearQuarterShort"] = "YearQuarter",
        ["YearHalfShort"] = "YearHalf",
        ["YearShort"] = "Year",
        ["LunarYearShort"] = "LunarYear"
    };
    private static readonly string[] Groups = ["dayWeek", "monthYear", "boundaries", "counts", "progress", "workday", "lunar"];

    /// <summary>目录按输出顺序排列并从 1 连续编号, 缩写紧邻对应完整字段.</summary>
    public static IReadOnlyList<ScaffoldCalendarField> All { get; } = Array.AsReadOnly(Ids
        .Select((id, index) => (Id: id, Index: index, Group: Group(index + 1)))
        .OrderBy(definition => Array.IndexOf(Groups, definition.Group))
        .ThenBy(definition => LayoutOrder(definition.Id, definition.Index))
        .Select((definition, outputIndex) =>
        {
            var definitionNumber = definition.Index + 1;
            return new ScaffoldCalendarField(definition.Id, outputIndex + 1, Type(definitionNumber), definition.Group,
                Descriptions[definition.Index], Sort(definition.Id), definition.Group == "lunar");
        }).ToArray());
    /// <summary>新方案推荐的15个语义字段.</summary>
    public static IReadOnlyList<string> Recommended { get; } = Array.AsReadOnly(["Dates", "Day", "WeekDay", "WeekCNS3", "WeekNumber", "YearWeek", "Month", "MonthCN", "YearMonthM", "YearMonth", "Quarter", "YearQuarterQ", "YearQuarter", "Year", "Status"]);
    /// <summary>参考简单日期表五种语义.</summary>
    public static IReadOnlyList<string> Simple { get; } = Array.AsReadOnly(["Dates", "Day", "MonthM", "YearMonthM", "FY00"]);

    /// <summary>按精确稳定ID查找, 不从编号或翻译猜测.</summary>
    public static ScaffoldCalendarField Get(string id) => All.FirstOrDefault(field => field.Id == id)
        ?? throw new AppException("INVALID_CALENDAR_FIELDS", "日期字段标识无效");

    /// <summary>返回已知字段的输出排序键, 同一语义的多别名保留输入相对位置.</summary>
    /// <param name="id">目录中的稳定字段标识.</param>
    /// <returns>用于比较的输出排序键.</returns>
    /// <exception cref="AppException">字段标识未知.</exception>
    public static int OutputOrder(string id) => Get(id).Number;

    /// <summary>按当前完整目录位次生成列名, 已有列由宿主核验实际映射.</summary>
    public static string ColumnName(string field, bool numbered)
    {
        var item = Get(field);
        return numbered ? NumberedName(item.Id, item.Number) : item.Id;
    }

    /// <summary>返回旧目录的标准编号列名, 供宿主识别已核验的原有生成列.</summary>
    public static string PreviousColumnName(string field) => NumberedName(field, PreviousNumber(field));

    /// <summary>返回旧目录编号, 仅用于核验原有生成记录; 未知字段抛出 AppException.</summary>
    public static int PreviousNumber(string field) => DefinitionIndex(field) + 1;

    /// <summary>匹配缩写字段到完整年份语义, 非缩写字段返回 null.</summary>
    internal static string? FullYearField(string field) => FullYearFields.GetValueOrDefault(field);

    /// <summary>按语义定位内部数据定义, 不受当前目录位次变化影响.</summary>
    internal static int DefinitionIndex(string field)
    {
        var index = Array.IndexOf(Ids, field);
        return index >= 0 ? index : throw new AppException("INVALID_CALENDAR_FIELDS", "日期字段标识无效");
    }

    /// <summary>simple/full 提供默认字段选集, 全部输出统一按当前编号偏好命名且要求日期键.</summary>
    public static IReadOnlyList<ScaffoldCalendarColumn> Resolve(ScaffoldCalendarOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.Kind is not ("simple" or "full")) throw new AppException("INVALID_CALENDAR_KIND", "日期表类型必须为 simple 或 full");
        var fields = options.Fields ?? (options.Kind == "simple" ? [.. Simple] : Ids);
        if (fields.Length == 0 || !fields.Contains("Dates", StringComparer.Ordinal) || fields.Distinct(StringComparer.Ordinal).Count() != fields.Length)
            throw new AppException("INVALID_CALENDAR_FIELDS", "日期字段必须包含Dates且不得重复");
        foreach (var field in fields) _ = Get(field);
        return Array.AsReadOnly(All.Where(field => fields.Contains(field.Id, StringComparer.Ordinal))
            .Select(field => new ScaffoldCalendarColumn(ColumnName(field.Id, options.NumberedColumns == true), field.Id)).ToArray());
    }

    /// <summary>按内部定义顺序排列主字段, 缩写紧跟配对字段, 描述紧跟日期状态.</summary>
    private static int LayoutOrder(string field, int definitionIndex)
    {
        var preceding = field == "Description" ? "Status" : FullYearField(field);
        return preceding is null ? definitionIndex * 2 : DefinitionIndex(preceding) * 2 + 1;
    }

    /// <summary>使用区域无关的前缀为指定字段编码旧或当前位次.</summary>
    private static string NumberedName(string field, int number) => "C" + number.ToString("00", CultureInfo.InvariantCulture) + "_" + field;

    private static string Type(int index) => index switch
    {
        1 or >= 31 and <= 40 => "DateTime",
        2 or 3 or 9 or 10 or 13 or 20 or 21 or 24 or 28 or >= 41 and <= 50 or >= 60 and <= 62 or 66 or 68 or 70 or 71 => "Int64",
        >= 51 and <= 55 => "Double",
        _ => "String"
    };
    private static string Group(int index) => index switch
    {
        <= 12 or 64 => "dayWeek",
        <= 30 => "monthYear",
        <= 40 => "boundaries",
        <= 50 => "counts",
        <= 55 => "progress",
        >= 57 and <= 62 => "lunar",
        >= 65 and <= 70 => "monthYear",
        71 => "lunar",
        _ => "workday"
    };
    private static string? Sort(string id) => id switch
    {
        "WeekCNS1" or "WeekCNS3" or "WeekENS3" or "WeekEN" => "WeekDay",
        "Week" => "WeekNumber",
        "MonthM" or "MonthCN" or "MonthENS3" or "MonthEN" => "Month",
        "YearMonthM" or "YearMonthUS" => "YearMonth",
        "YearMonthMShort" => "YearMonthShort",
        "QuarterQ" => "Quarter",
        "YearQuarterQ" => "YearQuarter",
        "YearQuarterQShort" => "YearQuarterShort",
        "LunarDateCN" => "LunarDate",
        _ => null
    };
}
