// FilePath    : pbi-utils\src\PbiUtils.Infrastructure\Models\LocalDateVariations.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 按 TOM 对象身份区分自动日期变体的配套关系与必须保留的独立关系.

using PbiUtils.Application.Models.Editing;
using TOM = Microsoft.AnalysisServices.Tabular;

namespace PbiUtils.Infrastructure.Models;

/// <summary>仅在当前模型对象有效期内使用. 展示和执行各自重新识别, 不跨会话复用判断.</summary>
internal sealed class LocalDateVariations
{
    private readonly Dictionary<TOM.Relationship, TOM.Table?> companions = [];
    private readonly List<(TOM.Variation Variation, TOM.Table Target)> bindings = [];

    /// <summary>按列扫描变体. 同一关系有任一不匹配的引用时, 整条关系保留.</summary>
    /// <param name="model">当前读取或写入上下文持有的模型.</param>
    /// <param name="token">写入预检期间允许取消, 不修改任何对象.</param>
    internal LocalDateVariations(TOM.Model model, CancellationToken token = default)
    {
        // 常规快照也经过此路径. 没有匹配表时无需遍历全模型的列和变体.
        if (!model.Tables.Any(table => TableDeleteBatch.IsLocalDateTable(table.Name))) return;
        foreach (var table in model.Tables)
        {
            token.ThrowIfCancellationRequested();
            foreach (var variation in table.Columns.SelectMany(column => column.Variations))
            {
                var target = Target(variation);
                if (target is not null) bindings.Add((variation, target));
                if (variation.Relationship is not { } link) continue;
                if (companions.TryGetValue(link, out var previous) && previous != target) target = null;
                companions[link] = target;
            }
        }
    }

    /// <summary>仅返回可随目标解除的配套关系所属表. 未引用、跨日期表或有歧义时返回 null.</summary>
    internal TOM.Table? CompanionTarget(TOM.Relationship link) => companions.GetValueOrDefault(link);

    /// <summary>在解除任何变体之前核实整个名单, 仅返回存活列上指向本批目标的绑定.</summary>
    /// <param name="removed">已核实的精确日期表集合.</param>
    /// <param name="links">任一端涉及本批目标的全部关系, 包括非活动关系.</param>
    /// <exception cref="PbiUtils.Core.AppException">存在独立关系时列出端点并拒绝整批.</exception>
    internal TOM.Variation[] RequireRemovable(HashSet<TOM.Table> removed, TOM.Relationship[] links)
    {
        TableDeleteBatch.RequireNoRelationships(links.Where(link => CompanionTarget(link) is not { } target || !removed.Contains(target))
            .Select(link => link is TOM.SingleColumnRelationship single
                ? (link.FromTable.Name, single.FromColumn.Name, link.ToTable.Name, single.ToColumn.Name)
                : (link.FromTable.Name, "?", link.ToTable.Name, "?")));
        return [.. bindings.Where(binding => removed.Contains(binding.Target) && !removed.Contains(binding.Variation.Column.Table))
            .Select(binding => binding.Variation)];
    }

    /// <summary>默认层级和默认列须指向同一日期表. 若有关系, 必须连接变体所属列与目标表.</summary>
    /// <returns>精确目标或 null. 不凭名称后缀、注解、关系方向或活动标志推断归属.</returns>
    private static TOM.Table? Target(TOM.Variation variation)
    {
        var date = variation.DefaultHierarchy?.Table ?? variation.DefaultColumn?.Table;
        if (date is null || !TableDeleteBatch.IsLocalDateTable(date.Name)
            || variation.DefaultColumn is { } column && column.Table != date) return null;
        if (variation.Relationship is null) return date;
        // 两端都是日期表时无法将关系归于单一目标, 自关联也保留.
        if (variation.Relationship is not TOM.SingleColumnRelationship link
            || TableDeleteBatch.IsLocalDateTable(variation.Column.Table.Name)) return null;
        var matches = link.FromColumn == variation.Column && link.ToTable == date
            || link.ToColumn == variation.Column && link.FromTable == date;
        return matches ? date : null;
    }
}
