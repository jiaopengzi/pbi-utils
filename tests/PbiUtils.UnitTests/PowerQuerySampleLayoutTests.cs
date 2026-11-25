// FilePath    : pbi-utils\tests\PbiUtils.UnitTests\PowerQuerySampleLayoutTests.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 以随包分区及上游格式化 API 快照核对 M 布局与幂等性.

using System.Text.Json;
using System.Text.RegularExpressions;
using PbiUtils.Application.Code;
using PbiUtils.Application.Code.PowerQuery;
using PbiUtils.Infrastructure.SampleData;
using TOM = Microsoft.AnalysisServices.Tabular;
using Xunit;

namespace PbiUtils.UnitTests;

/// <summary>从嵌入的 TOM 模型取得独立的期望文本, 不连接数据源.</summary>
public sealed partial class PowerQuerySampleLayoutTests
{
    /// <summary>已对齐的分区由单行恢复为模型内的精确排版, 再次格式化仍逐字符一致.</summary>
    /// <param name="table">示例模型中包含基准分区的表名. 缺表或非 M 分区时测试失败.</param>
    [Theory]
    [InlineData("D00_大区表")]
    [InlineData("D01_省份表")]
    [InlineData("D02_城市表")]
    [InlineData("T00_产品表")]
    [InlineData("T01_门店表")]
    [InlineData("T02_客户表")]
    [InlineData("T03_入库信息表")]
    [InlineData("T04_订单主表")]
    [InlineData("T05_订单子表")]
    [InlineData("T06_销售目标表")]
    [InlineData("Hour24")]
    [InlineData("MQHY")]
    [InlineData("RefreshTime")]
    public void CompactPartitionMatchesSampleText(string table)
    {
        using var database = SampleResources.LoadModel(["database", "model", "tables/" + table]);
        var partition = Assert.Single(database.Model.Tables[table].Partitions);
        var expected = Assert.IsType<TOM.MPartitionSource>(partition.Source).Expression.ReplaceLineEndings("\n");
        // 示例分区没有注释; 只压缩引号以外的空白, 连同绑定名对齐的填充一并去除.
        var compact = LiteralOrWhitespace().Replace(expected, match => match.Value[0] == '"' ? match.Value : " ");
        Assert.NotEqual(expected, compact);
        var formatter = CodeFormatting.ForOperation("format_m");
        var actual = formatter.Format(compact, default).Text;
        Assert.Equal(expected, actual);
        Assert.Equal(actual, formatter.Format(actual, default).Text);
    }

    /// <summary>其余示例分区与共享参数、类型、日期函数沿用各自源码, 验证可格式化且结果稳定.</summary>
    [Fact]
    public void FormatsOtherPartitionsAndSharedExpressionsIdempotently()
    {
        using var database = SampleResources.LoadModel();
        var expressions = database.Model.Expressions.Select(expression => expression.Expression).ToList();
        Assert.NotEmpty(expressions);
        foreach (var table in new[] { "Calendar", "Measure" })
        {
            var partition = Assert.Single(database.Model.Tables[table].Partitions);
            expressions.Add(Assert.IsType<TOM.MPartitionSource>(partition.Source).Expression);
        }
        foreach (var source in expressions)
        {
            var formatted = PowerQueryFormatter.Format(source);
            Assert.Equal(formatted, PowerQueryFormatter.Format(formatted));
        }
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

    /// <summary>独立核对参考服务默认设置下的参数分行、注释位置和字段对齐.</summary>
    /// <param name="name">报告中显示的用例名称.</param>
    /// <param name="source">公开请求中自造的 M 代码.</param>
    /// <param name="expected">服务实际返回的完整排版, 包含行末空格.</param>
    [Theory]
    [MemberData(nameof(FirstPassExamples), "Oracle", "cases")]
    public void MatchesReferenceApi(string name, string source, string expected)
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
