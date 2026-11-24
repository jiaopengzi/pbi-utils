// FilePath    : pbi-utils\src\PbiUtils.Application\TemplateMeasures\TemplateMeasureValidation.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 创建、持续配置与偏好共用的模板度量校验和默认配置.

using PbiUtils.Application.Input;
using PbiUtils.Application.Models;
using PbiUtils.Core;

namespace PbiUtils.Application.TemplateMeasures;

/// <summary>独立校验模板度量段, 不需要创建请求或访问外部环境.</summary>
public static class TemplateMeasureValidation
{
    private static readonly Lazy<string> DefaultLogo = new(ReadLogoSvg);

    /// <summary>读取随程序集分发的品牌 SVG 供模板编辑, 保留注释、颜色和路径.</summary>
    /// <returns>使用 LF 换行的 SVG 源码.</returns>
    /// <exception cref="InvalidOperationException">构建时没有嵌入品牌资源.</exception>
    private static string ReadLogoSvg()
    {
        using var stream = typeof(TemplateMeasureValidation).Assembly.GetManifestResourceStream("PbiUtils.Branding.Logo.svg")
            ?? throw new InvalidOperationException("缺少模板度量值品牌 SVG 资源.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd().ReplaceLineEndings("\n");
    }

    /// <summary>验证当前实际支持的模板度量存储模式, 不访问模型或配置文件.</summary>
    /// <param name="mode">精确的 tmdl 或 config 模式标识.</param>
    /// <exception cref="AppException">模式不受支持.</exception>
    public static void ValidateMode(string mode)
    {
        if (mode is not ("tmdl" or "config")) throw Invalid();
    }

    /// <summary>验证名称唯一性、支持类别、文本边界及 UTF-8 预算; null 表示未选择此段.</summary>
    /// <param name="measures">当前入口提供的完整模板度量定义或 null.</param>
    /// <exception cref="AppException">名称无效或定义超过共享输入边界.</exception>
    public static void Validate(TemplateMeasureDefinition[]? measures)
    {
        if (measures is null) return;
        if (measures.Length > 128 || measures.Any(item => item is null)
            || measures.Select(item => item.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != measures.Length) throw Invalid();
        foreach (var item in measures)
        {
            ModelNames.Validate(item.Name);
            if (item.IsExpression && string.IsNullOrWhiteSpace(item.Value) || !TemplateMeasureCategories.IsSupported(item.DataCategory)
                || !InputValidation.Text(item.Value, 32768) || !ValidMetadata(item.Description, 8192)
                || !ValidMetadata(item.DisplayFolder, 200) || item.DisplayFolder.AsSpan().ContainsAny("\r\n\u2028\u2029")) throw Invalid();
        }
    }

    /// <summary>允许空串和内部空白, 在既有字节和控制字符限制内检查元数据的首尾.</summary>
    /// <param name="value">未经裁剪的描述或显示文件夹.</param>
    /// <param name="maximum">字段的 UTF-8 字节上限.</param>
    /// <returns>原文可保存时返回 true.</returns>
    private static bool ValidMetadata(string value, int maximum) => InputValidation.Text(value, maximum)
        && (value.Length == 0 || !char.IsWhiteSpace(value[0]) && !char.IsWhiteSpace(value[^1]));

    /// <summary>构造独立默认配置, 不共享可变数组或写入用户偏好.</summary>
    /// <returns>包含默认业务度量和品牌标识的新数组.</returns>
    public static TemplateMeasureDefinition[] DefaultMeasures() =>
    [
        new("refresh.time", "", "Uncategorized", true, "数据刷新时间", "模板"),
        new("version", "v1.0.0", "Uncategorized", true, "项目版本", "模板"),
        new("author", "", "Uncategorized", true, "项目作者", "模板"),
        new("logo", DefaultLogo.Value, "ImageUrl", true, "品牌标识", "模板"),
        new("weburl", "https://jiaopengzi.com", "WebUrl", true, "网站链接", "模板"),
        new("weburl.text", "焦棚子", "Uncategorized", true, "网站文字", "模板"),
        new("weburl.tip", "https://jiaopengzi.com", "Uncategorized", true, "网站提示", "模板")
    ];

    /// <summary>保留原创建及配置入口的稳定输入错误, 不包含任意用户内容.</summary>
    private static AppException Invalid() => new("INVALID_SCAFFOLD_REQUEST", "脚手架参数无效, 请检查模板、名称、日期及选择内容");
}
