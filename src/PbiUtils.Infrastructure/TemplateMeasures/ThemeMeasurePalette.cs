// FilePath    : pbi-utils\src\PbiUtils.Infrastructure\TemplateMeasures\ThemeMeasurePalette.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 按基础主题、自定义主题和缺失项生成固定顺序的文本模板.

using System.Text.Json;
using PbiUtils.Application.TemplateMeasures;

namespace PbiUtils.Infrastructure.TemplateMeasures;

/// <summary>一次读取独享颜色槽位. 仅取前八个系列色和七个语义色, 不把视觉对象样式当成报表配色.</summary>
internal sealed class ThemeMeasurePalette
{
    private static readonly string[] Keys = ["good", "neutral", "bad", "maximum", "center", "minimum", "null"];
    private static readonly string[] Defaults =
    [
        "#1E2F56", "#C19220", "#2D1F58", "#154D4D", "#C1401F", "#188838", "#AAAAAA", "#333333",
        "#188818", "#DD8800", "#BB1818", "#276EDF", "#7DA8EE", "#DDEEFF", "#DDEEFF"
    ];

    private readonly string?[] colors = new string?[Defaults.Length];

    /// <summary>所有槽位均有真实来源时无需继续查找安装资源.</summary>
    public bool IsComplete => !colors.Contains(null);

    /// <summary>至少有一个可用颜色才允许预览报表或导入文件.</summary>
    public bool HasColors => colors.Any(color => color is not null);

    /// <summary>只补齐尚未指定的槽位, 保留报表或用户主题更高优先级的颜色.</summary>
    public void FillMissing(ThemeMeasurePalette source)
    {
        for (var i = 0; i < colors.Length; i++)
            colors[i] ??= source.colors[i];
    }

    /// <summary>安装资源缺失或不完整时使用已核实的备用色板, 也用于用户手选的三种基础配色.
    /// 经典 2018 的 CY18SU07 仅声明样式, 继承引擎默认色. 新版本从安装目录读取, 无需在此登记.
    /// 未核实的版本不猜配色, 返回 false 以便逐项披露缺失.</summary>
    public bool ApplyBase(string? name)
    {
        if (name is "classic2018" or "CY17SU10" or "CY17SU12" or "CY18SU04" or "CY18SU07")
        {
            string[] classic =
            [
                "#01B8AA", "#374649", "#FD625E", "#F2C80F", "#5F6B6D", "#8AD4EB", "#FE9666", "#A66999",
                "#3BB44A", "#F2C811", "#E81123", "#01B8AA", "#F5D33F", "#FD625E", "#FF7F48"
            ];
            classic.CopyTo(colors, 0);
            return true;
        }

        // 同一系列早期版本的语义色与渐变色会变化, 以已核实的资源名区分.
        var profile = name switch
        {
            "classic2026" or "CY26SU08" or "CY26SU09" or "CY26SU10" or "CY26SU11" or "CY26SU12" => (Modern: true, Fluent: false),
            "fluent2" or "Fluent2-CY26SU08" or "Fluent2-CY26SU09" or "Fluent2-CY26SU10" or "Fluent2-CY26SU11" or "Fluent2-CY26SU12"
                => (Modern: true, Fluent: true),
            "Fluent2-CY26SU04" or "Fluent2-CY26SU05" or "Fluent2-CY26SU06" or "Fluent2-CY26SU07"
                => (Modern: false, Fluent: true),
            "CY19SU06" or "CY19SU12" or "CY20SU07" or "CY20SU09"
                or "CY21SU02" or "CY21SU03" or "CY21SU04" or "CY21SU07" or "CY21SU11"
                or "CY22SU03" or "CY22SU08" or "CY22SU09" or "CY22SU11" or "CY23SU04"
                or "CY23SU08" or "CY23SU11" or "CY24SU02" or "CY24SU05" or "CY24SU06"
                or "CY24SU08" or "CY24SU10" or "CY25SU10" or "CY25SU11" or "CY25SU12"
                or "CY26SU02" or "CY26SU04" or "CY26SU05" or "CY26SU06" or "CY26SU07" or "Fluent2-CY26SU03"
                => (Modern: false, Fluent: false),
            _ => ((bool Modern, bool Fluent)?)null
        };
        if (profile is not { } selected) return false;

        string[] series = ["#118DFF", "#12239E", "#E66C37", "#6B007B", "#E044A7", "#744EC2", "#D9B300", "#D64550"];
        string[] status = selected.Modern ? ["#9FD89F", "#FDCFB4", "#EEACB2"] : ["#1AAB40", "#D9B300", "#D64554"];
        string[] gradient = selected.Fluent
            ? ["#D4EDFC", "#FAFAFA", "#FCE4D6"] : ["#118DFF", "#D9B300", "#DEEFFF"];
        series.CopyTo(colors, 0);
        status.CopyTo(colors, 8);
        gradient.CopyTo(colors, 11);
        colors[14] = "#FF7F48";
        return true;
    }

    /// <summary>仅覆盖 JSON 明确给出的槽位. 类型或色值不合法则抛出 JSON 错误.</summary>
    public void Overlay(JsonElement theme)
    {
        if (theme.TryGetProperty("dataColors", out var series))
        {
            var index = 0;
            foreach (var item in series.EnumerateArray().Take(8))
                colors[index++] = Hex(item);
        }
        for (var index = 0; index < Keys.Length; index++)
        {
            if (!theme.TryGetProperty(Keys[index], out var item)) continue;
            colors[8 + index] = Hex(item);
        }
    }

    /// <summary>将 #RGB 或 #RRGGBB 规范化为色盘和文本模板共用的六位大写色值, 无效输入报错.</summary>
    private static string Hex(JsonElement item)
    {
        var value = item.GetString();
        if (value is not { Length: 4 or 7 } || value[0] != '#' || !value.Skip(1).All(char.IsAsciiHexDigit))
            throw new JsonException();
        value = value.ToUpperInvariant();
        return value.Length == 7 ? value : $"#{value[1]}{value[1]}{value[2]}{value[2]}{value[3]}{value[3]}";
    }

    /// <summary>同一次解析生成两种命名的文本模板. 补缺清单使用请求语言的名称, 另一组按相同下标对应.</summary>
    public ThemeMeasurePreview Preview(string source, string? baseTheme, bool englishNames)
    {
        var measures = new TemplateMeasureDefinition[colors.Length];
        var alternate = new TemplateMeasureDefinition[colors.Length];
        List<string> defaulted = [];
        for (var i = 0; i < colors.Length; i++)
        {
            var value = colors[i] ?? Defaults[i];
            measures[i] = Measure(i, value, englishNames);
            alternate[i] = Measure(i, value, !englishNames);
            if (source != "defaults" && colors[i] is null) defaulted.Add(measures[i].Name);
        }
        return new(source, baseTheme, measures, [.. defaulted], alternate);
    }

    /// <summary>为有效槽位和已解析色值构造指定语言的名称、说明及显示文件夹.</summary>
    private static TemplateMeasureDefinition Measure(int index, string value, bool englishNames)
    {
        var label = ThemeMeasureNames.Label(index, englishNames);
        var description = (englishNames, index < 8) switch
        {
            (true, true) => $"Theme color {label}",
            (true, false) => $"{label} theme color",
            (false, true) => $"主题颜色{label}",
            (false, false) => $"{Keys[index - 8]}，{label}"
        };
        return new(ThemeMeasureNames.Name(index, englishNames), value, "Uncategorized", true, description, ThemeMeasureNames.Folder(englishNames));
    }
}
