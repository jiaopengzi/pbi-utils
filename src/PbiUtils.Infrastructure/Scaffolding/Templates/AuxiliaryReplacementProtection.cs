// FilePath    : pbi-utils\src\PbiUtils.Infrastructure\Scaffolding\Templates\AuxiliaryReplacementProtection.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 在确认的整表覆盖前检查将被删除的成员与仍存活的模型定义、权限及关系.

using System.Text.Json;
using System.Text.Json.Nodes;
using PbiUtils.Application.Code.Dax;
using PbiUtils.Application.Code.PowerQuery;
using PbiUtils.Application.Scaffolding;
using PbiUtils.Core;
using PbiUtils.Infrastructure.Models.Configuration;
using TOM = Microsoft.AnalysisServices.Tabular;

namespace PbiUtils.Infrastructure.Scaffolding.Templates;

internal static class AuxiliaryReplacementProtection
{
    /// <summary>只读预检整个已确认批次. 排除将被覆写的旧表达式, 保护未选中表及被保留的度量等成员.</summary>
    internal static void RequireSafe(TOM.Model model, ScaffoldTemplateQuery[] queries, Dictionary<string, TOM.Table> templates)
    {
        var selected = queries.Select(query => query.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        JsonNode? surviving = null;
        foreach (var query in queries)
        {
            var old = model.Tables.Find(query.Id);
            var source = templates.GetValueOrDefault(query.Id);
            var dropTable = old is not null && source is null;
            var columns = old?.Columns.Where(column => column is not TOM.RowNumberColumn &&
                (source?.Columns.Find(column.Name) is not { } next || !AuxiliaryTableTemplate.CanReuseColumn(column, next) || next.DataType != column.DataType))
                .ToHashSet() ?? [];
            var measures = old?.Measures.Where(measure => dropTable || source!.Columns.ContainsName(measure.Name)).ToHashSet() ?? [];
            var items = old?.CalculationGroup?.CalculationItems.Where(item => source?.CalculationGroup?.CalculationItems.ContainsName(item.Name) != true)
                .ToHashSet() ?? [];
            var oldQuery = model.Expressions.Find(query.Id);
            var checkM = oldQuery is not null && query.Kind != "query"
                || old is not null && old.Partitions.Any(part => part.Source is TOM.MPartitionSource) &&
                    (columns.Count != 0 || query.Kind != "table");
            if (!dropTable && columns.Count == 0 && measures.Count == 0 && items.Count == 0 && !checkM) continue;
            AppException Blocked(string? reference = null) => new("CONFIGURATION_AUXILIARY_CONFLICT",
                $"{query.Id} 待更换的定义仍有模型引用{(reference is null ? "" : " (" + reference + ")")}, 请先处理依赖后再覆盖", 3);
            if (old is not null)
            {
                var removedObjects = new HashSet<TOM.MetadataObject>(columns);
                removedObjects.UnionWith(measures);
                removedObjects.UnionWith(items);
                if (dropTable) removedObjects.Add(old);
                var hierarchies = old.Hierarchies.Where(hierarchy => dropTable || hierarchy.Levels.Any(level => columns.Contains(level.Column))).ToHashSet();
                removedObjects.UnionWith(hierarchies);
                if (model.Relationships.OfType<TOM.SingleColumnRelationship>().FirstOrDefault(link =>
                    columns.Contains(link.FromColumn) || columns.Contains(link.ToColumn)) is { } relationship)
                    throw Blocked("关系 " + relationship.Name);
                if (model.Roles.SelectMany(role => role.TablePermissions).Any(permission => permission.Table == old &&
                    (dropTable || permission.ColumnPermissions.Any(value => columns.Contains(value.Column))))) throw Blocked();
                if (model.Perspectives.SelectMany(perspective => perspective.PerspectiveTables).Any(view => view.Table == old &&
                    (dropTable || view.PerspectiveColumns.Any(value => columns.Contains(value.Column))
                        || view.PerspectiveHierarchies.Any(value => hierarchies.Contains(value.Hierarchy))
                        || view.PerspectiveMeasures.Any(value => measures.Contains(value.Measure))))) throw Blocked();
                foreach (var translation in model.Cultures.SelectMany(culture => culture.ObjectTranslations))
                    for (var obj = translation.Object; obj is not null; obj = obj.Parent)
                        if (removedObjects.Contains(obj)) throw Blocked();
                foreach (var column in model.Tables.SelectMany(table => table.Columns).Where(column => !columns.Contains(column)))
                    if (column.Table != old && columns.Contains(column.SortByColumn)
                        || columns.Contains(column.AlternateOf?.BaseColumn!)
                        || column.RelatedColumnDetails?.GroupByColumns.Any(group => columns.Contains(group.GroupingColumn)) == true
                        || column.Variations.Any(variation => columns.Contains(variation.DefaultColumn) || hierarchies.Contains(variation.DefaultHierarchy)))
                        throw Blocked();
            }
            surviving ??= SurvivingDefinition(model, selected, templates);
            var fields = columns.Select(column => column.Name).Concat(measures.Select(measure => measure.Name)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var itemNames = items.Select(item => item.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            Inspect(surviving);

            // 解析 SDK 可写定义, 按真实表达式语言检查. 业务绑定独立于 DAX/M 的字符串文本.
            void Inspect(JsonNode? node, string? owner = null, string? tableName = null)
            {
                if (node is JsonArray array) { foreach (var child in array) Inspect(child, owner, tableName); return; }
                if (node is not JsonObject obj) return;
                owner = Text(obj["name"]) ?? owner;
                var binding = Text(obj["table"]) ?? Text(obj["ConceptualEntity"]) ?? Text(obj["Table"]);
                if (query.Id.Equals(binding, StringComparison.OrdinalIgnoreCase) &&
                    (dropTable || fields.Contains(Text(obj["column"]) ?? Text(obj["measure"]) ?? Text(obj["ConceptualProperty"])
                        ?? Text(obj["Column"]) ?? Text(obj["Measure"]) ?? ""))) throw Blocked();
                foreach (var pair in obj)
                {
                    if (pair.Key is "annotations" or "extendedProperties") continue;
                    if (pair.Key == "linguisticMetadata" && pair.Value is JsonObject metadata && Text(metadata["content"]) is { } content)
                    {
                        try { Inspect(JsonNode.Parse(content), owner, tableName); }
                        catch (JsonException) { throw Blocked(); }
                    }
                    else if (pair.Value is not JsonObject && (pair.Key.EndsWith("expression", StringComparison.OrdinalIgnoreCase)
                        || pair.Key == "sourceColumn" && Text(obj["type"]) == "calculatedTableColumn"))
                    {
                        var expression = Text(pair.Value) ?? (pair.Value is JsonArray lines ? string.Join('\n', lines.Select(Text)) : "");
                        if (string.IsNullOrWhiteSpace(expression)) continue;
                        var m = Text(obj["kind"]) is "m" or "M" || Text(obj["type"]) is "m" or "M" ||
                            pair.Key is "sourceExpression" or "pollingExpression" && obj.ContainsKey("policyType");
                        if (m) { if (checkM && PowerQueryFormatter.MayReferenceQuery(expression, query.Id)) throw Blocked(owner); }
                        else if (Text(obj["type"]) != "query")
                        {
                            if (!DaxFormatter.TryReadMeasureReferences(expression, out var refs)) throw Blocked(owner);
                            if (refs.Any(reference => fields.Contains(reference.Name) &&
                                (reference.Table is { } qualifier ? query.Id.Equals(qualifier, StringComparison.OrdinalIgnoreCase)
                                    : tableName is null || query.Id.Equals(tableName, StringComparison.OrdinalIgnoreCase)
                                        || measures.Any(measure => measure.Name.Equals(reference.Name, StringComparison.OrdinalIgnoreCase))
                                        || model.Tables.Find(tableName)?.Columns.ContainsName(reference.Name) != true
                                        || DaxFormatter.MayReferenceTable(expression, query.Id)))) throw Blocked(owner);
                            if ((dropTable || itemNames.Count > 0) && DaxFormatter.MayReferenceTable(expression, query.Id, dropTable ? null : itemNames))
                                throw Blocked(owner);
                        }
                    }
                    else if (node == surviving && pair.Key == "tables" && pair.Value is JsonArray modelTables)
                        foreach (var candidate in modelTables) Inspect(candidate, owner, Text(candidate?["name"]));
                    else Inspect(pair.Value, owner, tableName);
                }
            }
        }
    }

    /// <summary>仅裁剪只读 JSON 扫描视图. 全批被删除和重写的旧定义不属于存活根, 保留其他模型对象原文.</summary>
    private static JsonNode SurvivingDefinition(TOM.Model model, HashSet<string> selected, Dictionary<string, TOM.Table> templates)
    {
        var definition = ModelConfigurationOwnership.Definition(model);
        if (definition["expressions"] is JsonArray expressions)
            foreach (var obj in expressions.OfType<JsonObject>().Where(obj => selected.Contains(Text(obj["name"])!)).ToArray())
                expressions.Remove(obj);
        if (definition["tables"] is not JsonArray tables) return definition;
        foreach (var table in tables.OfType<JsonObject>().Where(table => selected.Contains(Text(table["name"])!)).ToArray())
        {
            var name = selected.Single(id => id.Equals(Text(table["name"]), StringComparison.OrdinalIgnoreCase));
            if (!templates.TryGetValue(name, out var source)) { tables.Remove(table); continue; }
            table.Remove("partitions");
            table.Remove("refreshPolicy");
            table.Remove("columns");
            if (table["calculationGroup"] is JsonObject group)
            {
                if (source.CalculationGroup is null) table.Remove("calculationGroup");
                else group.Remove("calculationItems");
            }
            if (table["measures"] is JsonArray measures)
                foreach (var measure in measures.OfType<JsonObject>().Where(measure => source.Columns.ContainsName(Text(measure["name"])!)).ToArray())
                    measures.Remove(measure);
        }
        return definition;
    }

    /// <summary>读取 SDK JSON 字符串, 其他节点类型由外层继续检查.</summary>
    private static string? Text(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
}
