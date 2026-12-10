// FilePath    : pbi-utils\src\PbiUtils.Application\Code\Tmdl\TmdlFormatter.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 按 TMDL 的缩进层级和赋值边界排版声明, 复用 DAX/M 格式化并保留逐字表达式.

using System.Text;
using PbiUtils.Application.Code.Dax;
using PbiUtils.Application.Code.PowerQuery;
using PbiUtils.Core;

namespace PbiUtils.Application.Code.Tmdl;

/// <summary>只处理本地文本, 无需完整模型或执行表达式; 保留局部声明、引用和成员次序.</summary>
public static class TmdlFormatter
{
    private const int MaximumLength = 30000;
    private const int TabWidth = 4;
    private enum Language { Opaque, Dax, M }
    private sealed record Section(string Indent, string Layout, string Kind, string Value, Language? DefaultLanguage);
    private readonly record struct Line(string Text, string Ending);

    /// <summary>按对象层级使用单个 Tab, 分隔声明和属性值, 对能确定语言的非围栏表达式使用共享格式.</summary>
    /// <param name="source">完整 TMDL 文档或代码片段; 至多 30000 个字符, 三反引号块逐字保留.</param>
    /// <param name="cancellationToken">读取声明、布局和处理内嵌表达式时传播的取消信号.</param>
    /// <returns>可重复格式化的文本; 该操作不校验模型引用是否存在.</returns>
    /// <exception cref="AppException">边界、内嵌代码或字符预算无效, 不返回部分结果.</exception>
    /// <exception cref="OperationCanceledException">调用方取消格式化.</exception>
    public static string Format(string source, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(source)) throw Invalid();
        if (source.Length > MaximumLength) throw Limit();
        var lines = SplitLines(source);
        var newline = lines[0].Ending.Length > 0 ? lines[0].Ending : "\n";
        var output = new StringBuilder(source.Length);
        var sections = new Stack<Section>();
        var baseIndent = Indent(lines.First(line => line.Text.Trim().Length > 0).Text);

        for (var i = 0; i < lines.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var line = lines[i];
            var prefix = Indent(line.Text);
            var text = line.Text[prefix.Length..];
            if (text.Length == 0)
            {
                output.Append(line.Ending);
                continue;
            }
            // 声明仍按可比较的前缀定位, 表达式内的混合缩进由 ReadBody 单独识别.
            while (sections.TryPeek(out var top) && !IsChild(prefix, top.Indent))
            {
                if (!top.Indent.StartsWith(prefix, StringComparison.Ordinal)) throw Invalid();
                sections.Pop();
            }
            sections.TryPeek(out var parent);
            var layout = parent is null ? prefix[..Math.Min(baseIndent.Length, prefix.Length)] : parent.Layout + "\t";
            if (text.StartsWith("///", StringComparison.Ordinal))
            {
                // 描述紧邻声明, 不创建自己的子作用域.
                output.Append(layout).Append(text).Append(line.Ending);
                continue;
            }
            if (!char.IsAsciiLetter(text[0])) throw Invalid();

            var split = Delimiter(text);
            var head = (split < 0 ? text : text[..split]).TrimEnd(' ', '\t');
            var wordEnd = head.AsSpan().IndexOfAny(' ', '\t');
            var keyword = wordEnd < 0 ? head : head[..wordEnd];
            var name = wordEnd < 0 ? "" : head[wordEnd..].TrimStart(' ', '\t');
            var kind = keyword.ToLowerInvariant();
            var value = split < 0 ? "" : text[(split + 1)..].TrimStart(' ', '\t');
            var defaultLanguage = ObjectDefaultLanguage(kind, name.Length > 0, parent);
            sections.Push(new(prefix, layout, kind, value, defaultLanguage));
            output.Append(layout).Append(keyword);
            if (name.Length > 0) output.Append(' ').Append(name);
            if (split < 0 || text[split] == ':')
            {
                if (split >= 0)
                {
                    output.Append(':');
                    if (value.Length > 0) output.Append(' ').Append(value);
                }
                output.Append(line.Ending);
                continue;
            }
            output.Append(" =");
            if (value.TrimEnd(' ', '\t') == "```")
            {
                output.Append(" ```").Append(line.Ending);
                // 结束围栏及内部最小缩进共同决定 TOM 回读值, 整块连同行结束符原样输出.
                do
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (++i >= lines.Count) throw Invalid();
                    output.Append(lines[i].Text).Append(lines[i].Ending);
                } while (lines[i].Text.Trim(' ', '\t') != "```");
                continue;
            }

