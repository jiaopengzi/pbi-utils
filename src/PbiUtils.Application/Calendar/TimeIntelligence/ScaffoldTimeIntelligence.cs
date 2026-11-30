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
            || !options.BaseMeasures.Contains(baseMeasure, StringComparer.Ordinal) || options.EnableUnitMarker && !IsValidUnitMarker(options.UnitMarker)
            || options.NumberDigits is < 0 or > 8 || options.PercentDigits is < 0 or > 8)
            throw new AppException("INVALID_PERIOD_OPTIONS", "期间选择、基础指标或精度无效");
        foreach (var name in options.BaseMeasures) ModelNames.Validate(name);
        if (options.Templates.Length == 0) return [];
        var (stem, existingUnit, baseIsPercent) = SplitBaseName(baseMeasure, options.UnitMarker);
        var unit = existingUnit ?? (options.EnableUnitMarker ? options.UnitMarker : null);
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
            // 一次扫描替换避免用户名称中的占位文本被第二次解释为公式.
            var templateExpression = DaxGeneratedVariables.AvoidTableNames(definition.Expression, tableNames);
            var expression = Placeholder().Replace(templateExpression, match => match.Value switch
            {
                "{{DATE}}" => date,
                "{{TABLE}}" => dateTable,
                "{{MEASURE}}" => measure,
                _ => throw new InvalidOperationException()
            });
            var isPercent = template.Id.EndsWith(PercentMarker, StringComparison.Ordinal);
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

    /// <summary>按原基础度量和标记设置核对生成名称, 未知模板或无效启用标记不能匹配.</summary>
    /// <param name="name">待验证的实际度量名称.</param>
    /// <param name="templateId">归属记录中的期间模板标识.</param>
    /// <param name="baseMeasure">归属记录中的完整基础度量名称.</param>
    /// <param name="unitMarker">生成时配置的单位标记.</param>
    /// <param name="enableUnitMarker">是否为无标记的普通度量追加单位.</param>
    /// <param name="unitBeforeOrdinal">是否核验上一版把单位放在期间编号之前的归属名称.</param>
    /// <returns>名称与指定版本的生成规则是否精确匹配.</returns>
    public static bool MatchesGeneratedName(string name, string templateId, string baseMeasure, string? unitMarker, bool enableUnitMarker, bool unitBeforeOrdinal = false)
    {
        if (!Definitions.TryGetValue(templateId, out var definition) || enableUnitMarker && !IsValidUnitMarker(unitMarker)) return false;
        var (stem, existingUnit, baseIsPercent) = SplitBaseName(baseMeasure, unitMarker);
        return GeneratedName(definition, stem, existingUnit ?? (enableUnitMarker ? unitMarker : null), baseIsPercent, unitBeforeOrdinal) == name;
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

    /// <summary>校验期间单位可写入单行名称且不包含保留的百分比标记.</summary>
    /// <param name="marker">拟作为单位附加的文本.</param>
    /// <returns>标记满足期间生成约束时为 true.</returns>
    internal static bool IsValidUnitMarker(string? marker) => ScaffoldTemplateQueries.IsValidUnitMarker(marker)
        && !marker!.Contains(PercentMarker, StringComparison.Ordinal);

    /// <summary>返回期间文件夹末段, 移除基础度量名中的保留标记及自定义单位后缀.</summary>
    /// <exception cref="AppException">移除标记后没有有效的基础名称.</exception>
    public static string GeneratedFolderLeaf(string baseMeasure, string? unitMarker) => SplitBaseName(baseMeasure, unitMarker).Stem;

    /// <summary>提取自定义单位后缀和 Unit 识别的固定标记. 百分比优先, DAX 始终使用完整原名.</summary>
    /// <returns>文件夹末段、最靠近基础名称的已有单位和百分比标记状态.</returns>
    /// <exception cref="AppException">移除标记后没有有效的基础名称.</exception>
    private static (string Stem, string? Unit, bool IsPercent) SplitBaseName(string baseMeasure, string? unitMarker)
    {
        const string defaultUnit = ScaffoldPeriodOptions.DefaultUnitMarker;
        var configured = IsValidUnitMarker(unitMarker) ? unitMarker : null;
        string? existingUnit = null;
        var isPercent = baseMeasure.Contains(PercentMarker, StringComparison.Ordinal);
        var stem = baseMeasure.Replace(PercentMarker, "", StringComparison.Ordinal);
        while (stem.Length > 0)
        {
            var length = stem.EndsWith(defaultUnit, StringComparison.OrdinalIgnoreCase) ? defaultUnit.Length : 0;
            if (configured is not null && configured.Length > length && stem.EndsWith(configured, StringComparison.OrdinalIgnoreCase))
                length = configured.Length;
            if (length == 0) break;
            existingUnit = stem[^length..];
            stem = stem[..^length];
        }
        if (stem.Contains(defaultUnit, StringComparison.Ordinal))
        {
            existingUnit = defaultUnit;
            stem = stem.Replace(defaultUnit, "", StringComparison.Ordinal);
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

    [GeneratedRegex("\\{\\{(?:DATE|TABLE|MEASURE)\\}\\}", RegexOptions.CultureInvariant)]
    private static partial Regex Placeholder();
}
