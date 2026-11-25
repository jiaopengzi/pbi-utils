// FilePath    : pbi-utils\tests\PbiUtils.UnitTests\SampleModelAssert.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 核对各生成入口最终写入的示例 CSV 分区绑定与带引号字段的读取方式.

using TOM = Microsoft.AnalysisServices.Tabular;
using Xunit;

namespace PbiUtils.UnitTests;

internal static class SampleModelAssert
{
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
