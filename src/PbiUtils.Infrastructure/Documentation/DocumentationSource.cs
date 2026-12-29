// FilePath    : pbi-utils\src\PbiUtils.Infrastructure\Documentation\DocumentationSource.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 按稳定链接解析 Learn 函数目录、分类成员及站点地图.

using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using PbiUtils.Core;

namespace PbiUtils.Infrastructure.Documentation;

/// <summary>同一 Learn 分类的规范路径、显示名和函数成员.</summary>
internal sealed record SourceCategory(string Slug, string Title, Dictionary<string, string> Members);

/// <summary>分类中的一个权威函数名和瞬态来源说明, 无分类说明时通过详情页补齐.</summary>
internal sealed record SourceMember(string Name, string? Description);

/// <summary>解析已受传输大小限制的来源文档, 未知目录结构显式失败.</summary>
internal static partial class DocumentationSource
{
    /// <summary>识别包含稳定概览链接的函数根节点, 用分类概览路径配对不同语言的目录.</summary>
    internal static Dictionary<string, SourceCategory> Categories(string json, string language)
    {
        using var document = JsonDocument.Parse(json);
        var rootSlug = language == "dax" ? "dax-function-reference" : "power-query-m-function-reference";
        var roots = Descendants(document.RootElement.GetProperty("items"))
            .Where(node => node.TryGetProperty("children", out var children)
                && children.EnumerateArray().Any(child => Href(child) == rootSlug)).ToArray();
        if (roots.Length != 1) throw Incomplete();
        var categories = new Dictionary<string, SourceCategory>(StringComparer.Ordinal);
        foreach (var group in roots[0].GetProperty("children").EnumerateArray())
        {
            if (!group.TryGetProperty("children", out var children)) continue;
            var nodes = children.EnumerateArray().ToArray();
            var overviews = nodes.Select(Href).Where(slug => slug is not null && IsCategory(slug)).ToArray();
            if (overviews.Length != 1 || overviews[0] is not string key) throw Incomplete();
            var members = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var node in nodes)
            {
                var slug = Href(node);
                if (slug == key || slug == "understanding-functions-for-parent-child-hierarchies-in-dax") continue;
                if (slug is null || !Segment().IsMatch(slug) || !members.TryAdd(slug, Title(node)))
                    throw Incomplete();
            }
            if (members.Count == 0 || !categories.TryAdd(key, new(key, Title(group), members))) throw Incomplete();
        }
        return categories.Count != 0 ? categories : throw Incomplete();
    }

    /// <summary>按分类身份修正已核实会误解技术含义的翻译, 其余采用本次中文目录标题.</summary>
    internal static string ChineseTitle(SourceCategory category) => (category.Slug, category.Title) switch
    {
        ("record-functions", "录制功能") => "记录函数",
        ("list-functions", "列表功能") => "列表函数",
        ("accessing-data-functions", "数据访问功能") => "数据访问函数",
        ("parent-and-child-functions-dax", "父函数和子函数") => "父子层次结构函数",
        _ => category.Title
    };

    /// <summary>以目录及分类表组成成员集合, 按规范路径或目录内唯一名称识别纯文本行; 只在英文允许发现新成员.</summary>
    internal static Dictionary<string, SourceMember> MergeMembers(SourceCategory category, string markdown, bool discover)
    {
        var members = category.Members.ToDictionary(pair => pair.Key, pair => new SourceMember(pair.Value, null), StringComparer.Ordinal);
        var names = category.Members.GroupBy(pair => pair.Value, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() == 1).ToDictionary(group => group.Key, group => group.First().Key, StringComparer.OrdinalIgnoreCase);
        var matched = false;
        var hasRows = false;
        var pastHeader = false;
        foreach (var line in markdown.Split('\n'))
        {
            var row = Row().Match(line);
            if (!row.Success) continue;
            var slug = row.Groups["slug"].Value;
            var name = row.Groups["name"].Value.Trim(' ', '\x60');
            if (name.Length > 0 && name.All(c => c is '-' or ':' or ' '))
            {
                pastHeader = true;
                continue;
            }
            if (pastHeader && row.Groups["description"].Value.Length != 0) hasRows = true;
            if (slug.Length == 0)
            {
                if (!names.TryGetValue(name, out var knownSlug)) continue;
                slug = knownSlug;
            }
            // DISTINCT 列和表的重载保留不同的目录标签, 不用本地化显示名推断身份.
            if (members.TryGetValue(slug, out var existing))
            {
                if (!FunctionName().IsMatch(existing.Name) || !FunctionName().IsMatch(name)) name = existing.Name;
            }
            else if (!discover || !FunctionName().IsMatch(name)) continue;
            var description = DocumentationDescription.Normalize(row.Groups["description"].Value);
            members[slug] = new(name, description.Length == 0 ? null : description);
            matched = true;
        }
        // 中文机器翻译可能连 INFO 的无链接函数名也翻译; 不按行号猜函数, 改用规范详情页复核.
        return matched || (!discover && hasRows) ? members : throw Incomplete();
    }

    /// <summary>仅提取站点地图索引或分片的直接 loc, 忽略本地化备用链接. 拒绝 DTD、错误根节点及缺失的位置.</summary>
    internal static IEnumerable<string> SitemapLocations(string xml, bool index)
    {
        using var source = new StringReader(xml.TrimStart('\uFEFF'));
        using var reader = XmlReader.Create(source, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
        XNamespace sitemap = "http://www.sitemaps.org/schemas/sitemap/0.9";
        var root = XDocument.Load(reader).Root;
        if (root?.Name != sitemap + (index ? "sitemapindex" : "urlset")) throw Incomplete();
        foreach (var item in root.Elements(sitemap + (index ? "sitemap" : "url")))
        {
            var value = item.Element(sitemap + "loc")?.Value.Trim();
            yield return string.IsNullOrEmpty(value) ? throw Incomplete() : value;
        }
    }

    /// <summary>只从函数站点地图读取同域的单段路径, 拒绝空清单和任意外部地址.</summary>
    internal static HashSet<string> GuidePaths(string xml)
    {
        var paths = new HashSet<string>(StringComparer.Ordinal);
        foreach (var location in SitemapLocations(xml, index: false))
        {
            var match = GuideLink().Match(location);
            if (match.Success) paths.Add(match.Groups[1].Value);
        }
        return paths.Count != 0 ? paths : throw Incomplete();
    }

    /// <summary>按文档形状枚举候选节点, JSON 的深度在解析时已受限.</summary>
    private static IEnumerable<JsonElement> Descendants(JsonElement nodes)
    {
        foreach (var node in nodes.EnumerateArray())
        {
            yield return node;
            if (node.TryGetProperty("children", out var children))
                foreach (var child in Descendants(children)) yield return child;
        }
    }

    /// <summary>读取可选规范路径, 允许无路径的目录容器.</summary>
    private static string? Href(JsonElement node) => node.TryGetProperty("href", out var href) ? href.GetString() : null;

    /// <summary>读取目录标题, 拒绝无名称的成员或分类.</summary>
    private static string Title(JsonElement node) => node.TryGetProperty("toc_title", out var title)
        && title.GetString() is { Length: > 0 } value ? value : throw Incomplete();

    /// <summary>识别两套 Learn 目录的分类概览, 不依赖节点位置或本地化标题.</summary>
    private static bool IsCategory(string slug) => slug.EndsWith("-functions", StringComparison.Ordinal)
        || slug.EndsWith("-functions-dax", StringComparison.Ordinal) || slug is "function-values" or "error-handling";

    /// <summary>来源结构缺失时返回统一错误, 由调用方保留原快照.</summary>
    internal static AppException Incomplete() => new("DOCUMENTATION_INCOMPLETE", "文档来源不完整, 已保留原目录", 3);

    [GeneratedRegex(@"^[a-z0-9][a-z0-9-]{0,158}$", RegexOptions.CultureInvariant)]
    private static partial Regex Segment();

    [GeneratedRegex(@"^#?[A-Za-z][A-Za-z0-9._]*$", RegexOptions.CultureInvariant)]
    private static partial Regex FunctionName();

    [GeneratedRegex(@"^\s*\|\s*(?:\[(?<name>[^\]\r\n]+)\]\((?:\./)?(?<slug>[a-z0-9][a-z0-9-]{0,158})(?:\.md)?(?:#[^()\s]*)?\)|(?<name>[^|\[\]]+?))\s*\|\s*(?<description>.*?)\s*\|\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex Row();

    [GeneratedRegex(@"^https://dax\.guide/([a-z0-9-]+)/$", RegexOptions.CultureInvariant)]
    private static partial Regex GuideLink();
}

