// FilePath    : pbi-utils\src\PbiUtils.Application\Documentation\DocumentationIndex.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 为桌面、CLI、MCP 和静态网站统一筛选、分组与本地化函数条目.

using PbiUtils.Core;
using PbiUtils.Core.Documentation;

namespace PbiUtils.Application.Documentation;

/// <summary>对一个不可变的函数目录按分类或字母查询, 仅从已核验的路径构造外链.</summary>
public static class DocumentationIndex
{
    /// <summary>返回筛选后的完整目录及选中组的一页函数; 非法语言、视图和窗口立即失败.</summary>
    public static DocPage Query(DocSnapshot snapshot, DocQuery request)
    {
        if (request.Language is not ("dax" or "m") || request.View is not ("category" or "alpha")
            || request.Locale is not ("zh-cn" or "en-us") || request.Search?.Length > 160 || request.Group?.Length > 160
            || request.Offset is < 0 or > 100000 || request.Limit is < 1 or > 100)
            throw new AppException("VALIDATION_ERROR", "文档查询参数无效");

        var search = request.Search?.Trim();
        var english = request.Locale == "en-us";
        var attribution = snapshot.Attribution ?? throw new AppException("DOCUMENTATION_INVALID", "随包文档目录格式或内容无效", 3);
        var matches = snapshot.Entries.Where(entry => entry.Language == request.Language
            && (string.IsNullOrEmpty(search) || entry.Name.Contains(search, StringComparison.OrdinalIgnoreCase)
                || Summary(entry, english).Contains(search, StringComparison.OrdinalIgnoreCase))).ToArray();
        var groups = Groups(matches, request.View, english).ToArray();
        var selected = matches.Where(entry => string.IsNullOrEmpty(request.Group) || Key(entry, request.View) == request.Group);
        var rows = Unique(selected).ToArray();
        return new(snapshot.Version, rows.Length, groups,
            [.. rows.Skip(request.Offset).Take(request.Limit).Select(entry => Row(entry, english))],
            english ? attribution.En : attribution.Zh);
    }

    /// <summary>按稳定键分组, 分类保留来源次序, 字母按序排列并保留 # 等符号.</summary>
    public static IEnumerable<DocGroup> Groups(IEnumerable<DocEntry> entries, string view, bool english)
    {
        var groups = entries.GroupBy(entry => Key(entry, view), StringComparer.Ordinal);
        var ordered = view == "alpha" ? groups.OrderBy(group => group.Key, StringComparer.Ordinal) : groups.AsEnumerable();
        return ordered.Select(group => new DocGroup(group.Key,
            view == "alpha" ? group.Key : Category(group.First(), english), Unique(group).Count()));
    }

    /// <summary>分类使用规范路径键, 字母目录使用函数原名的大写首字符.</summary>
    public static string Key(DocEntry entry, string view) => view == "alpha" ? char.ToUpperInvariant(entry.Name[0]).ToString() : entry.Category;

    /// <summary>合并重复归类, 在所有入口按不依赖系统区域的名字排序.</summary>
    public static IEnumerable<DocEntry> Unique(IEnumerable<DocEntry> entries) => entries
        .DistinctBy(entry => entry.Name, StringComparer.Ordinal)
        .OrderBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase).ThenBy(entry => entry.Name, StringComparer.Ordinal);

    /// <summary>从规范标识和当前界面语言构造函数简介与中英文参考链接.</summary>
    public static DocRow Row(DocEntry entry, bool english)
    {
        var section = entry.Language == "dax" ? "dax" : "powerquery-m";
        var path = $"{section}/{entry.Slug}?WT.mc_id=DP-MVP-5005257";
        return new(entry.Name, Category(entry, english), Summary(entry, english),
            $"https://learn.microsoft.com/zh-cn/{path}", $"https://learn.microsoft.com/en-us/{path}",
            entry.GuideSlug is null ? null : $"https://dax.guide/{entry.GuideSlug}/");
    }

    /// <summary>取得当前语言分类标签.</summary>
    private static string Category(DocEntry entry, bool english) => english ? entry.CategoryEn : entry.CategoryZh;

    /// <summary>返回当前语言已经审阅的用途说明, 搜索与阅读使用同一字段.</summary>
    private static string Summary(DocEntry entry, bool english) => english ? entry.SummaryEn : entry.SummaryZh;
}
