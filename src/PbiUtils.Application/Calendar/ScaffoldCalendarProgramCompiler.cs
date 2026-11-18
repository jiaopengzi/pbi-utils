// FilePath    : pbi-utils\src\PbiUtils.Application\Calendar\ScaffoldCalendarProgramCompiler.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 以字段依赖闭包编译无外部读取的独立日期函数, 保留实际源列与固定业务值.

using PbiUtils.Application.Code.PowerQuery;
using System.Globalization;
using System.Text;
using PbiUtils.Core;

namespace PbiUtils.Application.Calendar;

/// <summary>声明式字段和计算节点只生成实际需要的依赖, 不裁剪原始 M 文本.</summary>
internal static class ScaffoldCalendarProgramCompiler
{
    /// <summary>一个全局或逐行计算节点及其稳定直接依赖.</summary>
    private sealed record Calculation(string Expression, bool Global, params string[] Dependencies)
    {
        internal (string Chinese, string English)? Explanation { get; init; }
    }

    /// <summary>字段结果表达式与直接依赖; 顺序仅由固定字段目录决定.</summary>
    private sealed record Field(string Expression, params string[] Dependencies)
    {
        internal (string Chinese, string English)? Explanation { get; init; }
    }

    private static readonly Dictionary<string, Calculation> Calculations = BuildCalculations();
    private static readonly Dictionary<string, Field> Fields = BuildFields();

