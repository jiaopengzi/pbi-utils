// FilePath    : pbi-utils\src\PbiUtils.Infrastructure\Models\Pbip\PbirDateReferences.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 从受限 PBIR 定义识别直接日期表引用及经业务列变体的引用, 缺失或无法解析时保留.

using System.Text.Json;
using PbiUtils.Application.Models;
using PbiUtils.Application.Models.Editing;
using TOM = Microsoft.AnalysisServices.Tabular;

namespace PbiUtils.Infrastructure.Models.Pbip;

/// <summary>只收集定位信息, 不把筛选值、公式、绝对路径或整份报表传给界面.</summary>
internal sealed class PbirDateReferences
{
    private readonly CancellationToken token;
    private readonly Dictionary<string, PageInfo> pages;
    private readonly Dictionary<string, SortedSet<string>> references;
    private readonly Dictionary<string, HashSet<string>> variations = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<(string Name, string Target)> projections = [];
    private readonly HashSet<string> expectedBookmarks = new(StringComparer.Ordinal);
    private readonly HashSet<string> bookmarks = new(StringComparer.Ordinal);
    private bool complete = true;
    private bool version;
    private bool index;
    private bool report;

    /// <summary>用当前 TOM 绑定索引实际变体. 普通 Column 只使用业务列, 不据此认定使用自动层次结构.</summary>
    public PbirDateReferences(TOM.Model model, IEnumerable<PageInfo> pages, CancellationToken token)
    {
        this.token = token;
        this.pages = pages.ToDictionary(page => page.Id, StringComparer.Ordinal);
        references = model.Tables.Where(table => TableDeleteBatch.IsLocalDateTable(table.Name))
            .ToDictionary(table => table.Name, _ => new SortedSet<string>(StringComparer.Ordinal), StringComparer.OrdinalIgnoreCase);
        foreach (var item in LocalDateReportBindings.Variations(model))
        {
            var key = Key(item.Column.Table.Name, item.Column.Name, item.Name);
            if (!variations.TryGetValue(key, out var targets)) variations.Add(key, targets = new(StringComparer.OrdinalIgnoreCase));
            if (item.DefaultHierarchy?.Table is { } hierarchy) targets.Add(hierarchy.Name);
            if (item.DefaultColumn?.Table is { } column) targets.Add(column.Name);
            if (targets.Count != 1) complete = false;
            foreach (var target in targets.Where(references.ContainsKey)) projections.Add((key.Replace('\0', '.'), target));
        }
    }

    /// <summary>附加文件无法可靠分析时, 禁止推断未引用.</summary>
    public void Incomplete() => complete = false;

    /// <summary>明确命中优先显示定位信息. 未命中须核实完整结构及书签清单后才能清理.</summary>
    public TableInfo Attach(TableInfo table)
    {
        if (!references.TryGetValue(table.Name, out var hits)) return table;
        var checkedAll = complete && version && index && report && pages.Count > 0 && expectedBookmarks.SetEquals(bookmarks);
        return table with { LocalDateReport = new(hits.Count > 0 ? "used" : checkedAll ? "clear" : "unknown", [.. hits]) };
    }

