// FilePath    : pbi-utils\src\PbiUtils.Application\Calendar\TimeIntelligence\DwmqhyCalculationGroup.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 从共享期间定义生成单表 DWMQHY 计算组与筛选列.

using System.Globalization;
using System.Text;
using PbiUtils.Application.Code.Dax;
using PbiUtils.Application.Models;
using PbiUtils.Core;

namespace PbiUtils.Application.Calendar.TimeIntelligence;

/// <summary>三种显式度量值名称中的字面匹配标记, 分别触发期间结果和起止日期标签.</summary>
public sealed record DwmqhyMarkers(string Period, string StartDate, string EndDate);

/// <summary>计算组使用的模型日期表及列, 由写入端在权威模型中核实类型和实际名称.</summary>
public sealed record DwmqhyDate(string Table, string Column);

/// <summary>在单张计算组表中提供 51 项期间及其筛选分类.</summary>
public static class DwmqhyCalculationGroup
{
    public const string Id = "DWMQHY";
    public const int DefaultPrecedence = 60;
    public const string DefaultDateTable = "Calendar";
    public const string DefaultDateColumn = "Dates";

    private const string MeasureExpression = "SELECTEDMEASURE ()";
    private const string PeriodMarkerToken = "{{PERIOD_MARKER}}";
    private const string StartDateMarkerToken = "{{START_DATE_MARKER}}";
    private const string EndDateMarkerToken = "{{END_DATE_MARKER}}";
    private const string DateLabelExpression = """
        IF (
            HasPeriodMarker,
            {{MEASURE}},
            IF (
                HasStartDateMarker,
                FORMAT ( MIN ( {{DATE}} ), "开始日期:YYYY-MM-DD" ),
                FORMAT ( MAX ( {{DATE}} ), "结束日期:YYYY-MM-DD" )
            )
        )
        """;
    private const string OrdinalReference = "'DWMQHY'[Ordinal]";
    public static DwmqhyMarkers DefaultMarkers { get; } = new(".D", ".开始日期", ".结束日期");

