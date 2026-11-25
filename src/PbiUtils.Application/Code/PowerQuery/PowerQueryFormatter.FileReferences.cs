// FilePath    : pbi-utils\src\PbiUtils.Application\Code\PowerQuery\PowerQueryFormatter.FileReferences.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 用共享 M 词法读取文本路径参数及直接文件引用, 不对模型表达式求值.

using PbiUtils.Core;

namespace PbiUtils.Application.Code.PowerQuery;

public static partial class PowerQueryFormatter
{
    /// <summary>读取单个 M 文本字面值, 可附带参数的元数据记录. 计算表达式不作为目录.</summary>
    /// <param name="expression">模型内的完整参数表达式.</param>
    /// <param name="token">解析期间响应取消.</param>
    /// <returns>解码后的文本. 无法核实为常量时返回 null.</returns>
    public static string? ReadTextParameter(string expression, CancellationToken token)
    {
        try
        {
            var tokens = BindingTokens(expression, token);
            if (tokens.Length == 0 || tokens[0].Kind != TokenKind.Text) return null;
            if (tokens.Length > 1)
            {
                if (tokens.Length < 4 || tokens[1].Text != "meta" || tokens[2].Text != "[") return null;
                var tree = new Parser(expression, tokens, token).Parse();
                if (tree.Children.Count != 2 || tree.Children[0].Kind != "atom" || tree.Children[1].Kind != "record") return null;
            }
            return DecodeQuoted(tokens[0].Text.AsSpan(1, tokens[0].Text.Length - 2), token);
        }
        catch (AppException) { return null; }
        catch (ArgumentException) { return null; }
        catch (OverflowException) { return null; }
    }

    /// <summary>只接受直接以指定参数拼接字面后缀的 File.Contents 调用, 忽略注释和常量中的伪引用.</summary>
    /// <param name="expression">分区或查询的完整 M 源码.</param>
    /// <param name="parameter">承载根目录的参数名, 精确区分大小写.</param>
    /// <param name="token">扫描时响应取消.</param>
    /// <returns>直接文件后缀. 遇到动态文件访问、参数遮蔽或无法核实的表达式时返回 null.</returns>
    public static IReadOnlyList<string>? ReadDirectFileReferences(string expression, string parameter, CancellationToken token)
    {
        try
        {
            var tokens = BindingTokens(expression, token);
            if (tokens.Length == 0) return null;
            var paths = new List<string>();
            for (var i = 0; i < tokens.Length; i++)
            {
                token.ThrowIfCancellationRequested();
                var name = QueryIdentifier(tokens[i], token);
                if (name == parameter || name is "#shared" or "#sections" or "Expression.Evaluate" or "Folder.Files" or "Folder.Contents")
                    return null;
                if (name != "File.Contents") continue;
                if (i + 5 >= tokens.Length || tokens[i + 1].Text != "(" || QueryIdentifier(tokens[i + 2], token) != parameter ||
                    tokens[i + 3].Text != "&" || tokens[i + 4].Kind != TokenKind.Text || tokens[i + 5].Text != ")") return null;
                var literal = tokens[i + 4].Text;
                paths.Add(DecodeQuoted(literal.AsSpan(1, literal.Length - 2), token));
                i += 5;
            }
            return paths;
        }
        catch (AppException) { return null; }
        catch (ArgumentException) { return null; }
        catch (OverflowException) { return null; }
    }

    /// <summary>过滤注释并限制绑定分析的输入预算, 过长或空白文本交由调用方判定为未知绑定.</summary>
    private static Token[] BindingTokens(string expression, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return string.IsNullOrWhiteSpace(expression) || Utf8.GetByteCount(expression) > MaximumInputBytes
            ? [] : [.. Lex(expression, token).Where(value => value.Kind is not (TokenKind.LineComment or TokenKind.BlockComment))];
    }
}
