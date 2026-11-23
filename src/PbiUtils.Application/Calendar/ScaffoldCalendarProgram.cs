// FilePath    : pbi-utils\src\PbiUtils.Application\Calendar\ScaffoldCalendarProgram.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 承载独立 Power Query 日期函数及其显式调用的不可变编译结果.

namespace PbiUtils.Application.Calendar;

/// <summary>仅含纯生成结果, 不授予函数名称或模型对象的写入权限.</summary>
/// <param name="FunctionName">确定性生成或由宿主核验的函数查询名.</param>
/// <param name="FunctionExpression">返回函数值的完整 M 查询.</param>
/// <param name="InvocationExpression">仅调用该函数的独立 M 表达式.</param>
/// <param name="Locale">注释和 Documentation 元数据语言.</param>
/// <param name="GeneratorVersion">独立函数生成器版本.</param>
/// <param name="ResourceVersion">本编译器使用的冻结农历规则版本.</param>
public sealed record ScaffoldCalendarProgram(string FunctionName, string FunctionExpression, string InvocationExpression,
    string Locale, string GeneratorVersion, string ResourceVersion)
{
    /// <summary>仅当前模型覆盖时填入, 用于解释哪些原关系需由用户处理.</summary>
    public IReadOnlyList<CalendarRelationshipConflict> RelationshipConflicts { get; init; } = [];
}

/// <summary>关系两端为真实表列名; Candidates 为 null 表示保留该端, 待替换端点可选择完整的日期字段目录.</summary>
public sealed record CalendarRelationshipEndpoint(string Table, string Column, string[]? Candidates);

/// <summary>模型基线中的单条关系, DefinitionTmdl 为 TOM 序列化的原始 TMDL 关系定义.</summary>
public sealed record CalendarRelationshipConflict(string Name, CalendarRelationshipEndpoint From, CalendarRelationshipEndpoint To,
    string DefinitionTmdl);

/// <summary>本次明确处理的关系; remove 解除整条关系, replace 只修改失去端点的一侧或两侧.</summary>
public sealed record CalendarRelationshipResolution(string Name, string Action, string? FromColumn = null, string? ToColumn = null);
