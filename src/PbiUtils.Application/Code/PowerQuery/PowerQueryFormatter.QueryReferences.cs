// FilePath    : pbi-utils\src\PbiUtils.Application\Code\PowerQuery\PowerQueryFormatter.QueryReferences.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 复用有界 M 词法保守识别查询名和动态环境依赖, 用于日期旧函数重命名保护.

using System.Globalization;
using System.Text;
using PbiUtils.Core;

namespace PbiUtils.Application.Code.PowerQuery;

public static partial class PowerQueryFormatter
{
    /// <summary>只读判断表达式是否可能依赖查询; 动态环境、未知词法和超限输入均不能证明可安全重命名.</summary>
    /// <param name="expression">其他 M 查询或分区的完整源码, 不执行或改写.</param>
    /// <param name="queryName">将被重命名的完整原查询名.</param>
    /// <param name="cancellationToken">取消词法扫描和标识符解码的令牌.</param>
    /// <returns>存在引用或不能证明没有引用时为 true; 注释和普通字符串不作为静态名称引用.</returns>
    /// <exception cref="ArgumentException">待检查的查询名称为空.</exception>
    /// <exception cref="OperationCanceledException">调用方取消分析.</exception>
    public static bool MayReferenceQuery(string expression, string queryName, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(queryName);
        return !TryReadQueryIdentifiers(expression, out var names, cancellationToken, resolveLocals: false) || names.Contains(queryName);
    }

