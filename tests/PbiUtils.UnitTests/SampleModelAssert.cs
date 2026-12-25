// FilePath    : pbi-utils\tests\PbiUtils.UnitTests\SampleModelAssert.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 核对示例 CSV 分区、源度量定义及可映射关系在各生成入口的实际输出.

using PbiUtils.Application.Calendar;
using PbiUtils.Application.Calendar.TimeIntelligence;
using PbiUtils.Infrastructure.Calendar;
using TOM = Microsoft.AnalysisServices.Tabular;
using Xunit;

namespace PbiUtils.UnitTests;

internal static class SampleModelAssert
{
    /// <summary>确定性选择普通度量用于同名测试, 排除需要计算组或示例函数的定义, 优先使用能区分大小写的名称.</summary>
    /// <param name="source">本轮内嵌样例模型.</param>
    /// <returns>由源模型持有的度量, 无可用候选时失败.</returns>
    internal static TOM.Measure ConflictMeasure(TOM.Model source) => source.Tables["Measure"].Measures
        .Where(measure => !DwmqhyCalculationGroup.Tooltips.ContainsKey(measure.Name)
            && !measure.Expression.Contains(DwmqhyCalculationGroup.Id, StringComparison.OrdinalIgnoreCase)
            && !source.Functions.Any(function => measure.Expression.Contains(function.Name, StringComparison.OrdinalIgnoreCase)))
        .OrderByDescending(measure => measure.Name.Any(char.IsAsciiLetter))
        .ThenBy(measure => measure.Expression.Length)
        .ThenBy(measure => measure.Name, StringComparer.Ordinal)
        .First();

    /// <summary>对照当次源定义核对正文与格式. 仅统一 TOM 文档的行结束符, 保留多行表达式内的空白.</summary>
    /// <param name="source">样例中的原度量.</param>
    /// <param name="actual">生成工程中未经显式覆盖的度量.</param>
    internal static void CopiedMeasure(TOM.Measure source, TOM.Measure actual)
    {
        Assert.Equal(source.Name, actual.Name);
        Assert.Equal(source.Expression.ReplaceLineEndings("\n"), actual.Expression.ReplaceLineEndings("\n"));
        Assert.Equal(source.DataCategory, actual.DataCategory);
        Assert.Equal(source.FormatString, actual.FormatString);
        Assert.Equal(source.FormatStringDefinition?.Expression.ReplaceLineEndings("\n"),
            actual.FormatStringDefinition?.Expression.ReplaceLineEndings("\n"));
    }

    /// <summary>按请求中的日期字段选集核对源关系的实际端点、活动状态和方向, 缺项或重复绑定时失败.</summary>
    /// <param name="source">本轮源模型.</param>
    /// <param name="actual">从工程回读的模型.</param>
    /// <param name="calendar">当前使用的日期表名、选集和编号选项.</param>
    /// <returns>源关系中无法映射到输出字段的数量, 供核对省略提示.</returns>
    internal static int Relationships(TOM.Model source, TOM.Model actual, ScaffoldCalendarOptions calendar)
    {
        var dateFields = ScaffoldCalendarFields.Resolve(calendar).ToDictionary(item => item.Field, item => item.Name, StringComparer.OrdinalIgnoreCase);
        var sourceFields = ScaffoldCalendarWriter.ReadMapping(source.Tables["Calendar"]).ToDictionary(item => item.Name, item => item.Field);
        var dateTable = actual.Tables[calendar.TableName];
        var relations = actual.Relationships.OfType<TOM.SingleColumnRelationship>().ToArray();
        Assert.NotEmpty(relations);
        var skipped = 0;
        foreach (var original in source.Relationships.OfType<TOM.SingleColumnRelationship>())
        {
            var from = Map(original.FromColumn);
            var to = Map(original.ToColumn);
            if (from is null || to is null) { skipped++; continue; }
            var relation = Assert.Single(relations, item => item.FromColumn == from && item.ToColumn == to);
            Assert.Equal(original.IsActive, relation.IsActive);
            Assert.Equal(original.CrossFilteringBehavior, relation.CrossFilteringBehavior);
        }
        Assert.Equal(source.Relationships.OfType<TOM.SingleColumnRelationship>().Count() - skipped, actual.Relationships.Count);
        return skipped;

        TOM.Column? Map(TOM.Column column) => column.Table.Name == "Calendar" && column is TOM.DataColumn data
            ? dateFields.TryGetValue(sourceFields[data.SourceColumn], out var name) ? dateTable.Columns[name] : null
            : actual.Tables.Find(column.Table.Name)?.Columns.Find(column.Name);
    }

    /// <summary>按预期源文件逐表检查实际落盘分区. 缺表、绑定到另一文件或不支持引号内换行时断言失败.</summary>
    /// <param name="model">从已生成工程重新读取的模型.</param>
    /// <param name="sourceFiles">该入口应在模型中导入的示例 CSV 文件名.</param>
    internal static void CsvPartitions(TOM.Model model, IEnumerable<string> sourceFiles)
    {
        foreach (var file in sourceFiles)
        {
            var table = model.Tables[Path.GetFileNameWithoutExtension(file)];
            var source = Assert.IsType<TOM.MPartitionSource>(Assert.Single(table.Partitions).Source);
            Assert.Contains(file, source.Expression, StringComparison.Ordinal);
            Assert.Matches(@"\bQuoteStyle\s*=\s*QuoteStyle\.Csv\b", source.Expression);
        }
    }
}
