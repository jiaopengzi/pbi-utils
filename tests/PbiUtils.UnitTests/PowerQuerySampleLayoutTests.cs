// FilePath    : pbi-utils\tests\PbiUtils.UnitTests\PowerQuerySampleLayoutTests.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 以独立查询样例、公开 Snippets 和参考服务快照核对 M 布局与幂等性.

using System.Text.Json;
using System.Text.RegularExpressions;
using PbiUtils.Application.Code;
using PbiUtils.Application.Code.PowerQuery;
using Xunit;

namespace PbiUtils.UnitTests;

/// <summary>以固定的 M 文本验证排版, 不依赖随包 PBIP 的表名、查询内容或保存格式.</summary>
public sealed partial class PowerQuerySampleLayoutTests
{
    /// <summary>从单行恢复 CSV 分区、类型化表和嵌套转换的精确排版, 再次格式化仍逐字符一致.</summary>
    /// <param name="layout">无注释的多行基准, 保留字符串中的空格和转义.</param>
    [Theory]
    [InlineData("""
        let
          源 = Csv.Document(
            File.Contents(Path & "\订单  明细.csv"),
            [Delimiter = ",", Columns = 4, Encoding = 65001, QuoteStyle = QuoteStyle.Csv]
          ),
          提升的标题 = Table.PromoteHeaders(源, [PromoteAllScalars = true]),
          更改的类型 = Table.TransformColumnTypes(
            提升的标题,
            {
              {"F_00_自动编号", Int64.Type},
              {"F_03_下单日期", type date},
              {"F_04_送货日期", type date},
              {"F_05_销售金额", Currency.Type}
            },
            "en-US"
          )
        in
          更改的类型
        """)]
    [InlineData("""
        let
          源 = #table(
            type table [ID = Int64.Type, 小时 = text, 小时L = Int64.Type, 小时R = Int64.Type],
            List.Transform(
              {1 .. 24},
              (n) => {n, "(" & Text.From(n - 1) & "," & Text.From(n) & "]", n - 1, n}
            )
          )
        in
          源
        """)]
    [InlineData("""
        let
          dimension = #table(
            type table [Index = Int64.Type, Period = text],
            List.Transform(
              {1 .. 19},
              (n) => {
                n,
                if n < 13 then
                  "M" & Number.ToText(n, "00")
                else if n < 17 then
                  "Q" & Number.ToText(n - 12, "0")
                else if n < 19 then
                  "H" & Number.ToText(n - 16, "0")
                else
                  "FY"
              }
            )
          )
        in
          dimension
        """)]
    [InlineData("""
        let
          源 = #table(
            type table [RefreshTime = text],
            {
              {
                Text.Format(
                  "#(000021BB) #[date]",
                  [date = DateTime.LocalNow() + #duration(0, 0, 0, 0)],
                  "zh-CN"
                )
              }
            }
          )
        in
          源
        """)]
    public void CompactPartitionMatchesSampleText(string layout)
    {
        // 显式补上基准中行末逗号后的一个空格, 避免编辑器清理源码行尾时丢失.
        var expected = layout.ReplaceLineEndings("\n").Replace(",\n", ", \n", StringComparison.Ordinal);
        var compact = LiteralOrWhitespace().Replace(expected, match => match.Value[0] == '"' ? match.Value : " ");
        Assert.NotEqual(expected, compact);
        var formatter = CodeFormatting.ForOperation("format_m");
        var actual = formatter.Format(compact, default).Text;
        Assert.Equal(expected, actual);
        Assert.Equal(actual, formatter.Format(actual, default).Text);
    }

