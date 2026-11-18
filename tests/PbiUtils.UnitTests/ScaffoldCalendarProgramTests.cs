// FilePath    : pbi-utils\tests\PbiUtils.UnitTests\ScaffoldCalendarProgramTests.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 验证独立日期函数的动态依赖, 显式调用与确定性编译边界.

using PbiUtils.Application.Calendar;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using PbiUtils.Application.Scaffolding;
using PbiUtils.Core;
using Xunit;

namespace PbiUtils.UnitTests;

/// <summary>编译契约只证明生成内容, 不冒充实际 Power Query 计算.</summary>
public sealed partial class ScaffoldCalendarProgramTests
{
    /// <summary>简单函数仅携带所需公历计算, 调用单独传四个参数.</summary>
    [Fact]
    public void SimpleCalendarReturnsFunctionWithoutUnusedCalculations()
    {
        var options = new ScaffoldCalendarOptions("simple", 1900, 2100, "Dates");
        var program = ScaffoldCalendarM.Compile(options, ScaffoldCalendarFields.Resolve(options));
        Assert.Contains("Value.ReplaceType", program.FunctionExpression, StringComparison.Ordinal);
        Assert.Contains("type function", program.FunctionExpression, StringComparison.Ordinal);
        Assert.Contains("Documentation.FieldCaption", program.FunctionExpression, StringComparison.Ordinal);
        Assert.StartsWith("PbiUtilsCalendar(", program.InvocationExpression);
        Assert.Contains("1900", program.InvocationExpression, StringComparison.Ordinal);
        Assert.Contains("2100", program.InvocationExpression, StringComparison.Ordinal);
        foreach (var unused in new[] { "Lunar", "YearRules", "Quarter", "OverrideMap", "WeekCN", "MonthCN", "ColumnIndexes" })
            Assert.DoesNotContain(unused, program.FunctionExpression, StringComparison.Ordinal);
        Assert.DoesNotContain("List.Dates", program.InvocationExpression, StringComparison.Ordinal);
        Assert.Equal("calendar-m-v5", program.GeneratorVersion);
    }

    /// <summary>函数类型只保留调用页实际展示的文档字段, 列表参数保留真实类型且不附加不可见元数据.</summary>
    /// <param name="locale">生成的说明语言.</param>
    /// <param name="lunar">是否选中农历字段.</param>
    /// <param name="caption">年份参数在调用页显示的标题.</param>
    [Theory]
    [InlineData("zh-cn", false, "开始年份(包含)")]
    [InlineData("en-us", false, "Start year (inclusive)")]
    [InlineData("zh-cn", true, "开始年份(包含)")]
    [InlineData("en-us", true, "Start year (inclusive)")]
    public void FunctionDocumentationKeepsOnlyInvocationPageMetadata(string locale, bool lunar, string caption)
    {
        var options = new ScaffoldCalendarOptions("full", 2024, 2024, Fields: lunar ? ["Dates", "LunarYear"] : ["Dates"]);
        var code = ScaffoldCalendarM.Compile(options, ScaffoldCalendarFields.Resolve(options), locale).FunctionExpression;
        string[] expectedFields = ["FieldCaption", "AllowedValues", "FieldCaption", "AllowedValues", "Name", "Description"];
        Assert.Contains("PbiUtilsCalendar = (", code, StringComparison.Ordinal);
        Assert.Contains("Value.ReplaceType(PbiUtilsCalendar, FunctionType)", code, StringComparison.Ordinal);
        Assert.Equal(expectedFields, DocumentationFieldPattern().Matches(code).Select(match => match.Groups["field"].Value).ToArray());
        Assert.Contains("Documentation.FieldCaption = \"" + caption + "\"", code, StringComparison.Ordinal);
        Assert.Equal(2, code.Split("Documentation.AllowedValues = " + (lunar ? "{2000 .. 2099}" : "{1900 .. 2100}")).Length - 1);
        Assert.Matches(@"StartYear\s+as\s+\(\s*type number\s+meta\s+\[", code);
        Assert.Matches(@"EndYear\s+as\s+\(\s*type number\s+meta\s+\[", code);
        Assert.Matches(@"Workdays\s+as\s+list\s*,\s*Overrides\s+as\s+list\s*\)\s*as\s+table\s+meta\s+\[", code);
    }

