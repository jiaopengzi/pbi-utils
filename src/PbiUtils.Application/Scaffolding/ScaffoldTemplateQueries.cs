// FilePath    : pbi-utils\src\PbiUtils.Application\Scaffolding\ScaffoldTemplateQueries.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 提供新建和模型配置共用的固定 M 与计算组目录、输入校验和 DAX 变量绑定.

using System.Text.Json;
using System.Collections.ObjectModel;
using PbiUtils.Application.Code.Dax;
using PbiUtils.Core;

namespace PbiUtils.Application.Scaffolding;

/// <summary>固定辅助项的名称、Power Query 分组、M 或 TMDL 原文与类型.</summary>
public sealed record ScaffoldTemplateQuery(string Id, string QueryGroup, string Expression, string Kind);

/// <summary>只从编译资源加载版本化目录, 返回不可变集合供预览和创建共用.</summary>
public static class ScaffoldTemplateQueries
{
    /// <summary>固定自包含辅助项. 模板资源缺失或损坏时明确失败.</summary>
    public static IReadOnlyList<ScaffoldTemplateQuery> All { get; } = Load();

    /// <summary>校验目录 ID、M 项分组和 Unit 原文标记. 新建的分段草稿允许先提供基础参数再选择计算组.</summary>
    /// <exception cref="AppException">选择重复、未知、组名无效或 Unit 标记为空白、含控制符或换行符.</exception>
    public static void ValidateSelection(string[]? selected, IReadOnlyDictionary<string, string>? groups, string? unitMarker)
    {
        if (unitMarker is not null && (string.IsNullOrWhiteSpace(unitMarker) || unitMarker.Any(c => char.IsControl(c) || c is '\u2028' or '\u2029')))
            throw new AppException("INVALID_SCAFFOLD_REQUEST", "Unit 度量名称匹配标记不能为空、纯空白或包含控制字符和换行符");
        if (selected is not null && (selected.Length > All.Count || selected.Distinct(StringComparer.Ordinal).Count() != selected.Length
            || selected.Any(id => !All.Any(query => query.Id == id)))
            || groups is not null && (groups.Count > All.Count || groups.Any(pair =>
                !All.Any(query => query.Id == pair.Key && query.Kind != "calculationGroup")
                || pair.Value is null || pair.Value.Length > 200 || pair.Value.Length > 0 && string.IsNullOrWhiteSpace(pair.Value)
                || pair.Value.Any(char.IsControl))))
            throw new AppException("INVALID_SCAFFOLD_REQUEST", "辅助项或查询分组无效, 请检查选择内容");
    }

    /// <summary>针对真实模型表名绑定内置计算项的变量, 按产品生成规则返回 Long 格式的 DAX.</summary>
    public static string BindCalculationExpression(string template, IReadOnlySet<string> tableNames) =>
        DaxFormatter.Format(DaxGeneratedVariables.AvoidTableNames(template, tableNames));

    /// <summary>读取 M 目录和独立的 Unit TMDL 资源, 保持预览及实际生成使用同一原文.</summary>
    private static ReadOnlyCollection<ScaffoldTemplateQuery> Load()
    {
        using var resource = typeof(ScaffoldTemplateQueries).Assembly.GetManifestResourceStream("PbiUtils.Scaffolding.TemplateQueries.v1")
            ?? throw new InvalidOperationException("固定 M 查询资源缺失");
        var queries = JsonSerializer.Deserialize<List<ScaffoldTemplateQuery>>(resource, JsonSerializerOptions.Web)
            ?? throw new InvalidOperationException("固定 M 查询资源无效");
        using var unit = typeof(ScaffoldTemplateQueries).Assembly.GetManifestResourceStream("PbiUtils.Scaffolding.Unit.tmdl")
            ?? throw new InvalidOperationException("Unit 计算组模板缺失");
        using var reader = new StreamReader(unit);
        queries.Add(new("Unit", "", reader.ReadToEnd(), "calculationGroup"));
        return queries.AsReadOnly();
    }
}