            var language = defaultLanguage ?? PropertyLanguage(kind, parent);
            // 对象的直接子属性比默认表达式少缩进一层, 尤其是计算组的动态格式与分区 source 的 attributes.
            var bodyIndent = layout + (defaultLanguage.HasValue ? "\t\t" : "\t");
            if (value.Length == 0)
            {
                var body = ReadBody(lines, prefix, ref i, out var mixedTabOffset);
                if (body.Length == 0)
                {
                    output.Append(line.Ending);
                    continue;
                }
                // 前导空行是表达式的一部分. 此处也包括非代码的 SQL、JSON 和原文 annotation.
                if (language == Language.Opaque || char.IsWhiteSpace(body[0]))
                {
                    // 公共缩进移到新列时保留内部 Tab 的制表位, 否则原有同宽正文行可能被读成属性.
                    if (mixedTabOffset is { } offset)
                    {
                        var padding = (offset - IndentWidth(bodyIndent) % TabWidth + TabWidth) % TabWidth;
                        bodyIndent += new string(' ', padding);
                    }
                    WriteBlock(output, body, bodyIndent, line.Ending, lines[i].Ending);
                }
                else
                    WriteExpression(output, FormatExpression(body, language, cancellationToken), bodyIndent, line.Ending, lines[i].Ending);
            }
            else if (language != Language.Opaque)
                WriteExpression(output, FormatExpression(value, language, cancellationToken), bodyIndent,
                    line.Ending.Length > 0 ? line.Ending : newline, line.Ending);
            else output.Append(' ').Append(value).Append(line.Ending);

