// FilePath    : pbi-utils\src\PbiUtils.Infrastructure\Scaffolding\Templates\ScaffoldTemplateQueryWriter.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 在新建工程和连接模型中写入固定辅助项, 校验覆写授权和保留既有对象引用.

using System.Text.Json;
using PbiUtils.Application.Calendar.TimeIntelligence;
using PbiUtils.Application.Scaffolding;
using PbiUtils.Core;
using PbiUtils.Infrastructure.Models;
using PbiUtils.Infrastructure.Models.Configuration;
using PbiUtils.Infrastructure.SampleData.Model;
using TOM = Microsoft.AnalysisServices.Tabular;

namespace PbiUtils.Infrastructure.Scaffolding.Templates;

/// <summary>在调用方持有的 staging 或专属 TOM 会话内应用选中的辅助项, 提交及失败回滚由外层负责.</summary>
internal static class ScaffoldTemplateQueryWriter
{
    /// <summary>先验证整批对象与现有引用, 再原位更新所选定义. 不执行业务数据源.</summary>
    /// <param name="model">本轮独占的候选模型.</param>
    /// <param name="selected">固定目录 ID. 空选择保留原模型.</param>
    /// <param name="builtin">新建流程已验证内置模板身份.</param>
    /// <param name="groups">M 项可选分组映射, 缺键沿用目录, 空串移除分组.</param>
    /// <param name="allowOverwrite">关联模型请求的独立覆写确认. 新建流程使用 null 保留原模板保护.</param>
    /// <param name="unitMarker">Unit 在度量名称中搜索的字面子串, 缺省使用模板标记.</param>
    /// <param name="calendarTable">新建流程明确选中的日期表, null 时从实际模型识别.</param>
    /// <param name="dwmqhyMarkers">DWMQHY 在度量值名称中匹配的三种字面标记.</param>
    /// <param name="dwmqhyDate">DWMQHY 显式选择的日期表与日期列.</param>
    /// <exception cref="AppException">输入无效、缺少确认或不能完整保留原对象引用.</exception>
    internal static void Apply(TOM.Model model, string[]? selected, bool builtin, IReadOnlyDictionary<string, string>? groups = null,
        bool? allowOverwrite = null, string? unitMarker = null, string? calendarTable = null, DwmqhyMarkers? dwmqhyMarkers = null,
        DwmqhyDate? dwmqhyDate = null)
    {
        ScaffoldTemplateQueries.ValidateSelection(selected, groups, unitMarker, dwmqhyMarkers, dwmqhyDate);
        if (selected is not { Length: > 0 }) return;
        var queries = ScaffoldTemplateQueries.All.Where(query => selected.Contains(query.Id, StringComparer.Ordinal)).ToArray();
        var tables = ScaffoldSampleModel.CloneAuxiliaries([.. queries.Where(query => query.Kind == "table").Select(query => query.Id)]);
        var priorities = model.Tables.Where(table => table.CalculationGroup is not null)
            .Select(table => table.CalculationGroup.Precedence).ToHashSet();
        var collisions = new List<string>();
        var conflictCode = allowOverwrite.HasValue ? "CONFIGURATION_AUXILIARY_CONFLICT" : "SCAFFOLD_OBJECT_CONFLICT";
        foreach (var query in queries)
        {
            var target = model.Tables.Find(query.Id);
            var expression = model.Expressions.Find(query.Id);
            if (model.Tables.Where(table => table != target).SelectMany(table => table.Partitions).Any(partition =>
                partition.Source is TOM.MPartitionSource && partition.Name.Equals(query.Id, StringComparison.OrdinalIgnoreCase)))
                throw new AppException(conflictCode, $"{query.Id} 与其他表的 M 分区同名, 请先处理命名冲突", 2);
            if (!allowOverwrite.HasValue && (target is not null || expression is not null &&
                !(builtin && query.Kind != "calculationGroup" && expression.Kind == TOM.ExpressionKind.M)))
                throw new AppException(conflictCode, $"{query.Id} 与模板现有表或查询同名", 2);
            if (query.Kind == "calculationGroup")
                tables.Add(query.Id, AuxiliaryTableTemplate.CreateCalculationGroup(model, query, conflictCode, unitMarker, priorities,
                    selected, calendarTable, dwmqhyMarkers, dwmqhyDate));
            if (target is not null || expression is not null && !builtin) collisions.Add(query.Id);
        }
        if (collisions.Count > 0 && allowOverwrite != true)
            throw new AppException(allowOverwrite == false ? "CONFIGURATION_AUXILIARY_REPLACEMENT_APPROVAL_REQUIRED" : conflictCode,
                "需要确认覆写已有辅助项: " + string.Join(", ", collisions), 2);

        if (allowOverwrite == true && collisions.Count > 0)
            AuxiliaryReplacementProtection.RequireSafe(model, queries, tables);
        var queryOrder = queries.Any(query => query.Kind != "calculationGroup" || model.Annotations.ContainsName("PBI_QueryOrder") &&
            (model.Expressions.ContainsName(query.Id) || model.Tables.Find(query.Id)?.Partitions.Any(part => part.Source is TOM.MPartitionSource) == true))
            ? AppendQueryOrder(model, queries, conflictCode) : null;
        var lineage = new AuxiliaryLineage(model);
        foreach (var query in queries)
        {
            var expression = model.Expressions.Find(query.Id);
            if (query.Kind != "query" && expression is not null) model.Expressions.Remove(expression);
            if (query.Kind == "calculationGroup")
            {
                model.DiscourageImplicitMeasures = true;
                ApplyTable(model, tables[query.Id], lineage, null, null);
                continue;
            }
            var folder = groups?.GetValueOrDefault(query.Id) ?? query.QueryGroup;
            TOM.QueryGroup? group = null;
            if (folder.Length > 0)
            {
                group = model.QueryGroups.Find(folder);
                if (group is null) { group = new TOM.QueryGroup { Folder = folder }; model.QueryGroups.Add(group); }
            }
            if (query.Kind == "table")
            {
                ApplyTable(model, tables[query.Id], lineage, query.Expression, group);
                continue;
            }
            if (model.Tables.Find(query.Id) is { } oldTable) model.Tables.Remove(oldTable);
            if (expression is null)
            {
                expression = new TOM.NamedExpression
                {
                    Name = query.Id,
                    Kind = TOM.ExpressionKind.M,
                    LineageTag = lineage.Reserve(null, "pbi-utils/template-query/v1/" + query.Id)
                };
                model.Expressions.Add(expression);
            }
            expression.Kind = TOM.ExpressionKind.M;
            expression.Expression = query.Expression;
            expression.QueryGroup = group;
            if (expression.Annotations.Find("PBI_ResultType") is { } resultType) resultType.Value = "Table";
            else expression.Annotations.Add(new TOM.Annotation { Name = "PBI_ResultType", Value = "Table" });
        }
        if (queryOrder is not null)
        {
            if (model.Annotations.Find("PBI_QueryOrder") is { } annotation) annotation.Value = queryOrder;
            else model.Annotations.Add(new TOM.Annotation { Name = "PBI_QueryOrder", Value = queryOrder });
        }
    }

