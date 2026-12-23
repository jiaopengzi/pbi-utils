// FilePath    : pbi-utils\src\PbiUtils.Infrastructure\Udf\LocalUdfExportIndex.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 保留包说明中的人工内容, 只生成有边界的函数索引与安装前提.

using System.Text;
using PbiUtils.Application.Udf;
using PbiUtils.Core;

namespace PbiUtils.Infrastructure.Udf;

/// <summary>保留用户原文、UTF-8 字节序标记及标记外换行. 无标记时显式报告插入位置.</summary>
internal sealed record LocalUdfExportIndex(string Mode, string Markdown, byte[] Bytes)
{
    private const string Start = "<!-- pbi-utils:functions:start -->";
    private const string End = "<!-- pbi-utils:functions:end -->";
    private static readonly UTF8Encoding Utf8 = new(false, true);

    /// <summary>解析现有包说明并计算本次索引及完整包说明. 不信任不完整、重复、颠倒或非独立成行的标记.</summary>
    /// <param name="source">只读包清单.</param>
    /// <param name="selection">本包选择和精确外部前提.</param>
    /// <param name="bytes">已有包 README 的原始字节, 不存在时为空引用.</param>
    /// <param name="position">首次插入的位置, 默认追加.</param>
    /// <returns>预览所见索引和待发布字节.</returns>
    internal static LocalUdfExportIndex Build(LocalUdfExportSource source, LocalUdfExportSelection selection, byte[]? bytes, string? position)
    {
        var text = bytes is null ? "" : Decode(bytes);
        var bom = text.StartsWith('\uFEFF');
        if (bom) text = text[1..];
        var newline = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var index = Render(selection).ReplaceLineEndings(newline);
        var block = Start + newline + index + End;
        var start = text.IndexOf(Start, StringComparison.Ordinal);
        var end = text.IndexOf(End, StringComparison.Ordinal);
        string result;
        string mode;
        if (text.Contains("pbi-utils:functions:", StringComparison.OrdinalIgnoreCase))
        {
            if (start < 0 || end <= start || text.Split("pbi-utils:functions:", StringSplitOptions.None).Length != 3 ||
                !IsLine(start, Start.Length) || !IsLine(end, End.Length)) throw Invalid();
            mode = "update";
            result = text[..start] + block + text[(end + End.Length)..];
        }
        else
        {
            var section = "## 函数索引" + newline + newline + block + newline;
            mode = text.Length == 0 ? "create" : position ?? "append";
            result = mode switch
            {
                "create" => $"# {source.Id}\n\n{source.Description}\n\n" + section,
                "prepend" => section + newline + text,
                _ => text + (text.EndsWith('\n') ? newline : newline + newline) + section
            };
        }
        return new(mode, index, Utf8.GetBytes((bom ? "\uFEFF" : "") + result));

        bool IsLine(int offset, int length) => (offset == 0 || text[offset - 1] == '\n') &&
            (offset + length == text.Length || text[offset + length] == '\n' || text.AsSpan(offset + length).StartsWith("\r\n"));
    }

    /// <summary>只把公开摘要放进表格. 安装前提使用函数版本, 不推断对应包的版本.</summary>
    private static string Render(LocalUdfExportSelection selection)
    {
        var result = new StringBuilder();
        if (selection.Prerequisites.Length > 0)
        {
            result.Append("> **安装前提**　请先安装包含以下函数的版本，再安装本包。\n>\n");
            foreach (var dependency in selection.Prerequisites)
                result.Append("> - `").Append(dependency.Function).Append("` ").Append(dependency.Version).Append('\n');
            result.Append('\n');
        }
        result.Append("| 函数 | 功能 | 详细文档 |\n| --- | --- | --- |\n");
        foreach (var entry in selection.Functions.OrderBy(e => e.Definition.Name, StringComparer.Ordinal))
        {
            var name = entry.Definition.Name;
            var description = entry.Definition.Metadata?.Description;
            if (string.IsNullOrWhiteSpace(description)) description = entry.Function!.Description.ReplaceLineEndings("\n").Split('\n')[0];
            // 保留摘要中的加粗、行内代码和 DAX 双引号, 禁止 HTML、链接、额外列和伪造索引标记.
            var summary = description.ReplaceLineEndings(" ").Trim()
                .Replace("&", "&amp;", StringComparison.Ordinal).Replace("<", "&lt;", StringComparison.Ordinal).Replace(">", "&gt;", StringComparison.Ordinal)
                .Replace("pbi-utils:functions:", "pbi-utils&#58;functions:", StringComparison.Ordinal);
            foreach (var c in @"\|[]") summary = summary.Replace(c.ToString(), "\\" + c, StringComparison.Ordinal);
            result.Append("| `").Append(name).Append("` | ").Append(summary).Append(" | [查看文档](../docs/functions/")
                .Append(Uri.EscapeDataString(name)).Append(".md) |\n");
        }
        return result.ToString();
    }

    /// <summary>严格解码, 防止将非法字节静默替换后写回.</summary>
    internal static string Decode(byte[] bytes)
    {
        try { return Utf8.GetString(bytes); }
        catch (DecoderFallbackException) { throw Invalid(); }
    }

    private static AppException Invalid() => new("UDF_EXPORT_INDEX", "请核对包说明的 UTF-8 编码及函数索引标记是否完整且唯一");
}
