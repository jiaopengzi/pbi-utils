// FilePath    : pbi-utils\src\PbiUtils.Application\Code\Dax\DaxFormatter.MeasureReferences.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 复用 DAX 词法器读取实际方括号引用和可选表限定名, 不把注释和字符串当引用.

using PbiUtils.Core;

namespace PbiUtils.Application.Code.Dax;

public static partial class DaxFormatter
{
    /// <summary>从固定计算组模板读取针对 MeasureName 的 FIND 或 SEARCH 字面参数, 按实际函数还原转义.</summary>
    /// <param name="expression">计算项或动态格式表达式. 不扫描注释和字符串中的伪调用.</param>
    /// <returns>按出现顺序返回标记. 语法不完整或转义无法往返时返回空集合.</returns>
    public static IReadOnlyList<string> MeasureNamePatterns(string? expression)
    {
        if (string.IsNullOrWhiteSpace(expression)) return [];
        try
        {
            var tokens = Lex(expression, default).Where(token => token.Kind is not (Kind.Comment or Kind.LineComment)).ToArray();
            var markers = new List<string>();
            for (var i = 0; i + 9 < tokens.Length; i++)
            {
                var search = tokens[i].Text.Equals("SEARCH", StringComparison.OrdinalIgnoreCase);
                if ((!search && !tokens[i].Text.Equals("FIND", StringComparison.OrdinalIgnoreCase)) || tokens[i + 1].Text != "("
                    || tokens[i + 2].Kind != Kind.Literal || !tokens[i + 2].Text.StartsWith('"')) continue;
                // 仅接受成对补点的完整搜索调用, 也可读取 Desktop 中直接搜索字面量的公式.
                var bounded = tokens[i + 3].Text == "&" && tokens[i + 4].Text == "\".\"";
                var name = i + (bounded ? 6 : 4);
                var tail = name + (bounded ? 3 : 1);
                if (tail + 4 >= tokens.Length || tokens[name - 1].Text != ","
                    || !tokens[name].Text.StartsWith("MeasureName", StringComparison.OrdinalIgnoreCase)
                    || tokens[name].Text.AsSpan("MeasureName".Length).ContainsAnyExceptInRange('0', '9')
                    || bounded && (tokens[name + 1].Text != "&" || tokens[name + 2].Text != "\".\"")
                    || tokens[tail].Text != "," || tokens[tail + 1].Text != "1" || tokens[tail + 2].Text != ","
                    || tokens[tail + 3].Text != "0" || tokens[tail + 4].Text != ")") continue;
                var literal = tokens[i + 2].Text;
                var marker = literal[1..^1].Replace("\"\"", "\"", StringComparison.Ordinal);
                // FIND 只解释 DAX 字符串引号. 已有模型中的 SEARCH 还需要解码通配符转义.
                if (search)
                {
                    marker = marker.Replace("~*", "*", StringComparison.Ordinal).Replace("~?", "?", StringComparison.Ordinal).Replace("~~", "~", StringComparison.Ordinal);
                    if (DaxLiterals.SearchPattern(marker) != literal) return [];
                }
                if (!DaxLiterals.IsValidSearchPattern(marker)) return [];
                markers.Add(marker);
            }
            return markers;
        }
        catch (AppException) { return []; }
    }

    /// <summary>判断 DAX 中的表标识符或该表与指定计算项文本是否共同出现. 跳过字符串内的表名、注释和函数调用.</summary>
    /// <param name="expression">待保留对象的完整表达式.</param>
    /// <param name="table">已核实的模型表名.</param>
    /// <param name="itemNames">为空时检查表本身, 否则还要求出现相应计算项的文本值.</param>
    public static bool MayReferenceTable(string expression, string table, IReadOnlySet<string>? itemNames = null)
    {
        var tokens = Lex(expression, default).Where(token => token.Kind is not (Kind.Comment or Kind.LineComment)).ToArray();
        var tableFound = false;
        var itemFound = itemNames is null;
        for (var index = 0; index < tokens.Length; index++)
        {
            var token = tokens[index];
            if (token.Kind == Kind.Word && (index + 1 == tokens.Length || tokens[index + 1].Text != "("))
                tableFound |= token.Text.Equals(table, StringComparison.OrdinalIgnoreCase);
            else if (token.Kind == Kind.Literal && token.Text.StartsWith('\''))
                tableFound |= token.Text[1..^1].Replace("''", "'", StringComparison.Ordinal).Equals(table, StringComparison.OrdinalIgnoreCase);
            else if (token.Kind == Kind.Literal && token.Text.StartsWith('"') && itemNames is not null)
                itemFound |= itemNames.Contains(token.Text[1..^1].Replace("\"\"", "\"", StringComparison.Ordinal));
        }
        return tableFound && itemFound;
    }

