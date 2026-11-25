// FilePath    : pbi-utils\src\PbiUtils.Application\Code\PowerQuery\PowerQueryFormatter.Layout.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 按实际起始列排版 M 表达式, 对齐可内联的步骤及记录字段.

namespace PbiUtils.Application.Code.PowerQuery;

public static partial class PowerQueryFormatter
{
    /// <summary>写入完整 M 源码, 仅调整已确认可修改的间隙. 取消或超出输出预算时终止.</summary>
    private static string Write(IReadOnlyList<Token> tokens, Node root, Dictionary<int, string> protectedGaps, CancellationToken token)
        => new LayoutWriter(tokens, protectedGaps, token).Format(root);

    private sealed partial class LayoutWriter
    {
        /// <summary>先记录不可内联的位置与各词元宽度, 再从根节点写到末尾注释.</summary>
        internal string Format(Node root)
        {
            Measure(root);
            WriteUntil(root.Start, 0);
            Visit(root, 0);
            WriteUntil(tokens.Count, lastTokenIndent);
            return output.ToString().TrimEnd('\n');
        }

        /// <summary>从当前列排版节点. 父节点负责节点前分隔符和换行, 每个词元仅输出一次.</summary>
        private void Visit(Node node, int indent, bool forceBreak = false)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var startColumn = StartColumn(indent);
            var broken = forceBreak || !Fits(node, startColumn, indent);
            if (node.Children.Count == 0 || node.Children[0].Start > node.Start) WriteUntil(node.Start + 1, indent);
            switch (node.Kind)
            {
                case "let":
                    var bindings = node.Children.Count - 1;
                    AlignPairs(node.Children, bindings, indent + 1);
                    if (tokens[position].Kind == TokenKind.LineComment) NewLine();
                    for (var i = 0; i < bindings; i++) Child(node.Children[i], indent + 1, true);
                    Before(node.Marker, indent, true);
                    WriteUntil(node.Marker + 1, indent);
                    Child(node.Children[^1], indent + 1, true);
                    break;
                case "attributedSection":
                    Child(node.Children[0], indent);
                    Child(node.Children[1], indent, true);
                    break;
                case "section":
                    foreach (var member in node.Children) Child(member, indent + 1, true);
                    break;
                case "function":
                    for (var i = 0; i < node.Children.Count - 1; i++) Child(node.Children[i], indent);
                    var body = node.Children[^1];
                    // 分行的花括号与箭头并排, 其内容自带一级缩进.
                    var pack = body.Kind is "record" or "list" or "parentheses" && !Fits(body, (indent + 1) * IndentWidth, indent + 1);
                    var move = broken && !pack;
                    WriteUntil(node.Marker + 1, indent);
                    Child(body, move ? indent + 1 : indent, move);
                    break;
                case "if":
                    Conditional(node, indent, broken);
                    break;
                case "try" when broken:
                    TryBranch(node.Children[0], indent + 1);
                    if (node.Children.Count > 1)
                    {
                        var handler = node.Children[1];
                        var keyword = PreviousCode(handler.Start);
                        Before(keyword, indent, true);
                        WriteUntil(keyword + 1, indent);
                        TryBranch(handler, indent + 1);
                    }
                    break;
                case "binding" or "field" when broken && node.Children[^1].Kind == "atom" && forced[node.End] == forced[node.Start]:
                    var value = node.Children[^1];
                    var equals = PreviousCode(value.Start);
                    if (node.Kind == "field") Child(node.Children[0], indent);
                    Before(equals, indent + 1, true);
                    WriteUntil(equals + 1, indent + 1);
                    Child(value, indent + 1);
                    break;
                case "postfix" when broken && node.Children.Count > 2 && node.Children[1].Kind != "arguments":
                    Child(node.Children[0], indent);
                    for (var i = 1; i < node.Children.Count; i++) Child(node.Children[i], indent + 1, true);
                    break;
                case "arguments" or "parameters" or "list" or "record" or "parentheses" or "selector" or "item":
                    if (broken && node.Children.Count > 0)
                    {
                        if (node.Kind == "record") AlignPairs(node.Children, node.Children.Count, indent + 1);
                        // 起始分隔符后尚无前一项可挂注释. 展开的容器按原顺序逐行写入首项说明.
                        while (position < node.Children[0].Start)
                        {
                            NewLine();
                            WriteUntil(position + 1, indent + 1);
                        }
                        foreach (var child in node.Children) Child(child, indent + 1, true);
                        var close = tokens[node.End - 1].Text == "?" ? PreviousCode(node.End - 1) : node.End - 1;
                        Before(close, indent, true);
                    }
                    else foreach (var child in node.Children) Child(child, indent);
                    break;
                default:
                    if (broken && node.Kind.StartsWith("binary", StringComparison.Ordinal))
                    {
                        // 展开的二元链也展开左侧累计的运算, 右操作数仍按自己的可用宽度排版.
                        var left = node.Children[0];
                        Child(left, indent, forceBreak: left.Kind.StartsWith("binary", StringComparison.Ordinal));
                        for (var i = 1; i < node.Children.Count; i++)
                        {
                            var operand = node.Children[i];
                            var op = PreviousCode(operand.Start);
                            Before(op, indent + 1, true);
                            WriteUntil(op + 1, indent + 1);
                            Child(operand, indent + 1);
                        }
                    }
                    else
                    {
                        foreach (var child in node.Children)
                        {
                            // let 或长 if 在赋值、each 等前缀之后另起一层, 已起行的子项沿用其容器缩进.
                            var startLine = child.Start > node.Start && (child.Kind == "let"
                                || child.Kind == "if" && !Fits(child, startColumn + FlatPrefix(node.Start, child.Start) + gaps[child.Start], indent));
                            Child(child, startLine ? indent + 1 : indent, startLine, startLine && child.Kind == "if");
                        }
                    }
                    break;
            }
            WriteUntil(node.End, indent);
        }