    /// <summary>默认工具提示与计算项共享固定名称, 日期角色不随用户标记改名.</summary>
    public static IReadOnlyDictionary<string, string> Tooltips { get; } = new System.Collections.ObjectModel.ReadOnlyDictionary<string, string>(
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["工具提示.指标"] = "SELECTEDVALUE ( 'DWMQHY'[DWMQHY] )",
            ["工具提示.开始日期"] = DaxLiterals.Text("开始日期"),
            ["工具提示.结束日期"] = DaxLiterals.Text("结束日期"),
            ["工具提示.指标说明"] = "SELECTEDVALUE ( 'DWMQHY'[说明] )"
        });

    private static readonly string TooltipNames = "{ " + string.Join(", ", Tooltips.Keys.Select(DaxLiterals.Text)) + " }";

    /// <summary>绑定日期角色、优先级和名称标记, 生成可预览并可加载到候选模型的完整 TMDL.</summary>
    /// <param name="dateTable">预览默认或已经校验存在的目标日期表名称.</param>
    /// <param name="dateColumn">预览默认或已经校验类型的日期列名称.</param>
    /// <param name="tableNames">真实模型与同批待建的表名, 用于 DAX 变量避让.</param>
    /// <param name="precedence">调用方为当前模型分配的计算组优先级.</param>
    /// <param name="markers">显式匹配的原始字面文本, null 使用固定默认值.</param>
    /// <returns>完整的单表计算组定义, 不执行或修改模型.</returns>
    /// <exception cref="Core.AppException">模型名称违反共享约束, 或表达式无法无损格式化.</exception>
    public static string CreateTmdl(string dateTable = DefaultDateTable, string dateColumn = DefaultDateColumn, IReadOnlySet<string>? tableNames = null,
        int precedence = DefaultPrecedence, DwmqhyMarkers? markers = null)
    {
        ValidateMarkers(markers);
        markers ??= DefaultMarkers;
        var periodMarker = DaxLiterals.Text(markers.Period);
        var markerBindings = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [PeriodMarkerToken] = periodMarker,
            [StartDateMarkerToken] = DaxLiterals.Text(markers.StartDate),
            [EndDateMarkerToken] = DaxLiterals.Text(markers.EndDate)
        };
        var percentFormat = $"""
            IF (
                NOT ( SELECTEDMEASURENAME () IN {TooltipNames} )
                    && {DaxLiterals.MeasureMarkerSearch(markers.Period, "SELECTEDMEASURENAME ()")} > 0,
                "0.0%",
                SELECTEDMEASUREFORMATSTRING ()
            )
            """;
        var dateTableReference = CalendarTemplates.TableReference(dateTable);
        var dateReference = dateTableReference + CalendarTemplates.ColumnReference(dateColumn);
        IEnumerable<string> modelNames = tableNames is null ? [] : tableNames;
        var reserved = modelNames.Append(Id).Append(dateTable).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var tmdl = new StringBuilder();
        tmdl.Append(CultureInfo.InvariantCulture, $"table {Id}\n\tcalculationGroup\n\t\tprecedence: {precedence}\n");
        var definitions = ScaffoldPeriodDefinitions.All;
        foreach (var definition in definitions)
        {
            var itemId = definition.Template.Id;
            var kind = ComparisonType(itemId);
            var displayName = kind == 3 ? itemId[..^2] + "%" : itemId;
            var body = ItemBody(definition.Expression, kind is 0 or 1, markers);
            var bound = ScaffoldTimeIntelligence.BindExpression(body, dateTableReference, dateReference, MeasureExpression, reserved, markerBindings);
            tmdl.Append(CultureInfo.InvariantCulture, $"\n\t\tcalculationItem '{displayName}' =\n");
            AppendExpression(tmdl, bound, "\t\t\t\t");
            tmdl.Append(CultureInfo.InvariantCulture, $"\t\t\tordinal: {definition.Ordinal}\n");
            if (kind == 3)
            {
                tmdl.Append("\t\t\tformatStringDefinition =\n");
                AppendExpression(tmdl, percentFormat, "\t\t\t\t");
            }
        }

        tmdl.Append("""

            	column DWMQHY
            		dataType: string
            		sourceColumn: Name
            		summarizeBy: none
            		sortByColumn: Ordinal

            	column Ordinal
            		dataType: int64
            		sourceColumn: Ordinal
            		isHidden
            		summarizeBy: none

            """);
        var ordinals = definitions.Select(definition => definition.Ordinal);
        AppendCategory(tmdl, "比较类型", "比较类型排序", ["B", "P", "Δ", "%"], definitions.Select(definition => ComparisonType(definition.Template.Id)), reserved);
        AppendCategory(tmdl, "期间", "期间排序", ["D", "W", "M", "Q", "H", "Y"], definitions.Select(definition => PeriodType(definition.Template.Group)), reserved);
        AppendCategory(tmdl, "粒度", "粒度排序", ["DAY", "XTD"], definitions.Select(definition =>
            (ComparisonType(definition.Template.Id) == 3 ? definition.Template.Id[..^2] : definition.Template.Id).EndsWith("TD", StringComparison.Ordinal) ? 1 : 0), reserved);
        var descriptions = definitions.Select(definition => DaxLiterals.Text(definition.Template.Description.Replace(".%", "%", StringComparison.Ordinal)));
        AppendCalculatedColumn(tmdl, "说明", "string", Switch(OrdinalReference, ordinals.Zip(descriptions), reserved));
        tmdl.Append(CultureInfo.InvariantCulture, $"\n\tpartition {Id} = calculationGroup\n\t\tmode: import\n");
        return tmdl.ToString();
    }

    /// <summary>按 FIND 的区分大小写匹配检查三个单行标记, 避免某个角色被另一角色永久遮蔽.</summary>
    /// <param name="markers">null 使用固定默认值, 非空对象要求三个有效值.</param>
    /// <exception cref="AppException">任一标记无效, 或任意两个标记相同或互相包含.</exception>
    internal static void ValidateMarkers(DwmqhyMarkers? markers)
    {
        if (markers is null) return;
        if (!(DaxLiterals.IsValidSearchPattern(markers.Period)
            && DaxLiterals.IsValidSearchPattern(markers.StartDate) && DaxLiterals.IsValidSearchPattern(markers.EndDate)))
            throw new AppException("INVALID_SCAFFOLD_REQUEST", "DWMQHY 度量名称匹配标记不能为空、纯空白或包含控制字符和换行符");
        if (Overlaps(markers.Period, markers.StartDate) || Overlaps(markers.Period, markers.EndDate) || Overlaps(markers.StartDate, markers.EndDate))
            throw new AppException("INVALID_SCAFFOLD_REQUEST", "DWMQHY 的数值、开始日期和结束日期标记不能相同或互相包含, 匹配时区分大小写", 2);

        static bool Overlaps(string left, string right) =>
            left.Contains(right, StringComparison.Ordinal) || right.Contains(left, StringComparison.Ordinal);
    }

    /// <summary>仅检查可选日期绑定的两个模型对象名称, 实际列类型由写入端校验.</summary>
    /// <param name="date">用户明确绑定的两个名称, null 时由调用入口使用默认日期.</param>
    /// <exception cref="AppException">表名或列名为空、过长或包含控制字符.</exception>
    internal static void ValidateDate(DwmqhyDate? date)
    {
        if (date is null) return;
        ModelNames.Validate(date.Table);
        ModelNames.Validate(date.Column);
    }

    /// <summary>按配置的度量名称标记选择期间计算或日期标签, 两者复用同一个日期筛选.</summary>
    /// <param name="template">基础值、对比值、差值或比率的共享 DAX.</param>
    /// <param name="hasDateLabel">当前项具有确定的单点或期间范围, 可显示起止日期.</param>
    /// <param name="markers">根据标记形状选择匹配边界, 字面量留到占位符绑定时才写入.</param>
    /// <returns>包含标记判断及基础度量占位符的受信模板.</returns>
    private static string ItemBody(string template, bool hasDateLabel, DwmqhyMarkers markers)
    {
        // IF 允许同一计算项保留数值度量的类型, 仅在选择起止日期度量时返回文字.
        var expression = hasDateLabel ? template.Replace("{{MEASURE}}", DateLabelExpression, StringComparison.Ordinal) : template;
        var selection = hasDateLabel ? "HasPeriodMarker || HasStartDateMarker || HasEndDateMarker" : "HasPeriodMarker";
        var fallback = hasDateLabel ? MeasureExpression : "IF ( HasStartDateMarker || HasEndDateMarker, BLANK (), SELECTEDMEASURE () )";
        return $"""
            VAR MeasureName =
                IF (
                    SELECTEDMEASURENAME () IN {TooltipNames},
                    "",
                    SELECTEDMEASURENAME ()
                )
            VAR HasPeriodMarker = {DaxLiterals.MeasureMarkerSearch(markers.Period, "MeasureName", PeriodMarkerToken)} > 0
            VAR HasStartDateMarker =
                SELECTEDMEASURENAME () = "工具提示.开始日期"
                    || {DaxLiterals.MeasureMarkerSearch(markers.StartDate, "MeasureName", StartDateMarkerToken)} > 0
            VAR HasEndDateMarker =
                SELECTEDMEASURENAME () = "工具提示.结束日期"
                    || {DaxLiterals.MeasureMarkerSearch(markers.EndDate, "MeasureName", EndDateMarkerToken)} > 0
            VAR AppliesPeriod = {selection}
            VAR PeriodValue =
                IF (
                    AppliesPeriod,
                    {expression}
                )
            VAR Result = IF ( AppliesPeriod, PeriodValue, {fallback} )
            RETURN
                Result
            """;
    }

    /// <summary>返回基础、对比、差值和比率的排序键, 用于解释和筛选计算项.</summary>
    private static int ComparisonType(string id) => id.EndsWith(".%", StringComparison.Ordinal) ? 3 : id[0] switch
    {
        'P' => 1,
        'Δ' => 2,
        _ => 0,
    };

    /// <summary>按日、周、月、季、半年度及年的固定顺序返回排序键.</summary>
    private static int PeriodType(string group) => group switch
    {
        "Day" => 0,
        "Week" => 1,
        "Month" => 2,
        "Quarter" => 3,
        "HalfYear" => 4,
        "Year" => 5,
        _ => throw new InvalidOperationException("未定义的 DWMQHY 期间分类"),
    };

    /// <summary>将历史维表的分类映射生成在同一表内, 可见分类列按对应的隐藏数值键排序.</summary>
    private static void AppendCategory(StringBuilder tmdl, string name, string orderName, string[] labels, IEnumerable<int> keys,
        IReadOnlySet<string> tableNames)
    {
        var orderReference = "'DWMQHY'" + CalendarTemplates.ColumnReference(orderName);
        var orderExpression = Switch(OrdinalReference, ScaffoldPeriodDefinitions.All.Zip(keys, (definition, key) =>
            (definition.Ordinal, key.ToString(CultureInfo.InvariantCulture))), tableNames);
        var labelExpression = Switch(orderReference, labels.Select((label, key) => (key, DaxLiterals.Text(label))), tableNames);
        AppendCalculatedColumn(tmdl, orderName, "int64", orderExpression, hidden: true);
        AppendCalculatedColumn(tmdl, name, "string", labelExpression, sortBy: orderName);
    }

    /// <summary>生成按序号选择分类值的 DAX, 未知项返回空值, 不引用其他表.</summary>
    private static string Switch(string selector, IEnumerable<(int Key, string Value)> branches, IReadOnlySet<string> tableNames)
    {
        var arms = string.Join('\n', branches.Select(pair => string.Create(CultureInfo.InvariantCulture, $"{pair.Key}, {pair.Value},")));
        var template = $"""
            VAR Result =
                SWITCH (
                    {selector},
                    {arms}
                    BLANK ()
                )
            RETURN
                Result
            """;
        return DaxGeneratedVariables.AvoidTableNames(template, tableNames);
    }

    /// <summary>追加单个计算列的定义、可见性及排序关系.</summary>
    private static void AppendCalculatedColumn(StringBuilder tmdl, string name, string type, string expression, bool hidden = false, string? sortBy = null)
    {
        tmdl.Append(CultureInfo.InvariantCulture, $"\n\tcolumn '{name}' =\n");
        AppendExpression(tmdl, expression, "\t\t\t");
        tmdl.Append(CultureInfo.InvariantCulture, $"\t\tdataType: {type}\n\t\tsummarizeBy: none\n");
        if (hidden) tmdl.Append("\t\tisHidden\n");
        if (sortBy is not null) tmdl.Append(CultureInfo.InvariantCulture, $"\t\tsortByColumn: '{sortBy}'\n");
    }

    /// <summary>按表达式槽独立使用 Long 排版, 然后按 TMDL 对象深度追加正文.</summary>
    private static void AppendExpression(StringBuilder tmdl, string expression, string indent)
    {
        foreach (var line in DaxFormatter.FormatExpression(expression, default).Split('\n'))
            tmdl.Append(indent).Append(line).Append('\n');
    }
}
