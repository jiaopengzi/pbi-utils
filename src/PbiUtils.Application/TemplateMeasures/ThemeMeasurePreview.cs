// FilePath    : pbi-utils\src\PbiUtils.Application\TemplateMeasures\ThemeMeasurePreview.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 主题颜色模板预览与补缺来源.

namespace PbiUtils.Application.TemplateMeasures;

/// <summary>只读预览. Source 区分默认值、报表与导入 JSON, BaseTheme 标识基础主题,
/// Measures 是待加入的文本模板, Defaulted 列出读取主题时仍需用产品默认值补齐的度量名.
/// AlternateMeasures 与 Measures 同序, 同色, 使用另一种命名语言, 供界面本地切换.</summary>
public sealed record ThemeMeasurePreview(string Source, string? BaseTheme, TemplateMeasureDefinition[] Measures, string[] Defaulted,
    TemplateMeasureDefinition[] AlternateMeasures);
