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

    /// <summary>核验模型中已有 SEARCH 调用的通配符转义.</summary>
    /// <param name="value">须逐字匹配的原始标记.</param>
    /// <returns>已转义通配符和 DAX 文本引号的单个字符串常量.</returns>
    internal static string SearchPattern(string value) => Text(value.Replace("~", "~~", StringComparison.Ordinal)
        .Replace("*", "~*", StringComparison.Ordinal).Replace("?", "~?", StringComparison.Ordinal));

    /// <summary>仅左侧带点、右侧无点的标记需要补齐右边界. 显式尾点和其他字面标记保持原样.</summary>
    private static bool NeedsMarkerBoundary(string marker) => marker.StartsWith('.') && !marker.EndsWith('.');

    /// <summary>判断名称中是否已有完整标记, 包括首个同前缀业务词之后的有效标记.</summary>
    /// <param name="name">度量值原名.</param>
    /// <param name="marker">已验证的非空名称标记.</param>
    /// <returns>按生成的 FIND 规则区分大小写, 点分段须到下一点或名称末尾.</returns>
    public static bool HasMeasureMarker(string name, string marker) => NeedsMarkerBoundary(marker)
        ? name.EndsWith(marker, StringComparison.Ordinal) || name.Contains(marker + ".", StringComparison.Ordinal)
        : name.Contains(marker, StringComparison.Ordinal);

    /// <summary>在 FIND 两侧同时补点以匹配完整段, 保留原始字面量供模型回读.</summary>
    /// <param name="marker">已验证的标记原文.</param>
    /// <param name="name">受信任的度量名称变量或函数.</param>
    /// <param name="token">可选的模板占位符, 在变量避让后才绑定已转义文本.</param>
    /// <returns>返回 FIND 表达式, 未找到时值为零.</returns>
    internal static string MeasureMarkerSearch(string marker, string name, string? token = null)
    {
        var literal = token ?? Text(marker);
        return NeedsMarkerBoundary(marker)
            ? $"""FIND ( {literal} & ".", {name} & ".", 1, 0 )"""
            : $"FIND ( {literal}, {name}, 1, 0 )";
    }
}
