// FilePath    : pbi-utils\src\PbiUtils.Application\Models\Configuration\ModelConfigurationValidation.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 持续模型配置直接组合同一组领域校验, 不依赖占位新建请求.

using PbiUtils.Application.Calendar;
using PbiUtils.Application.Calendar.TimeIntelligence;
using PbiUtils.Application.Scaffolding;
using PbiUtils.Application.TemplateMeasures;
using PbiUtils.Application.Udf;
using PbiUtils.Core;

namespace PbiUtils.Application.Models.Configuration;

/// <summary>冻结配置的共享输入边界, 资产、模型及升级授权仍由原宿主所有者管理.</summary>
public static class ModelConfigurationValidation
{
    /// <summary>校验配置入口语言、存储模式及每个明确选择的领域段, 不接触环境.</summary>
    /// <param name="request">宿主已冻结的完整配置请求.</param>
    /// <exception cref="AppException">配置入口或任一领域输入无效.</exception>
    public static void Validate(ModelConfigurationRequest request)
    {
        if (request is null || request.Locale is not ("zh-cn" or "en-us") || request.AllowCalendarReplacement && request.Calendar is null)
            throw new AppException("INVALID_SCAFFOLD_REQUEST", "脚手架参数无效, 请检查模板、名称、日期及选择内容");
        if (request.CalendarRelationships is { } relationships && (request.Calendar is null || !request.AllowCalendarReplacement
            || relationships.Length is 0 or > 1024 || relationships.Any(item => item is null || string.IsNullOrWhiteSpace(item.Name)
                || item.Name.Length > 512 || item.Action is not ("remove" or "replace")
                || item.Action == "remove" && (item.FromColumn is not null || item.ToColumn is not null)
                || item.Action == "replace" && item.FromColumn is null && item.ToColumn is null)
            || relationships.Select(item => item.Name).Distinct(StringComparer.Ordinal).Count() != relationships.Length))
            throw new AppException("INVALID_CALENDAR_RELATIONSHIPS", "日期关系处理方案无效", 2);
        if (request.TemplateQueries is { } selected)
        {
            if (selected.Length == 0 || request.Measures is not null || request.Calendar is not null || request.Periods is not null
                || request.Sample is not null || request.Udfs is not null || request.AllowCompatibilityUpgrade
                || request.MeasureConfigurationRevision is not null || request.UnitMarker is not null && !selected.Contains("Unit", StringComparer.Ordinal)
                || request.TemplateQueryGroups?.Keys.Any(key => !selected.Contains(key, StringComparer.Ordinal)) == true)
                throw new AppException("INVALID_SCAFFOLD_REQUEST", "辅助表请求只能包含本次选中的辅助表和分组");
            if (request.CalculationGroupBaseMeasures is { } bases)
                foreach (var (group, names) in bases)
                {
                    if (group is not ("Unit" or "DWMQHY") || !selected.Contains(group, StringComparer.Ordinal)
                        || names is not { Length: > 0 and <= 128 } || names.Distinct(StringComparer.OrdinalIgnoreCase).Count() != names.Length)
                        throw new AppException("INVALID_SCAFFOLD_REQUEST", "请为已选计算组指定不重复的基础度量值");
                    foreach (var name in names) ModelNames.Validate(name);
                }
            if (request.ReconcileMarkerGroups is { } confirmed && (confirmed.Length is < 1 or > 2
                || confirmed.Distinct(StringComparer.Ordinal).Count() != confirmed.Length
                || confirmed.Any(id => id is not ("Unit" or "DWMQHY") || request.CalculationGroupBaseMeasures?.ContainsKey(id) != true)))
                throw new AppException("INVALID_SCAFFOLD_REQUEST", "仅可核对本次已选基础度量的计算组标记");
            if (request.DwmqhyFolder is { } folder && (!selected.Contains("DWMQHY", StringComparer.Ordinal)
                || string.IsNullOrWhiteSpace(folder) || folder.Length > 200 || folder.Any(char.IsControl)))
                throw new AppException("INVALID_SCAFFOLD_REQUEST", "请选择 DWMQHY 并填写有效的工具提示显示文件夹");
            ScaffoldTemplateQueries.ValidateSelection(selected, request.TemplateQueryGroups, request.UnitMarker, request.DwmqhyMarkers,
                request.DwmqhyDate, request.CalculationGroupPrecedences);
        }
        else if (request.AllowAuxiliaryReplacement || request.TemplateQueryGroups is not null || request.UnitMarker is not null
            || request.DwmqhyMarkers is not null || request.DwmqhyDate is not null || request.CalculationGroupPrecedences is not null
            || request.CalculationGroupBaseMeasures is not null || request.ReconcileMarkerGroups is not null || request.DwmqhyFolder is not null)
            throw new AppException("INVALID_SCAFFOLD_REQUEST", "辅助表分组和替换确认需要明确选择辅助表");
        TemplateMeasureValidation.ValidateMode(request.MeasuresMode);
        TemplateMeasureValidation.Validate(request.Measures);
        request.Sample?.Validate();
        if (request.Calendar is { } calendar) CalendarValidation.Validate(calendar);
        if (request.Periods is { } periods) PeriodValidation.ValidateModelSelection(periods);
        else if (request.AllowPeriodRemoval)
            throw new AppException("INVALID_PERIOD_OPTIONS", "移除期间度量值须明确提供本次时间智能配置", 2);
        UdfSelectionValidation.Validate(request.Udfs);
    }
}
