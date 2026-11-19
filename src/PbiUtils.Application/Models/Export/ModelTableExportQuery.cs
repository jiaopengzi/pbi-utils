// FilePath    : pbi-utils\src\PbiUtils.Application\Models\Export\ModelTableExportQuery.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 根据已核验模型表名和可见列生成完整导出或模型侧抽样的固定 DAX 查询.

using PbiUtils.Application.Code.Dax;
using PbiUtils.Core;

namespace PbiUtils.Application.Models.Export;

/// <summary>仅从已核验模型结构生成固定单表查询, 不接受自由查询文本.</summary>
public static class ModelTableExportQuery
{
    /// <summary>通过 SELECTCOLUMNS 排除内部行号并保留原表重复行, 转义标识符和别名后使用共享 long 布局.</summary>
    /// <param name="table">权威快照中的实际表与列.</param>
    /// <param name="rowLimit">无排序模型侧抽样上限, null表示全部行.</param>
    /// <param name="cancellationToken">生成入口、逐列投影和共享排版期间检查取消; 不返回部分查询.</param>
    /// <returns>仅投影指定表实体列的 long DAX 查询, 不受交互式格式化容量限制.</returns>
    /// <exception cref="AppException">表没有可导出的实体列, 行数上限无效或查询无法安全排版.</exception>
    /// <exception cref="OperationCanceledException">调用方在生成开始前或生成过程中取消.</exception>
    public static string Create(TableInfo table, int? rowLimit = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var columns = table.Columns.Where(column =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            return column.Kind != "RowNumber";
        }).ToArray();
        cancellationToken.ThrowIfCancellationRequested();
        if (columns.Length == 0) throw new AppException("EXPORT_TABLE_EMPTY", "该表没有可导出的数据列", 3);
        var name = DaxIdentifiers.Table(table.Name);
        var projections = string.Join(",", columns.Select(column =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            // 文本别名与方括号标识符分别编码, 不把实际列名解释为 DAX 片段.
            var alias = column.Name.Replace("\"", "\"\"", StringComparison.Ordinal);
            var reference = name + DaxIdentifiers.Member(column.Name);
            return $"""
                "{alias}",{reference}
                """;
        }));
        cancellationToken.ThrowIfCancellationRequested();
        // 名称转义仍由固定模板负责; 复用 long 规划但保留合法大模型投影原有的查询容量.
        return DaxFormatter.FormatGeneratedQuery($"""EVALUATE SELECTCOLUMNS({Source(name, rowLimit)},{projections})""", cancellationToken);
    }

    /// <summary>有限Service直接查询实际数据列, 不依赖可能缺失的字段架构或引入去重.</summary>
    /// <param name="table">权威模型精确表名, 不接受查询正文.</param>
    /// <param name="rowLimit">正整数抽样上限, null表示全部行; 无排序且不保证重复运行稳定.</param>
    /// <param name="cancellationToken">生成入口和共享排版期间检查取消; 不返回部分查询.</param>
    /// <returns>模型侧限制的固定 long EVALUATE 查询, 所有实际字段由数据游标读取.</returns>
    /// <exception cref="AppException">行数上限不是正整数或查询无法安全排版.</exception>
    /// <exception cref="OperationCanceledException">调用方在生成开始前或生成过程中取消.</exception>
    public static string Create(string table, int? rowLimit = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return DaxFormatter.FormatGeneratedQuery($"""EVALUATE {Source(DaxIdentifiers.Table(table), rowLimit)}""", cancellationToken);
    }

    /// <summary>生成待统一排版的源表或 SAMPLE, 不增加业务排序、分组或去重.</summary>
    /// <param name="name">已完成 DAX 标识符转义的实际表名.</param>
    /// <param name="rowLimit">正整数抽样上限, null保持完整表路径.</param>
    /// <returns>仅由安全名称与固定参数构成的源表表达式; 不限制合法模型名的总长度.</returns>
    /// <exception cref="AppException">行数上限不是正整数.</exception>
    private static string Source(string name, int? rowLimit)
    {
        if (rowLimit is <= 0) throw new AppException("VALIDATION_ERROR", "导出参数无效");
        // 实际SDK要求至少三个参数; 固定标量0满足语法, 不选择业务排序列或承诺稳定/均匀抽样.
        return rowLimit is { } limit
            ? $"""SAMPLE({limit.ToString(System.Globalization.CultureInfo.InvariantCulture)},{name},0)"""
            : name;
    }
}
