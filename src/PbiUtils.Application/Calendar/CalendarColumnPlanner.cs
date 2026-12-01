// FilePath    : pbi-utils\src\PbiUtils.Application\Calendar\CalendarColumnPlanner.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 根据日期选项和宿主已核验的字段依赖规划输出列, 供预览、冻结和写入共用.

using PbiUtils.Application.Models.Configuration;
using PbiUtils.Core;

namespace PbiUtils.Application.Calendar;

/// <summary>以普通列映射计算最终名称与新增状态, 保留宿主已证实的引用与业务别名.</summary>
public static class CalendarColumnPlanner
{
    /// <summary>已停止生成但可能仍有模型引用的旧字段标识.</summary>
    public const string RetiredHoliday = "Holiday";
    /// <summary>模型能力提示与拒绝移除旧字段共用的原因.</summary>
    public const string RetiredHolidayInUse = "旧日期列 Holiday 仍被模型引用, 请先解除相关引用再应用日期配置";

    /// <summary>将显式选作关系端点的目录字段并入原选集, 供连接模型冻结和实际写入共用. 日期键已在原选集中.</summary>
    public static ScaffoldCalendarOptions IncludeRelationshipFields(ScaffoldCalendarOptions options, CalendarRelationshipResolution[]? choices)
    {
        if (choices is null) return options;
        var targets = choices.Where(choice => choice.Action == "replace")
            .SelectMany(choice => new[] { choice.FromColumn, choice.ToColumn }).ToHashSet(StringComparer.Ordinal);
        var selected = ScaffoldCalendarFields.Resolve(options).Select(column => column.Field).ToHashSet(StringComparer.Ordinal);
        foreach (var field in ScaffoldCalendarFields.All)
            if (targets.Contains(ScaffoldCalendarFields.ColumnName(field.Id, options.NumberedColumns == true))) selected.Add(field.Id);
        return options with { Fields = [.. ScaffoldCalendarFields.All.Where(field => selected.Contains(field.Id)).Select(field => field.Id)] };
    }

    /// <summary>规划当前显式或 kind 默认选集及宿主保护字段; 标准列仅按明确编号选项覆盖, 未指定及业务别名保持, 名称冲突抛错.</summary>
    /// <param name="options">本轮选择的日期类型、字段及编号选项.</param>
    /// <param name="prior">按当前顺序读取的真实显示名、源列名与稳定语义.</param>
    /// <param name="addSelected">是否补入本轮选中的字段.</param>
    /// <param name="requiredFields">宿主核验的必需语义集合, null 表示尚未核验移除权限.</param>
    /// <returns>供预览、冻结及写入使用的有序列映射.</returns>
    /// <exception cref="AppException">已有映射重复、目标名称冲突或不能移除旧字段.</exception>
    public static IReadOnlyList<ModelConfigurationCalendarColumn> PlanColumns(ScaffoldCalendarOptions options,
        IReadOnlyList<ModelConfigurationCalendarColumn> prior, bool addSelected = true, IReadOnlySet<string>? requiredFields = null)
    {
        var selected = ScaffoldCalendarFields.Resolve(options);
        var selectedFields = selected.Select(column => column.Field).ToHashSet(StringComparer.Ordinal);
        var mapping = prior.Select(column => column with { Added = false }).ToList();
        if (mapping.Select(value => value.SourceColumn).Distinct(StringComparer.OrdinalIgnoreCase).Count() != mapping.Count
            || mapping.Select(value => value.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != mapping.Count)
            throw new AppException("SCAFFOLD_CALENDAR_MAPPING", "日期已有输出列名称重复", 2);
        var retired = mapping.Where(value => value.Field == RetiredHoliday).ToArray();
        if (retired.Length > 0)
        {
            if (!addSelected || requiredFields is null)
                throw new AppException("CONFIGURATION_CALENDAR_RETIRED_FIELD_IN_USE", "已有日期表包含旧 Holiday 字段, 请先显式应用日期配置", 3);
            if (requiredFields.Contains(RetiredHoliday))
                throw new AppException("CONFIGURATION_CALENDAR_RETIRED_FIELD_IN_USE", RetiredHolidayInUse, 3);
        }
        if (addSelected && requiredFields is not null)
        {
            mapping.RemoveAll(column => !selectedFields.Contains(column.Field) && !requiredFields.Contains(column.Field));
            if (options.NumberedColumns is { } numbered)
                mapping = [.. mapping.Select(column => column with
                {
                    Name = StandardName(column.Name, column.Field, numbered),
                    SourceColumn = StandardName(column.SourceColumn, column.Field, numbered),
                    Added = StandardName(column.Name, column.Field, numbered) != column.Name
                })];
            if (mapping.Select(value => value.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != mapping.Count
                || mapping.Select(value => value.SourceColumn).Distinct(StringComparer.OrdinalIgnoreCase).Count() != mapping.Count)
                throw new AppException("SCAFFOLD_CALENDAR_MAPPING", "日期编号覆盖与已有别名冲突, 未合并或覆盖其他列", 2);
        }
        if (addSelected)
            foreach (var item in selected)
            {
                if (mapping.Any(value => value.Field == item.Field)) continue;
                if (mapping.FirstOrDefault(value => value.Name == item.Name) is { } existing)
                {
                    if (existing.Field != item.Field) throw new AppException("SCAFFOLD_COLUMN_TYPE_MISMATCH", "日期字段与模板语义冲突", 2);
                    continue;
                }
                if (mapping.Any(value => value.Name.Equals(item.Name, StringComparison.OrdinalIgnoreCase) || value.SourceColumn.Equals(item.Name, StringComparison.OrdinalIgnoreCase)))
                    throw new AppException("SCAFFOLD_CALENDAR_MAPPING", "日期新增字段与已有名称冲突", 2);
                mapping.Add(new(item.Name, item.Name, item.Field, true));
            }
        // 原列名也可能是业务别名; 不允许新字段沿用被移除列的对象及名称绑定.
        if (retired.Any(old => mapping.Any(value => value.Name.Equals(old.Name, StringComparison.OrdinalIgnoreCase)
                || value.SourceColumn.Equals(old.SourceColumn, StringComparison.OrdinalIgnoreCase))))
            throw new AppException("SCAFFOLD_CALENDAR_MAPPING", "旧日期列 Holiday 的别名与当前输出字段冲突, 请先调整编号或字段选择", 2);
        return mapping;
    }

    /// <summary>仅切换无编号语义名及新旧两种精确标准编号, 保留其他显示名或源别名.</summary>
    /// <param name="name">归属已核验的当前模型名或 M 源列名.</param>
    /// <param name="field">原列映射记录的稳定语义, 未知语义由目录拒绝.</param>
    /// <param name="numbered">本轮明确选择的编号开关.</param>
    /// <returns>当前标准名或原业务别名.</returns>
    public static string StandardName(string name, string field, bool numbered)
    {
        var current = ScaffoldCalendarFields.ColumnName(field, true);
        if (name != field && name != current && name != ScaffoldCalendarFields.PreviousColumnName(field)) return name;
        return numbered ? current : field;
    }
}
