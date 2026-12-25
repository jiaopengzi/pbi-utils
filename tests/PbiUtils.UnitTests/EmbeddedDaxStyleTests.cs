// FilePath    : pbi-utils\tests\PbiUtils.UnitTests\EmbeddedDaxStyleTests.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 用独立 DAX 输入和产品生成的度量核对字面量、TMDL 持久化和变量命名.

using System.Text.RegularExpressions;
using PbiUtils.Application.Calendar.TimeIntelligence;
using PbiUtils.Application.Code.Dax;
using Xunit;
using TOM = Microsoft.AnalysisServices.Tabular;

namespace PbiUtils.UnitTests;

/// <summary>格式化规则只约束工具生成的代码, 不把手工维护的报表当作格式基准.</summary>
public sealed partial class EmbeddedDaxStyleTests
{
    /// <summary>验证含引号、注释符号、重复文本及多行 SVG 的 DAX 在排版后保持全部字面量及顺序.</summary>
    [Fact]
    public void FormattingPreservesEveryBusinessLiteral()
    {
        const string source = """
            VAR Svg="<svg xmlns=""http://www.w3.org/2000/svg"">
              <text>  // -- /* */  </text>
            </svg>"
            // "注释" 不参与计算
            VAR Result=IF([Value]>0,Svg&" 业务键 "&FORMAT([Value],"#,0.00")," 业务键 ")
            RETURN Result
            """;
        var formatted = DaxFormatter.FormatMeasure(source);
        Assert.NotEqual(source, formatted.TrimStart());
        var original = Literals(source);
        Assert.Equal(4, original.Length);
        Assert.Equal(original, Literals(formatted));
        Assert.Equal(formatted, DaxFormatter.FormatMeasure(formatted));

        static string[] Literals(string text) => [.. LiteralOrCommentPattern().Matches(text)
            .Where(match => match.Value[0] == '"').Select(match => match.Value)];
    }

    /// <summary>Calendar 与内置函数同名, 即使仅有字母也必须保留表标识符引号.</summary>
    [Fact]
    public void ReservedTableNameRetainsRequiredQuotes()
    {
        using var database = new TOM.Database { Name = "quoted-table", CompatibilityLevel = 1606, Model = new TOM.Model() };
        database.Model.Tables.Add(new TOM.Table { Name = "Calendar" });
        var mirror = new TOM.Table { Name = "Mirror" };
        mirror.Partitions.Add(new TOM.Partition { Name = "Mirror", Source = new TOM.CalculatedPartitionSource { Expression = DaxFormatter.Format("'Calendar'") } });
        database.Model.Tables.Add(mirror);
        using var reopened = TOM.JsonSerializer.DeserializeDatabase(TOM.JsonSerializer.SerializeDatabase(database));
        var partition = Assert.Single(reopened.Model.Tables["Mirror"].Partitions);
        Assert.Equal("'Calendar'", Assert.IsType<TOM.CalculatedPartitionSource>(partition.Source).Expression);
    }

    /// <summary>通过 TOM 序列化及回读独立模型, 保证 Desktop 定义头与正文分行且首行顶格.</summary>
    /// <param name="source">原始常量、函数或变量表达式.</param>
    [Theory]
    [InlineData("\"作者\"")]
    [InlineData("SUM('订单'[金额])")]
    [InlineData("VAR Amount=SUM('订单'[金额]) VAR Result=Amount*2 RETURN Result")]
    public void MeasureBodiesPersistDefinitionHeaderLineBreak(string source)
    {
        using var database = new TOM.Database { Name = "format", CompatibilityLevel = 1606, Model = new TOM.Model() };
        var table = new TOM.Table { Name = "指标" };
        database.Model.Tables.Add(table);
        var body = DaxFormatter.FormatMeasure(source);
        table.Measures.Add(new TOM.Measure { Name = "结果", Expression = body });
        var directory = Directory.CreateTempSubdirectory("pbi-format-");
        try
        {
            TOM.TmdlSerializer.SerializeDatabaseToFolder(database, directory.FullName);
            using var saved = TOM.TmdlSerializer.DeserializeDatabaseFromFolder(directory.FullName);
            var expression = Assert.Single(saved.Model.Tables["指标"].Measures).Expression;
            Assert.Matches(@"^\n\S", expression);
            Assert.Equal(body, expression);
            Assert.Equal(body, DaxFormatter.FormatMeasure(expression));
        }
        finally { directory.Delete(true); }
    }

    /// <summary>对独立生成的期间度量检查 Long 布局、PascalCase 变量及最终返回值.</summary>
    [Fact]
    public void GeneratedExpressionsFollowSharedStyle()
    {
        var generated = ScaffoldTimeIntelligence.Generate("销售", new("日期", "日期", "指标", ["销售"],
            [.. ScaffoldTimeIntelligence.Templates.Select(t => t.Id)]));
        Assert.NotEmpty(generated);
        foreach (var measure in generated)
        {
            Assert.Equal(measure.Expression, DaxFormatter.FormatMeasure(measure.Expression));
            var active = LiteralOrCommentPattern().Replace(measure.Expression, " ");
            var variables = VariableDeclarationPattern().Matches(active);
            foreach (Match variable in variables)
                Assert.Matches("^[A-Z][A-Za-z0-9]*$", variable.Groups[1].Value);
            if (variables.Count > 0) Assert.Matches(@"\bRETURN\s+Result\s*$", active);
        }
    }

    /// <summary>跳过注释和转义标识符, 使字符串内部的引号和注释标记保持原样.</summary>
    [GeneratedRegex("\"(?:\"\"|[^\"])*\"|'(?:''|[^'])*'|\\[(?:\\]\\]|[^\\]])*\\]|//[^\\r\\n]*|--[^\\r\\n]*|/\\*[\\s\\S]*?\\*/")]
    private static partial Regex LiteralOrCommentPattern();

    /// <summary>提取活动 VAR 声明.</summary>
    [GeneratedRegex(@"\bVAR\s+([A-Za-z_]\w*)", RegexOptions.IgnoreCase)]
    private static partial Regex VariableDeclarationPattern();
}
