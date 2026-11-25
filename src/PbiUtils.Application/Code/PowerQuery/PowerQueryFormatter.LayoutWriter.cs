// FilePath    : pbi-utils\src\PbiUtils.Application\Code\PowerQuery\PowerQueryFormatter.LayoutWriter.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 度量 M 词元的内联宽度, 按 UTF8 预算写入保真的源码和布局间隙.

using System.Buffers;
using System.Text;

namespace PbiUtils.Application.Code.PowerQuery;

public static partial class PowerQueryFormatter
{
    /// <summary>持有一次布局的列位置、词元间距和输出预算. 不求值或修改任何 M 词元.</summary>
    private sealed partial class LayoutWriter(IReadOnlyList<Token> tokens, Dictionary<int, string> protectedGaps, CancellationToken cancellationToken)
    {
        private const int IndentWidth = 2;
        private static readonly SearchValues<char> LineEndings = SearchValues.Create("\r\n\u0085\u2028\u2029");
        private static readonly HashSet<string> SpacedOpeners = new("as is type table nullable function if then else in otherwise each error meta let try and or not catch".Split(' '), StringComparer.Ordinal);
        private readonly StringBuilder output = new();
        private readonly int[] gaps = new int[tokens.Count];
        private readonly int[] lengths = new int[tokens.Count + 1];
        private readonly int[] forced = new int[tokens.Count + 1];
        private readonly int[] nextInlineLineEnd = new int[tokens.Count + 1];
        private readonly bool[] inlineBlockComments = new bool[tokens.Count];
        private int position;
        private int column;
        private int bytesWritten;
        private int lineRevision;
        private bool AtLineStart => output.Length == 0 || output[^1] == '\n';

        /// <summary>预先累计词元宽度与强制换行标记, 并索引行尾注释, 供嵌套容器按物理行度量宽度.</summary>
        private void Measure(Node root)
        {
            for (var index = 0; index < tokens.Count; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                gaps[index] = protectedGaps.TryGetValue(index, out var gap) ? gap.Length : SpaceBefore(index);
            }
            MarkStructure(root);
            for (var index = 0; index < tokens.Count; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var token = tokens[index];
                lengths[index + 1] = lengths[index] + token.Text.Length + gaps[index];
                if (token.Kind == TokenKind.LineComment && nextInlineLineEnd[index] == 0
                    || OwnLineComment(index) || token.Text.AsSpan().ContainsAny(LineEndings)) forced[index + 1] = 1;
                forced[index + 1] += forced[index];
            }
            // 行尾注释结束的物理行可以继续内联容器. 记录最近的断点, 普通节点仍按前缀和直接判断.
            nextInlineLineEnd[^1] = tokens.Count;
            for (var index = tokens.Count - 1; index >= 0; index--)
                nextInlineLineEnd[index] = nextInlineLineEnd[index] != 0 ? index : nextInlineLineEnd[index + 1];
        }

        /// <summary>使用真实语法节点标记 let/section 和一元符号, 不把字段中的关键字或二元减号误判为前缀.</summary>
        private void MarkStructure(Node node)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (node.Kind is "let" or "section") forced[node.Start + 1] = 1;
            if (node.Kind is "arguments" or "parameters" or "list" or "record") MarkItemComments(node);
            if (node.Kind == "postfix")
            {
                for (var i = 1; i < node.Children.Count; i++)
                {
                    var opener = node.Children[i].Start;
                    if (!IsComment(tokens[opener - 1])) gaps[opener] = 0;
                }
            }
            if (node.Kind == "unary" && tokens[node.Start].Text is "+" or "-" or "@")
            {
                var next = node.Start + 1;
                if (next < node.End && !IsComment(tokens[next]) && tokens[next].Text is not ("+" or "-")) gaps[next] = 0;
            }
            foreach (var child in node.Children) MarkStructure(child);
        }

        /// <summary>区分逗号列表的行尾注释与独立行注释. 同行的块注释贴住后续元素, 行注释只结束当前物理行.</summary>
        private void MarkItemComments(Node node)
        {
            for (var item = 0; item < node.Children.Count; item++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var end = item + 1 < node.Children.Count ? node.Children[item + 1].Start : node.End - 1;
                var afterComma = false;
                for (var index = node.Children[item].End; index < end; index++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var token = tokens[index];
                    if (token.Text == ",") afterComma = true;
                    if (token.Kind == TokenKind.LineComment && !token.StartsLine) nextInlineLineEnd[index] = 1;
                    if (token.Kind == TokenKind.BlockComment && !token.Text.AsSpan().ContainsAny(LineEndings))
                    {
                        // 逗号前的注释归前项; 与下一词元同一行的短块注释也可内联.
                        // 独占一行的项目说明和闭括号前的独立注释继续分行.
                        var next = tokens[index + 1];
                        inlineBlockComments[index] = !token.StartsLine || !next.StartsLine || next.Text == ",";
                        if (inlineBlockComments[index] && afterComma && index + 1 == end) gaps[end] = 0;
                    }
                }
            }
        }