    /// <summary>验证最终映射并生成当前独立函数及调用.</summary>
    internal static ScaffoldCalendarProgram Compile(ScaffoldCalendarOptions options, IReadOnlyList<ScaffoldCalendarColumn> columns,
        string locale, string? functionName, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(columns);
        if (locale is not ("zh-cn" or "en-us")) throw new AppException("INVALID_LOCALE", "日期函数说明语言必须为 zh-cn 或 en-us");
        _ = ScaffoldCalendarFields.Resolve(options);
        if (columns.Count is < 1 or > 256 || !columns.Any(column => column is not null && column.Field == "Dates")
            || columns.Any(column => column is null || string.IsNullOrWhiteSpace(column.Name) || column.Name.Length > 100
                || column.Name.Any(char.IsControl) || column.Name.Contains('\uFEFF', StringComparison.Ordinal))
            || columns.Select(column => column.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != columns.Count)
            throw new AppException("SCAFFOLD_CALENDAR_MAPPING", "日期输出列映射无效或名称重复");
        var ordered = columns.OrderBy(column => ScaffoldCalendarFields.OutputOrder(column.Field)).ToArray();
        ScaffoldCalendar.ValidateOptions(options, ordered.Select(column => ScaffoldCalendarFields.Get(column.Field)).ToArray());
        functionName ??= ScaffoldCalendarM.FunctionName;
        if (string.IsNullOrWhiteSpace(functionName) || functionName.Length > 200 || functionName.Any(char.IsControl)
            || functionName.Contains('\uFEFF', StringComparison.Ordinal))
            throw new AppException("SCAFFOLD_CALENDAR_FUNCTION_NAME", "日期函数查询名称无效");
        var selected = ordered.Select(column => column.Field).Distinct(StringComparer.Ordinal).ToArray();
        var closure = Closure(selected, token);
        var lunar = selected.Any(field => ScaffoldCalendarFields.Get(field).RequiresLunar);
        var definition = Definition(ordered, closure, lunar, locale, functionName, token);
        var invocation = Invocation(options, functionName, token);
        token.ThrowIfCancellationRequested();
        var formattedDefinition = PowerQueryFormatter.Format(definition, token);
        var formattedInvocation = PowerQueryFormatter.Format(invocation, token);
        if ((long)Encoding.UTF8.GetByteCount(formattedDefinition) + Encoding.UTF8.GetByteCount(formattedInvocation) > PowerQueryFormatter.MaximumOutputBytes)
            throw new AppException("SCAFFOLD_CALENDAR_PROGRAM_LIMIT", "日期函数和调用代码超过允许的总大小");
        return new(functionName, formattedDefinition, formattedInvocation, locale,
            ScaffoldCalendarM.FunctionGeneratorVersion, ScaffoldCalendar.LunarResourceVersion);
    }

    /// <summary>按字段目录和依赖声明顺序深度优先展开, 计算拓扑不改变实际输出列顺序.</summary>
    private static List<string> Closure(IEnumerable<string> fields, CancellationToken token)
    {
        var included = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<string>();
        foreach (var field in fields)
            foreach (var dependency in Fields[field].Dependencies) Add(dependency);
        return result;

        // 节点定义是受信静态有向无环图; 递归农历函数只在 M 内自引用, 不作为图依赖.
        void Add(string name)
        {
            token.ThrowIfCancellationRequested();
            if (!included.Add(name)) return;
            foreach (var dependency in Calculations[name].Dependencies) Add(dependency);
            result.Add(name);
        }
    }

    /// <summary>根据实际列和语言生成返回函数值的查询; 校验直接参与返回值避免 M 惰性求值跳过.</summary>
    /// <param name="columns">已核验且按固定目录排序的实际输出列.</param>
    /// <param name="closure">按拓扑顺序展开的计算依赖闭包.</param>
    /// <param name="lunar">是否生成农历依赖及其年份约束.</param>
    /// <param name="locale">已核验的说明语言.</param>
    /// <param name="functionName">已核验且仍需按 M 标识符规则编码的函数名称.</param>
    /// <param name="token">取消生成的令牌.</param>
    /// <returns>包含动态计算节点和调用页可见函数元数据的 M 函数查询.</returns>
    /// <exception cref="OperationCanceledException">生成过程中收到取消请求.</exception>
    private static string Definition(ScaffoldCalendarColumn[] columns, IReadOnlyList<string> closure, bool lunar,
        string locale, string functionName, CancellationToken token)
    {
        var english = locale == "en-us";
        var outputStep = functionName == "TypedFunction" ? "TypedCalendarFunction" : "TypedFunction";
        var code = new StringBuilder("let\n");
        Comment(code, english ? "Generate selected fields from explicit parameters; no external data source." : "按显式参数生成所选字段, 不读取外部数据源.", 4);
        var reference = functionName == ScaffoldCalendarM.FunctionName ? functionName : "#" + Text(functionName);
        code.Append("    ").Append(reference).AppendLine(" = (StartYear as number, EndYear as number, Workdays as list, Overrides as list) as table =>");
        code.AppendLine("    let");
        Comment(code, english ? "Validate years, workweek and every override before generating any date." : "先验证年份, 工作周和全部自定义覆盖, 再生成日期.", 8);
        code.AppendLine("        Integer = (x as any) as logical => Value.Is(x, type number) and Number.RoundDown(x) = x,");
        code.AppendLine("""        Fail = (message as text) => error Error.Record("InvalidCalendar", message, null),""");
        Comment(code, lunar
            ? (english ? "The embedded lunar rules cover Gregorian years 2000 through 2099." : "内置农历规则支持公历 2000 至 2099 年.")
            : (english ? "Gregorian-only calendars support years 1900 through 2100." : "仅含公历字段时, 支持 1900 至 2100 年."), 8);
        code.Append("        ValidYears = Integer(StartYear) and Integer(EndYear) and StartYear <= EndYear and StartYear >= ")
            .Append(lunar ? "2000" : "1900").Append(" and EndYear <= ").Append(lunar ? "2099" : "2100").AppendLine(",");
        Comment(code, english ? "A week has seven distinct slots numbered Monday 0 through Sunday 6."
            : "每周有 7 天, 周一为 0, 周日为 6, 每个工作日序号只能出现一次.", 8);
        code.AppendLine("        ValidWeek = List.Count(Workdays) <= 7 and List.Count(List.Distinct(Workdays)) = List.Count(Workdays) and List.AllTrue(List.Transform(Workdays, each Integer(_) and _ >= 0 and _ <= 6)),");
        Comment(code, english ? "Include complete years from January 1 to December 31."
            : "日期范围从开始年的 1 月 1 日到结束年的 12 月 31 日.", 8);
        code.AppendLine("        First = #date(StartYear, 1, 1),");
        code.AppendLine("        Last = #date(EndYear, 12, 31),");
        Comment(code, english ? "Descriptions allow up to 200 characters, excluding control codes 0–31 and 127–159 and the BOM (U+FEFF = 65279)."
            : "描述最多 200 个字符, 排除 0 至 31 和 127 至 159 的控制字符以及 BOM (U+FEFF = 65279).", 8);
        code.AppendLine("        CleanText = (x as any) as logical => Value.Is(x, type text) and Text.Length(x) <= 200 and List.AllTrue(List.Transform(Text.ToList(x), each let n = Character.ToNumber(_) in n >= 32 and n <> 65279 and (n < 127 or n > 159))),");
        code.Append("        AllowedStatuses = ").Append(List(WorkdayImport.Statuses)).AppendLine(",");
        Comment(code, english ? "Each override has exactly three fields: Date, Status and Description."
            : "每条自定义覆盖恰好包含 Date, Status 和 Description 这 3 个字段.", 8);
        code.AppendLine("""        OverrideOk = (o as any) as logical => Value.Is(o, type record) and Record.HasFields(o, {"Date", "Status", "Description"}) and Record.FieldCount(o) = 3 and Value.Is(o[Date], type date) and o[Date] >= First and o[Date] <= Last and Value.Is(o[Status], type text) and List.Contains(AllowedStatuses, o[Status]) and CleanText(o[Description]),""");
        Comment(code, english ? "The import and function share a limit of 10,000 overrides, with one record per date."
            : "自定义覆盖与批量导入共用 10000 条上限, 每个日期只能有一条记录.", 8);
        code.AppendLine("        ValidOverrides = List.Count(Overrides) <= 10000 and List.AllTrue(List.Transform(Overrides, OverrideOk)) and List.Count(List.Distinct(List.Transform(Overrides, each [Date]))) = List.Count(Overrides),");
        foreach (var name in closure.Where(name => Calculations[name].Global))
        {
            token.ThrowIfCancellationRequested();
            var calculation = Calculations[name];
            Comment(code, calculation.Explanation, english, 8);
            var expression = name == "LunarBytes"
                ? "List.Buffer(Binary.ToList(Binary.FromText(" + Text(Convert.ToBase64String(ScaffoldCalendar.GetLunarYearData())) + ", BinaryEncoding.Base64)))"
                : calculation.Expression;
            code.Append("        ").Append(name).Append(" = ").Append(expression).AppendLine(",");
        }
        Comment(code, english ? "Only required dependencies are calculated; output aliases retain catalog order." : "只计算所需依赖; 输出别名保持固定字段目录顺序.", 8);
        var rowNodes = closure.Where(name => !Calculations[name].Global).ToArray();
        code.AppendLine("        Row = (d as date) as list =>");
        if (rowNodes.Length > 0)
        {
            code.AppendLine("            let");
            for (var index = 0; index < rowNodes.Length; index++)
            {
                token.ThrowIfCancellationRequested();
                var name = rowNodes[index];
                var calculation = Calculations[name];
                Comment(code, calculation.Explanation, english, 16);
                code.Append("                ").Append(name).Append(" = ").Append(calculation.Expression)
                    .AppendLine(index + 1 == rowNodes.Length ? "" : ",");
            }
            code.Append("            in ");
        }
        else code.Append("            ");
        code.AppendLine("{");
        var explainedFields = new HashSet<string>(StringComparer.Ordinal);
        for (var index = 0; index < columns.Length; index++)
        {
            token.ThrowIfCancellationRequested();
            var fieldId = columns[index].Field;
            var field = Fields[fieldId];
            if (field.Explanation is not null && explainedFields.Add(fieldId)) Comment(code, field.Explanation, english, 16);
            code.Append("                ").Append(field.Expression).AppendLine(index + 1 == columns.Length ? "" : ",");
        }
        code.AppendLine("            },");
        Comment(code, english ? "Generate dates one day at a time. Add 1 to include the last date."
            : "日期列表以 1 天为步长, 首尾天数差加 1 以包含最后一天.", 8);
        code.Append("        Result = if not ValidYears then Fail(").Append(Text(lunar ? "Lunar fields require years 2000-2099" : "Gregorian years must be 1900-2100"))
            .AppendLine(")");
        code.AppendLine("""            else if not ValidWeek then Fail("Workdays must contain unique integers from 0 to 6")""");
        code.AppendLine("""            else if not ValidOverrides then Fail("Overrides must have unique dates in range, a supported status and a valid description; maximum 10000 rows")""");
        code.Append("            else Table.TransformColumnTypes(Table.FromRows(List.Transform(List.Dates(First, Duration.Days(Last - First) + 1, #duration(1, 0, 0, 0)), Row), ")
            .Append(List(columns.Select(column => column.Name))).Append("), {")
            .AppendJoin(", ", columns.Select(column => "{" + Text(column.Name) + ", " + Type(column.Field) + "}"))
            .AppendLine("""}, "en-US")""");
        code.AppendLine("    in");
        code.AppendLine("        Result,");
        Comment(code, english ? "Function documentation is localized; business names and values remain unchanged." : "函数说明随界面语言变化, 业务名称和值保持原样.", 4);
        ScaffoldCalendarFunctionMetadata.Append(code, functionName, lunar, english);
        // 将类型包装绑定为最后一个步骤并直接返回, 保留参数元数据和函数值以消除 Power Query 简化提示.
        code.AppendLine(",");
        code.Append("    ").Append(outputStep).Append(" = Value.ReplaceType(").Append(reference).AppendLine(", FunctionType)");
        code.AppendLine("in");
        code.Append("    ").Append(outputStep);
        return code.ToString();
    }

    /// <summary>生成唯一函数调用, 覆盖和工作周先规范排序以保证跨区域确定性.</summary>
    private static string Invocation(ScaffoldCalendarOptions options, string functionName, CancellationToken token)
    {
        var reference = functionName == ScaffoldCalendarM.FunctionName ? functionName : "#" + Text(functionName);
        var code = new StringBuilder(reference + "(" + Number(options.StartYear) + ", " + Number(options.EndYear) + ", {");
        code.AppendJoin(", ", ScaffoldCalendar.ValidateWorkdays(options.Workdays).Select(Number)).Append("}, {");
        var first = true;
        foreach (var value in (options.Overrides ?? []).OrderBy(value => value.Date, StringComparer.Ordinal))
        {
            token.ThrowIfCancellationRequested();
            var date = DateOnly.ParseExact(value.Date, "yyyy-MM-dd", CultureInfo.InvariantCulture);
            if (!first) code.Append(", ");
            first = false;
            code.Append("[Date = #date(").Append(Number(date.Year)).Append(", ").Append(Number(date.Month)).Append(", ").Append(Number(date.Day))
                .Append("), Status = ").Append(Text(value.Status)).Append(", Description = ").Append(Text(value.Description)).Append(']');
        }
        return code.Append("})").ToString();
    }

    /// <summary>只写入固定本地化说明, 不把用户业务值插入注释.</summary>
    private static void Comment(StringBuilder code, string text, int indent) => code.Append(' ', indent).Append("// ").AppendLine(text);

    /// <summary>为当前计算或输出写入已选语言的固定说明, 未声明说明时跳过.</summary>
    /// <param name="code">接收 M 注释的输出.</param>
    /// <param name="explanation">与当前表达式关联的中文和英文说明.</param>
    /// <param name="english">是否选用英文.</param>
    /// <param name="indent">初始缩进所用空格数.</param>
    private static void Comment(StringBuilder code, (string Chinese, string English)? explanation, bool english, int indent)
    {
        if (explanation is { } text) Comment(code, english ? text.English : text.Chinese, indent);
    }

    /// <summary>M 文本分别编码引号和转义引导符, 不允许业务名称注入表达式.</summary>
    private static string Text(string value) => "\"" + value.Replace("#", "#(#)", StringComparison.Ordinal).Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";

    /// <summary>输出固定次序的 M 文本列表.</summary>
    private static string List(IEnumerable<string> values) => "{" + string.Join(", ", values.Select(Text)) + "}";

    /// <summary>数字始终使用不受系统区域影响的十进制格式.</summary>
    private static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);