    /// <summary>逐字符核对日期调用、空表、路径参数和类型列表, 覆盖字符串内空格与注释保留.</summary>
    /// <param name="source">待排版的独立 M 查询.</param>
    /// <param name="expected">首遍和再次格式化均应得到的完整文本.</param>
    [Theory]
    [InlineData("Calendar(2022,2026,{0,1,2,3,4},{})", "Calendar(2022, 2026, {0, 1, 2, 3, 4}, {})")]
    [InlineData("let 源=#table({},{}) in 源\n// 备用", "let\n  源 = #table({}, {})\nin\n  源\n  // 备用")]
    [InlineData("""
        "C:\测试  目录\data" meta [IsParameterQuery=true,Type="Text",IsParameterQueryRequired=true]
        """, """
        "C:\测试  目录\data" meta [IsParameterQuery = true, Type = "Text", IsParameterQueryRequired = true]
        """)]
    [InlineData("let 源={type text,type number,Int32.Type,type date} in 源", "let\n  源 = {type text, type number, Int32.Type, type date}\nin\n  源")]
    public void SharedQueriesMatchExpectedLayout(string source, string expected)
    {
        var formatted = PowerQueryFormatter.Format(source);
        Assert.Equal(expected, formatted);
        Assert.Equal(formatted, PowerQueryFormatter.Format(formatted));
    }

    /// <summary>用大量日期覆盖记录跨过交互字符上限, 直接核对底层格式化器的完整输出与幂等性.</summary>
    [Fact]
    public void LargeCalendarQueryKeepsEveryRecordAndLineBreak()
    {
        const int count = 512;
        const string compact = """[Date=#date(2024,1,1),Status="假期",Description=""]""";
        const string record = """[Date = #date(2024, 1, 1), Status = "假期", Description = ""]""";
        var source = "{" + string.Join(',', Enumerable.Repeat(compact, count)) + "}";
        var expected = "{\n  " + string.Join(", \n  ", Enumerable.Repeat(record, count)) + "\n}";
        Assert.True(source.Length > CodeFormatting.MaximumTextLength);
        Assert.Equal(expected, PowerQueryFormatter.Format(source));
        Assert.Equal(expected, PowerQueryFormatter.Format(expected));
    }

    /// <summary>读取在线 API 或指定上游提交首遍即稳定的离线排版样例. 缺少资源直接失败.</summary>
    /// <param name="resource">测试程序集中的固定快照名.</param>
    /// <param name="group">快照中首遍输出样例所在的数组.</param>
    /// <returns>名称、原始输入和精确的期望文本.</returns>
    public static TheoryData<string, string, string> FirstPassExamples(string resource, string group)
    {
        using var snapshot = ReadSnapshot(resource);
        var cases = new TheoryData<string, string, string>();
        foreach (var item in snapshot.RootElement.GetProperty(group).EnumerateArray())
            cases.Add(item.GetProperty("name").GetString()!, item.GetProperty("source").GetString()!, item.GetProperty("expected").GetString()!);
        return cases;
    }

    /// <summary>逐字符核对网页 Snippets 和 API 快照的首遍排版, 再次格式化须得到相同结果.</summary>
    /// <param name="name">报告中显示的用例名称.</param>
    /// <param name="source">提交给参考服务的 M 原文, 包含公开 Snippets 的完整注释.</param>
    /// <param name="expected">参考格式化器实际生成的完整文本, 包含行末空格.</param>
    [Theory]
    [MemberData(nameof(FirstPassExamples), "Oracle", "cases")]
    [MemberData(nameof(FirstPassExamples), "Snippets", "cases")]
    public void MatchesReferenceLayout(string name, string source, string expected)
    {
        Assert.False(string.IsNullOrWhiteSpace(name));
        Assert.Equal(expected, PowerQueryFormatter.Format(source));
        Assert.Equal(expected, PowerQueryFormatter.Format(expected));
    }

    /// <summary>比较相邻注释在参数、逗号、值和 try 分支中的首遍稳定排版.</summary>
    /// <param name="name">注释的位置与形态.</param>
    /// <param name="source">原始注释及相邻表达式.</param>
    /// <param name="expected">固定上游提交第一次输出的稳定文本.</param>
    [Theory]
    [MemberData(nameof(FirstPassExamples), "CommentLayout", "firstPass")]
    public void MatchesStableFirstPassCommentLayout(string name, string source, string expected)
    {
        Assert.False(string.IsNullOrWhiteSpace(name));
        Assert.Equal(expected, PowerQueryFormatter.Format(source));
        Assert.Equal(expected, PowerQueryFormatter.Format(expected));
    }