    /// <summary>新增时复用完整模板, 覆写时保留原表、列及分区引用. 只对新建表签发完整生成归属.</summary>
    private static void ApplyTable(TOM.Model model, TOM.Table source, AuxiliaryLineage lineage, string? m, TOM.QueryGroup? group)
    {
        var target = model.Tables.Find(source.Name);
        var created = target is null;
        var owned = target is not null && ModelConfigurationOwnership.IsOwned(target, target.Annotations);
        if (target is null)
        {
            target = source;
            target.LineageTag = lineage.Reserve(target.LineageTag, target.Name);
            foreach (var column in target.Columns) column.LineageTag = lineage.Reserve(column.LineageTag, target.Name + "/" + column.Name);
            if (m is not null) target.Partitions.Clear();
            model.Tables.Add(target);
        }
        else AuxiliaryTableTemplate.Merge(target, source, lineage);
        if (m is not null)
        {
            target.ExcludeFromModelRefresh = false;
            ModelImportPartition.Set(target, m);
            target.Partitions[0].Mode = TOM.ModeType.Import;
            target.Partitions[0].QueryGroup = group;
        }
        if (created || owned) ModelConfigurationOwnership.Mark(target, target.Annotations, includeChildren: created);
    }

    /// <summary>在写模型前核验原顺序并生成追加结果, 保留用户成员; 损坏元数据在修改候选前拒绝.</summary>
    /// <param name="model">尚未更改的私有候选模型.</param>
    /// <param name="queries">本次已通过命名冲突检查的固定查询.</param>
    /// <param name="conflictCode">由创建或连接配置入口选定的冲突代码.</param>
    /// <returns>保留原成员的查询顺序 JSON; 损坏原值抛出稳定冲突错误.</returns>
    private static string AppendQueryOrder(TOM.Model model, ScaffoldTemplateQuery[] queries, string conflictCode)
    {
        var annotation = model.Annotations.Find("PBI_QueryOrder");
        List<string> order;
        try { order = annotation is null ? [] : JsonSerializer.Deserialize<List<string>>(annotation.Value) ?? throw new JsonException(); }
        catch (JsonException) { throw new AppException(conflictCode, "模板查询顺序元数据无效, 未覆盖", 2); }
        if (order.Any(string.IsNullOrWhiteSpace)) throw new AppException(conflictCode, "模板查询顺序元数据无效, 未覆盖", 2);
        foreach (var query in queries)
        {
            if (query.Kind == "calculationGroup") order.RemoveAll(name => name.Equals(query.Id, StringComparison.OrdinalIgnoreCase));
            else if (!order.Contains(query.Id, StringComparer.OrdinalIgnoreCase)) order.Add(query.Id);
        }
        return JsonSerializer.Serialize(order);
    }
}
