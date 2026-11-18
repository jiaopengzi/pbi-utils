// FilePath    : pbi-utils\tests\PbiUtils.UnitTests\ScaffoldCalendarMTests.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 检查自包含M编译边界与字段映射, 真实M执行由隔离Desktop验收覆盖.

using PbiUtils.Application.Code.PowerQuery;
using PbiUtils.Application.Calendar;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using PbiUtils.Application;
using PbiUtils.Application.Scaffolding;
using PbiUtils.Core;
using Xunit;

namespace PbiUtils.UnitTests;

/// <summary>编译契约测试不冒充真实Power Query引擎执行.</summary>
public sealed class ScaffoldCalendarMTests
{
    /// <summary>宿主必须提前拒绝M独立函数不接受的不可见别名.</summary>
    [Fact]
    public void BomAliasIsRejectedBeforePublishing()
    {
        var options = new ScaffoldCalendarOptions("full", 2024, 2024, Fields: ["Dates"]);
        Assert.Throws<AppException>(() => ScaffoldCalendarM.Compile(options, [new("\uFEFFDates", "Dates")]));
    }
    /// <summary>百年输出仍是短函数, 仅315字节农历年规则且没有全日期行或外部读取.</summary>
    [Fact]
    public void CenturyCompilesToSelfContainedFunction()
    {
        var options = new ScaffoldCalendarOptions("full", 2000, 2099);
        var program = ScaffoldCalendarM.Compile(options, ScaffoldCalendarFields.Resolve(options));
        var code = program.FunctionExpression;
        Assert.True((long)Encoding.UTF8.GetByteCount(code) + Encoding.UTF8.GetByteCount(program.InvocationExpression) <= PowerQueryFormatter.MaximumOutputBytes);
        var singleYear = options with { EndYear = options.StartYear };
        Assert.Equal(ScaffoldCalendarM.Compile(singleYear, ScaffoldCalendarFields.Resolve(singleYear)).FunctionExpression, code);
        Assert.Contains("List.Dates(First", code, StringComparison.Ordinal);
        Assert.Contains("type date", code, StringComparison.Ordinal);
        foreach (var forbidden in new[] { "File.Contents", "Folder.", "Web.Contents", "DateTime.LocalNow", "DateTimeZone.", "#table(", "__LUNAR__", "__FIELDS__", "__TYPES__" })
            Assert.DoesNotContain(forbidden, code, StringComparison.Ordinal);
        var resource = ScaffoldCalendar.GetLunarYearData();
        Assert.Equal(315, resource.Length);
        Assert.Equal("93E54D4A49576BEF30BA1C595013DFFC0A7465BF46B995DD3372E4C2B48F3432", Convert.ToHexString(SHA256.HashData(resource)));
        Assert.Contains(Convert.ToBase64String(resource), code, StringComparison.Ordinal);
        resource[0] = 0;
        Assert.Equal((byte)'L', ScaffoldCalendar.GetLunarYearData()[0]);
    }

    /// <summary>输出绑定保留多别名, 目录排序稳定, 不把名称内容解释成M.</summary>
    [Fact]
    public void ExistingAliasesAndTextEscapesArePreserved()
    {
        var options = new ScaffoldCalendarOptions("full", 2024, 2024, Fields: ["Dates", "Status"], NumberedColumns: false,
            Overrides: [new("2024-01-01", "假期", "引号\"与#(lf)")]);
        var code = ScaffoldCalendarM.Compile(options, [new("状态", "Status"), new("日期\"#(lf)", "Dates"), new("旧日期", "Dates")]).FunctionExpression;
        Assert.Contains("\"日期\"\"#(#)(lf)\"", code, StringComparison.Ordinal);
        Assert.Contains("\"旧日期\"", code, StringComparison.Ordinal);
        Assert.Contains("Status = \"假期\", Description = \"引号\"\"与#(#)(lf)\"", ScaffoldCalendarM.Compile(options, ScaffoldCalendarFields.Resolve(options)).InvocationExpression, StringComparison.Ordinal);
        Assert.True(code.IndexOf("\"旧日期\"", StringComparison.Ordinal) < code.IndexOf("\"状态\"", StringComparison.Ordinal));
        var values = ScaffoldCalendar.GenerateFields(options, ["Dates", "Dates", "Status"]);
        Assert.Equal(["2024-01-01", "2024-01-01", "假期"], values.Rows[0]);
    }

