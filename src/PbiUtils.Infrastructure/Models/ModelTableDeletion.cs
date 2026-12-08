// FilePath    : pbi-utils\src\PbiUtils.Infrastructure\Models\ModelTableDeletion.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 删除表前检查整批范围之外的模型绑定和表达式, 只向调用方返回对象名称.

using System.Text.Json;
using System.Text.Json.Nodes;
using PbiUtils.Application.Code.Dax;
using PbiUtils.Application.Code.PowerQuery;
using PbiUtils.Application.Models.Editing;
using PbiUtils.Core;
using PbiUtils.Infrastructure.Models.Configuration;
using TOM = Microsoft.AnalysisServices.Tabular;

namespace PbiUtils.Infrastructure.Models;

/// <summary>只读检查 SDK 可写定义. 不构造第二个操作模型, 不读取报表视觉对象或执行用户代码.</summary>
internal static class ModelTableDeletion
{
    /// <summary>整批预检通过后由原事务移除关系和表. 任一存活依赖或无法核实的绑定均拒绝整批.</summary>
    /// <param name="model">原事务持有的权威模型.</param>
    /// <param name="removed">已核实的精确删除集合, 集合内部引用随表消失.</param>
    /// <param name="links">本次随表删除的关系, 引用这些关系的其他对象仍须保护.</param>
    /// <param name="detach">仅本次精确解除的日期变体. 普通删除传 null, 保持原有保守词法检查.</param>
    /// <param name="token">只读扫描可取消, 不尝试中断同步 SDK 调用.</param>
    /// <exception cref="AppException">TABLE_REFERENCED 仅包含对象路径, 不回传公式.</exception>
    internal static void RequireSafe(TOM.Model model, HashSet<TOM.Table> removed, TOM.Relationship[] links, TOM.Variation[]? detach, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var comparer = StringComparer.OrdinalIgnoreCase;
        var targets = removed.ToDictionary(table => table.Name, comparer);
        var queries = removed.Where(table => table.Partitions.Any(partition => partition.Source is TOM.MPartitionSource))
            .Select(table => table.Name).ToHashSet(comparer);
        var measures = removed.SelectMany(table => table.Measures).ToLookup(measure => measure.Name, comparer);
        var relationships = links.ToDictionary(link => link.Name, comparer);
        var dateColumns = detach?.ToLookup(variation => variation.Column.Name, comparer);
        var references = new SortedSet<string>(StringComparer.Ordinal);
        var truncated = false;
        // 自动日期表可能只允许通过变体使用. 删除最后的来源也会破坏存活目标,
        // 不能按 LocalDateTable 或 DateTableTemplate 名称猜测归属并擅自扩大删除范围.
        var variations = model.Tables.SelectMany(table => table.Columns).SelectMany(column => column.Variations)
            .GroupBy(variation => variation.DefaultHierarchy?.Table ?? variation.DefaultColumn?.Table);
        foreach (var group in variations)
        {
            token.ThrowIfCancellationRequested();
            if (group.Key is not { ShowAsVariationsOnly: true } target || removed.Contains(target)
                || group.Any(variation => !removed.Contains(variation.Column.Table))) continue;
            foreach (var variation in group) Block(variation.Column.Table.Name, target.Name);
        }
        foreach (var role in model.Roles)
            foreach (var permission in role.TablePermissions)
                if (removed.Contains(permission.Table)) Block(permission.Table.Name, role.Name);
        foreach (var perspective in model.Perspectives)
            foreach (var view in perspective.PerspectiveTables)
                if (removed.Contains(view.Table)) Block(view.Table.Name, perspective.Name);
        foreach (var culture in model.Cultures)
            foreach (var translation in culture.ObjectTranslations)
                for (var item = translation.Object; item is not null; item = item.Parent)
                    if (item is TOM.Table table && removed.Contains(table)) Block(table.Name, culture.Name);

        var definition = ModelConfigurationOwnership.Definition(model).AsObject();
        if (detach is { Length: > 0 }) ExcludeDetachedVariations(definition, detach);
        foreach (var pair in definition)
        {
            // 关系自身两端随本批删除. 关系上的变体等外部引用仍由存活对象扫描.
            if (pair.Key is "relationships" or "annotations" or "extendedProperties") continue;
            if (pair.Key == "tables" && pair.Value is JsonArray tables)
            {
                foreach (var table in tables.OfType<JsonObject>())
                    if (!targets.ContainsKey(Text(table["name"])!)) Scan(table, "");
            }
            else Scan(pair.Value, "");
        }
        if (references.Count != 0) throw TableDeleteBatch.Referenced(references, truncated);

        // 限制一次反馈大小, 同一对象多个槽位只报告一次. 问号明确表示无法确定具体绑定.
        void Block(string target, string owner)
        {
            var line = $"- {target} ← {(owner.Length == 0 ? "Model" : owner)}";
            if (references.Count < 128) references.Add(line);
            else if (!references.Contains(line)) truncated = true;
        }

        // 同时识别表参数、限定字段和跨表未限定度量. 已知其他表的同名限定列不构成依赖.
        void CheckExpression(string? expression, bool m, string owner)
        {
            if (m && queries.Count == 0) return;
            if (expression is null) { Block("?", owner); return; }
            if (string.IsNullOrWhiteSpace(expression)) return;
            if (m)
            {
                if (!PowerQueryFormatter.TryReadQueryIdentifiers(expression, out var names, token)) Block("?", owner);
                else foreach (var name in names.Where(queries.Contains)) Block(targets[name].Name, owner);
                return;
            }
            var candidates = new HashSet<string>(comparer);
            List<(string? Table, string Column)>? hierarchies = dateColumns is null ? null : [];
            if (!DaxFormatter.TryReadModelReferences(expression, out var fields, candidates, hierarchies, token)) { Block("?", owner); return; }
            // 普通日期列仍然存在. 只有访问其层级字段才依赖变体, 未限定或无法解析的表别名按同名来源保守处理.
            if (dateColumns is not null && hierarchies is not null)
                foreach (var (table, column) in hierarchies)
                    foreach (var variation in dateColumns[column])
                        if (table is null || model.Tables.Find(table) is not { } source || source == variation.Column.Table)
                            Block((variation.DefaultHierarchy?.Table ?? variation.DefaultColumn.Table).Name, owner);
            foreach (var name in candidates)
                if (targets.TryGetValue(name, out var target)) Block(target.Name, owner);
            foreach (var (table, name) in fields)
                if (table is null || model.Tables.Find(table) is null)
                    foreach (var measure in measures[name]) Block(measure.Table.Name, owner);
        }

        // 按 SDK 槽位区分 DAX、M、原生查询及元数据. 不把说明、注解或字符串中的同名文本当作引用.
        void Scan(JsonNode? node, string owner, bool linguistic = false)
        {
            token.ThrowIfCancellationRequested();
            if (node is JsonArray array) { foreach (var child in array) Scan(child, owner, linguistic); return; }
            if (node is not JsonObject obj) return;
            if (!linguistic && Text(obj["name"]) is { } name) owner = owner.Length == 0 ? name : owner + " / " + name;
            foreach (var pair in obj)
            {
                if (pair.Value is null || pair.Key is "annotations" or "extendedProperties") continue;
                var value = Text(pair.Value);
                if (pair.Key is "table" or "baseTable" or "defaultTable" or "ConceptualEntity" or "Table"
                    && value is not null && targets.TryGetValue(value, out var target)) Block(target.Name, owner);
                if (pair.Key is "measure" or "measureName" or "defaultMeasure" && value is not null)
                    foreach (var measure in measures[value]) Block(measure.Table.Name, owner);
                if (pair.Key == "relationship" && value is not null && relationships.TryGetValue(value, out var link))
                {
                    if (removed.Contains(link.FromTable)) Block(link.FromTable.Name, owner);
                    if (removed.Contains(link.ToTable)) Block(link.ToTable.Name, owner);
                }
                if (!linguistic && pair.Key == "linguisticMetadata")
                {
                    var content = pair.Value is JsonObject metadata ? metadata["content"] : pair.Value;
                    try
                    {
                        var parsed = Text(content) is { } json ? JsonNode.Parse(json) : content;
                        if (parsed is JsonObject or JsonArray) Scan(parsed, owner, true);
                        else Block("?", owner);
                    }
                    catch (JsonException) { Block("?", owner); }
                }
                else if (!linguistic && pair.Value is not JsonObject && (pair.Key.EndsWith("expression", StringComparison.OrdinalIgnoreCase)
                    || pair.Key == "sourceColumn" && Text(obj["type"]) == "calculatedTableColumn"))
                {
                    if (Text(obj["type"]) == "query") continue;
                    var m = Text(obj["kind"]) is "m" or "M" || Text(obj["type"]) is "m" or "M"
                        || obj.ContainsKey("policyType") && pair.Key is "sourceExpression" or "pollingExpression";
                    CheckExpression(value ?? (pair.Value is JsonArray lines && lines.All(line => Text(line) is not null)
                        ? string.Join('\n', lines.Select(Text)) : null), m, owner);
                }
                else Scan(pair.Value, owner, linguistic);
            }
        }
    }