    /// <summary>识别定义所在页和视觉, 完整遍历隐藏页、过滤器、排序、钻取、书签及格式表达式.</summary>
    /// <param name="path">相对于 definition 的正斜杠路径.</param>
    /// <param name="root">已由工程扫描器限制大小并拒绝重复字段的 JSON.</param>
    public void Read(string path, JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object) { Incomplete(); return; }
        if (Field(root, "$schema").ValueKind != JsonValueKind.Undefined && !KnownSchema(Text(root, "$schema"))) Incomplete();
        var location = path;
        var parts = path.Split('/');
        switch (parts)
        {
            case ["version.json"]:
                version = Text(root, "version") == "2.0.0";
                break;
            case ["report.json"]:
                report = true;
                if (Field(root, "publicCustomVisuals") is { ValueKind: JsonValueKind.Array } custom && custom.GetArrayLength() != 0) Incomplete();
                break;
            case ["pages", "pages.json"]:
                index = Field(root, "pageOrder") is { ValueKind: JsonValueKind.Array } order
                    && order.GetArrayLength() == pages.Count && pages.Keys.ToHashSet(StringComparer.Ordinal)
                        .SetEquals(order.EnumerateArray().Select(item => item.ValueKind == JsonValueKind.String ? item.GetString()! : ""));
                break;
            case ["pages", var pageId, "page.json"]:
                if (!pages.TryGetValue(pageId, out var page) || Text(root, "name") != pageId) Incomplete();
                else location = PageLabel(page);
                break;
            case ["pages", var owner, "visuals", var visual, "visual.json"]:
                if (!pages.TryGetValue(owner, out var parent) || Text(root, "name") != visual
                    || Text(Field(root, "visual"), "visualType") is null && Field(root, "visualGroup").ValueKind != JsonValueKind.Object)
                    Incomplete();
                else location = PageLabel(parent) + " / " + visual;
                break;
            case ["bookmarks", "bookmarks.json"]:
                if (Field(root, "items") is { ValueKind: JsonValueKind.Array } items)
                    foreach (var item in items.EnumerateArray())
                    {
                        if (Text(item, "name") is { } name) expectedBookmarks.Add(name);
                        else Incomplete();
                    }
                else Incomplete();
                break;
            case ["bookmarks", var file] when file.EndsWith(".bookmark.json", StringComparison.Ordinal):
                if (Text(root, "name") is { } id && Field(root, "explorationState").ValueKind == JsonValueKind.Object)
                {
                    if (!bookmarks.Add(id)) Incomplete();
                    location = (Text(root, "displayName") ?? id) + " / " + file;
                }
                else Incomplete();
                break;
            case ["pages", _, "visuals", _, "mobile.json"]:
            case ["pages", _, "mobile.json"]:
                break;
            default:
                // 未识别的扩展也检查直接命中, 未命中只能标为未知.
                Incomplete();
                break;
        }
        Visit(root, location, new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>拒绝无法识别的定义系列或未来主版本. 未声明单文件架构时仍须核对根版本和具体结构.</summary>
    private static bool KnownSchema(string? schema)
    {
        if (!Uri.TryCreate(schema, UriKind.Absolute, out var uri) || uri.Host != "developer.microsoft.com") return false;
        var parts = uri.AbsolutePath.Split('/');
        if (parts.Length < 4 || !Version.TryParse(parts[^2], out var version)) return false;
        return parts[^3] switch
        {
            "report" => version.Major is 1 or 2 or 3,
            "page" or "visualContainer" => version.Major is 1 or 2,
            "versionMetadata" or "pagesMetadata" or "bookmarksMetadata" or "bookmark" or "mobileState" => version.Major == 1,
            _ => false
        };
    }

    /// <summary>查询别名仅在本层 From 及其子表达式中有效. 未解析的别名不按未引用处理.</summary>
    private void Visit(JsonElement value, string location, Dictionary<string, string> aliases)
    {
        token.ThrowIfCancellationRequested();
        if (value.ValueKind == JsonValueKind.Array)
        {
            foreach (var child in value.EnumerateArray()) Visit(child, location, aliases);
            return;
        }
        if (value.ValueKind != JsonValueKind.Object) return;
        if (Field(value, "Column") is { ValueKind: JsonValueKind.Object } columnReference
            && Field(columnReference, "Expression").ValueKind != JsonValueKind.Object) Incomplete();
        if (Field(value, "HierarchyLevel") is { ValueKind: not JsonValueKind.Undefined } level
            && Field(level, "Expression").ValueKind != JsonValueKind.Object) Incomplete();
        if (Field(value, "Hierarchy") is { ValueKind: JsonValueKind.Object } hierarchy
            && Field(hierarchy, "Expression").ValueKind != JsonValueKind.Object) Incomplete();
        if (Field(value, "From") is { ValueKind: JsonValueKind.Array } sources)
        {
            aliases = new(aliases, StringComparer.OrdinalIgnoreCase);
            foreach (var source in sources.EnumerateArray())
            {
                if (Text(source, "Name") is { } name && Text(source, "Entity") is { } entity) aliases[name] = entity;
                else Incomplete();
            }
        }
        if (Field(value, "SourceRef") is { ValueKind: not JsonValueKind.Undefined } sourceRef)
        {
            if (Entity(sourceRef, aliases) is { } table) Hit(table, location);
            else Incomplete();
        }
        if (Field(value, "PropertyVariationSource") is { ValueKind: not JsonValueKind.Undefined } variation)
        {
            var table = Entity(Field(Field(variation, "Expression"), "SourceRef"), aliases);
            if (table is not null && Text(variation, "Property") is { } column && Text(variation, "Name") is { } name
                && variations.TryGetValue(Key(table, column, name), out var targets))
            {
                foreach (var target in targets) Hit(target, location);
            }
            else Incomplete();
        }
        foreach (var property in value.EnumerateObject())
        {
            if (property.Value.ValueKind == JsonValueKind.String)
            {
                var text = property.Value.GetString()!;
                // 旧式内嵌 JSON 与自定义编码可能隐藏字段绑定, 无法按结构核实时保留.
                if (text.AsSpan().TrimStart().StartsWith("{", StringComparison.Ordinal)
                    || text.Contains("PropertyVariationSource", StringComparison.OrdinalIgnoreCase)) Incomplete();
                CheckText(text, location);
            }
            else Visit(property.Value, location, aliases);
        }
    }

    /// <summary>处理投影名、书签及选择器中的扁平限定字段. 普通业务日期列缺少变体段, 不会命中.</summary>
    private void CheckText(string text, string location)
    {
        if (text.Contains("LocalDateTable_", StringComparison.OrdinalIgnoreCase))
            foreach (var table in references.Keys)
                if (ContainsName(text, table)) Hit(table, location);
        if (!text.Contains('.', StringComparison.Ordinal)) return;
        foreach (var (name, target) in projections)
            if (ContainsName(text, name)) Hit(target, location);
    }

    /// <summary>避免短表名误命中同前缀长表名, 同时允许带引号的标识符及聚合包装.</summary>
    private static bool ContainsName(string text, string name)
    {
        var start = 0;
        while ((start = text.IndexOf(name, start, StringComparison.OrdinalIgnoreCase)) >= 0)
        {
            var end = start + name.Length;
            if ((start == 0 || Boundary(text[start - 1])) && (end == text.Length || Boundary(text[end]))) return true;
            start++;
        }
        return false;

        static bool Boundary(char value) => !char.IsLetterOrDigit(value) && value is not '_' and not '-';
    }

    /// <summary>按目标去重并限制展示条数. 即使达到上限也保留已使用结论.</summary>
    private void Hit(string table, string location)
    {
        if (references.TryGetValue(table, out var entries) && entries.Count < 128) entries.Add(location);
    }

    private static string PageLabel(PageInfo page) => page.DisplayName + " (" + page.Id + ")";
    private static string Key(string table, string column, string variation) => string.Join('\0', table, column, variation);
    private static JsonElement Field(JsonElement item, string name) =>
        item.ValueKind == JsonValueKind.Object && item.TryGetProperty(name, out var field) ? field : default;
    private static string? Text(JsonElement item, string name) =>
        Field(item, name) is { ValueKind: JsonValueKind.String } value && !string.IsNullOrWhiteSpace(value.GetString()) ? value.GetString() : null;
    private static string? Entity(JsonElement source, Dictionary<string, string> aliases) =>
        Text(source, "Entity") ?? (Text(source, "Source") is { } alias ? aliases.GetValueOrDefault(alias) : null);
}