    /// <summary>字段输出类型仅来自共享固定目录.</summary>
    private static string Type(string field) => ScaffoldCalendarFields.Get(field).DataType switch
    {
        "DateTime" => "type date",
        "Int64" => "Int64.Type",
        "Double" => "type number",
        _ => "type text"
    };

    /// <summary>声明逐行和全局计算依赖; 日期键与展示标签独立计算.</summary>
    /// <returns>按精确节点名称索引的固定 M 表达式与直接依赖.</returns>
    private static Dictionary<string, Calculation> BuildCalculations() => new(StringComparer.Ordinal)
    {
        ["Pad"] = new("""(n as number, size as number) as text => Text.PadStart(Number.ToText(n, "0", "en-US"), size, "0")""", true)
        {
            Explanation = ("标签左侧补零. 完整年份用 4 位, 短年份与月周标签用 2 位, 季度和半年标签用 1 位.",
                "Pad labels with leading zeros. Use four digits for full years, two for short years, months and weeks, and one for quarters and half-years.")
        },
        ["WeekCN"] = new("""{"一", "二", "三", "四", "五", "六", "日"}""", true),
        ["WeekEN"] = new("""{"Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday", "Sunday"}""", true),
        ["MonthCN"] = new("""{"一月", "二月", "三月", "四月", "五月", "六月", "七月", "八月", "九月", "十月", "十一月", "十二月"}""", true),
        ["MonthEN"] = new("""{"January", "February", "March", "April", "May", "June", "July", "August", "September", "October", "November", "December"}""", true),
        ["OverrideKey"] = new("""(d as date) as text => Pad(Date.Year(d), 4) & "-" & Pad(Date.Month(d), 2) & "-" & Pad(Date.Day(d), 2)""", true, "Pad")
        {
            Explanation = ("覆盖记录使用 yyyy-MM-dd 作为键, 年占 4 位, 月与日各占 2 位.",
                "Key each override by yyyy-MM-dd, with four digits for the year and two each for month and day.")
        },
        ["OverrideMap"] = new("Record.FromList(Overrides, List.Transform(Overrides, each OverrideKey([Date])))", true, "OverrideKey")
        {
            Explanation = ("自定义覆盖优先于每周工作日集合.", "An explicit override takes priority over the weekly workday set.")
        },
        ["LunarBytes"] = new("", true)
        {
            Explanation = ("用 Base64 内嵌 315 字节的固定农历年规则, 运行时无需读取文件.",
                "The fixed lunar year rules are embedded as 315 bytes in Base64 and need no file access at runtime.")
        },
        ["YearRules"] = new("List.Buffer(List.Transform({0..100}, (i) => let at = 12 + i * 3 in LunarBytes{at} + LunarBytes{at + 1} * 256 + LunarBytes{at + 2} * 65536))", true, "LunarBytes")
        {
            Explanation = ("跳过 12 字节文件头, 读取 1999 至 2099 的 101 条农历年规则. 每条为 3 字节小端整数, 字节权重为 1, 256 和 65536.",
                "Skip the 12-byte header and read 101 lunar year rules for 1999–2099. Each is a three-byte little-endian integer with weights 1, 256 and 65536.")
        },
        ["MonthRules"] = new("List.Buffer(List.Combine(List.Transform({0..100}, (i) => let rule = YearRules{i}, leap = Number.Mod(Number.IntegerDivide(rule, 8192), 16) in List.Transform({1..(if leap = 0 then 12 else 13)}, (m) => [Year = 1999 + i, Month = m - (if leap <> 0 and m > leap then 1 else 0), Leap = leap <> 0 and m = leap + 1, Days = 29 + Number.Mod(Number.IntegerDivide(rule, Number.Power(2, m - 1)), 2)]))))", true, "YearRules")
        {
            Explanation = ("除以 8192 (2 的 13 次方) 再对 16 取余, 取位索引 13 至 16 的闰月位置. 0 表示无闰月 (12 个月), 其余值表示在对应月后插入闰月 (13 个月). 位索引 0 至 12 依次标记各月为 29 天 (0) 或 30 天 (1).",
                "Divide by 8192 (2^13) and take the remainder modulo 16 to read the leap-month position in bits 13–16. Zero means 12 months. Otherwise insert a leap month after that month, giving 13. Bits 0–12 encode 29 (0) or 30 (1) days per month.")
        },
        ["MonthStarts"] = new("List.Buffer(List.Generate(() => [i = 0, date = #date(1999, 2, 16)], each [i] < List.Count(MonthRules), each [i = [i] + 1, date = Date.AddDays([date], MonthRules{[i]}[Days])], each [date]))", true, "MonthRules")
        {
            Explanation = ("公历 1999-02-16 是农历 1999 年正月初一. 从该日逐月累加天数, 得到后续农历月的首日.",
                "Gregorian 1999-02-16 is the first day of the 1999 lunar year. Add each month's length to find the next month's first day.")
        },
        ["LunarMonths"] = new("List.Buffer(List.Transform(List.Positions(MonthRules), (i) => Record.Combine({MonthRules{i}, [Start = MonthStarts{i}]})))", true, "MonthRules", "MonthStarts"),
        ["FindMonth"] = new("(d as date, lo as number, hi as number) as record => if lo = hi then LunarMonths{lo} else let mid = Number.IntegerDivide(lo + hi + 1, 2) in if LunarMonths{mid}[Start] <= d then @FindMonth(d, mid, hi) else @FindMonth(d, lo, mid - 1)", true, "LunarMonths")
        {
            Explanation = ("二分查找不晚于当天的最后一个农历月首日. 中点向上取整, 保证只剩两个候选时也能缩小范围.",
                "Binary-search for the latest lunar month start on or before the date. Round the midpoint up so the search also advances with two candidates.")
        },
        ["LunarMonthCN"] = new("""{"正月", "二月", "三月", "四月", "五月", "六月", "七月", "八月", "九月", "十月", "十一月", "腊月"}""", true),
        ["LunarDayCN"] = new("""{"初一", "初二", "初三", "初四", "初五", "初六", "初七", "初八", "初九", "初十", "十一", "十二", "十三", "十四", "十五", "十六", "十七", "十八", "十九", "二十", "廿一", "廿二", "廿三", "廿四", "廿五", "廿六", "廿七", "廿八", "廿九", "三十"}""", true),
        ["Animals"] = new("""{"鼠", "牛", "虎", "兔", "龙", "蛇", "马", "羊", "猴", "鸡", "狗", "猪"}""", true),
        ["y"] = new("Date.Year(d)", false),
        ["shortYear"] = new("Number.Mod(y, 100)", false, "y")
        {
            Explanation = ("年份对 100 取余得到末两位, 如 2024 变为 24.", "Take the year modulo 100 to get its last two digits, so 2024 becomes 24.")
        },
        ["shortYearLabel"] = new("Pad(shortYear, 2)", false, "shortYear", "Pad"),
        ["m"] = new("Date.Month(d)", false),
        ["day"] = new("Date.Day(d)", false),
        ["wd"] = new("Date.DayOfWeek(d, Day.Monday)", false),
        ["ys"] = new("#date(y, 1, 1)", false, "y"),
        ["ms"] = new("#date(y, m, 1)", false, "y", "m"),
        ["q"] = new("Number.IntegerDivide(m - 1, 3) + 1", false, "m")
        {
            Explanation = ("每 3 个月为一季, 先把月份换成从 0 起算, 再将季度序号还原为 1 至 4.",
                "Group zero-based months in sets of three, then number the resulting quarters from 1 to 4.")
        },
        ["qs"] = new("#date(y, (q - 1) * 3 + 1, 1)", false, "y", "q"),
        ["h"] = new("if m < 7 then 1 else 2", false, "m")
        {
            Explanation = ("上半年从 1 月开始, 下半年从 7 月开始.", "The first half starts in January, and the second in July.")
        },
        ["hs"] = new("#date(y, if h = 1 then 1 else 7, 1)", false, "y", "h"),
        ["ws"] = new("Date.AddDays(d, -wd)", false, "wd"),
        ["ye"] = new("Date.AddDays(Date.AddYears(ys, 1), -1)", false, "ys"),
        ["me"] = new("Date.AddDays(Date.AddMonths(ms, 1), -1)", false, "ms"),
        ["qe"] = new("Date.AddDays(Date.AddMonths(qs, 3), -1)", false, "qs")
        {
            Explanation = ("季首加 3 个月得到下一季首日, 回退 1 天得到本季末日.",
                "Add three months to reach the next quarter start, then subtract one day to get this quarter's last day.")
        },
        ["he"] = new("Date.AddDays(Date.AddMonths(hs, 6), -1)", false, "hs")
        {
            Explanation = ("半年首日加 6 个月得到下一段首日, 回退 1 天得到本段末日.",
                "Add six months to reach the next half-year start, then subtract one day to get this half-year's last day.")
        },
        ["dy"] = new("Duration.Days(d - ys) + 1", false, "ys"),
        ["dq"] = new("Duration.Days(d - qs) + 1", false, "qs"),
        ["dh"] = new("Duration.Days(d - hs) + 1", false, "hs"),
        ["ny"] = new("Duration.Days(ye - ys) + 1", false, "ye", "ys"),
        ["nq"] = new("Duration.Days(qe - qs) + 1", false, "qe", "qs"),
        ["nh"] = new("Duration.Days(he - hs) + 1", false, "he", "hs"),
        ["nm"] = new("Date.Day(me)", false, "me"),
        ["wn"] = new("Number.IntegerDivide(dy - 1 + Date.DayOfWeek(ys, Day.Monday), 7) + 1", false, "dy", "ys")
        {
            Explanation = ("每周从周一开始. 计算时将 1 月 1 日对齐到所在周的周一, 该周记为第 1 周, 即使年内不足 7 天.",
                "Weeks start on Monday. Align January 1 to its week's Monday and count that week as week 1 even when it contains fewer than seven days of the year.")
        },
        ["o"] = new("Record.FieldOrDefault(OverrideMap, OverrideKey(d), null)", false, "OverrideMap", "OverrideKey"),
        ["work"] = new("List.Contains(Workdays, wd)", false, "wd"),
        ["status"] = new("if o <> null then o[Status] else if work then \"工作日\" else if wd >= 5 then \"周末\" else \"调休\"", false, "o", "work")
        {
            Explanation = ("自定义覆盖优先, 其次按工作周设置判断. 未选作工作日的周六 (5) 和周日 (6) 为周末, 其余未选日期为调休.",
                "Use an override first, then the configured workweek. Unselected Saturday (5) and Sunday (6) are weekends. Other unselected days are adjusted days off.")
        },
        ["lm"] = new("FindMonth(d, 0, List.Count(LunarMonths) - 1)", false, "FindMonth", "LunarMonths"),
        ["ld"] = new("Duration.Days(d - lm[Start]) + 1", false, "lm")
    };

