// FilePath    : pbi-utils\src\PbiUtils.Desktop\Bridge\UdfDocumentationLinks.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 从后台实际交付的 UDF 文档限定桌面端可打开的 HTTP(S) 地址.

using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace PbiUtils.Desktop.Bridge;

internal static partial class UdfDocumentationLinks
{
    /// <summary>从指定结果的 README 与简介提取原文实际包含的 HTTP(S) 地址.
    /// Markdown 语法仍由前端解析; 此处只核对地址来源, 不接受网页提交的链接列表.
    /// </summary>
    /// <param name="method">后台标记的原请求方法.</param>
    /// <param name="result">后台已交付的成功结果.</param>
    /// <returns>用于匹配 WebView2 新窗口事件的规范地址.</returns>
    public static HashSet<string> Read(string method, JsonElement result)
    {
        var links = new HashSet<string>(StringComparer.Ordinal);
        switch (method)
        {
            case "udf.catalog":
                var package = Property(result, "package");
                Collect(Property(package, "description"), links);
                Collect(Property(package, "readme"), links);
                break;
            case "udf.localList":
                var items = Property(result, "items");
                if (items.ValueKind == JsonValueKind.Array)
                    foreach (var item in items.EnumerateArray()) CollectLocal(item, links);
                break;
            case "udf.localGet" or "udf.localSave":
                CollectLocal(result, links);
                break;
        }
        return links;
    }

    /// <summary>从本地函数定义和清单短说明提取地址, 图片映射和其他字段不参与授权.</summary>
    private static void CollectLocal(JsonElement entry, HashSet<string> links)
    {
        var definition = Property(entry, "definition");
        Collect(Property(definition, "description"), links);
        Collect(Property(Property(definition, "metadata"), "description"), links);
    }

    /// <summary>读取可选 JSON 成员; 无成员或非对象返回未定义值.</summary>
    private static JsonElement Property(JsonElement value, string name) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out var property) ? property : default;

    /// <summary>识别普通和尖括号包裹的地址, 支持引用式、行内与裸链接中常见的结束符.</summary>
    private static void Collect(JsonElement text, HashSet<string> links)
    {
        if (text.ValueKind != JsonValueKind.String) return;
        var markdown = text.GetString()!;
        var addresses = Addresses();
        for (var match = addresses.Match(markdown); match.Success;)
        {
            var anglePrefix = markdown[match.Index] == '<';
            var start = match.Index + (anglePrefix ? 1 : 0);
            var prefixEnd = match.Index + match.Length;
            var angleEnd = anglePrefix ? markdown.AsSpan(prefixEnd).IndexOfAny("><\r\n") : -1;
            var angle = angleEnd >= 0 && markdown[prefixEnd + angleEnd] == '>';
            var end = angle ? prefixEnd + angleEnd : EndOfAddress(markdown, prefixEnd);
            var address = markdown[start..end];
            Add(address);
            // 裸链接可紧邻句末标点, 行内链接则可以将该标点作为地址的一部分.
            if (!angle)
            {
                var trimmed = address.TrimEnd('.', ',', ';', ':', '!', '?', '\'', '*', '_', '~');
                if (trimmed.Length != address.Length) Add(trimmed);
                var trailingEntity = BareLinkEntitySuffix().Match(address);
                if (trailingEntity.Success) Add(address[..trailingEntity.Index]);
            }
            // 下一次从实际词尾继续, 使图片的外层目标可见, 且相邻链接不会反复扫描同一长串.
            match = addresses.Match(markdown, end + (angle ? 1 : 0));
        }

        void Add(string value)
        {
            var decoded = WebUtility.HtmlDecode(MarkdownEscape().Replace(value, "$1"));
            if (decoded.StartsWith("www.", StringComparison.OrdinalIgnoreCase)) decoded = "http://" + decoded;
            if (Normalize(decoded) is { } address) links.Add(address);
        }
    }

    /// <summary>从协议后读取普通地址的词尾, 保留地址内部的成对括号及 IPv6 方括号.</summary>
    private static int EndOfAddress(string markdown, int start)
    {
        var parentheses = 0;
        var brackets = 0;
        for (var index = start; index < markdown.Length; index++)
        {
            var character = markdown[index];
            if (char.IsWhiteSpace(character)) return index;
            switch (character)
            {
                case '<' or '>' or '"' or '\x60':
                    return index;
                case '\\' when index + 1 < markdown.Length && markdown[index + 1] is ('(' or ')' or '[' or ']' or '<' or '>' or '"' or '\x60'):
                    index++;
                    break;
                case '(':
                    parentheses++;
                    break;
                case ')':
                    if (parentheses == 0) return index;
                    parentheses--;
                    break;
                case '[':
                    brackets++;
                    break;
                case ']':
                    if (brackets == 0) return index;
                    brackets--;
                    break;
            }
        }
        return markdown.Length;
    }

    /// <summary>规范化显式的无凭据 HTTP(S) 地址. 其他协议和无法解析的值返回 null.</summary>
    public static string? Normalize(string address)
    {
        if ((!address.StartsWith("https://", StringComparison.OrdinalIgnoreCase) && !address.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
            || address.Contains('\\') || address.Any(char.IsControl) || !Uri.TryCreate(address, UriKind.Absolute, out var uri)
            || uri.Host.Length == 0 || uri.UserInfo.Length != 0) return null;
        try
        {
            // Chromium 对国际域名使用 ASCII, 并对 HTTP(S) 查询中的单引号编码.
            var host = uri.IdnHost;
            var query = uri.Query.Replace("'", "%27", StringComparison.Ordinal);
            return host == uri.Host && query == uri.Query
                ? uri.AbsoluteUri
                : new UriBuilder(uri) { Host = host, Query = query }.Uri.AbsoluteUri;
        }
        catch (UriFormatException)
        {
            return null;
        }
    }

    [GeneratedRegex("""<?https?://|www\.""",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex Addresses();

    [GeneratedRegex("""\\([\x21-\x2f\x3a-\x40\x5b-\x60\x7b-\x7e])""",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex MarkdownEscape();

    [GeneratedRegex("""&[a-zA-Z0-9]+;\z""", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex BareLinkEntitySuffix();
}
