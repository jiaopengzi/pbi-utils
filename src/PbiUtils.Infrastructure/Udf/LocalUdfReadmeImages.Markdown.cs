// FilePath    : pbi-utils\src\PbiUtils.Infrastructure\Udf\LocalUdfReadmeImages.Markdown.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 定位本地 UDF 文档中可读写的图片目的地, 保持 Markdown 原排版.

using System.Text.RegularExpressions;

namespace PbiUtils.Infrastructure.Udf;

internal static partial class LocalUdfReadmeImages
{
    // 可读目录及旧图片名无括号和空格. 这里只定位目的地, 文件访问仍由归属和规范路径校验决定.
    private const string Destination = """(?:<(?<path>[^<>\s]+)>|(?<path>[^<>\s()]+))""";
    private const string Title = """(?:"(?:\\[^\r\n]|[^"\\])*"|'(?:\\[^\r\n]|[^'\\])*'|\((?:\\[^\r\n]|[^()\\])*\))""";
    private const string Container = """(?:[ ]{0,3}>[ \t]?)*[ ]{0,3}""";
    private const string ListMarker = """(?:(?:[-+*]|[0-9]{1,9}[.)])[ \t]+)?""";
    private const string LineBreak = """\r?\n""";

    /// <summary>检查包说明实际显示的媒体地址, 跳过代码示例. 导出不能依赖本机图片或内嵌数据.</summary>
    /// <param name="markdown">本地函数的原始说明.</param>
    /// <returns>存在非公开网络地址或含凭据的图片引用时返回 true.</returns>
    internal static bool HasUnsupportedExportImage(string markdown)
    {
        if (References(markdown).Any(reference => Unsupported(reference.Value))) return true;
        // 本地图片管理仅识别规范目的地. 外部 Markdown 渲染器还可以显示未加引号的 src 和带括号的路径.
        var prose = MaskCode(markdown);
        foreach (Match image in HtmlPictures().Matches(prose))
            foreach (Match attribute in UnquotedSource().Matches(image.Value))
                if (Unsupported(attribute.Groups["path"].Value)) return true;
        foreach (Match image in MarkdownPictures().Matches(prose))
        {
            var end = image.Index + image.Length;
            if (image.Groups["path"].Success || end >= prose.Length || prose[end] != '(') continue;
            var tail = prose.AsSpan(end + 1).TrimStart();
            var close = tail.IndexOf(')');
            if (close >= 0 && Unsupported(tail[..close].ToString())) return true;
        }
        return false;

        static bool Unsupported(string path) =>
            !Uri.TryCreate(path, UriKind.Absolute, out var url) || url.Scheme is not ("https" or "http") ||
            url.IsLoopback || url.UserInfo.Length != 0;
    }

