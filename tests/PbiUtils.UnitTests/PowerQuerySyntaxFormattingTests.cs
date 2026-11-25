// FilePath    : pbi-utils\tests\PbiUtils.UnitTests\PowerQuerySyntaxFormattingTests.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 验证 M 的范围、字段名、类型及跨 section 表达式按原语法排版.

using PbiUtils.Application.Code.PowerQuery;
using PbiUtils.Core;
using Xunit;

namespace PbiUtils.UnitTests;

public sealed class PowerQuerySyntaxFormattingTests
{
    /// <summary>从紧凑的合法 M 排出规范短式, 第二次格式化保留相同的标识符、运算符和字面量.</summary>
    [Theory]
    [InlineData("{1+2..10-1,.5..1.5}", "{1 + 2 .. 10 - 1, .5 .. 1.5}")]
    [InlineData("[1EUR=7][1EUR]", "[1EUR = 7][1EUR]")]
    [InlineData("[1each=1e+3][1each]", "[1each = 1e+3][1each]")]
    [InlineData("[1EUR  amount=7][1EUR  amount]", "[1EUR  amount = 7][1EUR  amount]")]
    [InlineData("{1E2,1e-2,1.25E+3}", "{1E2, 1e-2, 1.25E+3}")]
    [InlineData("(x as function) as null=>...", "(x as function) as null => ...")]
    [InlineData("type table [A,optional B=nullable number]", "type table [A, optional B = nullable number]")]
    [InlineData("#\"Sales Area\"!#\"Get Sales\"(1)", "#\"Sales Area\"!#\"Get Sales\"(1)")]
    [InlineData("[Documentation.Name=\"Sales\"] section Sales;shared Total=1;", "[Documentation.Name = \"Sales\"]\nsection Sales;\n  shared Total = 1;")]
    [InlineData("[] section Empty;", "[]\nsection Empty;")]
    [InlineData("[A={1,[B=null]},Note=true] // header\nsection S; [Doc=\"Total\"] /* member */ shared T=1;",
        "[A = {1, [B = null]}, Note = true] // header\nsection S;\n  [Doc = \"Total\"] /* member */ shared T = 1;")]
    public void PreservesValidPowerQuerySyntax(string source, string expected)
    {
        var formatted = PowerQueryFormatter.Format(source);
        Assert.Equal(expected, formatted);
        Assert.Equal(formatted, PowerQueryFormatter.Format(formatted));
    }

    /// <summary>字段声明和读取允许 quoted 标识符内含换行, 两处均逐字保留名称内部空白.</summary>
    [Fact]
    public void PreservesMultilineQuotedFieldName()
    {
        const string name = "#\"First\r\n  Second\"";
        var formatted = PowerQueryFormatter.Format($"[{name}=1][{name}]");
        Assert.Equal(3, formatted.Split(name, StringSplitOptions.None).Length);
        Assert.Equal(formatted, PowerQueryFormatter.Format(formatted));
    }

    /// <summary>连续字段读取、调用和可选项目选择保持原始顺序, 长链重复格式化仍得到完整结果.</summary>
    [Fact]
    public void PreservesChainedFieldAndItemSelections()
    {
        var steps = string.Concat(Enumerable.Repeat("[Next](){0}?", 256));
        var formatted = PowerQueryFormatter.Format("Source" + steps);
        Assert.Equal("Source" + string.Concat(Enumerable.Repeat("\n  [Next]\n  ()\n  {0}?", 256)), formatted);
        Assert.Equal(formatted, PowerQueryFormatter.Format(formatted));
    }

    /// <summary>范围只在列表项中有意义, 不把残缺范围或混用的字段名格式化为成功结果.</summary>
    [Theory]
    [InlineData("1..3")]
    [InlineData("1e")]
    [InlineData("1E+")]
    [InlineData("1EUR")]
    [InlineData("f(1..3)")]
    [InlineData("{1..2..3}")]
    [InlineData("[#\"First\" Second = 1]")]
    [InlineData("[Field] section S;")]
    [InlineData("[A={1,SomeFunction()}] section S;")]
    public void RejectsMalformedRangeAndFieldSyntax(string source)
    {
        var error = Assert.Throws<AppException>(() => PowerQueryFormatter.Format(source));
        Assert.Equal("M_FORMAT_INVALID", error.Code);
    }
}
