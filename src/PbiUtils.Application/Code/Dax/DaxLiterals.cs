// FilePath    : pbi-utils\src\PbiUtils.Application\Code\Dax\DaxLiterals.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 为自有 DAX 表达式及模板编码文本常量.

namespace PbiUtils.Application.Code.Dax;

/// <summary>编码业务文本后才将其插入自有 DAX 模板.</summary>
public static class DaxLiterals
{
    /// <summary>转义模板文本为 DAX 常量, 按 TMDL 保存语义统一 LF, 不修改配置或草稿原文.</summary>
    /// <param name="value">业务文本, 引号作为文本编码, 换行按模型存储约定归一.</param>
    /// <returns>包含首尾双引号的 DAX 文本常量.</returns>
    public static string Text(string value) => "\"" + value.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n')
        .Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";

    /// <summary>判断度量值名称匹配标记是否为单行且包含非空白字符.</summary>
    /// <param name="value">原始字面标记, 不调整有效首尾空格.</param>
    /// <returns>可直接用于单行 SEARCH 字面匹配时返回 true.</returns>
    internal static bool IsValidSearchPattern(string? value) => !string.IsNullOrWhiteSpace(value)
        && !value.Any(character => char.IsControl(character) || character is '\u2028' or '\u2029');

    /// <summary>将已校验的原始字面标记编码为 DAX SEARCH 的文本参数.</summary>
    /// <param name="value">须逐字匹配的原始标记.</param>
    /// <returns>已转义通配符和 DAX 文本引号的单个字符串常量.</returns>
    internal static string SearchPattern(string value) => Text(value.Replace("~", "~~", StringComparison.Ordinal)
        .Replace("*", "~*", StringComparison.Ordinal).Replace("?", "~?", StringComparison.Ordinal));
}
