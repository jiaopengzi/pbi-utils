// FilePath    : pbi-utils\tests\PbiUtils.UnitTests\TmdlFormatterTests.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 核验 TMDL 布局、嵌入 M、原样表达式和真实计算组元数据回读.

using System.Text;
using Microsoft.AnalysisServices.Tabular.Serialization;
using PbiUtils.Application.Code.Dax;
using PbiUtils.Application.Code.PowerQuery;
using PbiUtils.Application.Code.Tmdl;
using PbiUtils.Application.Scaffolding;
using PbiUtils.Core;
using Xunit;
using TOM = Microsoft.AnalysisServices.Tabular;

namespace PbiUtils.UnitTests;

/// <summary>使用格式化输出和 TOM 内存回读校验结构、代码和引用.</summary>
public sealed class TmdlFormatterTests
{
    /// <summary>对象、命名引用和标量属性只调整结构空白, 名称内的符号和说明保持.</summary>
    [Fact]
    public void FormatsDeclarationAndReferenceWithoutChangingEscapes()
    {
        const string input = "table   'A'' : = B'\r\n    /// Keep  description.\r\n    column   'X = 1'\r\n        sortByColumn :   'Column:  2'\r\n        formatString:  \" 0 ; 00 \"";
        const string expected = "table 'A'' : = B'\r\n\t/// Keep  description.\r\n\tcolumn 'X = 1'\r\n\t\tsortByColumn: 'Column:  2'\r\n\t\tformatString: \" 0 ; 00 \"";
        Assert.Equal(expected, TmdlFormatter.Format(input));
        Assert.Equal(expected, TmdlFormatter.Format(expected));
    }

    /// <summary>在明确的 M 分区中复用共享 M 格式化器; 真实 TOM 回读保留多行字符串的内部空白.</summary>
    [Fact]
    public void FormatsPartitionMWithMultilineLiteralAndKeepsNativeQueryOpaque()
    {
        const string m = "let a=\"first\r\n  next\",b=a in b";
        const string source = "table T\r\n    partition T = m\r\n        mode: import\r\n        source =\r\n            let a=\"first\r\n              next\",b=a in b";
        var result = TmdlFormatter.Format(source);
        using var database = ParseTable(result, "T");
        var expression = Assert.IsType<TOM.MPartitionSource>(database.Model.Tables["T"].Partitions["T"].Source).Expression;
        Assert.Equal(PowerQueryFormatter.Format(m).ReplaceLineEndings("\n"), expression.ReplaceLineEndings("\n"));
        Assert.Equal(result, TmdlFormatter.Format(result));
        const string native = "table T\n\tpartition T = query\n\t\tsource =\n\t\t\tSELECT  'a:b = c'\n\t\t\t  FROM T";
        Assert.Equal(native, TmdlFormatter.Format(native));
    }

    /// <summary>通过 TOM 回读分区中的嵌套 let、注释和可选字段, 核对每个内部空格及换行.</summary>
    /// <param name="m">本轮差异对应的原始 M 源码.</param>
    /// <param name="expected">回读后应保留的完整 M 正文, 包含仅有缩进的空行.</param>
    [Theory]
    [InlineData("let x=try let a=5 in a otherwise 2 in x", "let\n  x = try\n    \n      let\n        a = 5\n      in\n        a\n  otherwise\n    2\nin\n  x")]
    [InlineData("f(1, /*inline*/ 2)", "f(1,  /*inline*/2)")]
    [InlineData("f(1, // inline comment\n2)", "f(1,  // inline comment\n2)")]
    [InlineData("type table [a, optional b=number]", "type table [a, optional b = number]")]
    public void PreservesPartitionLayoutThroughTom(string m, string expected)
    {
        const string indent = "\t\t\t\t";
        var source = "table T\n\tpartition T = m\n\t\tsource =\n" + indent + m.Replace("\n", "\n" + indent, StringComparison.Ordinal);
        var formatted = TmdlFormatter.Format(source);
        using var database = ParseTable(formatted, "T");
        var partition = Assert.IsType<TOM.MPartitionSource>(database.Model.Tables["T"].Partitions["T"].Source);
        Assert.Equal(expected, partition.Expression.ReplaceLineEndings("\n"));
        Assert.Equal(formatted, TmdlFormatter.Format(formatted));
    }