    /// <summary>读取上游第一次排版后还会变化的注释样例, 保留首遍和稳定结果作为独立证据.</summary>
    /// <returns>名称、原文、上游首遍文本与经三遍确认的稳定文本.</returns>
    public static TheoryData<string, string, string, string> SecondPassExamples()
    {
        using var snapshot = ReadSnapshot("CommentLayout");
        var cases = new TheoryData<string, string, string, string>();
        foreach (var item in snapshot.RootElement.GetProperty("secondPass").EnumerateArray())
            cases.Add(item.GetProperty("name").GetString()!, item.GetProperty("source").GetString()!,
                item.GetProperty("first").GetString()!, item.GetProperty("expected").GetString()!);
        return cases;
    }

    /// <summary>从原文或上游首遍布局均直接收敛到相同输出, 再次格式化保持幂等.</summary>
    /// <param name="name">注释的位置与形态.</param>
    /// <param name="source">包含注释的初始 M 文本.</param>
    /// <param name="first">上游首遍输出.</param>
    /// <param name="expected">上游第二、三遍一致且保留注释正文和顺序的输出.</param>
    [Theory]
    [MemberData(nameof(SecondPassExamples))]
    public void MatchesConvergedSecondPassCommentLayout(string name, string source, string first, string expected)
    {
        Assert.False(string.IsNullOrWhiteSpace(name));
        Assert.NotEqual(first, expected);
        Assert.Equal(expected, PowerQueryFormatter.Format(source));
        Assert.Equal(expected, PowerQueryFormatter.Format(first));
        Assert.Equal(expected, PowerQueryFormatter.Format(expected));
    }

    /// <summary>调用开头的注释按原顺序位于第一个参数之前, 块注释内部的 CRLF 保留.</summary>
    [Fact]
    public void KeepsLeadingCommentsAndTheirOriginalLineEndings()
    {
        var formatted = PowerQueryFormatter.Format("f(/*first*/ /*line\r\nbreak*/1,2)");
        Assert.Matches(@"^f\(\s*/\*first\*/\s*/\*line\r\nbreak\*/\s*1,\s*2\s*\)$", formatted);
        Assert.Equal(formatted, PowerQueryFormatter.Format(formatted));
    }

    /// <summary>读出固定测试资源并独立解析为 JSON, 缺少或损坏时直接失败.</summary>
    private static JsonDocument ReadSnapshot(string name)
    {
        using var stream = typeof(PowerQuerySampleLayoutTests).Assembly.GetManifestResourceStream("PbiUtils.Tests.PowerQueryFormatting." + name)
            ?? throw new InvalidOperationException("缺少 Power Query 格式化基准: " + name);
        return JsonDocument.Parse(stream);
    }

    /// <summary>把 optional 保留为字段名之前的修饰符, 同时保护带引号和广义字段名的原文.</summary>
    /// <param name="source">包含可选字段的记录类型或表类型.</param>
    /// <param name="expected">名称、修饰符和类型均保持原有顺序的结果.</param>
    [Theory]
    [InlineData("type table [a, optional b=number]", "type table [a, optional b = number]")]
    [InlineData("type [a, optional b=number]", "type [a, optional b = number]")]
    [InlineData("type [optional #\"Two Words\"=nullable number, Value=text]", "type [optional #\"Two Words\" = nullable number, Value = text]")]
    [InlineData("type table [a, optional Base  Line=number]", "type table [a, optional Base  Line = number]")]
    public void PreservesOptionalFieldIdentity(string source, string expected)
    {
        var formatted = PowerQueryFormatter.Format(source);
        Assert.Equal(expected, formatted);
        Assert.Equal(formatted, PowerQueryFormatter.Format(formatted));
    }

    /// <summary>匹配完整 M 引号内容及外部空白, 保留示例中的转义引号和字符串内空格.</summary>
    [GeneratedRegex("\"(?:\"\"|[^\"])*\"|\\s+")]
    private static partial Regex LiteralOrWhitespace();
}
