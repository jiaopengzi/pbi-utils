// FilePath    : pbi-utils\src\PbiUtils.Infrastructure\Models\LocalDateReportBindings.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 对齐已保存报表和在线模型之间的日期变体名称、目标及关系端点.

using System.Security.Cryptography;
using System.Text.Json;
using PbiUtils.Application.Models.Editing;
using TOM = Microsoft.AnalysisServices.Tabular;

namespace PbiUtils.Infrastructure.Models;

internal static class LocalDateReportBindings
{
    /// <summary>提取报表按表、列、变体名称绑定的日期目标. 同一列可有多个变体, 不依赖显示语言.</summary>
    internal static IEnumerable<TOM.Variation> Variations(TOM.Model model) =>
        model.Tables.SelectMany(table => table.Columns).SelectMany(column => column.Variations);

    /// <summary>摘要仅覆盖判断日期引用所需的对象, 忽略加载时自动补齐的 lineageTag 和对象枚举顺序.</summary>
    /// <returns>没有本地日期表时为 null. 不向客户端发送原始定义或借此替代完整写入基线.</returns>
    internal static string? Fingerprint(TOM.Model model)
    {
        var tables = model.Tables.Where(table => TableDeleteBatch.IsLocalDateTable(table.Name))
            .Select(table => table.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (tables.Count == 0) return null;
        var variations = Variations(model).Select(item => JsonSerializer.Serialize(new
        {
            Table = item.Column.Table.Name,
            Column = item.Column.Name,
            item.Name,
            HierarchyTable = item.DefaultHierarchy?.Table.Name,
            Hierarchy = item.DefaultHierarchy?.Name,
            ColumnTable = item.DefaultColumn?.Table.Name,
            DefaultColumn = item.DefaultColumn?.Name,
            Relationship = item.Relationship?.Name
        }));
        var links = model.Relationships.OfType<TOM.SingleColumnRelationship>()
            .Where(link => tables.Contains(link.FromTable.Name) || tables.Contains(link.ToTable.Name))
            .Select(link => JsonSerializer.Serialize(new
            {
                link.Name,
                From = link.FromTable.Name,
                FromColumn = link.FromColumn.Name,
                To = link.ToTable.Name,
                ToColumn = link.ToColumn.Name,
                link.IsActive
            }));
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new
        {
            Tables = tables.Order(StringComparer.Ordinal),
            Variations = variations.Order(StringComparer.Ordinal),
            Links = links.Order(StringComparer.Ordinal)
        });
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }
}