    /// <summary>Desktop 调用页只显示短说明, 其中包含参数约束、可复制示例、覆盖输出列和作者.</summary>
    /// <param name="locale">生成的说明语言.</param>
    /// <param name="lunar">是否选中农历字段.</param>
    /// <param name="yearRange">实际年份范围在可见说明中的文本.</param>
    [Theory]
    [InlineData("zh-cn", false, "1900 至 2100")]
    [InlineData("zh-cn", true, "2000 至 2099")]
    [InlineData("en-us", false, "1900 through 2100")]
    [InlineData("en-us", true, "2000 through 2099")]
    public void DesktopDescriptionIncludesParameterGuidanceAndExamples(string locale, bool lunar, string yearRange)
    {
        var english = locale == "en-us";
        var options = new ScaffoldCalendarOptions("full", 2024, 2024, Fields: lunar ? ["Dates", "LunarYear"] : ["Dates"]);
        var code = ScaffoldCalendarM.Compile(options, ScaffoldCalendarFields.Resolve(options), locale).FunctionExpression;
        var description = DocumentationDescriptionPattern().Match(code);

        Assert.True(description.Success);
        var visible = description.Groups["value"].Value;
        Assert.Contains(yearRange, visible, StringComparison.Ordinal);
        Assert.Contains("#(lf)• StartYear / EndYear", visible, StringComparison.Ordinal);
        Assert.Contains("#(lf)• Workdays", visible, StringComparison.Ordinal);
        Assert.Contains("#(lf)• Overrides", visible, StringComparison.Ordinal);
        Assert.Contains("#(lf)  " + (english ? "Record" : "记录格式") + ": [Date = date, Status = text, Description = text]",
            visible, StringComparison.Ordinal);
        Assert.Contains("#(lf)  " + (english ? "Limits" : "限制") + ":", visible, StringComparison.Ordinal);
        Assert.Contains("#(lf)    PbiUtilsCalendar(2024, 2024, {0, 1, 2, 3, 4}, {})", visible, StringComparison.Ordinal);
        Assert.Contains("PbiUtilsCalendar(2024, 2024, {0, 1, 2, 3, 4},#(lf)        {[Date", visible, StringComparison.Ordinal);
        Assert.Contains("Status = \"\"假期\"\", Description = \"\"元旦\"\"]}#(lf)    )", visible, StringComparison.Ordinal);
        Assert.Contains(english ? "the selected Status and Description columns show this override" : "已选的 Status 与 Description 列显示该覆盖",
            visible, StringComparison.Ordinal);
        Assert.EndsWith("#(lf)#(lf)" + (english ? "Author" : "作者") + ": 焦棚子 · www.jiaopengzi.com", visible, StringComparison.Ordinal);
        Assert.DoesNotContain("<code>", visible, StringComparison.Ordinal);
        Assert.DoesNotContain("<li>", visible, StringComparison.Ordinal);
    }

    /// <summary>函数名含引号、井号和转义文本时, 可见说明中的示例仍与实际生成的调用一致.</summary>
    [Fact]
    public void DescriptionExamplesQuoteSpecialFunctionNames()
    {
        const string functionName = """Calendar<&"#(lf)>""";
        var options = new ScaffoldCalendarOptions("full", 2024, 2024, Fields: ["Dates"]);
        var program = ScaffoldCalendarM.Compile(options, ScaffoldCalendarFields.Resolve(options), "zh-cn", functionName);
        var description = DocumentationDescriptionPattern().Match(program.FunctionExpression);

        Assert.True(description.Success);
        Assert.Contains("\n    " + program.InvocationExpression + "\n", DecodeDocumentationText(description.Groups["value"].Value),
            StringComparison.Ordinal);
    }

