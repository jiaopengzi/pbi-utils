// FilePath    : pbi-utils\src\PbiUtils.Infrastructure\Projects\ReportMeasureReferences.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 按表和度量身份同步 PBIR 查询、筛选、排序、条件格式与书签中的度量引用.

using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using PbiUtils.Core;
using PbiUtils.Infrastructure.Models;

namespace PbiUtils.Infrastructure.Projects;

/// <summary>仅处理结构化度量表达式和由这些表达式确定的查询引用, 不搜索替换报表文本.</summary>
public static class ReportMeasureReferences
{
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;

    /// <summary>在已核验的增强报表 definition 清单内选择能包含度量表达式的文件, 不用于确定路径权限.</summary>
    internal static bool IsReferenceFile(string path)
    {
        var file = Path.GetFileName(path);
        return Names.Equals(file, "report.json") || Names.Equals(file, "page.json") || Names.Equals(file, "visual.json")
            || file.EndsWith(".bookmark.json", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>模型根可与入口目录相同, 但不能把报表文件解释为模型定义或反过来.</summary>
    /// <param name="model">已核实的本地语义模型根目录.</param>
    /// <param name="definition">同一工程的增强 PBIR 定义目录.</param>
    /// <exception cref="AppException">两个定义目录重叠, 不能证明写入范围.</exception>
    internal static void RequireSeparateDefinition(string model, string definition)
    {
        if (ChangeWorkspaceFiles.Inside(Path.Combine(model, "definition"), definition) || ChangeWorkspaceFiles.Inside(definition, model))
            throw new AppException("UNSAFE_PROJECT_PATH", "报表定义与模型目录重叠, 未同步度量引用", 3);
    }

    /// <summary>按同一次模型修改的实际前后绑定更新一份 PBIR 定义, 不读取文件或执行提交.</summary>
    /// <param name="source">完整的 UTF-8 JSON 对象或数组, 可带 BOM.</param>
    /// <param name="changes">来自同一模型操作上下文的改名、跨表移动和移除集合.</param>
    /// <param name="token">解析及遍历期间的取消令牌.</param>
    /// <returns>仅修改已绑定词元的新字节数组. 无需修改时返回原数组.</returns>
    /// <exception cref="AppException">报表仍使用待删度量, 或无法安全确定受影响的绑定.</exception>
    public static byte[] Rewrite(byte[] source, ReportMeasureChanges changes, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (changes.Renames.Count == 0 && changes.Removed.Count == 0) return source;
        var start = source.AsSpan().StartsWith(Encoding.UTF8.Preamble) ? Encoding.UTF8.Preamble.Length : 0;
        try
        {
            var root = JsonNode.Parse(source.AsSpan(start), documentOptions: new() { AllowDuplicateProperties = false });
            if (root is not (JsonObject or JsonArray)) throw InvalidReference();
            var edits = new PbirJsonEdits();
            var projections = new Projections();
            Visit(root, null, projections);
            projections.Apply(edits);
            return edits.Apply(source, start, root, token);

            // 语义查询的 From 和投影名称只在当前作用域生效, 嵌套 TopN 子查询可以复用外层别名.
            void Visit(JsonNode? node, Sources? sources, Projections inherited)
            {
                token.ThrowIfCancellationRequested();
                if (node is JsonArray array)
                {
                    foreach (var child in array) Visit(child, sources, inherited);
                    return;
                }
                if (node is not JsonObject obj) return;
                if (obj["From"] is JsonArray from) sources = new Sources(from);
                var current = obj["From"] is JsonArray || obj["query"] is JsonObject ? new Projections() : inherited;
                if (obj["field"] is JsonObject) current.Reserve(obj["queryRef"]);
                if (obj.Parent is JsonArray items && items.Parent is JsonObject query && query["Select"] == items) current.Reserve(obj["Name"]);
                if (obj["Measure"] is JsonObject measure) Bind(measure, obj, changes, sources, current, edits);
                if (obj["selector"] is JsonObject selector) current.Remember(selector["metadata"]);
                if (obj["SelectRef"] is JsonObject select) current.Remember(select["ExpressionName"]);
                foreach (var pair in obj) Visit(pair.Value, sources, current);
                if (current != inherited) current.Apply(edits);
            }
        }
        catch (JsonException) { throw InvalidReference(); }
    }

    /// <summary>解析直接实体或当前 From 别名, 绑定成功后只登记该度量与它的默认投影名.</summary>
    /// <param name="measure">Measure 表达式的属性与来源.</param>
    /// <param name="field">持有该表达式的字段或查询选择项.</param>
    /// <param name="changes">冻结的原对象到最终对象映射.</param>
    /// <param name="sources">当前查询可用的表别名.</param>
    /// <param name="projections">当前查询默认名称及其引用.</param>
    /// <param name="edits">只记录原始节点的字节替换计划.</param>
    /// <exception cref="AppException">删除仍被引用的度量, 或受影响字段的来源不明确.</exception>
    private static void Bind(JsonObject measure, JsonObject field, ReportMeasureChanges changes, Sources? sources,
        Projections projections, PbirJsonEdits edits)
    {
        if (Text(measure["Property"]) is not { } name) return;
        var source = (measure["Expression"] as JsonObject)?["SourceRef"] as JsonObject;
        var entity = Text(source?["Entity"]);
        var alias = Text(source?["Source"]);
        var table = alias is null ? entity : sources?.Resolve(alias);
        if (table is null || entity is not null && alias is not null)
        {
            if (changes.Renames.Keys.Concat(changes.Removed).Any(item => Names.Equals(item.Name, name))) throw InvalidReference();
            return;
        }
        var before = new MeasureBinding(table, name);
        if (changes.Removed.Contains(before))
            throw new AppException("REPORT_MEASURE_IN_USE", $"报表仍引用度量值 '{table}'[{name}], 请先移除报表引用", 3);
        if (!changes.Renames.TryGetValue(before, out var after)) return;
        edits.Replace(measure["Property"]!.AsValue(), after.Name);
        if (alias is null) edits.Replace(source!["Entity"]!.AsValue(), after.Table);
        else if (!Names.Equals(table, after.Table))
            edits.Replace(source!["Source"]!.AsValue(), sources!.ForTable(after.Table, edits));

        // queryRef 可以是用户或 Desktop 保留的独立别名, 不能由句点拆分推断表名和字段名.
        if (field.Parent is JsonObject projection && projection["field"] == field)
        {
            projections.Rename(projection["queryRef"], before, after);
            if (Text(projection["nativeQueryRef"]) == name)
                edits.Replace(projection["nativeQueryRef"]!.AsValue(), after.Name);
        }
        if (field.Parent is JsonArray items && items.Parent is JsonObject query && query["Select"] == items)
            projections.Rename(field["Name"], before, after);
    }

    /// <summary>存在且为字符串的节点才可作为表名、属性名或查询别名.</summary>
    private static string? Text(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    /// <summary>不回传报表原文、路径或底层解析错误.</summary>
    private static AppException InvalidReference() => new("INVALID_REPORT_REFERENCE", "无法确认报表中的度量值引用, 请检查报表定义", 3);

    /// <summary>当前语义查询的独立 From. 不把原表别名整体改到新表, 避免影响共用它的列或其他度量.</summary>
    private sealed class Sources
    {
        private readonly JsonArray from;
        private readonly Dictionary<string, string?> entities = new(StringComparer.Ordinal);

        /// <summary>读取直接实体来源. 同一别名多次出现时不推断它对应的实体.</summary>
        internal Sources(JsonArray from)
        {
            this.from = from;
            foreach (var item in from.OfType<JsonObject>())
                if (Text(item["Name"]) is { } name && !entities.TryAdd(name, Text(item["Entity"]))) entities[name] = null;
        }

        /// <summary>返回当前作用域内的唯一实体, 未解析到则返回 null.</summary>
        internal string? Resolve(string alias) => entities.GetValueOrDefault(alias);

        /// <summary>复用当前查询的目标实体别名. 缺失时仅追加一次新的独立来源.</summary>
        internal string ForTable(string table, PbirJsonEdits edits)
        {
            foreach (var pair in entities)
                if (Names.Equals(pair.Value, table)) return pair.Key;
            var index = entities.Count;
            string alias;
            do { alias = $"pbi{index++}"; } while (!entities.TryAdd(alias, table));
            edits.AppendSource(from, alias, table);
            return alias;
        }
    }

    /// <summary>按同一查询收集默认投影名, 待全部字段已知后再处理可能出现在投影之前的格式选择器.</summary>
    private sealed class Projections
    {
        private readonly Dictionary<string, string> renamed = new(Names);
        private readonly List<JsonValue> references = [];
        private readonly HashSet<string> occupied = new(Names);

        /// <summary>列、其他度量和用户自定义查询别名均可能占用本次默认投影名.</summary>
        internal void Reserve(JsonNode? node)
        {
            if (Text(node) is { } value) occupied.Add(value);
        }

        /// <summary>只登记格式选择器或查询选择引用中的实际字符串.</summary>
        internal void Remember(JsonNode? node)
        {
            if (node is JsonValue value && Text(value) is not null) references.Add(value);
        }

        /// <summary>仅按完整的旧表名和旧度量名匹配默认投影. 显式别名与 displayName 原样保留.</summary>
        internal void Rename(JsonNode? node, MeasureBinding before, MeasureBinding after)
        {
            if (Text(node) is not { } value || !Names.Equals(value, $"{before.Table}.{before.Name}")) return;
            var next = $"{after.Table}.{after.Name}";
            if (!renamed.TryAdd(value, next) && renamed[value] != next) throw InvalidReference();
            references.Add(node!.AsValue());
        }

        /// <summary>仅同步可确认且无冲突的默认投影. 冲突时沿用原别名及其选择器, 底层字段仍按身份更新.</summary>
        internal void Apply(PbirJsonEdits edits)
        {
            foreach (var reference in references)
            {
                var value = reference.GetValue<string>();
                if (renamed.TryGetValue(value, out var next) && (Names.Equals(value, next) || !occupied.Contains(next)))
                    edits.Replace(reference, next);
            }
        }
    }
}
