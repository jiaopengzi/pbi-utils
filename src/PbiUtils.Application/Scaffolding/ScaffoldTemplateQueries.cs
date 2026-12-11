// FilePath    : pbi-utils\src\PbiUtils.Application\Scaffolding\ScaffoldTemplateQueries.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 提供新建和模型配置共用的固定 M 与计算组目录、输入校验和 DAX 变量绑定.

using System.Text.Json;
using System.Collections.ObjectModel;
using PbiUtils.Application.Calendar.TimeIntelligence;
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
    /// <summary>固定辅助项目录. DWMQHY 使用示例日期引用, 写入时重新绑定真实模型.</summary>
    public static IReadOnlyList<ScaffoldTemplateQuery> All { get; } = Load();

    /// <summary>判断 Unit 计算组的字面搜索标记是否非空白且可放入单行名称.</summary>
    public static bool IsValidUnitMarker(string? marker) => DaxLiterals.IsValidSearchPattern(marker);

    /// <summary>校验目录 ID、M 项分组和计算组配置. 分段草稿和目录预览可以先提供配置.</summary>
    /// <param name="selected">本次选择的固定目录 ID.</param>
    /// <param name="groups">选中 M 项的可选分组.</param>
    /// <param name="unitMarker">Unit 字面标记, null 使用默认值.</param>
    /// <param name="dwmqhyMarkers">DWMQHY 的三种字面标记, null 使用默认值.</param>
    /// <param name="dwmqhyDate">DWMQHY 的表名和列名, null 使用实际模型默认日期.</param>
    /// <param name="allowUnselectedDwmqhyOptions">只有分段草稿或目录预览可以携带未选计算组的专属配置.</param>
    /// <exception cref="AppException">选择重复、未知, 配置与所选项不匹配, 或值超出约束.</exception>
    public static void ValidateSelection(string[]? selected, IReadOnlyDictionary<string, string>? groups, string? unitMarker,
        DwmqhyMarkers? dwmqhyMarkers = null, DwmqhyDate? dwmqhyDate = null, bool allowUnselectedDwmqhyOptions = false)
    {
        if (unitMarker is not null && !IsValidUnitMarker(unitMarker))
            throw new AppException("INVALID_SCAFFOLD_REQUEST", "Unit 度量名称匹配标记不能为空、纯空白或包含控制字符和换行符");
        DwmqhyCalculationGroup.ValidateMarkers(dwmqhyMarkers);
        DwmqhyCalculationGroup.ValidateDate(dwmqhyDate);
        if (!allowUnselectedDwmqhyOptions && selected?.Contains(DwmqhyCalculationGroup.Id, StringComparer.Ordinal) != true)
        {
            if (dwmqhyMarkers is not null)
                throw new AppException("INVALID_SCAFFOLD_REQUEST", "DWMQHY 度量名称匹配标记需要明确选择 DWMQHY 计算组");
            if (dwmqhyDate is not null)
                throw new AppException("INVALID_SCAFFOLD_REQUEST", "DWMQHY 日期绑定需要明确选择 DWMQHY 计算组");
        }
        if (selected is not null && (selected.Length > All.Count || selected.Distinct(StringComparer.Ordinal).Count() != selected.Length
            || selected.Any(id => !All.Any(query => query.Id == id)))
            || groups is not null && (groups.Count > All.Count || groups.Any(pair =>
                !All.Any(query => query.Id == pair.Key && query.Kind != "calculationGroup")
                || pair.Value is null || pair.Value.Length > 200 || pair.Value.Length > 0 && string.IsNullOrWhiteSpace(pair.Value)
                || pair.Value.Any(char.IsControl))))
            throw new AppException("INVALID_SCAFFOLD_REQUEST", "辅助项或查询分组无效, 请检查选择内容");
    }

    /// <summary>返回辅助项目录及按指定标记和日期引用展开的计算组 TMDL.</summary>
    /// <param name="unitMarker">Unit 字面标记, null 使用原始目录.</param>
    /// <param name="dwmqhyMarkers">DWMQHY 的三种字面标记, null 使用原始目录.</param>
    /// <param name="dwmqhyDate">预览要使用的日期表名和列名, 不要求实际连接.</param>
    /// <returns>保持原顺序的目录, 按需生成具有指定配置的计算组定义.</returns>
    /// <exception cref="AppException">标记或日期名称违反共享选择约束.</exception>
    public static IReadOnlyList<ScaffoldTemplateQuery> PreviewCatalog(string? unitMarker, DwmqhyMarkers? dwmqhyMarkers = null,
        DwmqhyDate? dwmqhyDate = null)
    {
        if (unitMarker is null && dwmqhyMarkers is null && dwmqhyDate is null) return All;
        ValidateSelection(null, null, unitMarker, dwmqhyMarkers, dwmqhyDate, allowUnselectedDwmqhyOptions: true);
        return All.Select(query => query.Id switch
        {
            "Unit" when unitMarker is not null => query with { Expression = BindUnitMarker(query.Expression, unitMarker) },
            DwmqhyCalculationGroup.Id when dwmqhyMarkers is not null || dwmqhyDate is not null => query with
            {
                Expression = DwmqhyCalculationGroup.CreateTmdl(dwmqhyDate?.Table ?? DwmqhyCalculationGroup.DefaultDateTable,
                    dwmqhyDate?.Column ?? DwmqhyCalculationGroup.DefaultDateColumn, markers: dwmqhyMarkers)
            },
            _ => query
        }).ToArray();
    }

    /// <summary>仅替换固定模板内的 Unit 搜索调用, 先转义 SEARCH 的通配符再编码 DAX 文本; 百分比检测保留原文.</summary>
    /// <param name="template">内置 TMDL 或其中单条 DAX, 只替换固定搜索调用.</param>
    /// <param name="marker">已核验的字面文本, null 使用原文.</param>
    /// <returns>绑定标记的模板原文.</returns>
    private static string BindUnitMarker(string template, string? marker)
    {
        if (marker is null) return template;
        var literal = DaxLiterals.SearchPattern(marker);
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

    /// <summary>加载内置 M 查询和计算组的 TMDL, 供预览、复制和实际生成共同使用.</summary>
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
        queries.Add(new(DwmqhyCalculationGroup.Id, "", DwmqhyCalculationGroup.CreateTmdl(), "calculationGroup"));
        return queries.AsReadOnly();
    }
}
