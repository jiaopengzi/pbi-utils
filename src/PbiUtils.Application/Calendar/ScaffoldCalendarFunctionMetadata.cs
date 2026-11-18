// FilePath    : pbi-utils\src\PbiUtils.Application\Calendar\ScaffoldCalendarFunctionMetadata.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 为自包含日期函数生成 Power Query 调用页实际展示的双语函数文档元数据.

using System.Text;

namespace PbiUtils.Application.Calendar;

/// <summary>元数据只描述当前四参数契约, 字段选择和输出别名仍由共享编译器固定.</summary>
/// <remarks>
/// Power BI Desktop 的 Power Query 调用页只展示 <c>Documentation.Name</c>, 纯文本 <c>Documentation.Description</c>,
/// 以及数值参数的标题和允许值下拉. 下拉不显示参数说明与示例值, 列表参数只显示原名且无法输入,
/// 长说明与原生示例仅旧版编辑器读取, 作者字段不展示. 因此参数约束、调用示例和作者只写入 Description 一处,
/// 不再输出这些重复或不可见的文档字段.
/// </remarks>
internal static class ScaffoldCalendarFunctionMetadata
{
    /// <summary>为指定函数追加类型化参数和调用页可见的完整说明; 固定示例在公历与农历范围内均有效.</summary>
    /// <param name="code">接收 M 查询片段的输出.</param>
    /// <param name="functionName">已校验的查询名称, 按 M 文本编码.</param>
    /// <param name="lunar">实际输出映射是否需要农历范围.</param>
    /// <param name="english">是否输出英文说明, 不改变业务值和参数名称.</param>
    internal static void Append(StringBuilder code, string functionName, bool lunar, bool english)
    {
        var range = lunar ? "{2000 .. 2099}" : "{1900 .. 2100}";
        var yearDescription = english
            ? (lunar ? "Whole years from 2000 through 2099 (Gregorian dates with lunar fields). The start year must not exceed the end year."
                : "Whole years from 1900 through 2100. The start year must not exceed the end year.")
            : (lunar ? "含农历字段时支持公历整数年份 2000 至 2099, 开始年份不能晚于结束年份."
                : "整数年份 1900 至 2100, 开始年份不能晚于结束年份.");
        const string workdaySample = "{0, 1, 2, 3, 4}";
        const string overrideRecord = "[Date = date, Status = text, Description = text]";
        const string overrideSample = """{[Date = #date(2026, 1, 1), Status = "假期", Description = "元旦"]}""";
        const string attribution = "焦棚子 · www.jiaopengzi.com";
        var workdayCaption = english ? "Weekly workdays" : "每周工作日";
        var overrideCaption = english ? "Custom overrides" : "自定义覆盖";
        var workdayDescription = english
            ? "Use unique integers from Monday 0 through Sunday 6. {} means no weekly workdays."
            : "填写不重复的星期序号，周一为 0、周日为 6。{} 表示没有固定工作日。";
        var overrideSummary = english
            ? "Per-date rules take priority over Workdays. {} means no overrides."
            : "按日期覆盖 Workdays 的规则。{} 表示不覆盖。";
        var recordLabel = english ? "Record" : "记录格式";
        var statusLabel = english ? "Supported statuses" : "可用状态";
        var limitLabel = english ? "Limits" : "限制";
        var statuses = string.Join(", ", WorkdayImport.Statuses);
        var overrideLimits = english
            ? "Up to 10,000 unique dates in the selected years. A description may be empty or up to 200 characters."
            : "所选年份内最多记录 10,000 个不同日期。描述可留空，最多 200 个字符。";
        var reference = functionName == ScaffoldCalendarM.FunctionName ? functionName : "#" + Text(functionName);
        var basicCall = $"{reference}(2024, 2024, {workdaySample}, {{}})";
        var overrideCall = $"{reference}(2024, 2024, {workdaySample},\n    {overrideSample}\n)";
        var basicExample = english ? "Generate the 366 dates in 2024 with Monday through Friday as workdays."
            : "生成 2024 年的 366 个日期, 周一至周五为工作日.";
        // 覆盖值只写入 Status 与 Description 列, 在可见示例中直接说明.
        var overrideExample = english ? "Set January 1 to 假期 with a custom description; the selected Status and Description columns show this override."
            : "将 1 月 1 日设为假期并指定描述, 已选的 Status 与 Description 列显示该覆盖.";
        var summary = english ? "Generates the selected calendar columns with fixed output names, using no external data source."
            : "生成所选日期表字段，输出名称固定，不读取外部数据源。";
        var parameterHeading = english ? "Parameters" : "参数";
        var exampleHeading = english ? "M call examples" : "M 调用示例";
        var usage = english ? "Pass the list arguments in an M call from another query." : "在另一条查询中用 M 调用传入两个列表。";
        var authorLabel = english ? "Author" : "作者";
        var years = (english ? "Includes both years. " : "含首尾年份。") + yearDescription;
        var description = string.Join('\n', summary, "", parameterHeading,
            "• StartYear / EndYear: " + years,
            $"• Workdays ({workdayCaption}): {workdayDescription}",
            $"• Overrides ({overrideCaption}): {overrideSummary}",
            $"  {recordLabel}: {overrideRecord}",
            $"  {statusLabel}: {statuses}",
            $"  {limitLabel}: {overrideLimits}",
            "", exampleHeading, usage,
            "1. " + basicExample, "    " + basicCall, "2. " + overrideExample,
            "    " + overrideCall.Replace("\n", "\n    ", StringComparison.Ordinal), "", authorLabel + ": " + attribution);
        var startCaption = english ? "Start year (inclusive)" : "开始年份(包含)";
        var endCaption = english ? "End year (inclusive)" : "结束年份(包含)";

        // 列表参数只声明真实类型; 调用页不展示其元数据, 标题、约束与示例统一由 Description 说明.
        code.AppendLine($"""
                FunctionType = type function (
                    StartYear as (type number meta [Documentation.FieldCaption = {Text(startCaption)}, Documentation.AllowedValues = {range}]),
                    EndYear as (type number meta [Documentation.FieldCaption = {Text(endCaption)}, Documentation.AllowedValues = {range}]),
                    Workdays as list,
                    Overrides as list
                ) as table meta [
                    Documentation.Name = {Text(functionName)},
                    Documentation.Description = {Text(description)}
                ]
            """);
    }

    /// <summary>将多行说明和查询名称编码为 M 文本, 保留真实引号、井号与换行.</summary>
    /// <param name="value">待编码的文档文本或查询名称.</param>
    /// <returns>可作为 M 词元写入的带引号文本.</returns>
    private static string Text(string value) => "\"" + value.Replace("#", "#(#)", StringComparison.Ordinal)
        .Replace("\"", "\"\"", StringComparison.Ordinal).Replace("\n", "#(lf)", StringComparison.Ordinal) + "\"";
}