    /// <summary>单行命名 M 可展开为多行, 分组属性仍归属原对象且再次格式化稳定.</summary>
    [Fact]
    public void FormatsInlineNamedMAndKeepsFollowingProperty()
    {
        const string input = "expression   Helper=let x=1,y=x+2 in y\n    kind : m";
        var formatted = TmdlFormatter.Format(input);
        Assert.Contains("expression Helper = ```\n\t\tlet\n\t\t  x = 1, \n", formatted, StringComparison.Ordinal);
        Assert.EndsWith("\n\tkind: m", formatted, StringComparison.Ordinal);
        Assert.Equal(formatted, TmdlFormatter.Format(formatted));
    }

    /// <summary>两种选择表达式都是带独立动态格式的计算组子对象; 缩进回退后两个表达式分别绑定.</summary>
    [Fact]
    public void PreservesSelectionExpressionsAndTheirDynamicFormats()
    {
        const string input = """
            table T
                calculationGroup
                    noSelectionExpression =
                            VAR FirstSelectedAmount=SUMX(T,1+2) VAR SelectedResult=FirstSelectedAmount+1 RETURN SelectedResult
                        formatStringDefinition = "no"
                    multipleOrEmptySelectionExpression =
                            VAR FirstSelectedAmount=SUMX(T,3+4) VAR SelectedResult=FirstSelectedAmount+2 RETURN SelectedResult
                        formatStringDefinition = "multiple"
            """;
        var formatted = TmdlFormatter.Format(input);
        using var before = ParseTable(input, "T");
        using var after = ParseTable(formatted, "T");
        var original = before.Model.Tables["T"].CalculationGroup;
        var result = after.Model.Tables["T"].CalculationGroup;
        foreach (var (source, actual) in new[]
        {
            (original.NoSelectionExpression, result.NoSelectionExpression),
            (original.MultipleOrEmptySelectionExpression, result.MultipleOrEmptySelectionExpression),
        })
        {
            Assert.Contains('\n', actual.Expression);
            Assert.Equal(DaxFormatter.Format(source.Expression).ReplaceLineEndings("\n"), actual.Expression.ReplaceLineEndings("\n"));
            Assert.Equal(source.FormatStringDefinition.Expression, actual.FormatStringDefinition?.Expression);
        }
        Assert.Equal(formatted, TmdlFormatter.Format(formatted));
    }

    /// <summary>显式 expression 属性由其父对象决定语言, 包括有独立属性的分区 source 对象.</summary>
    [Fact]
    public void FormatsExplicitExpressionsAccordingToTheirOwningObject()
    {
        const string input = """
            table T
                measure X
                    expression = SUMX(T,1+2)
                partition Import = m
                    source
                        expression = let x=1 in x
            expression Shared
                expression = let x=1,y=2 in x+y
            """;
        var formatted = TmdlFormatter.Format(input);
        using var before = ParseTable(input, "T");
        using var after = ParseTable(formatted, "T");
        var table = after.Model.Tables["T"];
        Assert.Equal(DaxFormatter.Format(before.Model.Tables["T"].Measures["X"].Expression), table.Measures["X"].Expression);
        var partitionSource = Assert.IsType<TOM.MPartitionSource>(table.Partitions["Import"].Source);
        Assert.Equal(PowerQueryFormatter.Format("let x=1 in x").ReplaceLineEndings("\n"), partitionSource.Expression.ReplaceLineEndings("\n"));
        Assert.Equal(PowerQueryFormatter.Format(before.Model.Expressions["Shared"].Expression).ReplaceLineEndings("\n"),
            after.Model.Expressions["Shared"].Expression.ReplaceLineEndings("\n"));
        Assert.Equal(formatted, TmdlFormatter.Format(formatted));
    }

