// FilePath    : pbi-utils\src\PbiUtils.Application\Scaffolding\ScaffoldTemplateQueries.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 提供新建和模型配置共用的固定 M 与计算组目录、输入校验和 DAX 变量绑定.

using System.Text.Json;
using System.Collections.ObjectModel;
using PbiUtils.Application.Code.Dax;
using PbiUtils.Application.Code.PowerQuery;
using PbiUtils.Application.Code.Tmdl;
using PbiUtils.Core;

namespace PbiUtils.Application.Scaffolding;

/// <summary>固定辅助项的名称、Power Query 分组、M 或 TMDL 原文与类型.</summary>
public sealed record ScaffoldTemplateQuery(string Id, string QueryGroup, string Expression, string Kind);

/// <summary>只从编译资源加载版本化目录, 返回不可变集合供预览和创建共用.</summary>
public static class ScaffoldTemplateQueries
{
    /// <summary>固定自包含辅助项. 模板资源缺失或损坏时明确失败.</summary>
    public static IReadOnlyList<ScaffoldTemplateQuery> All { get; } = Load();

    /// <summary>判断 Unit 搜索和时间智能后缀共用的字面标记是否非空白且可放入单行名称.</summary>
    public static bool IsValidUnitMarker(string? marker) => !string.IsNullOrWhiteSpace(marker)
        && !marker.Any(c => char.IsControl(c) || c is '\u2028' or '\u2029');

    /// <summary>校验目录 ID、M 项分组和 Unit 原文标记. 新建的分段草稿允许先提供基础参数再选择计算组.</summary>
    /// <exception cref="AppException">选择重复、未知、组名无效或 Unit 标记为空白、含控制符或换行符.</exception>
    public static void ValidateSelection(string[]? selected, IReadOnlyDictionary<string, string>? groups, string? unitMarker)
    {
        if (unitMarker is not null && !IsValidUnitMarker(unitMarker))
            throw new AppException("INVALID_SCAFFOLD_REQUEST", "Unit 度量名称匹配标记不能为空、纯空白或包含控制字符和换行符");
        if (selected is not null && (selected.Length > All.Count || selected.Distinct(StringComparer.Ordinal).Count() != selected.Length
            || selected.Any(id => !All.Any(query => query.Id == id)))
            || groups is not null && (groups.Count > All.Count || groups.Any(pair =>
                !All.Any(query => query.Id == pair.Key && query.Kind != "calculationGroup")
                || pair.Value is null || pair.Value.Length > 200 || pair.Value.Length > 0 && string.IsNullOrWhiteSpace(pair.Value)
                || pair.Value.Any(char.IsControl))))
            throw new AppException("INVALID_SCAFFOLD_REQUEST", "辅助项或查询分组无效, 请检查选择内容");
    }

    /// <summary>返回辅助项目录及按指定度量名称标记展开的 Unit TMDL, 空白或控制字符由共享选择校验拒绝.</summary>
    /// <param name="unitMarker">明确的搜索文本, null 使用原始目录.</param>
    /// <returns>保持原顺序的目录, 仅 Unit 的字面标记按需替换.</returns>
    /// <exception cref="AppException">标记违反共享选择约束.</exception>
    public static IReadOnlyList<ScaffoldTemplateQuery> PreviewCatalog(string? unitMarker)
    {
        if (unitMarker is null) return All;
        ValidateSelection(null, null, unitMarker);
        return All.Select(query => query.Id == "Unit"
            ? query with { Expression = BindUnitMarker(query.Expression, unitMarker) } : query).ToArray();
    }

    /// <summary>仅替换固定模板内的 Unit 搜索调用, 先转义 SEARCH 的通配符再编码 DAX 文本; 百分比检测保留原文.</summary>
    /// <param name="template">内置 TMDL 或其中单条 DAX, 只替换固定搜索调用.</param>
    /// <param name="marker">已核验的字面文本, null 使用原文.</param>
    /// <returns>绑定标记的模板原文.</returns>
    private static string BindUnitMarker(string template, string? marker)
    {
        if (marker is null) return template;
        var literal = DaxLiterals.Text(marker.Replace("~", "~~", StringComparison.Ordinal)
            .Replace("*", "~*", StringComparison.Ordinal).Replace("?", "~?", StringComparison.Ordinal));
        return template.Replace("""SEARCH ( ".单位", MeasureName, 1, 0 )""", $"SEARCH ( {literal}, MeasureName, 1, 0 )", StringComparison.Ordinal);
    }

    /// <summary>针对真实模型表名绑定内置计算项的变量, 按产品生成规则返回 Long 格式的 DAX.</summary>
    /// <param name="template">内置 Unit 计算项正文或动态格式.</param>
    /// <param name="tableNames">调用方实际模型的完整表名, 用于避开变量命名冲突.</param>
    /// <returns>已经消除变量冲突并按 Long 格式排版的 DAX.</returns>
    /// <exception cref="AppException">生成的 DAX 无法安全格式化.</exception>
    public static string BindCalculationExpression(string template, IReadOnlySet<string> tableNames) =>
        DaxFormatter.Format(DaxGeneratedVariables.AvoidTableNames(template, tableNames));

    /// <summary>为 Unit 计算组绑定字面搜索标记, 再按共享计算项规则绑定对应模型并格式化.</summary>
    /// <param name="template">内置计算项正文或动态格式.</param>
    /// <param name="tableNames">目标模型的完整表名.</param>
    /// <param name="unitMarker">已核验的标记, null 使用模板原文.</param>
    /// <returns>可写入 TOM 的计算项表达式.</returns>
    /// <exception cref="AppException">生成的 DAX 无法安全格式化.</exception>
    public static string BindCalculationExpression(string template, IReadOnlySet<string> tableNames, string? unitMarker) =>
        BindCalculationExpression(BindUnitMarker(template, unitMarker), tableNames);

    /// <summary>加载时统一排版内置 M 查询和 Unit TMDL, 供预览、复制和实际生成共同使用.</summary>
    private static ReadOnlyCollection<ScaffoldTemplateQuery> Load()
    {
        using var resource = typeof(ScaffoldTemplateQueries).Assembly.GetManifestResourceStream("PbiUtils.Scaffolding.TemplateQueries.v1")
            ?? throw new InvalidOperationException("固定 M 查询资源缺失");
        var queries = JsonSerializer.Deserialize<List<ScaffoldTemplateQuery>>(resource, JsonSerializerOptions.Web)
            ?? throw new InvalidOperationException("固定 M 查询资源无效");
        for (var i = 0; i < queries.Count; i++)
            queries[i] = queries[i] with { Expression = PowerQueryFormatter.Format(queries[i].Expression) };
        using var unit = typeof(ScaffoldTemplateQueries).Assembly.GetManifestResourceStream("PbiUtils.Scaffolding.Unit.tmdl")
            ?? throw new InvalidOperationException("Unit 计算组模板缺失");
        using var reader = new StreamReader(unit);
        queries.Add(new("Unit", "", TmdlFormatter.Format(reader.ReadToEnd()), "calculationGroup"));
        return queries.AsReadOnly();
    }
}
