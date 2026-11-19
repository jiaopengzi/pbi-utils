// FilePath    : pbi-utils\src\PbiUtils.Application\Code\Dax\DaxIdentifiers.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 将已确定的模型对象名编码为 DAX 引用, 名称校验与绑定由业务入口负责.

namespace PbiUtils.Application.Code.Dax;

/// <summary>对实际模型名添加 DAX 分隔符并转义同名字符, 保留原有空白、大小写及换行.</summary>
public static class DaxIdentifiers
{
    /// <summary>将实际表名编码为带单引号的 DAX 表引用.</summary>
    /// <param name="name">调用方已确定的原始表名.</param>
    /// <returns>包含首尾单引号且内部单引号已转义的表引用.</returns>
    public static string Table(string name) => "'" + name.Replace("'", "''", StringComparison.Ordinal) + "'";

    /// <summary>将列名或度量值名编码为方括号引用, 可跟在限定表名之后.</summary>
    /// <param name="name">调用方已确定的原始列名或度量值名.</param>
    /// <returns>包含首尾方括号且内部右方括号已转义的成员引用.</returns>
    public static string Member(string name) => "[" + name.Replace("]", "]]", StringComparison.Ordinal) + "]";
}
