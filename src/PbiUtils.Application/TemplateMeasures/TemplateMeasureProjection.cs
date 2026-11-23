// FilePath    : pbi-utils\src\PbiUtils.Application\TemplateMeasures\TemplateMeasureProjection.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 从当前模型回填同名模板项, 保留配置文本和直接执行的 DAX 之间的区别.

using PbiUtils.Application.Code.Dax;
using PbiUtils.Application.Models;
using PbiUtils.Core;

namespace PbiUtils.Application.TemplateMeasures;

/// <summary>只投影模板清单中的名称, 不认领其他度量或改变模型对象.</summary>
public sealed class TemplateMeasureProjection(ModelInfo model)
{
    private readonly ILookup<string, MeasureInfo> measures = model.Measures.ToLookup(item => item.Name, StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, TemplateMeasureDefinition> installed = (model.TemplateMeasureConfiguration?.Measures ?? [])
        .ToDictionary(item => item.Name, StringComparer.OrdinalIgnoreCase);

    /// <summary>把实际度量投影到选定来源; 未修改的已生成字段保留来源原文, 包括文件中的后续编辑.</summary>
    /// <param name="rows">已记录的模板、偏好或有效文件条目; 保留条目范围、顺序和显式空集.</param>
    /// <returns>独立展示清单, 只更新能够唯一定位的同名度量.</returns>
    public TemplateMeasureDefinition[] Read(TemplateMeasureDefinition[] rows) => [.. rows.Select(Project)];

    /// <summary>比较模型与上次安装的定义; 配置查值保持业务值, 手改的公式和元数据按实际对象回填.</summary>
    private TemplateMeasureDefinition Project(TemplateMeasureDefinition row)
    {
        var matches = measures[row.Name];
        if (matches.Count() != 1) return row;
        var actual = matches.First();
        var prior = installed.GetValueOrDefault(row.Name);
        if (prior is { Enabled: false } && actual.IsHidden) return row;
        var input = actual.Expression?.Trim();
        var projected = row;
        if (!string.IsNullOrEmpty(input) && (prior is null || !MatchesInstalled(input, prior)))
        {
            // 仅整式为一个双引号常量时解码, 引号拼接、注释及其他词元都属于公式.
            var quoted = prior?.IsExpression != true && input.Length >= 2 && input[0] == '"' && input[^1] == '"';
            var text = quoted ? input[1..^1].Replace("\"\"", "\"", StringComparison.Ordinal) : "";
            var literal = quoted && DaxLiterals.Text(text) == input.ReplaceLineEndings("\n");
            projected = row with { IsExpression = !literal, Value = literal ? text : input };
        }
        var category = actual.DataCategory is null or "" ? "Uncategorized" : actual.DataCategory;
        return projected with
        {
            Enabled = prior?.Enabled == !actual.IsHidden ? row.Enabled : !actual.IsHidden,
            Description = prior?.Description == (actual.Description ?? "") ? row.Description : actual.Description ?? "",
            DisplayFolder = prior?.DisplayFolder == (actual.DisplayFolder ?? "") ? row.DisplayFolder : actual.DisplayFolder ?? "",
            DataCategory = prior?.DataCategory == category ? row.DataCategory : category
        };
    }

    /// <summary>整式核对当前已安装的文本或公式; 无法格式化时保留真实模型正文供编辑.</summary>
    private bool MatchesInstalled(string input, TemplateMeasureDefinition prior)
    {
        if (!prior.IsExpression && model.TemplateMeasureConfiguration?.Mode == "config")
            return model.TemplateConfigTable is { } table
                && TemplateMeasureExpressions.MatchesConfigLookup(input, table, prior, out _);
        try { return TemplateMeasureExpressions.ForModel(prior).Trim() == input.ReplaceLineEndings("\n"); }
        catch (AppException) { return false; }
    }
}
