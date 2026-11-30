// FilePath    : pbi-utils\src\PbiUtils.Application\Calendar\TimeIntelligence\PeriodContracts.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 创建与持续配置共用的期间选择及独立模板契约.

namespace PbiUtils.Application.Calendar.TimeIntelligence;

/// <summary>明确基础指标与日期角色, Templates 为声明式期间标识.</summary>
public sealed record ScaffoldPeriodOptions(string DateTable, string DateColumn, string MeasureTable, string[] BaseMeasures,
    string[] Templates, string Folder = "时间智能", int NumberDigits = 2, int PercentDigits = 2);

/// <summary>单项可独立生成的期间选择描述.</summary>
public sealed record ScaffoldPeriodTemplate(string Id, string Group, string Label, string Description);

/// <summary>当前模型中已核验归属的实际期间度量值及其基础度量、期间角色.</summary>
public sealed record ScaffoldPeriodMeasureInfo(string BaseMeasure, string TemplateId, string Name);
