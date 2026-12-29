// FilePath    : pbi-utils\src\PbiUtils.Infrastructure\Documentation\LearnDocumentationSitemap.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 从 Microsoft Learn 英文站点地图发现目录外的 DAX 和 M 详情页并核实函数名称.

using System.Globalization;
using System.Text.RegularExpressions;

namespace PbiUtils.Infrastructure.Documentation;

/// <summary>只信任 Learn 的两套英文分片和规范单段路径, 不直接请求外部提供的链接.</summary>
internal static partial class LearnDocumentationSitemap
{
    internal const string Index = "https://learn.microsoft.com/_sitemaps/sitemapindex.xml";

    /// <summary>读取官方索引, 分别验证 DAX 与 M 的分片从 1 连续编号, 再返回去重后的语言和分片地址.</summary>
    internal static IEnumerable<(string Language, string Address)> Shards(string xml)
    {
        var parts = new Dictionary<string, SortedSet<int>>(StringComparer.Ordinal) { ["dax"] = [], ["powerquery-m"] = [] };
        foreach (var location in DocumentationSource.SitemapLocations(xml, index: true))
        {
            var match = Shard().Match(location);
            if (match.Success) parts[match.Groups[1].Value].Add(int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture));
        }
        if (parts.Values.Any(numbers => numbers.Count == 0 || numbers.Max != numbers.Count)) throw DocumentationSource.Incomplete();
        foreach (var (section, numbers) in parts)
            foreach (var number in numbers)
                yield return (section == "dax" ? "dax" : "m",
                    FormattableString.Invariant($"https://learn.microsoft.com/_sitemaps/{section}_en-us_{number}.xml"));
    }

    /// <summary>提取当前分片中的候选路径, 拒绝没有可信页面的分片. M 没有函数专属后缀, 需按正文判断.</summary>
    internal static HashSet<string> CandidateSlugs(string xml, string language)
    {
        var section = language == "dax" ? "dax" : "powerquery-m";
        var slugs = new HashSet<string>(StringComparer.Ordinal);
        foreach (var location in DocumentationSource.SitemapLocations(xml, index: false))
        {
            var match = Page().Match(location);
            if (!match.Success || match.Groups[1].Value != section) continue;
            var slug = match.Groups[2].Value;
            if (language == "m" || slug.EndsWith("-function-dax", StringComparison.Ordinal)) slugs.Add(slug);
        }
        return slugs.Count > 0 ? slugs : throw DocumentationSource.Incomplete();
    }

    /// <summary>核对英文标题与 Syntax 首次调用. M 常量、枚举和概述没有 Syntax, 返回 null. 签名损坏或名称冲突时拒绝采集.</summary>
    internal static string? FunctionName(string markdown, string language)
    {
        const string fence = "```";
        var lines = markdown.ReplaceLineEndings("\n").Split('\n');
        int header = Array.FindIndex(lines, line => line.StartsWith("# ", StringComparison.Ordinal));
        if (header < 0) throw DocumentationSource.Incomplete();
        int syntax = Array.FindIndex(lines, header + 1, line => line.Trim().Equals("## Syntax", StringComparison.OrdinalIgnoreCase));
        if (syntax < 0 && language == "m") return null;
        var title = Heading().Match(lines[header]);
        if (!title.Success || syntax < 0 || (language == "dax" && title.Groups[1].Value.StartsWith('#')))
            throw DocumentationSource.Incomplete();
        var inCode = false;
        foreach (var line in lines.Skip(syntax + 1))
        {
            var text = line.Trim();
            if (text.Length == 0) continue;
            if (text.StartsWith("##", StringComparison.Ordinal)) break;
            if (!inCode)
            {
                inCode = text == fence || (language == "m" ? text.StartsWith(fence, StringComparison.Ordinal)
                    : text.Equals(fence + "dax", StringComparison.OrdinalIgnoreCase));
                continue;
            }
            var call = Signature().Match(text);
            // M 区分大小写且构造器以 # 开头, 不从 URL 还原名称, 也不把 Value.Type 当成枚举类型.
            var comparison = language == "m" ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
            if (call.Success && title.Groups[1].Value.Equals(call.Groups[1].Value, comparison))
                return language == "m" ? call.Groups[1].Value : call.Groups[1].Value.ToUpperInvariant();
            break;
        }
        throw DocumentationSource.Incomplete();
    }

    /// <summary>仅为没有官方归类的详情选择阅读器分类. 新函数也进入审阅, 官方补充归类后以官方为准.</summary>
    internal static string DaxCategory(string name) => name switch
    {
        "ALLSELECTEDAPPLY" or "ALLSELECTEDREMOVE" or "ALWAYSAPPLY" or "COLLAPSE" or "COLLAPSEALL"
            or "EXPAND" or "EXPANDALL" or "NONFILTER" or "SHADOWCLUSTER" => "filter-functions-dax",
        "DEPENDON" or "FILTERCLUSTER" or "GROUPCROSSAPPLY" or "GROUPCROSSAPPLYTABLE" or "TOPNSKIP" => "table-manipulation-functions-dax",
        "ISATLEVEL" => "information-functions-dax",
        "SAMPLEAXISWITHLOCALMINMAX" => "statistical-functions-dax",
        _ => "other-functions-dax"
    };

    /// <summary>从 M 调用名的命名空间或构造器查找现有分类, 未知分类由调用方统一归入其他函数.</summary>
    internal static string MCategory(string name) => name.Split('.')[0].TrimStart('#') switch
    {
        "Function" => "function-values",
        "Diagnostics" or "Error" => "error-handling",
        "BinaryFormat" => "binary-functions",
        "ItemExpression" or "RowExpression" or "Tables" => "table-functions",
        var family => family.ToLowerInvariant() + "-functions"
    };

    [GeneratedRegex(@"\Ahttps://learn\.microsoft\.com/_sitemaps/(dax|powerquery-m)_en-us_([1-9][0-9]{0,2})\.xml\z", RegexOptions.CultureInvariant)]
    private static partial Regex Shard();

    [GeneratedRegex(@"\Ahttps://learn\.microsoft\.com/en-us/(dax|powerquery-m)/([a-z0-9][a-z0-9-]{0,158})\z", RegexOptions.CultureInvariant)]
    private static partial Regex Page();

    [GeneratedRegex(@"^#\s+(#?[A-Za-z][A-Za-z0-9._]*)(?:\s|$)", RegexOptions.CultureInvariant)]
    private static partial Regex Heading();

    [GeneratedRegex(@"^(#?[A-Za-z][A-Za-z0-9._]*)\s*\(", RegexOptions.CultureInvariant)]
    private static partial Regex Signature();
}