    [GeneratedRegex("""\ssrc\s*=\s*(?<path>[^\s"'<>=]+)""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 1000)]
    private static partial Regex UnquotedSource();

    /// <summary>定位内联图片、实际用于图片的引用定义和可渲染的 HTML 图片属性.</summary>
    private static IEnumerable<ImageReference> References(string markdown)
    {
        var prose = MaskCode(markdown);
        var references = new List<ImageReference>();
        var markdownProse = HtmlPictures().Replace(prose, image =>
        {
            // 与详情渲染相同, 重复 src 使用最后一个带引号的值. 属性内的 Markdown 保持文字.
            var source = HtmlAttributes().Matches(prose, image.Index).Cast<Match>()
                .TakeWhile(match => match.Index + match.Length <= image.Index + image.Length)
                .LastOrDefault(match => match.Groups["attribute"].Value.Equals("src", StringComparison.OrdinalIgnoreCase));
            if (source is not null)
            {
                var path = source.Groups["path"];
                references.Add(new(path.Value, path.Index, path.Length));
            }
            return MaskMatch(image);
        });
        var definitions = ReferenceDefinitions().Matches(markdownProse)
            .ToLookup(match => ReferenceKey(match.Groups["label"].Value), StringComparer.Ordinal);
        foreach (Match match in MarkdownPictures().Matches(markdownProse))
        {
            if (match.Groups["path"] is { Success: true } path)
            {
                references.Add(MarkdownReference(path));
                continue;
            }
            var label = match.Groups["reference"].Value;
            if (label.Length == 0) label = match.Groups["alt"].Value;
            var definition = definitions[ReferenceKey(label)].FirstOrDefault();
            if (definition is not null) references.Add(MarkdownReference(definition.Groups["path"]));
        }
        return references.OrderBy(path => path.Index).DistinctBy(path => path.Index);
    }

    /// <summary>解码 Markdown 目的地中受管文件名可用的转义符号, 同时保留原文替换范围.</summary>
    private static ImageReference MarkdownReference(Group path) =>
        new(DestinationEscapes().Replace(path.Value, "$1"), path.Index, path.Length);

    /// <summary>命名引用的标签按渲染器规则合并空白, 并在同一文档忽略大小写.</summary>
    private static string ReferenceKey(string label) => LabelWhitespace().Replace(label.Trim(), " ").ToLowerInvariant();

    /// <summary>迁出时保护仍在疑似图片语法中的旧文件; 普通文字、未使用的定义和代码样例可以原样保留.</summary>
    private static bool HasUnresolvedReference(string markdown, string prefix, IEnumerable<string> names)
    {
        var prose = ReferenceDefinitions().Replace(MaskCode(markdown), MaskMatch);
        var owned = names.ToHashSet(StringComparer.Ordinal);
        return PossiblePictureDestinations().Matches(prose).Any(match =>
            ScopedFileName(match.Groups["path"].Value, prefix) is { } name && owned.Contains(name));
    }

    /// <summary>按行遮蔽围栏和缩进代码, 再处理反引号代码, 所有字符位置仍对应原文.</summary>
    private static string MaskCode(string markdown)
    {
        var result = markdown.ToCharArray();
        var source = markdown.AsSpan();
        var fence = '\0';
        var fenceLength = 0;
        var fenceDepth = 0;
        var fenceIndent = 0;
        var indented = false;
        var previousBlank = true;
        var index = 0;
        while (index < source.Length)
        {
            var next = source[index..].IndexOf('\n');
            var length = next < 0 ? source.Length - index : next + 1;
            var line = source.Slice(index, length).TrimEnd('\n').TrimEnd('\r');
            var (start, depth) = ContentStart(line);
            var body = line[start..];
            var blank = body.Trim().IsEmpty;
            var indentation = body.IndexOfAnyExcept(' ');
            var content = body.TrimStart(' ');
            if (fence != '\0' && (depth < fenceDepth || depth == fenceDepth && !blank && indentation < fenceIndent))
                fence = '\0';
            if (fence != '\0')
            {
                // 容器结束即终止其中的围栏, 不遮蔽接下来的正文.
                var width = FenceWidth(content, fence);
                if (depth == fenceDepth && indentation >= fenceIndent && indentation <= fenceIndent + 3 &&
                    width >= fenceLength && content[width..].Trim().IsEmpty)
                    fence = '\0';
                Blank(result.AsSpan(index, line.Length));
            }
            else if (TryOpenFence(content, indentation, out fence, out fenceLength, out fenceIndent))
            {
                fenceDepth = depth;
                Blank(result.AsSpan(index, line.Length));
            }
            else
            {
                indented = (indented || previousBlank) && (blank || indentation >= 4 || !body.IsEmpty && body[0] == '\t');
                if (indented && !blank) Blank(result.AsSpan(index, line.Length));
            }
            previousBlank = blank;
            index += length;
        }
        return InlineCode().Replace(new string(result), MaskMatch);
    }

    /// <summary>定位行首嵌套引用的内容起点, 供文档围栏跟踪容器边界.</summary>
    private static (int Start, int Depth) ContentStart(ReadOnlySpan<char> line)
    {
        var start = 0;
        var depth = 0;
        while (start < line.Length)
        {
            var mark = start;
            while (mark < line.Length && mark - start < 3 && line[mark] == ' ') mark++;
            if (mark == line.Length || line[mark] != '>') break;
            depth++;
            start = mark + 1;
            if (start < line.Length && line[start] is ' ' or '\t') start++;
        }
        return (start, depth);
    }

    /// <summary>识别 CommonMark 围栏起始标记及长度, 不把正文内的短反引号误当成围栏.</summary>
    private static bool TryOpenFence(ReadOnlySpan<char> content, int indentation, out char marker, out int length, out int itemIndent)
    {
        marker = '\0';
        length = 0;
        itemIndent = 0;
        if (indentation is < 0 or > 3 || content.IsEmpty) return false;
        foreach (var item in FenceListPrefix().EnumerateMatches(content))
        {
            itemIndent = indentation + item.Length;
            content = content[item.Length..];
            break;
        }
        if (content.IsEmpty || content[0] is not ('`' or '~')) return false;
        var width = FenceWidth(content, content[0]);
        if (width < 3 || content[0] == '`' && content[width..].Contains('`')) return false;
        marker = content[0];
        length = width;
        return true;
    }

    /// <summary>返回行首相同围栏字符的宽度.</summary>
    private static int FenceWidth(ReadOnlySpan<char> text, char marker)
    {
        var end = text.IndexOfAnyExcept(marker);
        return end < 0 ? text.Length : end;
    }

    /// <summary>将指定片段遮蔽为等长空白, 保留 CR/LF 作为结构边界.</summary>
    private static string MaskMatch(Match match) => string.Create(match.Length, match.Value, (result, text) =>
    {
        text.AsSpan().CopyTo(result);
        Blank(result);
    });

    private static void Blank(Span<char> text)
    {
        for (var index = 0; index < text.Length; index++)
            if (text[index] is not ('\r' or '\n')) text[index] = ' ';
    }

    [GeneratedRegex("""(?<!\\)(?:\\\\)*!\[(?<alt>(?:\\[^\r\n]|(?<bracket>\[)|(?<-bracket>\])|[^\[\]\\\r\n]|\r?\n(?![ \t]*\r?\n))*?)(?(bracket)(?!))\](?:\([ \t\r\n]*""" +
        Destination + """(?:[ \t\r\n]+""" + Title + """)?[ \t\r\n]*\)|\[(?<reference>(?:\\[^\r\n]|[^\[\]\\\r\n])*)\])?""",
        RegexOptions.CultureInvariant, 1000)]
    private static partial Regex MarkdownPictures();

    [GeneratedRegex("^" + Container + ListMarker + """\[(?<label>(?:\\[^\r\n]|[^\[\]\\\r\n])+)\]:[ \t]*(?:""" + LineBreak + Container + ")?" +
        Destination + """(?:[ \t]+""" + Title + """)?[ \t]*(?=\r?$)""", RegexOptions.Multiline | RegexOptions.CultureInvariant, 1000)]
    private static partial Regex ReferenceDefinitions();

    [GeneratedRegex("""(?<!\\)(?:\\\\)*<img\b[^<>]{1,4096}>""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, 1000)]
    private static partial Regex HtmlPictures();

    [GeneratedRegex("""\s(?<attribute>[\w:-]+)\s*=\s*(?:"(?<path>[^"<>]*)"|'(?<path>[^'<>]*)')""", RegexOptions.CultureInvariant, 1000)]
    private static partial Regex HtmlAttributes();

    [GeneratedRegex("""(?<!\\)(?:\\\\)*(?:!\[[^\r\n]*?\]\([ \t\r\n]*<?|<img\b[^<>]{0,4096}?\ssrc\s*=\s*["'])(?<path>""" +
        ImagePrefix + """[A-Za-z0-9_.+-]+/[0-9]+\.png)(?=[<>"'()\s]|$)""",
        RegexOptions.CultureInvariant, 1000)]
    private static partial Regex PossiblePictureDestinations();

    [GeneratedRegex("""\A(?:[-+*]|[0-9]{1,9}[.)])[ ]{1,4}(?![ \t])""", RegexOptions.CultureInvariant, 1000)]
    private static partial Regex FenceListPrefix();

    [GeneratedRegex("""(?<![\\`])(?<ticks>`+)(?!`)(?:[^\r\n]|\r?\n(?![ \t]*\r?\n))*?(?<!`)\k<ticks>(?!`)""", RegexOptions.CultureInvariant, 1000)]
    private static partial Regex InlineCode();

    [GeneratedRegex("""\s+""", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex LabelWhitespace();

    [GeneratedRegex("""\\([.+_/-])""", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex DestinationEscapes();

    private readonly record struct ImageReference(string Value, int Index, int Length);
}