    /// <summary>固定字段表达式, 计算依赖与源列命名独立, 不受界面语言影响.</summary>
    /// <returns>按精确字段标识索引的固定 M 结果表达式与直接依赖.</returns>
    private static Dictionary<string, Field> BuildFields() => new(StringComparer.Ordinal)
    {
        ["Dates"] = new("d"),
        ["Day"] = new("day", "day"),
        ["WeekDay"] = new("wd", "wd"),
        ["WeekCNS1"] = new("WeekCN{wd}", "WeekCN", "wd"),
        ["WeekCNS3"] = new("\"星期\" & WeekCN{wd}", "WeekCN", "wd"),
        ["WeekENS1"] = new("Text.Start(WeekEN{wd}, 1)", "WeekEN", "wd"),
        ["WeekENS3"] = new("Text.Start(WeekEN{wd}, 3)", "WeekEN", "wd"),
        ["WeekEN"] = new("WeekEN{wd}", "WeekEN", "wd"),
        ["WeekIndex"] = new("Number.IntegerDivide(Duration.Days(d - #date(1900, 1, 1)), 7) + 1")
        {
            Explanation = ("连续周序号以 1900-01-01 (周一) 为第 1 周, 之后每 7 天递增.",
                "Starts at 1900-01-01 (Monday) as week 1 and increments every seven days.")
        },
        ["WeekNumber"] = new("wn", "wn"),
        ["Week"] = new("\"W\" & Pad(wn, 2)", "wn", "Pad"),
        ["YearWeek"] = new("""Pad(y, 4) & "W" & Pad(wn, 2)""", "y", "wn", "Pad"),
        ["Month"] = new("m", "m"),
        ["MonthM"] = new("\"M\" & Pad(m, 2)", "m", "Pad"),
        ["MonthCN"] = new("MonthCN{m - 1}", "MonthCN", "m"),
        ["MonthENS3"] = new("Text.Start(MonthEN{m - 1}, 3)", "MonthEN", "m"),
        ["MonthEN"] = new("MonthEN{m - 1}", "MonthEN", "m"),
        ["YearMonthM"] = new("""Pad(y, 4) & "M" & Pad(m, 2)""", "y", "m", "Pad"),
        ["YearMonthUS"] = new("""Text.Start(MonthEN{m - 1}, 3) & "-" & Pad(Number.Mod(y, 100), 2)""", "MonthEN", "m", "y", "Pad")
        {
            Explanation = ("英文年月使用英文月份前三个字母和年份末两位, 如 Jan-24.",
                "Use the first three letters of the English month and the last two digits of the year, as in Jan-24.")
        },
        ["YearMonth"] = new("y * 100 + m", "y", "m")
        {
            Explanation = ("年份乘以 100 给月份留两位, 如 2024 年 1 月的排序键为 202401.",
                "Multiply the year by 100 to reserve two digits for the month. January 2024 sorts as 202401.")
        },
        ["Quarter"] = new("q", "q"),
        ["QuarterQ"] = new("\"Q\" & Pad(q, 1)", "q", "Pad"),
        ["YearQuarterQ"] = new("""Pad(y, 4) & "Q" & Pad(q, 1)""", "y", "q", "Pad"),
        ["YearQuarter"] = new("y * 100 + q", "y", "q")
        {
            Explanation = ("年份乘以 100 给季度留两位, 如 2024 年第 1 季度的排序键为 202401.",
                "Multiply the year by 100 to reserve two digits for the quarter. Q1 2024 sorts as 202401.")
        },
        ["HalfOfYearCN"] = new("if h = 1 then \"上半年\" else \"下半年\"", "h"),
        ["HalfOfYearEN"] = new("\"H\" & Pad(h, 1)", "h", "Pad"),
        ["YearHalf"] = new("""Pad(y, 4) & "H" & Pad(h, 1)""", "y", "h", "Pad"),
        ["Year"] = new("y", "y"),
        ["FY00"] = new("\"FY\" & Pad(Number.Mod(y, 100), 2)", "y", "Pad")
        {
            Explanation = ("年份对 100 取余并补齐两位, 如 2024 的标签为 FY24.",
                "Take the year modulo 100 and pad it to two digits. The label for 2024 is FY24.")
        },
        ["FY"] = new("\"FY\""),
        ["StartOfWeek"] = new("ws", "ws"),
        ["StartOfMonth"] = new("ms", "ms"),
        ["StartOfQuarter"] = new("qs", "qs"),
        ["StartOfHalfYear"] = new("hs", "hs"),
        ["StartOfYear"] = new("ys", "ys"),
        ["EndOfWeek"] = new("Date.AddDays(ws, 6)", "ws")
        {
            Explanation = ("周一加 6 天得到周日.", "Add six days to Monday to get Sunday.")
        },
        ["EndOfMonth"] = new("me", "me"),
        ["EndOfQuarter"] = new("qe", "qe"),
        ["EndOfHalfYear"] = new("he", "he"),
        ["EndOfYear"] = new("ye", "ye"),
        ["DayOfWeek"] = new("wd + 1", "wd"),
        ["DayOfMonth"] = new("day", "day"),
        ["DayOfQuarter"] = new("dq", "dq"),
        ["DayOfHalfYear"] = new("dh", "dh"),
        ["DayOfYear"] = new("dy", "dy"),
        ["DaysOfWeek"] = new("7"),
        ["DaysOfMonth"] = new("nm", "nm"),
        ["DaysOfQuarter"] = new("nq", "nq"),
        ["DaysOfHalfYear"] = new("nh", "nh"),
        ["DaysOfYear"] = new("ny", "ny"),
        ["ProgressOfWeek"] = new("(wd + 1) / 7", "wd"),
        ["ProgressOfMonth"] = new("day / nm", "day", "nm"),
        ["ProgressOfQuarter"] = new("dq / nq", "dq", "nq"),
        ["ProgressOfHalfYear"] = new("dh / nh", "dh", "nh"),
        ["ProgressOfYear"] = new("dy / ny", "dy", "ny"),
        ["Description"] = new("if o <> null then o[Description] else \"\"", "o"),
        ["Animal"] = new("Animals{Number.Mod(lm[Year] - 4, 12)}", "Animals", "lm")
        {
            Explanation = ("生肖每 12 年循环. 农历年份减 4 后取余, 使鼠年 (如 2020 年) 与索引 0 对应.",
                "The zodiac repeats every 12 years. Subtract 4 before taking the remainder so Rat years such as 2020 map to index zero.")
        },
        ["LunarDateCN"] = new("LunarDayCN{ld - 1}", "LunarDayCN", "ld"),
        ["LunarMonthCN"] = new("""(if lm[Leap] then "闰" else "") & LunarMonthCN{lm[Month] - 1}""", "lm", "LunarMonthCN"),
        ["LunarDate"] = new("ld", "ld"),
        ["LunarMonth"] = new("lm[Month]", "lm"),
        ["LunarYear"] = new("lm[Year]", "lm"),
        ["Status"] = new("status", "status"),
        ["YearWeekShort"] = new("""shortYearLabel & "W" & Pad(wn, 2)""", "shortYearLabel", "wn", "Pad"),
        ["YearMonthMShort"] = new("""shortYearLabel & "M" & Pad(m, 2)""", "shortYearLabel", "m", "Pad"),
        ["YearMonthShort"] = new("shortYear * 100 + m", "shortYear", "m")
        {
            Explanation = ("短年份乘以 100 给月份留两位, 如 2024 年 1 月的缩写排序键为 2401.",
                "Multiply the short year by 100 to reserve two digits for the month. January 2024 sorts as 2401.")
        },
        ["YearQuarterQShort"] = new("""shortYearLabel & "Q" & Pad(q, 1)""", "shortYearLabel", "q", "Pad"),
        ["YearQuarterShort"] = new("shortYear * 100 + q", "shortYear", "q")
        {
            Explanation = ("短年份乘以 100 给季度留两位, 如 2024 年第 1 季度的缩写排序键为 2401.",
                "Multiply the short year by 100 to reserve two digits for the quarter. Q1 2024 sorts as 2401.")
        },
        ["YearHalfShort"] = new("""shortYearLabel & "H" & Pad(h, 1)""", "shortYearLabel", "h", "Pad"),
        ["YearShort"] = new("shortYear", "shortYear"),
        ["LunarYearShort"] = new("Number.Mod(lm[Year], 100)", "lm")
        {
            Explanation = ("农历年份对 100 取余得到末两位.", "Take the lunar year modulo 100 to get its last two digits.")
        }
    };
}