    /// <summary>多行 M 和逐字 JSON 均在默认值之后保留独立子属性; JSON 的内部空白不参与代码格式化.</summary>
    [Fact]
    public void PreservesPartitionSourceAttributesAndLinguisticContentType()
    {
        const string input = """
            table T
                partition P = m
                    source =
                            let x=1 in x
                        attributes: keep
            cultureInfo 'en-US'
                linguisticMetadata =
                        {
                           "Tag" : "keep   me"
                        }
                    contentType: json
            """;
        var formatted = TmdlFormatter.Format(input);
        using var before = ParseTable(input, "T");
        using var after = ParseTable(formatted, "T");
        var partition = Assert.IsType<TOM.MPartitionSource>(after.Model.Tables["T"].Partitions["P"].Source);
        Assert.Equal("keep", partition.Attributes);
        Assert.Equal(PowerQueryFormatter.Format("let x=1 in x").ReplaceLineEndings("\n"), partition.Expression.ReplaceLineEndings("\n"));
        var original = before.Model.Cultures["en-US"].LinguisticMetadata;
        var actual = after.Model.Cultures["en-US"].LinguisticMetadata;
        Assert.Equal(original.Content, actual.Content);
        Assert.Equal(original.ContentType, actual.ContentType);
        Assert.Equal(formatted, TmdlFormatter.Format(formatted));
    }

    /// <summary>反引号表达式的换行、空行、缩进和尾部空格完整保留, 限界符内的声明样文本不参与布局.</summary>
    [Fact]
    public void PreservesVerbatimFencesIncludingOutdentedLines()
    {
        const string block = "            \"a\r\n    table   Fake  \r\n\r\n            x\"\r\n            ```";
        const string source = "table   T\r\n    measure   Name= ```\r\n" + block + "\r\n        formatString:  #,0";
        var result = TmdlFormatter.Format(source);
        Assert.Contains(block, result, StringComparison.Ordinal);
        Assert.Equal(result, TmdlFormatter.Format(result));
        using var before = ParseTable(source, "T");
        using var after = ParseTable(result, "T");
        Assert.Equal(before.Model.Tables["T"].Measures["Name"].Expression, after.Model.Tables["T"].Measures["Name"].Expression);
    }

    /// <summary>普通表达式以 TOM 的有效行内容为准, 显式逐字围栏则保留字符串内的行末空白.</summary>
    /// <param name="verbatim">是否使用原有逐字围栏.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PreservesDaxAndPartitionStringsThroughTom(bool verbatim)
    {
        var fence = verbatim ? " ```" : "";
        var source = $"table T\n\tmeasure M ={fence}\n\t\t\t\"a  \t\u00a0\r\n\t\t\tb\"\n"
            + (verbatim ? "\t\t\t```\n" : "") + "\t\tformatString: 0.00\n"
            + $"\tpartition T = m\n\t\tmode: import\n\t\tsource ={fence}\n"
            + "\t\t\t\tlet Text = \"a  \t\u00a0\r\n\t\t\t\tb\" in #table({\"Text\"}, {{Text}})\n"
            + (verbatim ? "\t\t\t\t```\n" : "");
        using var before = ParseTable(source, "T");
        var formatted = TmdlFormatter.Format(source);
        using var after = ParseTable(formatted, "T");
        var original = before.Model.Tables["T"];
        var result = after.Model.Tables["T"];

        var literal = verbatim ? "\"a  \t\u00a0\nb\"" : "\"a\nb\"";
        Assert.Equal(literal, original.Measures["M"].Expression.ReplaceLineEndings("\n"));
        Assert.Equal(literal, result.Measures["M"].Expression.ReplaceLineEndings("\n"));
        Assert.Equal("0.00", result.Measures["M"].FormatString);
        var m = Assert.IsType<TOM.MPartitionSource>(original.Partitions["T"].Source).Expression;
        var formattedM = Assert.IsType<TOM.MPartitionSource>(result.Partitions["T"].Source).Expression;
        Assert.Contains(literal, m.ReplaceLineEndings("\n"), StringComparison.Ordinal);
        Assert.Equal((verbatim ? m : PowerQueryFormatter.Format(m)).ReplaceLineEndings("\n"), formattedM.ReplaceLineEndings("\n"));
        Assert.Equal(formatted, TmdlFormatter.Format(formatted));
    }

