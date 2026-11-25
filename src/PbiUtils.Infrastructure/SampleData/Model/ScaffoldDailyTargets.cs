// FilePath    : pbi-utils\src\PbiUtils.Infrastructure\SampleData\Model\ScaffoldDailyTargets.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 脚手架与模型配置复用示例目标表的日粒度列及其月源展开查询.

using PbiUtils.Application.SampleData;
using PbiUtils.Core;
using PbiUtils.Infrastructure.Code.PowerQuery;
using PbiUtils.Infrastructure.Models;
using TOM = Microsoft.AnalysisServices.Tabular;

namespace PbiUtils.Infrastructure.SampleData.Model;

/// <summary>月源 CSV 经内嵌 T06 的正式查询转换为日目标, 提供给模板度量与日期关系.</summary>
internal static class ScaffoldDailyTargets
{
    private static readonly string Name = Path.GetFileNameWithoutExtension(SampleTables.FileSaleTarget);
    internal const string RelativePath = "data/" + SampleTables.FileSaleTarget;

    /// <summary>识别由标准模拟数据拥有的 T06, 其他业务模板自己的月目标映射仍按其字段处理.</summary>
    internal static bool UsesMonthlySource(string tableName, string role) =>
        role is "sample-direct" or "sample-compatible" && tableName.Equals(Name, StringComparison.OrdinalIgnoreCase);

    /// <summary>原位安装固定日目标列和 M 查询, 保留模板额外列与引用. 重复源映射或计算列冲突时拒绝.</summary>
    /// <param name="table">新建工作区或已经核验生成归属的目标表.</param>
    /// <param name="warnings">接收无映射字段置空的说明.</param>
    internal static void Apply(TOM.Table table, List<string> warnings)
    {
        using var definition = SampleResources.LoadModel(["database", "model", "tables/" + Name]);
        var source = definition.Model.Tables[Name];
        foreach (var original in source.Columns.OfType<TOM.DataColumn>())
        {
            var existing = table.Columns.Find(original.Name);
            if (existing is not null && existing is not TOM.DataColumn)
                throw new AppException("SCAFFOLD_COLUMN_MAPPING", "同名模拟字段与模板计算列不兼容, 未发布工程", 2);
            if (existing is not TOM.DataColumn column) { column = new TOM.DataColumn { Name = original.Name }; table.Columns.Add(column); }
            column.SourceColumn = original.SourceColumn;
            column.DataType = original.DataType;
            column.SummarizeBy = original.SummarizeBy;
            column.FormatString = original.FormatString;
        }
        var names = table.Columns.OfType<TOM.DataColumn>().Select(column => column.SourceColumn).ToArray();
        if (names.Any(string.IsNullOrEmpty) || names.Distinct(StringComparer.OrdinalIgnoreCase).Count() != names.Length)
            throw new AppException("SCAFFOLD_COLUMN_MAPPING", "模板兼容字段缺少唯一源列映射, 未发布工程", 2);
        if (names.Length > source.Columns.Count)
            warnings.Add($"{table.Name}: 同名表已接入本轮模拟数据, 保留的模板额外数据列没有样例映射, 值为空");

        // 局部 Path 只绑定当前工程的固定 data 目录. 内层查询与独立示例完全相同, 分摊规则仅有一份.
        var daily = ((TOM.MPartitionSource)source.Partitions[0].Source).Expression;
        var projected = string.Join(", ", names.Select(PowerQueryLiterals.Text));
        var expression = $$"""
            let
                Path = PbiUtilsProjectRoot & "/data",
                DailyTargets = {{daily}}
            in
                Table.SelectColumns(DailyTargets, {{{projected}}}, MissingField.UseNull)
            """;
        ModelImportPartition.Set(table, expression, nativeDate: true);
    }
}
