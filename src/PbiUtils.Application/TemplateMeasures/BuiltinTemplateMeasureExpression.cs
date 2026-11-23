// FilePath    : pbi-utils\src\PbiUtils.Application\TemplateMeasures\BuiltinTemplateMeasureExpression.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 识别受信内置模板附带的两种查值表达式并还原文本度量.

using System.Text.RegularExpressions;
using PbiUtils.Application.Code.Dax;
using PbiUtils.Core;

namespace PbiUtils.Application.TemplateMeasures;

/// <summary>仅完整匹配内置模板的查值公式, 生成同一配置值的独立 DAX.</summary>
public static partial class BuiltinTemplateMeasureExpression
{
    /// <summary>将受信内置公式的参数表查询替换为本轮配置文本.</summary>
    /// <param name="expression">当前模型保存的完整度量表达式.</param>
    /// <param name="table">调用方已证明来源的参数表名.</param>
    /// <param name="values">本轮完整配置, 缺少原键时使用空字符串.</param>
    /// <param name="dataCategory">原度量的真实分类, 决定裸 SVG 文本的处理方式.</param>
    /// <returns>匹配时返回可直接保存的完整度量正文, 未知或无法格式化的公式返回 null.</returns>
    public static string? Materialize(string expression, string table, IReadOnlyList<TemplateMeasureDefinition> values, string? dataCategory)
    {
        var match = ConfigKey().Match(expression);
        if (!match.Success) return null;
        var key = match.Groups[1].Value.Replace("\"\"", "\"", StringComparison.Ordinal);
        var quoted = DaxIdentifiers.Table(table);
        var basis = $"""
            VAR ConfigTable =
                FILTER (
                    {quoted},
                    {quoted}[name] = {DaxLiterals.Text(key)}
                )

            VAR ConfigValue =
                CONCATENATEX (
                    ConfigTable,
                    {quoted}[value]
                )
            """;
        var expected = $"""
            {basis}
            VAR Result =
                ConfigValue

            RETURN
                Result
            """;
        var image = $"""
            VAR SvgStartImage =
                "data:image/svg+xml;utf8,"

            {basis}

            VAR Status =
                SEARCH (
                    "<svg*</svg>",
                    ConfigValue,
                    1,
                    BLANK ()
                )

            VAR Result =
                IF (
                    ISBLANK ( Status ),
                    ConfigValue,
                    SvgStartImage & ConfigValue
                )

            RETURN
                Result
            """;
        if (!Equivalent(expression, expected) && !Equivalent(expression, image)) return null;
        var row = values.FirstOrDefault(value => value.Name.Equals(key, StringComparison.OrdinalIgnoreCase));
        return row is { IsExpression: true } ? TemplateMeasureExpressions.ForModel(row) : TemplateMeasureExpressions.ForTmdl(row?.Value ?? "", dataCategory);
    }

    /// <summary>格式化只用于完整词元比较, 失败即拒绝把表达式视为已知模板.</summary>
    private static bool Equivalent(string actual, string expected)
    {
        try { return DaxFormatter.FormatMeasure(actual) == DaxFormatter.FormatMeasure(expected); }
        catch (AppException) { return false; }
    }

    /// <summary>提取候选配置键; 完整公式匹配通过后才采用该键.</summary>
    [GeneratedRegex("\\[name\\]\\s*=\\s*\"((?:[^\"]|\"\")*)\"", RegexOptions.CultureInvariant)]
    private static partial Regex ConfigKey();
}