    /// <summary>普通正文共享外层空格时允许不同内部缩进, 并保留后续度量属性的绑定.</summary>
    /// <param name="firstIndent">正文首行的原始缩进.</param>
    /// <param name="followingIndent">正文后续行的原始缩进.</param>
    /// <param name="literalIndent">TOM 读取后应留在字符串内的空白.</param>
    [Theory]
    [InlineData("            ", "        \t", "\t")]
    [InlineData("         \t", "            ", "   ")]
    public void PreservesTomBodyWithMixedInnerIndentationAndFollowingProperties(string firstIndent, string followingIndent, string literalIndent)
    {
        var source = $"table T\n    measure M =\n{firstIndent}VAR X = \"a\n{followingIndent}b\"\n{followingIndent}RETURN X\n        formatString: 0.00\n        isHidden";
        using var before = ParseTable(source, "T");
        var formatted = TmdlFormatter.Format(source);
        using var after = ParseTable(formatted, "T");
        var original = before.Model.Tables["T"].Measures["M"];
        var result = after.Model.Tables["T"].Measures["M"];

        Assert.Contains($"\"a\n{literalIndent}b\"", original.Expression, StringComparison.Ordinal);
        Assert.Equal(original.Expression, result.Expression);
        Assert.Equal("0.00", result.FormatString);
        Assert.True(result.IsHidden);
        Assert.Equal(formatted, TmdlFormatter.Format(formatted));
    }

    /// <summary>使用实际嵌入资源验证所有计算项、格式、列、分区和引用绑定完整等价.</summary>
    [Fact]
    public void UnitRoundTripsThroughTomAndPreservesTheTemplateMarker()
    {
        using var stream = typeof(ScaffoldTemplateQueries).Assembly.GetManifestResourceStream("PbiUtils.Scaffolding.Unit.tmdl")!;
        using var reader = new StreamReader(stream);
        // 使用等价的非规范声明, 即便嵌入资源本身已经规范化也能验证真实的布局变换.
        var source = reader.ReadToEnd().Replace("table Unit", "table   Unit", StringComparison.Ordinal);
        var formatted = TmdlFormatter.Format(source);
        using var original = ParseTable(source, "Unit");
        using var reparsed = ParseTable(formatted, "Unit");
        Assert.NotEqual(source, formatted);
        Assert.Equal(TOM.JsonSerializer.SerializeObject(original.Model.Tables["Unit"]), TOM.JsonSerializer.SerializeObject(reparsed.Model.Tables["Unit"]));
        Assert.Equal(formatted, TmdlFormatter.Format(formatted));
        Assert.Contains("""FIND ( ".单位" & ".", MeasureName & ".", 1, 0 )""", formatted, StringComparison.Ordinal);
    }

    /// <summary>未闭合名称和表达式围栏拒绝整次格式化, 取消优先于内容校验.</summary>
    [Fact]
    public void RejectsBrokenBoundariesAndCancellation()
    {
        Assert.Equal("TMDL_FORMAT_INVALID", Assert.Throws<AppException>(() => TmdlFormatter.Format("table 'broken")).Code);
        Assert.Equal("TMDL_FORMAT_INVALID", Assert.Throws<AppException>(() => TmdlFormatter.Format("measure M = ```\n\t1")).Code);
        Assert.Equal("DAX_FORMAT_INVALID", Assert.Throws<AppException>(() => TmdlFormatter.Format("measure M = VAR x=1")).Code);
        Assert.Equal("measure M = [A] = 1", TmdlFormatter.Format("measure M = [A]=1"));
        Assert.ThrowsAny<OperationCanceledException>(() => TmdlFormatter.Format("", new CancellationToken(true)));
    }