    /// <summary>仅从预检定义排除本批解除的变体. 精确匹配表、列和变体名称, 不影响同名引用.</summary>
    /// <param name="definition">独立 JSON 预检视图, 不改动 TOM 原对象.</param>
    /// <param name="detach">已按原对象关系和默认目标核实的变体.</param>
    /// <exception cref="AppException">无法在定义中核实全部变体时拒绝整批.</exception>
    private static void ExcludeDetachedVariations(JsonObject definition, TOM.Variation[] detach)
    {
        var pending = detach.Select(value => (value.Column.Table.Name, value.Column.Name, value.Name)).ToHashSet();
        foreach (var table in definition["tables"]!.AsArray().OfType<JsonObject>())
        {
            if (table["columns"] is not JsonArray columns) continue;
            foreach (var column in columns.OfType<JsonObject>())
            {
                if (column["variations"] is not JsonArray variations) continue;
                foreach (var variation in variations.OfType<JsonObject>().ToArray())
                    if (pending.Remove((Text(table["name"])!, Text(column["name"])!, Text(variation["name"])!)))
                        variations.Remove(variation);
            }
        }
        if (pending.Count != 0) throw new AppException("TABLE_RELATIONSHIP_UNSUPPORTED", "模型包含无法安全核验端点的关系, 未删除表", 3);
    }

    /// <summary>只接受 SDK 字符串, 不把嵌套对象或数组格式化为可见名称.</summary>
    private static string? Text(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
}
