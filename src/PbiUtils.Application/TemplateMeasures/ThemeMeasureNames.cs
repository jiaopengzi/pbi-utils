// FilePath    : pbi-utils\src\PbiUtils.Application\TemplateMeasures\ThemeMeasureNames.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 主题颜色模板的固定名称及跨工程偏好识别.

using System.Globalization;

namespace PbiUtils.Application.TemplateMeasures;

/// <summary>预览和偏好筛选共用同一组精确名称, 不按文件夹、颜色值或名称前缀推测其他模板.</summary>
public static class ThemeMeasureNames
{
    private static readonly string[] Chinese = ["较好", "一般", "较差", "最大值", "中间值", "最小值", "空值"];
    private static readonly string[] English = ["Good", "Neutral", "Bad", "Maximum", "Center", "Minimum", "Null"];
    private static readonly HashSet<string> Known = BuildNames();

    /// <summary>按本次命名语言返回显示文件夹, 不依赖当前界面语言.</summary>
    public static string Folder(bool englishNames) => englishNames ? "Theme" : "主题";

    /// <summary>返回从零开始的槽位标签. 前八项为编号, 其余按语言选择语义标签, 越界拒绝.</summary>
    public static string Label(int index, bool englishNames)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, 8 + Chinese.Length);
        return index < 8 ? (index + 1).ToString(CultureInfo.InvariantCulture) : (englishNames ? English : Chinese)[index - 8];
    }

    /// <summary>按槽位和语言生成完整名称, 越界由标签校验拒绝.</summary>
    public static string Name(int index, bool englishNames) => (englishNames ? "Color." : "颜色.") + Label(index, englishNames);

    /// <summary>向新建页面提供独立的精确名称清单, 使继续创建时与宿主偏好筛选一致.</summary>
    public static string[] ProjectOnlyNames() => [.. Known.Order(StringComparer.Ordinal)];

    /// <summary>按模型名称规则忽略大小写匹配. 旧名称仅用于防止跨工程带入, 保留已有对象的原名.</summary>
    public static bool IsThemeName(string name) => Known.Contains(name);

    /// <summary>收集各槽位的中英文名称及曾写入偏好的中文名称, 不修改模型或偏好文件.</summary>
    private static HashSet<string> BuildNames()
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var index = 0; index < 8 + Chinese.Length; index++)
        {
            names.Add(Name(index, false));
            names.Add(Name(index, true));
            names.Add("主题颜色" + Label(index, false));
        }
        return names;
    }
}
