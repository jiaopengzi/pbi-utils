// FilePath    : pbi-utils\src\PbiUtils.Application\Calendar\TimeIntelligence\ScaffoldTimeIntelligence.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 生成51项声明式期间度量值.

using PbiUtils.Application.Code.Dax;
using PbiUtils.Application.Calendar;
using System.Globalization;
using System.Text.RegularExpressions;
using PbiUtils.Core;
using PbiUtils.Application.Scaffolding;
using PbiUtils.Application.Models;

namespace PbiUtils.Application.Calendar.TimeIntelligence;

/// <summary>仅生成明确选择的期间定义, 不操作已有模型.</summary>
public static partial class ScaffoldTimeIntelligence
{
    private static readonly Dictionary<string, ScaffoldPeriodDefinitions.Definition> Definitions = ScaffoldPeriodDefinitions.All.ToDictionary(d => d.Template.Id, StringComparer.Ordinal);
    private const string PercentMarker = ".%";
    private const string DefaultUnitMarker = ".单位";

    /// <summary>供选择界面展示的定义.</summary>
    public static IReadOnlyList<ScaffoldPeriodTemplate> Templates => ScaffoldPeriodDefinitions.All.Select(d => d.Template).ToArray();

    /// <summary>生成指定基础指标的独立期间定义.</summary>
    /// <param name="baseMeasure">经过验证的基础度量名称.</param>
    /// <param name="options">实际日期角色、输出表及期间选择.</param>
    /// <param name="reservedTableNames">宿主已知的完整表名集合, 包括同批即将创建的表; 另始终预留日期及输出表.</param>
    /// <returns>安全避让表名并经本地格式化的所选期间度量值及对应说明, 文件夹使用无标记的基础名称.</returns>
    /// <exception cref="AppException">参数、模板或名称无效, 或生成结果无法安全格式化.</exception>
    public static IReadOnlyList<GeneratedMeasure> Generate(string baseMeasure, ScaffoldPeriodOptions options, IEnumerable<string>? reservedTableNames = null)
    {
        ModelNames.Validate(baseMeasure);
        if (options is null) throw new AppException("INVALID_PERIOD_OPTIONS", "期间参数缺失");
        ModelNames.Validate(options.DateTable);
        ModelNames.Validate(options.DateColumn);
        ModelNames.Validate(options.MeasureTable);
        ModelNames.Validate(options.Folder);
        if (options.Templates is null || options.Templates.Length > 51 || options.BaseMeasures is null
            || options.BaseMeasures.Length is < 1 or > 200 || options.BaseMeasures.Distinct(StringComparer.OrdinalIgnoreCase).Count() != options.BaseMeasures.Length
            || !options.BaseMeasures.Contains(baseMeasure, StringComparer.Ordinal)
            || options.NumberDigits is < 0 or > 8 || options.PercentDigits is < 0 or > 8)
            throw new AppException("INVALID_PERIOD_OPTIONS", "期间选择、基础指标或精度无效");
        foreach (var name in options.BaseMeasures) ModelNames.Validate(name);
        if (options.Templates.Length == 0) return [];
        var (stem, unit, baseIsPercent) = SplitBaseName(baseMeasure);
        var folder = options.Folder + "\\" + stem;
        var dateTable = CalendarTemplates.TableReference(options.DateTable);
        var date = dateTable + CalendarTemplates.ColumnReference(options.DateColumn);
        var measure = CalendarTemplates.ColumnReference(baseMeasure);
        var tableNames = (reservedTableNames ?? []).Append(options.DateTable).Append(options.MeasureTable).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var result = new List<GeneratedMeasure>(options.Templates.Length);
        foreach (var id in options.Templates.Distinct(StringComparer.Ordinal))
        {
            if (id is null || !Definitions.TryGetValue(id, out var definition))
                throw new AppException("INVALID_PERIOD_TEMPLATE", "存在未知期间模板");
            var template = definition.Template;
            var expression = BindExpression(definition.Expression, dateTable, date, measure, tableNames);
            // 比例基础度量的当期、同期和差值仍是比例. 仅设置显示格式, 保留原始数值和差值公式.
            var isPercent = baseIsPercent || template.Id.EndsWith(PercentMarker, StringComparison.Ordinal);
            var digits = isPercent ? options.PercentDigits : options.NumberDigits;
            var format = "#,0" + (digits == 0 ? "" : "." + new string('0', digits)) + (isPercent ? "%" : "");
            result.Add(new(GeneratedName(definition, stem, unit, baseIsPercent), DaxFormatter.FormatMeasure(expression), format, folder, template.Id)
            {
                Description = template.Description
            });
        }
        if (result.Select(m => m.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != result.Count)
            throw new AppException("PERIOD_NAME_CONFLICT", "生成的期间名称存在冲突");
        return result;
    }

    /// <summary>避让模型表名, 再为度量值或计算项绑定已经转义的日期引用与基础计算.</summary>
    /// <param name="template">自有 DAX 模板, 可以包含日期列、日期表及基础度量占位符.</param>
    /// <param name="dateTable">已转义的日期表引用.</param>
    /// <param name="date">已转义的完整日期列引用.</param>
    /// <param name="measure">已转义的度量引用, 或计算项的 SELECTEDMEASURE 调用.</param>
    /// <param name="tableNames">避让变量冲突所需的完整表名集合.</param>
    /// <param name="additionalBindings">计算项额外已编码的占位内容, 与常规引用在同一扫描中替换.</param>
    /// <returns>已按同一规则绑定模型引用、尚未排版的 DAX 正文.</returns>
    internal static string BindExpression(string template, string dateTable, string date, string measure, IReadOnlySet<string> tableNames,
        IReadOnlyDictionary<string, string>? additionalBindings = null)
    {
        // 一次扫描替换避免用户名称中的占位文本被第二次解释为公式.
        var templateExpression = DaxGeneratedVariables.AvoidTableNames(template, tableNames);
        return Placeholder().Replace(templateExpression, match => match.Value switch
        {
            "{{DATE}}" => date,
            "{{TABLE}}" => dateTable,
            "{{MEASURE}}" => measure,
            _ => additionalBindings?.GetValueOrDefault(match.Value) ?? match.Value
        });
    }

    /// <summary>按当前基础度量命名规则核对归属, 并返回其文件夹末段.</summary>
    /// <param name="name">待验证的实际度量名称.</param>
    /// <param name="templateId">归属记录中的期间模板标识.</param>
    /// <param name="baseMeasure">归属记录中的完整基础度量名称.</param>
    /// <returns>名称精确匹配时返回文件夹末段, 否则返回 null.</returns>
    /// <exception cref="AppException">基础名称或生成名称违反模型名称约束.</exception>
    public static string? VerifiedFolderLeaf(string name, string templateId, string baseMeasure)
    {
        if (!Definitions.TryGetValue(templateId, out var definition)) return null;
        var (stem, unit, baseIsPercent) = SplitBaseName(baseMeasure);
        return GeneratedName(definition, stem, unit, baseIsPercent) == name ? stem : null;
    }

    /// <summary>仅核验配置过单位标记的历史生成对象, 保留其原始命名和目录规则.</summary>
    /// <param name="name">待验证的实际度量名称.</param>
    /// <param name="templateId">归属记录中的期间模板标识.</param>
    /// <param name="baseMeasure">归属记录中的完整基础度量名称.</param>
    /// <param name="unitMarker">旧归属注解记录的单位标记.</param>
    /// <param name="enableUnitMarker">旧归属是否声明为未带标记的普通度量追加标记.</param>
    /// <param name="unitBeforeOrdinal">旧名称是否把单位放在期间编号之前.</param>
    /// <returns>旧名称精确匹配时返回原文件夹末段, 否则返回 null.</returns>
    /// <exception cref="AppException">基础名称或生成名称违反模型名称约束.</exception>
    public static string? VerifiedPreviousFolderLeaf(string name, string templateId, string baseMeasure, string? unitMarker, bool enableUnitMarker, bool unitBeforeOrdinal)
    {
        if (!Definitions.TryGetValue(templateId, out var definition) || enableUnitMarker && !IsValidPreviousUnitMarker(unitMarker)) return null;
        var (stem, existingUnit, baseIsPercent) = SplitBaseName(baseMeasure, unitMarker);
        return GeneratedName(definition, stem, existingUnit ?? (enableUnitMarker ? unitMarker : null), baseIsPercent, unitBeforeOrdinal) == name ? stem : null;
    }

    /// <summary>按旧归属记录的基础度量、模板与生效单位重建旧名称, 仅用于核验待更新对象.</summary>
    /// <returns>旧版精确名称, 归属参数不受支持时返回 null.</returns>
    public static string? PreviousGeneratedName(string templateId, string baseMeasure, string? unitMarker)
    {
        if (!Definitions.TryGetValue(templateId, out var definition) || unitMarker is not null && !ScaffoldTemplateQueries.IsValidUnitMarker(unitMarker)) return null;
        var id = definition.Template.Id;
        if (unitMarker is not null)
        {
            var hasSuffix = baseMeasure.EndsWith(unitMarker, StringComparison.OrdinalIgnoreCase);
            var isPercent = id.EndsWith(PercentMarker, StringComparison.Ordinal);
            if (isPercent && hasSuffix)
                baseMeasure = baseMeasure[..^unitMarker.Length];
            else if (!isPercent && !baseMeasure.Contains(PercentMarker, StringComparison.Ordinal) && !hasSuffix)
                baseMeasure += unitMarker;
        }
        return $"{definition.Ordinal.ToString("00", CultureInfo.InvariantCulture)}_{id}_{baseMeasure}";
    }

    /// <summary>核验历史归属中的自定义单位符合当时的单行名称和百分比标记约束.</summary>
    /// <param name="marker">旧归属声明的文本.</param>
    /// <returns>旧标记满足当时的生成约束时为 true.</returns>
    private static bool IsValidPreviousUnitMarker(string? marker) => ScaffoldTemplateQueries.IsValidUnitMarker(marker)
        && !marker!.Contains(PercentMarker, StringComparison.Ordinal);

    /// <summary>提取基础度量中的固定标记. 百分比优先, DAX 始终使用完整原名.</summary>
    /// <param name="baseMeasure">实际基础度量名称.</param>
    /// <param name="previousUnitMarker">仅核验历史归属时提供的旧自定义单位后缀.</param>
    /// <returns>文件夹末段、最靠近基础名称的已有单位和百分比标记状态.</returns>
    /// <exception cref="AppException">移除标记后没有有效的基础名称.</exception>
    private static (string Stem, string? Unit, bool IsPercent) SplitBaseName(string baseMeasure, string? previousUnitMarker = null)
    {
        var configured = previousUnitMarker is not null && IsValidPreviousUnitMarker(previousUnitMarker) ? previousUnitMarker : null;
        string? existingUnit = null;
        var isPercent = baseMeasure.Contains(PercentMarker, StringComparison.Ordinal);
        var stem = baseMeasure.Replace(PercentMarker, "", StringComparison.Ordinal);
        while (stem.Length > 0)
        {
            var length = stem.EndsWith(DefaultUnitMarker, StringComparison.OrdinalIgnoreCase) ? DefaultUnitMarker.Length : 0;
            if (configured is not null && configured.Length > length && stem.EndsWith(configured, StringComparison.Ordinal))
                length = configured.Length;
            if (length == 0) break;
            existingUnit = stem[^length..];
            stem = stem[..^length];
        }
        // 末尾单位已在上面提取. 中间只移除完整的 .单位 段, 保留 .单位成本 等业务名称.
        for (var index = stem.IndexOf(DefaultUnitMarker + ".", StringComparison.Ordinal); index >= 0;
            index = stem.IndexOf(DefaultUnitMarker + ".", index, StringComparison.Ordinal))
        {
            existingUnit = DefaultUnitMarker;
            stem = stem.Remove(index, DefaultUnitMarker.Length);
        }
        return (ModelNames.Validate(stem), existingUnit, isPercent);
    }

    /// <summary>在基础名称之后紧跟期间编号, 并在末尾保留一类显示标记. 旧顺序只用于验证既有归属.</summary>
    /// <param name="definition">目录中的序号及期间定义.</param>
    /// <param name="stem">去掉显示标记的基础名称.</param>
    /// <param name="unitMarker">普通输出使用的单位, 可省略.</param>
    /// <param name="baseIsPercent">基础度量是否带百分比标记.</param>
    /// <param name="unitBeforeOrdinal">是否核验单位仍在编号之前的旧名称.</param>
    /// <returns>通过长度和字符限制的完整期间度量名称.</returns>
    /// <exception cref="AppException">拼接后名称超过模型名称上限.</exception>
    private static string GeneratedName(ScaffoldPeriodDefinitions.Definition definition, string stem, string? unitMarker, bool baseIsPercent, bool unitBeforeOrdinal = false)
    {
        var id = definition.Template.Id;
        var isPercentTemplate = id.EndsWith(PercentMarker, StringComparison.Ordinal);
        var unit = isPercentTemplate || baseIsPercent ? null : unitMarker;
        var percent = baseIsPercent && !isPercentTemplate ? PercentMarker : null;
        var period = $".{definition.Ordinal.ToString("00", CultureInfo.InvariantCulture)}.{id}";
        return ModelNames.Validate(unitBeforeOrdinal ? $"{stem}{unit}{period}{percent}" : $"{stem}{period}{percent ?? unit}");
    }

    [GeneratedRegex("\\{\\{[A-Z_]+\\}\\}", RegexOptions.CultureInvariant)]
    private static partial Regex Placeholder();
}