            if (output.Length > MaximumLength) throw Limit();
        }
        if (output.Length > MaximumLength) throw Limit();
        return output.ToString();
    }

    /// <summary>按 TOM 的普通正文规则读取有效行, 文本边界不足时抛出格式错误.</summary>
    /// <param name="lines">保留原物理行尾的文档.</param>
    /// <param name="parentIndent">拥有正文的声明缩进.</param>
    /// <param name="index">定义所在行; 有正文时更新为正文最后一行.</param>
    /// <param name="mixedTabOffset">混合缩进时公共缩进在制表位内的列偏移, 供输出重建; 普通缩进时为 null.</param>
    /// <returns>去除公共缩进和行末空白的正文.</returns>
    private static string ReadBody(List<Line> lines, string parentIndent, ref int index, out int? mixedTabOffset)
    {
        mixedTabOffset = null;
        var first = index + 1;
        while (first < lines.Count && string.IsNullOrWhiteSpace(lines[first].Text)) first++;
        if (first == lines.Count) return "";
        var bodyPrefix = Indent(lines[first].Text);
        var bodyWidth = IndentWidth(bodyPrefix);
        if (bodyWidth <= IndentWidth(parentIndent)) throw Invalid();
        var commonLength = bodyPrefix.Length;
        var last = first;
        for (var next = first + 1; next < lines.Count; next++)
        {
            var text = lines[next].Text;
            if (string.IsNullOrWhiteSpace(text)) continue;
            // 正文范围按展开后的宽度判断, 但 TOM 只剥离实际共有的缩进字符.
            var nextIndent = Indent(text);
            if (IndentWidth(nextIndent) < bodyWidth) break;
            commonLength = bodyPrefix.AsSpan(0, commonLength).CommonPrefixLength(nextIndent.AsSpan());
            last = next;
        }
        if (commonLength != bodyPrefix.Length)
            mixedTabOffset = IndentWidth(bodyPrefix.AsSpan(0, commonLength)) % TabWidth;
        var body = new StringBuilder();
        for (var j = index + 1; j <= last; j++)
        {
            // 普通块的行末空白在 TOM 读取时丢弃. 在格式化前处理, 防止转为围栏后改变字符串内容.
            var part = lines[j].Text.AsSpan().TrimEnd();
            if (!part.IsEmpty) body.Append(part[commonLength..]);
            if (j < last) body.Append(lines[j].Ending);
        }
        index = last;
        return body.ToString();
    }

    /// <summary>根据对象声明及直属分区判断 TOM 默认表达式的语言. Opaque 表示原文对象, null 表示普通属性.</summary>
    private static Language? ObjectDefaultLanguage(string kind, bool named, Section? parent) => kind switch
    {
        "expression" when named => Language.M,
        "source" when parent?.Kind == "partition" && parent.Value.TrimEnd().Equals("m", StringComparison.OrdinalIgnoreCase) => Language.M,
        "source" when parent?.Kind == "partition" && parent.Value.TrimEnd().Equals("calculated", StringComparison.OrdinalIgnoreCase) => Language.Dax,
        "measure" or "function" or "column" or "calculationitem" or "tablepermission" or "formatstringdefinition" or "detailrowsdefinition"
            or "calculationexpression" or "datacoveragedefinition" or "noselectionexpression" or "multipleoremptyselectionexpression" => Language.Dax,
        "linguisticmetadata" or "dataaccessoptions" or "automaticaggregationoptions" or "connectiondetails" or "options"
            or "credential" or "changedproperty" or "calendarcolumngroup" => Language.Opaque,
        _ when named => Language.Opaque,
        _ => null
    };

    /// <summary>显式 expression 继承父对象已确定的语言; 未知上下文、原生查询和 JSON 保留原文.</summary>
    private static Language PropertyLanguage(string kind, Section? parent) => kind switch
    {
        "expression" => parent?.DefaultLanguage ?? Language.Opaque,
        "sourceexpression" or "pollingexpression" => Language.M,
        "filterexpression" or "statusexpression" or "targetexpression" or "trendexpression" => Language.Dax,
        _ => Language.Opaque
    };

    /// <summary>按 TMDL 已确定的 M 或 DAX 正文槽格式化, 返回无定义头的内容, 取消、语法及容量错误向调用方传播.</summary>
    private static string FormatExpression(string source, Language language, CancellationToken token) => language == Language.M
        ? PowerQueryFormatter.Format(source, token) : DaxFormatter.FormatExpression(source, token);

    /// <summary>按表达式布局选择行内、普通块或逐字围栏. TOM 只在围栏内保留物理行末空白.</summary>
    private static void WriteExpression(StringBuilder output, string value, string indent, string firstEnding, string lastEnding)
    {
        var lines = SplitLines(value);
        if (lines.Any(line => line.Text.EndsWith(' ') || line.Text.EndsWith('\t')))
        {
            // M 字符串或注释自身可能含有结束围栏, 此时不能生成歧义的元数据.
            if (lines.Any(line => line.Text.Trim(' ', '\t') == "```")) throw Invalid();
            output.Append(" ```");
            WriteBlock(output, value, indent, firstEnding, firstEnding);
            output.Append(indent).Append("```").Append(lastEnding);
        }
        else if (value.AsSpan().ContainsAny('\r', '\n')) WriteBlock(output, value, indent, firstEnding, lastEnding);
        else output.Append(' ').Append(value).Append(lastEnding);
    }

    /// <summary>仅加上 TMDL 读取时会去除的外层缩进, 保留内层字符和混合换行符.</summary>
    private static void WriteBlock(StringBuilder output, string value, string indent, string firstEnding, string lastEnding)
    {
        output.Append(firstEnding);
        foreach (var line in SplitLines(value))
        {
            if (line.Text.Length != 0) output.Append(indent);
            output.Append(line.Text).Append(line.Ending);
            if (output.Length > MaximumLength) throw Limit();
        }
        output.Append(lastEnding);
    }

    /// <summary>只在声明左侧识别赋值分隔符; 单引号标识符可包含转义引号、冒号或等号.</summary>
    private static int Delimiter(string text)
    {
        var quoted = false;
        for (var i = 0; i < text.Length; i++)
        {
            if (!quoted && text[i] is '=' or ':') return i;
            if (text[i] != '\'') continue;
            if (quoted && i + 1 < text.Length && text[i + 1] == '\'') i++;
            else quoted = !quoted;
        }
        if (quoted) throw Invalid();
        return -1;
    }

    /// <summary>切分物理行同时保存每个实际行尾, 不转换词元内部的 CRLF、LF 或 CR.</summary>
    private static List<Line> SplitLines(string source)
    {
        var lines = new List<Line>();
        for (var start = 0; start < source.Length;)
        {
            var index = source.AsSpan(start).IndexOfAny('\r', '\n');
            var end = index < 0 ? source.Length : start + index;
            var next = end < source.Length && source[end] == '\r' && end + 1 < source.Length && source[end + 1] == '\n' ? end + 2 : Math.Min(end + 1, source.Length);
            lines.Add(new(source[start..end], source[end..next]));
            start = next;
        }
        return lines;
    }

    /// <summary>读取结构前缀, 仅把 Tab 与普通空格视为缩进.</summary>
    private static string Indent(string line) => line[..(line.Length - line.AsSpan().TrimStart(" \t").Length)];
    /// <summary>按 TOM 的四列制表位计算正文缩进宽度.</summary>
    /// <param name="indent">由 Tab 和空格组成的行前缀.</param>
    /// <returns>从行首开始的缩进列数.</returns>
    private static int IndentWidth(ReadOnlySpan<char> indent)
    {
        var width = 0;
        foreach (var character in indent)
            width += character == '\t' ? TabWidth - width % TabWidth : 1;
        return width;
    }

    /// <summary>按实际前缀判断父子, 不改变同级成员的顺序或归属.</summary>
    private static bool IsChild(string indent, string parent) => indent.Length > parent.Length && indent.StartsWith(parent, StringComparison.Ordinal);
    /// <summary>对不完整的 TMDL 名称或表达式返回固定错误, 不回显用户代码.</summary>
    private static AppException Invalid() => new("TMDL_FORMAT_INVALID", "TMDL 声明或表达式边界不完整");
    /// <summary>输入或输出越界时整份拒绝, 不截断表达式.</summary>
    private static AppException Limit() => new("TMDL_FORMAT_LIMIT", "TMDL 原文或格式化结果超过 30000 字符");
}
