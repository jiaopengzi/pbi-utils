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
}