        /// <summary>错误处理分支占一行; 直接嵌入的 let 和分行 if 从下一缩进层起排, 保留分支自身的空行与前置注释.</summary>
        private void TryBranch(Node branch, int indent)
        {
            var extraLine = branch.Kind == "let" || branch.Kind == "if" && !Fits(branch, indent * IndentWidth, indent);
            // 分支前同一行的块注释属于分支正文, 行尾注释及完整独占行则留在原行.
            var joinComment = !extraLine && position < branch.Start && tokens[branch.Start - 1] is { Kind: TokenKind.BlockComment, StartsLine: true }
                && !tokens[branch.Start].StartsLine;
            Before(branch.Start, indent, true, joinComment);
            if (joinComment) gaps[branch.Start] = 0;
            if (extraLine)
            {
                Append(new string(' ', indent * IndentWidth));
                Append("\n");
                indent++;
            }
            Visit(branch, indent);
        }

        /// <summary>长条件的 then 与 if 对齐, else if 沿用首层缩进且整条链使用同一断行方式.</summary>
        private void Conditional(Node node, int indent, bool broken)
        {
            var beforeCondition = lineRevision;
            Child(node.Children[0], indent);
            var whenTrue = node.Children[1];
            var then = PreviousCode(whenTrue.Start);
            Before(then, indent, broken && beforeCondition != lineRevision);
            WriteUntil(then + 1, indent);
            Child(whenTrue, broken ? indent + 1 : indent, broken);
            Before(node.Marker, indent, broken);
            WriteUntil(node.Marker + 1, indent);
            var whenFalse = node.Children[2];
            var elseIf = whenFalse.Kind == "if";
            Child(whenFalse, broken && !elseIf ? indent + 1 : indent, broken && !elseIf, broken && elseIf);
        }

        /// <summary>输出下一个子节点前的标点及注释, 递归处理其缩进与可选结构性断行.</summary>
        private void Child(Node child, int indent, bool newLine = false, bool forceBreak = false)
        {
            Before(child.Start, indent, newLine);
            Visit(child, indent, forceBreak);
        }

        /// <summary>同组键值均能以最长键的宽度单行排版时对齐等号, 有多行值时使用普通空格.</summary>
        private void AlignPairs(IReadOnlyList<Node> items, int count, int indent)
        {
            if (count < 2) return;
            var longest = 0;
            for (var i = 0; i < count; i++)
            {
                var item = items[i];
                if (item.Kind is not ("binding" or "field" or "typeField") || item.Kind == "typeField" && item.Children.Count < 2) return;
                if (item.Start > 0 && IsComment(tokens[item.Start - 1]) && (i == 0 || tokens[item.Start - 1].StartsLine)) return;
                var equals = PreviousCode(item.Children[^1].Start);
                longest = Math.Max(longest, FlatPrefix(item.Start, equals));
            }
            for (var i = 0; i < count; i++)
            {
                var item = items[i];
                var equals = PreviousCode(item.Children[^1].Start);
                if (nextInlineLineEnd[item.Start] < item.End || !Fits(item, indent * IndentWidth + longest - FlatPrefix(item.Start, equals), indent)) return;
            }
            for (var i = 0; i < count; i++)
            {
                var item = items[i];
                var equals = PreviousCode(item.Children[^1].Start);
                gaps[equals] += longest - FlatPrefix(item.Start, equals);
            }
        }

        /// <summary>从子节点向前越过注释, 返回已经由解析器确认的等号或运算符.</summary>
        private int PreviousCode(int start)
        {
            var index = start - 1;
            while (IsComment(tokens[index])) index--;
            return index;
        }
    }
}