    /// <summary>查询输出直接引用最后一个已绑定步骤, 保留函数类型和调用页元数据.</summary>
    [Theory]
    [InlineData("zh-cn", false)]
    [InlineData("en-us", false)]
    [InlineData("zh-cn", true)]
    [InlineData("en-us", true)]
    public void FunctionOutputReferencesItsFinalTypedStep(string locale, bool lunar)
    {
        var options = new ScaffoldCalendarOptions("full", 2024, 2024, Fields: lunar ? ["Dates", "LunarYear"] : ["Dates"]);
        var program = ScaffoldCalendarM.Compile(options, ScaffoldCalendarFields.Resolve(options), locale);
        Assert.Matches(@"(?s)\]\s*,\s*(?<step>[A-Za-z][A-Za-z0-9_]*)\s*=\s*Value\.ReplaceType\(PbiUtilsCalendar,\s*FunctionType\)\s*in\s*\k<step>\s*$", program.FunctionExpression);
    }

    /// <summary>显式函数名与默认输出步骤同名时, 最后步骤仍唯一且直接返回类型包装结果.</summary>
    [Theory]
    [InlineData("zh-cn")]
    [InlineData("en-us")]
    public void FunctionOutputStepDoesNotDuplicateItsBoundFunctionName(string locale)
    {
        var options = new ScaffoldCalendarOptions("full", 2024, 2024, Fields: ["Dates"]);
        var program = ScaffoldCalendarM.Compile(options, ScaffoldCalendarFields.Resolve(options), locale, "TypedFunction");
        var output = TypedFunctionOutputPattern().Match(program.FunctionExpression);
        Assert.True(output.Success);
        Assert.NotEqual(program.FunctionName, output.Groups["step"].Value);
    }

    /// <summary>状态和描述独立于农历, 可单独选择并覆盖整个公历范围.</summary>
    [Fact]
    public void OverrideFieldsDoNotCarryLunarRules()
    {
        var options = new ScaffoldCalendarOptions("full", 1900, 2100, Fields: ["Dates", "Description", "Status"]);
        var code = ScaffoldCalendarM.Compile(options, ScaffoldCalendarFields.Resolve(options)).FunctionExpression;
        Assert.Contains("OverrideMap", code, StringComparison.Ordinal);
        Assert.Contains("工作日", code, StringComparison.Ordinal);
        Assert.Contains("o[Status]", code, StringComparison.Ordinal);
        Assert.Contains("o[Description]", code, StringComparison.Ordinal);
        Assert.DoesNotContain("IsWorkday", code, StringComparison.Ordinal);
        Assert.DoesNotContain("Lunar", code, StringComparison.Ordinal);
        Assert.DoesNotContain("Binary.FromText", code, StringComparison.Ordinal);
    }

    /// <summary>最终映射中的旧农历列决定边界和固定规则, 不只看用户字段.</summary>
    [Fact]
    public void FinalAliasesDetermineLunarClosureAndBounds()
    {
        var options = new ScaffoldCalendarOptions("full", 2000, 2099, Fields: ["Dates"]);
        var program = ScaffoldCalendarM.Compile(options, [new("日期", "Dates"), new("旧农历年", "LunarYear")]);
        Assert.Contains(Convert.ToBase64String(ScaffoldCalendar.GetLunarYearData()), program.FunctionExpression, StringComparison.Ordinal);
        Assert.Contains("FindMonth", program.FunctionExpression, StringComparison.Ordinal);
        Assert.DoesNotContain("LunarDayCN", program.FunctionExpression, StringComparison.Ordinal);
        Assert.Throws<AppException>(() => ScaffoldCalendarM.Compile(options with { StartYear = 1900 }, [new("日期", "Dates"), new("旧农历年", "LunarYear")]));
    }

    /// <summary>同一语义多别名保留其相对顺序, 输出顺序遵循固定目录.</summary>
    [Fact]
    public void AliasesKeepActualNamesAndCatalogOrder()
    {
        var options = new ScaffoldCalendarOptions("full", 2024, 2024, Fields: ["Dates", "Year"], NumberedColumns: false);
        var code = ScaffoldCalendarM.Compile(options, [new("年", "Year"), new("日期\"#(lf)", "Dates"), new("旧日期", "Dates")]).FunctionExpression;
        Assert.Contains("日期\"\"#(#)(lf)", code, StringComparison.Ordinal);
        Assert.True(code.IndexOf("日期\"\"#(#)(lf)", StringComparison.Ordinal) < code.IndexOf("旧日期", StringComparison.Ordinal));
        Assert.DoesNotContain("C34_Year", code, StringComparison.Ordinal);
        Assert.DoesNotContain("NameFor", code, StringComparison.Ordinal);
    }