    /// <summary>一次扫描提取可能的静态查询标识符, 动态环境或无法核实的表达式返回 false, 调用方不得使用部分结果.</summary>
    /// <param name="expression">完整 M 源码.</param>
    /// <param name="names">忽略大小写的候选标识符, 包含已解码的引号名称.</param>
    /// <param name="cancellationToken">取消扫描时直接传播.</param>
    /// <param name="resolveLocals">删表时排除可证明的局部绑定, 旧查询重命名仍采用全部词法候选.</param>
    public static bool TryReadQueryIdentifiers(string expression, out HashSet<string> names, CancellationToken cancellationToken, bool resolveLocals = true)
    {
        names = new(StringComparer.OrdinalIgnoreCase);
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            if (string.IsNullOrWhiteSpace(expression) || Utf8.GetByteCount(expression) > MaximumInputBytes) return false;
            var tokens = Lex(expression, cancellationToken).Where(value => value.Kind is not (TokenKind.LineComment or TokenKind.BlockComment)).ToArray();
            for (var index = 0; index < tokens.Length; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var token = tokens[index];
                var name = QueryIdentifier(token, cancellationToken);
                if (name.Length != 0) names.Add(name);
                if (name.Equals("#shared", StringComparison.OrdinalIgnoreCase)
                    || name.Equals("#sections", StringComparison.OrdinalIgnoreCase)
                    || name.Equals("Expression.Evaluate", StringComparison.OrdinalIgnoreCase)
                    || token.Kind == TokenKind.Verbatim) return false;
                if (name.Equals("Expression", StringComparison.OrdinalIgnoreCase) && index + 2 < tokens.Length
                    && tokens[index + 1].Text == "." && QueryIdentifier(tokens[index + 2], cancellationToken).Equals("Evaluate", StringComparison.OrdinalIgnoreCase)) return false;
            }
            if (resolveLocals)
            {
                var tree = new Parser(expression, tokens, cancellationToken).Parse();
                names = ExternalNames(tree, tokens, cancellationToken);
            }
            return true;
        }
        // 词法或 UTF8 无法可靠读取时保留旧查询; 取消异常不在此捕获, 继续遵守调用方取消边界.
        catch (AppException) { return false; }
        catch (ArgumentException) { return false; }
        catch (OverflowException) { return false; }
    }

    /// <summary>从已解析的 M 中收集外部名称. 字段名和局部步骤声明不构成引用, 同名步骤自身的右值仍可引用外层查询.</summary>
    /// <param name="tree">完整语法树, 不对表达式求值.</param>
    /// <param name="tokens">剔除注释且与节点位置一致的词元.</param>
    /// <param name="token">取消扫描时直接传播.</param>
    /// <returns>可能的外部查询名, 局部作用域按 M 规则精确区分大小写.</returns>
    private static HashSet<string> ExternalNames(Node tree, Token[] tokens, CancellationToken token)
    {
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var stack = new Stack<(Node Node, Func<string, bool> Local)>();
        stack.Push((tree, _ => false));
        while (stack.TryPop(out var current))
        {
            token.ThrowIfCancellationRequested();
            var (node, local) = current;
            if (node.Kind == "let")
            {
                var bindings = node.Children.SkipLast(1).Select(binding => QueryIdentifier(tokens[binding.Start], token)).ToHashSet(StringComparer.Ordinal);
                foreach (var binding in node.Children.SkipLast(1))
                {
                    var own = QueryIdentifier(tokens[binding.Start], token);
                    stack.Push((binding.Children[0], name => name != own && bindings.Contains(name) || local(name)));
                }
                stack.Push((node.Children[^1], name => bindings.Contains(name) || local(name)));
            }
            else if (node.Kind == "function")
            {
                var parameters = node.Children[0].Children.Select(parameter =>
                    QueryIdentifier(tokens[parameter.Start + (tokens[parameter.Start].Text == "optional" ? 1 : 0)], token)).ToHashSet(StringComparer.Ordinal);
                foreach (var signature in node.Children.SkipLast(1)) stack.Push((signature, local));
                stack.Push((node.Children[^1], name => parameters.Contains(name) || local(name)));
            }
            else if (node.Kind == "atom")
            {
                for (var index = node.Start; index < node.End; index++)
                {
                    var name = QueryIdentifier(tokens[index], token);
                    if (name.Length != 0 && (node.End != node.Start + 1 || !local(name))) result.Add(name);
                }
            }
            else if (node.Kind == "field") stack.Push((node.Children[1], local));
            else if (node.Kind != "selector")
                foreach (var child in node.Children) stack.Push((child, local));
        }
        return result;
    }

    /// <summary>在有界 M 文本中识别明确的同名调用词元, 忽略注释、字符串及单纯的动态引用.</summary>
    /// <param name="expression">不执行的分区 M 源码.</param>
    /// <param name="queryName">已由宿主独立核实的查询名称.</param>
    /// <returns>存在同名标识符及紧随的左括号时为 true; 无法读取词元则为 false.</returns>
    public static bool HasNamedInvocation(string expression, string queryName)
    {
        if (string.IsNullOrWhiteSpace(expression)) return false;
        try
        {
            if (Utf8.GetByteCount(expression) > MaximumInputBytes) return false;
            var tokens = Lex(expression, CancellationToken.None).Where(value => value.Kind is not (TokenKind.LineComment or TokenKind.BlockComment)).ToArray();
            for (var index = 0; index + 1 < tokens.Length; index++)
                if (tokens[index + 1].Text == "(" && QueryIdentifier(tokens[index], CancellationToken.None).Equals(queryName, StringComparison.Ordinal)) return true;
            return false;
        }
        catch (AppException) { return false; }
        catch (ArgumentException) { return false; }
        catch (OverflowException) { return false; }
    }

    /// <summary>解码词法已校验的引号标识符, 支持双引号及单次四位/八位字符转义; 普通字符串返回空名.</summary>
    private static string QueryIdentifier(Token token, CancellationToken cancellationToken)
    {
        if (token.Kind == TokenKind.Word) return token.Text;
        if (token.Kind != TokenKind.QuotedName) return "";
        return DecodeQuoted(token.Text.AsSpan(2, token.Text.Length - 3), cancellationToken);
    }

    /// <summary>解码已通过词法验证并剥离外侧引号的 M 文本或标识符, 保留取消与字符转义语义.</summary>
    private static string DecodeQuoted(ReadOnlySpan<char> source, CancellationToken cancellationToken)
    {
        var result = new StringBuilder();
        for (var index = 0; index < source.Length; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (source[index] == '"') { result.Append('"'); index++; }
            else if (source[index..].StartsWith("#("))
            {
                var end = index + source[index..].IndexOf(')');
                foreach (var escape in source[(index + 2)..end].ToString().Split(','))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    result.Append(escape switch
                    {
                        "cr" => "\r",
                        "lf" => "\n",
                        "tab" => "\t",
                        "#" => "#",
                        _ when escape.Length == 4 => ((char)int.Parse(escape, NumberStyles.HexNumber, CultureInfo.InvariantCulture)).ToString(),
                        _ => char.ConvertFromUtf32(int.Parse(escape, NumberStyles.HexNumber, CultureInfo.InvariantCulture))
                    });
                }
                index = end;
            }
            else result.Append(source[index]);
        }
        return result.ToString();
    }
}
