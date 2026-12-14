// FilePath    : pbi-utils\src\PbiUtils.Application\Code\Dax\DaxFormatter.Numeric.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 当度量值没有确定的引擎类型时识别可确认的数值结果.

using PbiUtils.Core;

namespace PbiUtils.Application.Code.Dax;

public static partial class DaxFormatter
{
    /// <summary>仅认可数值常量、数值聚合及其简单变量返回, 未知类型或词法失败不作为可用基础度量.</summary>
    /// <param name="expression">不带名称的度量正文. 不执行 DAX, 不按格式串猜测类型.</param>
    /// <param name="numericReference">由模型目录核实未限定度量引用, 未提供时拒绝未知引用.</param>
    /// <returns>返回项可静态判断为数值时为 true.</returns>
    public static bool HasNumericResult(string expression, Func<string, bool>? numericReference = null)
    {
        if (string.IsNullOrWhiteSpace(expression)) return false;
        Token[] tokens;
        try { tokens = [.. Lex(expression, default).Where(item => item.Kind is not (Kind.Comment or Kind.LineComment))]; }
        catch (AppException) { return false; }
        var variables = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        var start = 0;
        while (start < tokens.Length && tokens[start].Text.Equals("VAR", StringComparison.OrdinalIgnoreCase))
        {
            if (start + 3 >= tokens.Length || tokens[start + 2].Text != "=") return false;
            var end = start + 3;
            var depth = 0;
            for (; end < tokens.Length; end++)
            {
                var text = tokens[end].Text;
                if (depth == 0 && (text.Equals("VAR", StringComparison.OrdinalIgnoreCase) || text.Equals("RETURN", StringComparison.OrdinalIgnoreCase))) break;
                if (text is "(" or "{") depth++;
                if (text is ")" or "}") depth--;
            }
            if (end == tokens.Length) return false;
            variables[tokens[start + 1].Text] = Numeric(start + 3, end);
            if (tokens[end].Text.Equals("RETURN", StringComparison.OrdinalIgnoreCase)) return Numeric(end + 1, tokens.Length);
            start = end;
        }
        return Numeric(start, tokens.Length);

        // 必须覆盖整个返回项, 不能把 SUM (...) & "元" 或比较式当作数值.
        bool Numeric(int first, int end, int nesting = 0)
        {
            if (nesting > 32) return false;
            while (first < end)
            {
                if (tokens[first].Text is "+" or "-") first++;
                if (first >= end) return false;
                var item = tokens[first++];
                if (item.Kind == Kind.Reference)
                {
                    var name = item.Text[1..^1].Replace("]]", "]", StringComparison.Ordinal);
                    if (numericReference?.Invoke(name) != true) return false;
                }
                else if (item.Kind == Kind.Word && first < end && tokens[first].Text == "(")
                {
                    var calculate = item.Text.Equals("CALCULATE", StringComparison.OrdinalIgnoreCase);
                    if (!calculate && item.Text.ToUpperInvariant() is not ("SUM" or "SUMX" or "AVERAGE" or "AVERAGEX"
                        or "COUNT" or "COUNTA" or "COUNTX" or "COUNTROWS" or "DISTINCTCOUNT" or "DISTINCTCOUNTNOBLANK"
                        or "DIVIDE" or "ROUND" or "ROUNDUP" or "ROUNDDOWN" or "INT" or "ABS" or "VALUE" or "RANKX" or "PRODUCT" or "PRODUCTX")) return false;
                    var depth = 1;
                    var argument = ++first;
                    var separator = -1;
                    while (first < end && depth > 0)
                    {
                        var text = tokens[first++].Text;
                        if (text is "(" or "{") depth++;
                        if (text is ")" or "}") depth--;
                        if (depth == 1 && text == "," && separator < 0) separator = first - 1;
                    }
                    // CALCULATE 保留首个表达式的类型. 筛选参数即使包含数值也不能证明结果是数值.
                    if (depth != 0 || calculate && !Numeric(argument, separator < 0 ? first - 1 : separator, nesting + 1)) return false;
                }
                else if (item.Kind != Kind.Number && !variables.GetValueOrDefault(item.Text)) return false;
                if (first == end) return true;
                if (tokens[first++].Text is not ("+" or "-" or "*" or "/" or "^")) return false;
            }
            return false;
        }
    }
}