    /// <summary>名称固定且不受表名影响, 显式调用与系统区域及配置输入顺序无关.</summary>
    [Fact]
    public void EquivalentInputsProduceIdenticalProgramAndStableName()
    {
        var options = new ScaffoldCalendarOptions("full", 2024, 2024, "Dates", Fields: ["Status", "Dates"], Workdays: [6, 0],
            Overrides: [new("2024-03-01", "补班", ""), new("2024-01-01", "假期", "假")]);
        var first = ScaffoldCalendarM.Compile(options, ScaffoldCalendarFields.Resolve(options));
        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("ar-SA");
            var reordered = options with { Fields = ["Dates", "Status"], Workdays = [0, 6], Overrides = [.. options.Overrides!.Reverse()] };
            Assert.Equal(first, ScaffoldCalendarM.Compile(reordered, ScaffoldCalendarFields.Resolve(reordered)));
        }
        finally { CultureInfo.CurrentCulture = previous; }
        Assert.Equal("PbiUtilsCalendar", first.FunctionName);
        Assert.Equal(first.FunctionName, ScaffoldCalendarM.Compile(options with { TableName = "dates" }, ScaffoldCalendarFields.Resolve(options)).FunctionName);
    }

    /// <summary>界面语言只改变函数说明, 调用和固定业务标签保持原值.</summary>
    [Fact]
    public void LocaleChangesDocumentationWithoutChangingInvocation()
    {
        var options = new ScaffoldCalendarOptions("full", 2024, 2024, Fields: ["Dates", "Status"]);
        var zh = ScaffoldCalendarM.Compile(options, ScaffoldCalendarFields.Resolve(options));
        var en = ScaffoldCalendarM.Compile(options, ScaffoldCalendarFields.Resolve(options), "en-us");
        Assert.Equal(zh.InvocationExpression, en.InvocationExpression);
        Assert.Contains("开始年份", zh.FunctionExpression, StringComparison.Ordinal);
        Assert.Contains("Start year", en.FunctionExpression, StringComparison.Ordinal);
        Assert.Contains("工作日", en.FunctionExpression, StringComparison.Ordinal);
        Assert.Equal("en-us", en.Locale);
        Assert.Throws<AppException>(() => ScaffoldCalendarM.Compile(options, ScaffoldCalendarFields.Resolve(options), "fr-fr"));
    }

    /// <summary>宿主提供的绑定名称始终作为引用编码, 不允许控制字符或表达式注入.</summary>
    [Fact]
    public void BoundFunctionNamesAreQuotedAndInvalidInputsRejected()
    {
        var options = new ScaffoldCalendarOptions("full", 2024, 2024, Fields: ["Dates"]);
        var code = ScaffoldCalendarM.Compile(options, ScaffoldCalendarFields.Resolve(options), functionName: "函数\"#(lf)");
        Assert.StartsWith("#\"函数\"\"#(#)(lf)\"(", code.InvocationExpression);
        Assert.Throws<AppException>(() => ScaffoldCalendarM.Compile(options, [new("Date", "Dates"), new("date", "Year")]));
        Assert.Throws<AppException>(() => ScaffoldCalendarM.Compile(options, ScaffoldCalendarFields.Resolve(options), functionName: "bad\nname"));
        Assert.Throws<OperationCanceledException>(() => ScaffoldCalendarM.Compile(options, ScaffoldCalendarFields.Resolve(options), cancellationToken: new(true)));
    }

    /// <summary>每个字段可独立展开依赖, 只有目录标记的农历字段携带固定规则.</summary>
    [Fact]
    public void EveryCatalogFieldCompilesWithItsOwnDependencyClosure()
    {
        foreach (var field in ScaffoldCalendarFields.All)
        {
            var options = new ScaffoldCalendarOptions("full", 2024, 2024, Fields: field.Id == "Dates" ? ["Dates"] : ["Dates", field.Id]);
            var program = ScaffoldCalendarM.Compile(options, ScaffoldCalendarFields.Resolve(options));
            Assert.Equal(field.RequiresLunar, program.FunctionExpression.Contains("Binary.FromText", StringComparison.Ordinal));
            foreach (var forbidden in new[] { "File.Contents", "Web.Contents", "DateTime.LocalNow", "DateTimeZone.", "ColumnIndexes" })
                Assert.DoesNotContain(forbidden, program.FunctionExpression, StringComparison.Ordinal);
        }
    }

    /// <summary>合法大批量覆盖和最大别名数不被通用格式化的小输入边界误伤.</summary>
    [Theory]
    [InlineData(9198, "")]
    [InlineData(1900, "########################################################################################################################################################################################################")]
    [InlineData(1000, "\"\"\"\"\"\"\"\"\"\"\"\"\"\"\"\"\"\"\"\"")]
    public void AcceptedLargeOverridesFitTheProgramBudget(int count, string name)
    {
        var start = new DateOnly(2000, 1, 1);
        var overrides = Enumerable.Range(0, count).Select(index => new WorkdayOverride(start.AddDays(index).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), "假期", name)).ToArray();
        var options = new ScaffoldCalendarOptions("full", 2000, 2099, Fields: ["Dates"], Overrides: overrides);
        var columns = Enumerable.Range(0, 256).Select(index => new ScaffoldCalendarColumn("Date_" + index.ToString(CultureInfo.InvariantCulture), "Dates")).ToArray();
        var program = ScaffoldCalendarM.Compile(options, columns);
        Assert.True(Encoding.UTF8.GetByteCount(program.FunctionExpression) + Encoding.UTF8.GetByteCount(program.InvocationExpression) <= 3 * 1024 * 1024);
        Assert.Contains("Date_255", program.FunctionExpression, StringComparison.Ordinal);
        Assert.Contains("#date", program.InvocationExpression, StringComparison.Ordinal);
    }

    /// <summary>生产程序集只保留年度规则, 独立逐日预言机改由测试程序集持有.</summary>
    [Fact]
    public void LegacyDailyOracleIsNotShippedInProductionAssembly()
    {
        Assert.DoesNotContain("PbiUtils.Scaffolding.Lunar.v1", typeof(ScaffoldCalendar).Assembly.GetManifestResourceNames());
        using var stream = typeof(ScaffoldCalendarProgramTests).Assembly.GetManifestResourceStream("PbiUtils.Tests.Scaffolding.Lunar.v1");
        Assert.NotNull(stream);
        Assert.Equal(146100, stream.Length);
        Assert.Equal("1B1611C6F1A378C45EA073532126E26E7F1D0FAC5581E198A26B50B3949ED4D0", Convert.ToHexString(SHA256.HashData(stream)));
    }
    /// <summary>匹配内部函数名与默认输出步骤同名时的最终类型包装和直接返回约束.</summary>
    [GeneratedRegex(@"(?s)\]\s*,\s*(?<step>[A-Za-z][A-Za-z0-9_]*)\s*=\s*Value\.ReplaceType\(#""TypedFunction"",\s*FunctionType\)\s*in\s*\k<step>\s*$")]
    private static partial Regex TypedFunctionOutputPattern();

    /// <summary>匹配可见函数说明字段及其中用双引号转义的 M 示例.</summary>
    [GeneratedRegex("Documentation\\.Description\\s*=\\s*\"(?<value>(?:\"\"|[^\"])*)\"")]
    private static partial Regex DocumentationDescriptionPattern();

    /// <summary>按出现顺序匹配函数类型及参数类型中的全部文档字段名.</summary>
    [GeneratedRegex(@"\bDocumentation\.(?<field>[A-Za-z]+)\s*=")]
    private static partial Regex DocumentationFieldPattern();

    /// <summary>还原生成说明的 M 字符串转义, 供验证实际元数据内容.</summary>
    /// <param name="value">不含最外层引号的带转义文本.</param>
    /// <returns>函数类型文档中的原始文本.</returns>
    private static string DecodeDocumentationText(string value) =>
        value.Replace("#(lf)", "\n", StringComparison.Ordinal)
            .Replace("#(#)", "#", StringComparison.Ordinal).Replace("\"\"", "\"", StringComparison.Ordinal);

}