    /// <summary>同宽正文行即使没有共同物理缩进也属于同一表达式, 字面量中的空格仍保留.</summary>
    [Fact]
    public void KeepsAllPayloadIndentationWithoutACommonBodyPrefix()
    {
        const string input = "table T\n\tmeasure X =\n\t\t\t\"first\n            second\"\n\t\tisHidden";
        using var before = ParseTable(input, "T");
        var formatted = TmdlFormatter.Format(input);
        using var after = ParseTable(formatted, "T");
        var original = before.Model.Tables["T"].Measures["X"];
        var result = after.Model.Tables["T"].Measures["X"];
        Assert.Contains("            second", original.Expression, StringComparison.Ordinal);
        Assert.Equal(original.Expression, result.Expression);
        Assert.True(result.IsHidden);
        Assert.Equal(formatted, TmdlFormatter.Format(formatted));
    }

    /// <summary>未围栏表达式相对首行回退时 TOM 读取下一个属性; 冒号后的双引号仅影响本行标量.</summary>
    [Fact]
    public void LeavesOutdentedPropertiesOutsideTheDefaultExpression()
    {
        const string input = "table T\n\tmeasure X =\n\t\t\t   1\n\t\t\tformatString :  \"a\n\t\t\tisHidden";
        using var before = ParseTable(input, "T");
        var formatted = TmdlFormatter.Format(input);
        using var after = ParseTable(formatted, "T");
        Assert.Equal("1", after.Model.Tables["T"].Measures["X"].Expression);
        Assert.Equal("\"a", after.Model.Tables["T"].Measures["X"].FormatString);
        Assert.True(after.Model.Tables["T"].Measures["X"].IsHidden);
        Assert.Equal(TOM.JsonSerializer.SerializeObject(before.Model.Tables["T"]), TOM.JsonSerializer.SerializeObject(after.Model.Tables["T"]));
        Assert.Equal(formatted, TmdlFormatter.Format(formatted));
    }

    /// <summary>块注释只属于嵌入表达式; 处于声明层时明确拒绝, 不将后面的正文当作元数据.</summary>
    [Fact]
    public void RejectsHostBlockCommentsAndKeepsMultilineDaxTokens()
    {
        Assert.Equal("TMDL_FORMAT_INVALID", Assert.Throws<AppException>(() => TmdlFormatter.Format("table T\n/* text\ninside */")).Code);
        const string source = "table T\n    measure X =\n            \"line\r\n               table  Fake\" /* a\r\n              b */\n        formatString: #,0";
        var formatted = TmdlFormatter.Format(source);
        using var before = ParseTable(source, "T");
        using var after = ParseTable(formatted, "T");
        foreach (var database in new[] { before, after })
        {
            var expression = database.Model.Tables["T"].Measures["X"].Expression;
            Assert.Contains("\"line\n   table  Fake\"", expression, StringComparison.Ordinal);
            Assert.Contains("/* a\n  b */", expression, StringComparison.Ordinal);
        }
        Assert.Equal(formatted, TmdlFormatter.Format(formatted));
    }

    /// <summary>把单个表文档交给 TOM 解析成独立内存数据库, 无文件或服务依赖.</summary>
    private static TOM.Database ParseTable(string source, string name)
    {
        var context = MetadataSerializationContext.Create(MetadataSerializationStyle.Tmdl);
        using var reader = new StringReader(source);
        context.ReadFromDocument("tables/" + name, reader, Encoding.UTF8);
        var database = new TOM.Database { CompatibilityLevel = 1606, Model = new TOM.Model() };
        context.UpdateModel(database.Model);
        return database;
    }
}