        /// <summary>返回区间自身的内联长度, 不包含首词元前的空格.</summary>
        private int FlatPrefix(int start, int end)
            => start == end ? 0 : lengths[end] - lengths[start + 1] + tokens[start].Text.Length;

        /// <summary>从给定起始列逐行检查内联宽度. 尾随行注释之后从当前层级继续, 结构性换行和多行字面量单独排版.</summary>
        private bool Fits(Node node, int startColumn, int indent)
        {
            if (forced[node.End] != forced[node.Start]) return false;
            var start = node.Start;
            for (var lineEnd = nextInlineLineEnd[start]; lineEnd < node.End; lineEnd = nextInlineLineEnd[start])
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (startColumn + FlatPrefix(start, lineEnd + 1) > TargetWidth) return false;
                start = lineEnd + 1;
                startColumn = indent * IndentWidth;
            }
            return startColumn + FlatPrefix(start, node.End) <= TargetWidth;
        }

        /// <summary>取得即将写入的词元左边界, 包含行首缩进或相邻词元间的空格.</summary>
        private int StartColumn(int indent) => AtLineStart ? indent * IndentWidth : column + gaps[position];

        /// <summary>将分隔符和行尾注释留在原节点, 让后续独立注释与目标节点一起换行.</summary>
        private void Before(int target, int indent, bool newLine, bool joinLeadingComment = false)
        {
            if (newLine)
            {
                var first = target;
                while (first > position && OwnLineComment(first - 1)) first--;
                WriteUntil(first, indent);
                NewLine();
            }
            WriteUntil(target, indent);
            if (newLine && !joinLeadingComment) NewLine();
        }

        /// <summary>判断注释是否必须保留独立起行. 可以折回相邻列表项的块注释不强制父容器断行.</summary>
        private bool OwnLineComment(int index) => IsComment(tokens[index]) && tokens[index].StartsLine && !inlineBlockComments[index];

        /// <summary>顺序写至指定词元之前. 保护广义名称内部空白及行注释尾空格, 超限或取消直接抛出.</summary>
        private void WriteUntil(int end, int indent)
        {
            while (position < end)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var item = tokens[position];
                if (protectedGaps.TryGetValue(position, out var gap)) Append(gap);
                else
                {
                    if (OwnLineComment(position) || item.StartsLine && position > 0 && tokens[position - 1].Kind == TokenKind.BlockComment && OwnLineComment(position - 1)) NewLine();
                    var spaces = AtLineStart ? indent * IndentWidth : gaps[position];
                    if (spaces > 0) Append(new string(' ', spaces));
                }
                Append(item.Text);
                position++;
                if (item.Kind == TokenKind.LineComment) NewLine();
            }
        }

        /// <summary>按示例序列化约定保留逗号、等号和 each 后的分隔空格, 注释原文由词元独立提供.</summary>
        private void NewLine()
        {
            if (AtLineStart) return;
            if (position > 0 && tokens[position - 1].Text is "," or "=" or "each") Append(" ");
            Append("\n");
        }

        /// <summary>累计 UTF8 字节并更新最后一行列位置, 超过上限时不返回部分源码.</summary>
        private void Append(string value)
        {
            bytesWritten += Utf8.GetByteCount(value);
            if (bytesWritten > MaximumOutputBytes) throw Limit();
            output.Append(value);
            var lastLine = value.AsSpan().LastIndexOfAny(LineEndings);
            if (lastLine >= 0) lineRevision++;
            column = lastLine < 0 ? column + value.Length : value.Length - lastLine - 1;
        }

        /// <summary>计算 M 词元间所需的空格, 调用、字段访问和 section 成员限定符紧邻其目标.</summary>
        private int SpaceBefore(int index)
        {
            if (index == 0) return 0;
            var current = tokens[index];
            var previous = tokens[index - 1];
            if (IsComment(current)) return previous.Text == "," ? 2 : 1;
            if (current.Text is ")" or "]" or "}" or "," or ";" or "." or "?" or "!" || previous.Text is "(" or "[" or "{" or "." or "@" or "!") return 0;
            if (current.Text is "(" or "[" or "{" && (previous.Kind == TokenKind.QuotedName || previous.Kind == TokenKind.Word && !SpacedOpeners.Contains(previous.Text)
                || previous.Text is ")" or "]" or "}" or "?")) return 0;
            return 1;
        }
    }
}