    /// <summary>只读提取可能指向度量值的方括号引用, 列与度量值的消歧由完整模型调用方处理.</summary>
    /// <param name="expression">完整 DAX, 不执行或验证业务计算.</param>
    /// <param name="references">已解码的可选表名与对象名, 不包含字符串和注释内容.</param>
    /// <param name="token">词法扫描取消令牌, 取消继续传播.</param>
    /// <returns>词法和括号完整时为 true; 未知词元或不完整结构返回 false, 不提供部分引用.</returns>
    public static bool TryReadMeasureReferences(string expression, out IReadOnlyList<(string? Table, string Name)> references, CancellationToken token = default) =>
        TryReadModelReferences(expression, out references, null, token);

    /// <summary>一次词法扫描收集字段及可能的表名, 避免整批删除时按表重复解析. 返回 false 时调用方必须丢弃全部结果.</summary>
    /// <param name="expression">完整 DAX 表达式.</param>
    /// <param name="references">可选表限定和字段名.</param>
    /// <param name="tables">接收非调用标识符及转义表名, 由调用方按模型身份筛选.</param>
    /// <param name="token">取消时直接传播.</param>
    public static bool TryReadModelReferences(string expression, out IReadOnlyList<(string? Table, string Name)> references,
        ISet<string>? tables, CancellationToken token)
    {
        references = [];
        try
        {
            var tokens = Lex(expression, token).Where(item => item.Kind is not (Kind.Comment or Kind.LineComment)).ToArray();
            var result = new List<(string? Table, string Name)>();
            var stack = new Stack<string>();
            for (var index = 0; index < tokens.Length; index++)
            {
                token.ThrowIfCancellationRequested();
                var item = tokens[index];
                if (item.Kind == Kind.Word && (index + 1 == tokens.Length || tokens[index + 1].Text != "("))
                    tables?.Add(item.Text);
                else if (item.Kind == Kind.Literal && item.Text.StartsWith('\''))
                    tables?.Add(item.Text[1..^1].Replace("''", "'", StringComparison.Ordinal));
                if (item.Text == "." && (index == 0 || index + 1 >= tokens.Length || tokens[index - 1].Kind != Kind.Word || tokens[index + 1].Kind != Kind.Word)
                    || item.Text == ":" && index + 1 < tokens.Length && tokens[index + 1].Text == ":"
                    || item.Kind is Kind.Literal or Kind.Reference && index + 1 < tokens.Length && tokens[index + 1].Text == "(") return false;
                if (item.Text is "(" or "{") stack.Push(item.Text);
                else if (item.Text is ")" or "}")
                {
                    if (!stack.TryPop(out var opening) || opening != (item.Text == ")" ? "(" : "{")) return false;
                }
                if (item.Kind != Kind.Reference) continue;
                string? table = null;
                if (index > 0)
                {
                    var prior = tokens[index - 1];
                    if (prior.Kind == Kind.Literal && prior.Text.StartsWith('\'')) table = prior.Text[1..^1].Replace("''", "'", StringComparison.Ordinal);
                    else if (prior.Kind == Kind.Word && !IsControlWord(prior)) table = prior.Text;
                }
                result.Add((table, item.Text[1..^1].Replace("]]", "]", StringComparison.Ordinal)));
            }
            if (stack.Count != 0) return false;
            references = result;
            return true;
        }
        catch (AppException) { return false; }
    }
}
