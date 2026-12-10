// FilePath    : pbi-utils\src\PbiUtils.Infrastructure\Documentation\DocumentationHtml.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 根据同一函数快照生成可独立阅读、筛选和互相跳转的网站 HTML.

using System.Globalization;
using System.Net;
using System.Text;
using PbiUtils.Application.Documentation;
using PbiUtils.Core.Documentation;

namespace PbiUtils.Infrastructure.Documentation;

/// <summary>将可信模板与编码后的目录数据组合, 不把远程 HTML 或脚本带入站点.</summary>
internal static class DocumentationHtml
{
    internal static readonly (string Language, string View, string File, string Label)[] Views =
    [
        ("dax", "category", "dax-category.html", "DAX 分类"), ("dax", "alpha", "dax-sort.html", "DAX.A–Z"),
        ("m", "category", "m-category.html", "M 分类"), ("m", "alpha", "m-sort.html", "M.A–Z")
    ];
    private static readonly Lazy<string> Style = new(() => Resource("reader.css"));
    private static readonly Lazy<string> Script = new(() => Resource("filter.js"));

    /// <summary>把一份快照的一种视图写成静态正文; 没有 JavaScript 时目录和全部链接仍可阅读.</summary>
    internal static string Render(DocSnapshot snapshot, string language, string view, CancellationToken token)
    {
        var entries = snapshot.Entries.Where(e => e.Language == language).ToArray();
        var groups = DocumentationIndex.Groups(entries, view, false).ToArray();
        var byGroup = entries.ToLookup(e => DocumentationIndex.Key(e, view));
        var title = $"{(language == "dax" ? "DAX" : "Power Query M")} 函数文档 · {(view == "category" ? "功能分类" : "首字母排序")}";
        // 静态正文使用导出机器的本地时间; 浏览器可从同一 UTC 瞬间换算到阅读者时区.
        var instant = DateTimeOffset.Parse(snapshot.Version, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
        var attribution = snapshot.Attribution ?? throw new InvalidOperationException("缺少随包文档来源说明");
        var utc = instant.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
        var local = instant.LocalDateTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        var html = new StringBuilder(256 * 1024);
        html.Append($"""
            <!doctype html>
            <html lang="zh-CN"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
            <link rel="icon" href="https://image.jiaopengzi.com/blog/uploads/2026/04/14/i-2-cf283074.ico" type="image/x-icon">
            <title>{title} | 焦棚子</title><style>{Style.Value}</style></head><body>
            <a class="skip" href="#functions">跳到函数列表</a>
            <header id="top" tabindex="-1"><div class="head"><a href="https://jiaopengzi.com/page/doc-dax-m">← 返回文档主页</a><h1>{title}</h1>
            <nav class="views" aria-label="文档视图">
            """);
        foreach (var item in Views)
        {
            var state = item.Language == language && item.View == view ? " aria-current=\"page\"" : "";
            html.Append($"<a href=\"{item.File}\"{state}>{item.Label}</a>");
        }
        html.Append("""
            </nav></div></header><div class="layout">
            <aside><details id="directory" open><summary>目录</summary><nav aria-label="函数目录"><ul>
            """);
        for (var i = 0; i < groups.Length; i++)
            html.Append($"<li><a href=\"#{i + 1}\">{E(groups[i].Label)} <span>{groups[i].Count}</span></a></li>");
        html.Append("""
            </ul></nav></details></aside><main id="functions" tabindex="-1">
            <div id="searchbar" hidden><label for="search">查找函数</label>
            <span class="search-field">
                <svg class="search-icon" aria-hidden="true" focusable="false" width="16" height="16" viewBox="0 0 16 16" fill="none" stroke="currentColor" stroke-width="1.5" stroke-linecap="round">
                    <circle cx="7" cy="7" r="4.75"/><path d="m10.5 10.5 3.75 3.75"/>
                </svg>
                <input type="search" id="search" placeholder="函数名或简介" maxlength="160" autocomplete="off">
            </span>
            <output id="matches" aria-live="polite"></output></div>
            """);
        for (var i = 0; i < groups.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            var group = groups[i];
            html.Append($"<section id=\"{i + 1}\"><h2>{E(group.Label)}</h2>");
            html.Append("<table><thead><tr><th scope=\"col\">函数名称</th><th scope=\"col\">简介</th><th scope=\"col\">文档链接</th></tr></thead><tbody>");
            foreach (var entry in DocumentationIndex.Unique(byGroup[group.Key]))
            {
                var row = DocumentationIndex.Row(entry, false);
                html.Append($"<tr><th scope=\"row\">{E(row.Name)}</th><td>{E(row.Summary)}</td><td class=\"links\">");
                Link(html, row.ChineseUrl, "中文");
                Link(html, row.EnglishUrl, "英文");
                if (row.GuideUrl is not null) Link(html, row.GuideUrl, "SQLBI");
                html.Append("</td></tr>");
            }
            html.Append("</tbody></table></section>");
        }
        html.Append($"""
            </main></div><footer><a href="https://jiaopengzi.com/">焦棚子</a> · 更新时间 <time datetime="{utc}">{local}</time> · {E(attribution.Zh)}</footer>
            <a class="back-top" href="#top" aria-label="返回顶部" title="返回顶部">
                <svg aria-hidden="true" focusable="false" width="24" height="24" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round">
                    <path d="M5 5h14M12 19V9m-5 5 5-5 5 5"/>
                </svg>
            </a>
            <script>{Script.Value}</script></body></html>
            """);
        return html.ToString();
    }

    /// <summary>分别编码函数文档的外链 URL 和标签, 由用户点击链接打开.</summary>
    private static void Link(StringBuilder html, string url, string label) =>
        html.Append($"<a href=\"{E(url)}\" target=\"_blank\" rel=\"noopener noreferrer\">{label}</a> ");

    /// <summary>编码不受模板控制的所有文本和属性值.</summary>
    private static string E(string value) => WebUtility.HtmlEncode(value);

    /// <summary>读取指定的内嵌页面资源, 仅从输出剥离开头的项目文件头. 缺少资源时抛出异常.</summary>
    private static string Resource(string name)
    {
        using var stream = typeof(DocumentationHtml).Assembly.GetManifestResourceStream("PbiUtils.Documentation/" + name)
            ?? throw new InvalidOperationException("缺少文档阅读资源");
        using var reader = new StreamReader(stream);
        var content = reader.ReadToEnd();
        if (content.StartsWith("/**", StringComparison.Ordinal)
            && content.AsSpan(3).TrimStart().StartsWith("* FilePath ", StringComparison.Ordinal))
        {
            var end = content.IndexOf("*/", 3, StringComparison.Ordinal);
            if (end >= 0)
                return content[(end + 2)..].TrimStart();
        }
        return content;
    }
}