    /// <summary>不同字段输入顺序、工作周顺序、覆盖顺序与系统区域不改变编译结果.</summary>
    [Fact]
    public void EquivalentParametersCompileDeterministically()
    {
        var options = new ScaffoldCalendarOptions("full", 2024, 2024, Fields: ["Status", "Dates", "Year"], Workdays: [6, 0],
            Overrides: [new("2024-03-01", "补班", ""), new("2024-01-01", "假期", "假")]);
        var first = ScaffoldCalendarM.Compile(options, ScaffoldCalendarFields.Resolve(options));
        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("ar-SA");
            var reordered = options with { Fields = ["Dates", "Year", "Status"], Workdays = [0, 6], Overrides = [.. options.Overrides!.Reverse()] };
            Assert.Equal(first, ScaffoldCalendarM.Compile(reordered, ScaffoldCalendarFields.Resolve(reordered)));
        }
        finally { CultureInfo.CurrentCulture = previous; }
    }

    /// <summary>实际输出中的农历依赖独立校验, 不因用户只选公历而忽略锁定的旧农历列.</summary>
    [Fact]
    public void ActualMappingEnforcesLunarBoundsAndNames()
    {
        var options = new ScaffoldCalendarOptions("full", 1900, 1900, Fields: ["Dates"]);
        Assert.Contains("PbiUtilsCalendar(1900, 1900", ScaffoldCalendarM.Compile(options, [new("Dates", "Dates")]).InvocationExpression, StringComparison.Ordinal);
        Assert.Throws<AppException>(() => ScaffoldCalendarM.Compile(options, [new("Dates", "Dates"), new("Lunar", "LunarYear")]));
        Assert.Throws<AppException>(() => ScaffoldCalendarM.Compile(options, [new("Dates", "Dates"), new("dates", "Day")]));
        Assert.Throws<AppException>(() => ScaffoldCalendarM.Compile(options, [new("非法\n列", "Dates")]));
        Assert.Throws<AppException>(() => ScaffoldCalendarM.Compile(options, [new("未知", "Bad")]));
    }

    /// <summary>五种覆盖状态遵循用户选择, 不重新解释为默认工作周的状态.</summary>
    [Fact]
    public void CustomWorkweekKeepsExplicitOverrideMeanings()
    {
        var options = new ScaffoldCalendarOptions("full", 2024, 2024, Fields: ["Dates", "Status"], NumberedColumns: false, Workdays: [6],
            Overrides: [new("2024-01-01", "补班", ""), new("2024-01-07", "假期", ""), new("2024-01-08", "周末", ""),
                new("2024-01-09", "工作日", ""), new("2024-01-14", "调休", "")]);
        var data = ScaffoldCalendar.Generate(options);
        Assert.Equal("补班", data.Rows[0][1]);
        Assert.Equal("调休", data.Rows[1][1]);
        Assert.Equal("假期", data.Rows[6][1]);
        Assert.Equal("周末", data.Rows[7][1]);
        Assert.Equal("工作日", data.Rows[8][1]);
        Assert.Equal("调休", data.Rows[13][1]);
        Assert.Equal("工作日", data.Rows[20][1]);
    }

    /// <summary>直接传入的覆盖描述保留用户提交的首尾空格.</summary>
    [Fact]
    public void OverrideDescriptionsKeepOriginalText()
    {
        var options = new ScaffoldCalendarOptions("full", 2024, 2024, Fields: ["Dates", "Description"], Overrides: [new("2024-01-01", "假期", " 公司假期 ")]);
        Assert.Equal(["2024-01-01", " 公司假期 "], ScaffoldCalendar.Generate(options).Rows[0]);
        Assert.Contains(" 公司假期 ", ScaffoldCalendarM.Compile(options, ScaffoldCalendarFields.Resolve(options)).InvocationExpression, StringComparison.Ordinal);
    }

    /// <summary>两位年份可与完整年份同时生成, 函数仍使用四参数调用.</summary>
    [Fact]
    public void ShortYearFieldsKeepTheOriginalYearFieldsInTheSameDefinition()
    {
        var options = new ScaffoldCalendarOptions("full", 2026, 2026, Fields: ["Dates", "YearMonthM", "YearMonth", "YearQuarterQ", "YearQuarter", "Year", "LunarYear",
            "YearMonthMShort", "YearMonthShort", "YearQuarterQShort", "YearQuarterShort", "YearShort", "LunarYearShort"]);
        var program = ScaffoldCalendarM.Compile(options, ScaffoldCalendarFields.Resolve(options));
        Assert.Equal("PbiUtilsCalendar(2026, 2026, {0, 1, 2, 3, 4}, {})", program.InvocationExpression);
        Assert.Contains("Pad(y, 4)", program.FunctionExpression, StringComparison.Ordinal);
        Assert.Contains("Pad(shortYear, 2)", program.FunctionExpression, StringComparison.Ordinal);
        Assert.Contains("Number.Mod(y, 100)", program.FunctionExpression, StringComparison.Ordinal);
        Assert.Contains("y * 100 + m", program.FunctionExpression, StringComparison.Ordinal);
        Assert.Contains("y * 100 + q", program.FunctionExpression, StringComparison.Ordinal);
        Assert.Contains("shortYear * 100 + m", program.FunctionExpression, StringComparison.Ordinal);
        Assert.Contains("shortYear * 100 + q", program.FunctionExpression, StringComparison.Ordinal);
        Assert.Contains("Number.Mod(lm[Year], 100)", program.FunctionExpression, StringComparison.Ordinal);
        Assert.DoesNotContain("春节", program.FunctionExpression, StringComparison.Ordinal);
    }

    /// <summary>缩写位于对应完整字段之后, 编号连续且多别名保留相对次序.</summary>
    [Theory]
    [InlineData("YearWeek", 12, "dayWeek")]
    [InlineData("YearMonthM", 19, "monthYear")]
    [InlineData("YearMonth", 22, "monthYear")]
    [InlineData("YearQuarterQ", 26, "monthYear")]
    [InlineData("YearQuarter", 28, "monthYear")]
    [InlineData("YearHalf", 32, "monthYear")]
    [InlineData("Year", 34, "monthYear")]
    [InlineData("LunarYear", 70, "lunar")]
    public void ShortYearFieldsFollowFullFieldsWithSequentialNumbers(string fullField, int fullNumber, string group)
    {
        var shortField = fullField + "Short";
        var catalog = ScaffoldCalendarFields.All.ToArray();
        var position = Array.FindIndex(catalog, field => field.Id == fullField);
        Assert.Equal(fullNumber, catalog[position].Number);
        var adjacent = catalog[position + 1];
        Assert.Equal(shortField, adjacent.Id);
        Assert.Equal(fullNumber + 1, adjacent.Number);
        Assert.Equal(group, adjacent.Group);
        Assert.Equal(catalog[position].DataType, adjacent.DataType);
        var options = new ScaffoldCalendarOptions("full", 2024, 2024, Fields: [shortField, "Status", "Dates", fullField]);
        var expected = group == "lunar" ? new[] { "Dates", "Status", fullField, shortField } : ["Dates", fullField, shortField, "Status"];
        Assert.Equal(expected, ScaffoldCalendarFields.Resolve(options).Select(column => column.Field));

        var program = ScaffoldCalendarM.Compile(options, [new("Short label", shortField), new("First full label", fullField),
            new("Status value", "Status"), new("Second full label", fullField), new("Date value", "Dates")]);
        var code = program.FunctionExpression;
        var date = code.IndexOf("\"Date value\"", StringComparison.Ordinal);
        var first = code.IndexOf("\"First full label\"", StringComparison.Ordinal);
        var second = code.IndexOf("\"Second full label\"", StringComparison.Ordinal);
        var shortened = code.IndexOf("\"Short label\"", StringComparison.Ordinal);
        var status = code.IndexOf("\"Status value\"", StringComparison.Ordinal);
        Assert.True(date >= 0 && date < first && first < second && second < shortened);
        Assert.True(group == "lunar" ? date < status && status < first : shortened < status);
    }
}
