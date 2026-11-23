// FilePath    : pbi-utils\src\PbiUtils.Application\TemplateMeasures\TemplateMeasureExpressions.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 生成直接 DAX、TMDL 文本常量和 Config 文本查值度量, 仅完整识别的旧查值表达式可物化.

using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using PbiUtils.Application.Code.Dax;
using PbiUtils.Core;

namespace PbiUtils.Application.TemplateMeasures;

/// <summary>根据模板内容、分类与宿主提供的表名生成确定的 DAX.</summary>
public static partial class TemplateMeasureExpressions
{
    private const string SvgBase64Prefix = "data:image/svg+xml;base64,";
    private const string SvgTextPrefix = "data:image/svg+xml;utf8,";

    /// <summary>将已转义的单个模板常量放在度量定义头下一行, 不缩进字符串内部换行且保留 32768 字符配置容量.</summary>
    /// <param name="value">模板的原始业务文本, 不作为 DAX 片段执行.</param>
    /// <returns>含起始 LF 且常量顶格的完整度量表达式.</returns>
    internal static string LiteralMeasure(string value) => "\n" + DaxLiterals.Text(value);

    /// <summary>仅完整匹配本工具当前 Config 生成式时给出无外部源的等值表达式, 不按旧清单名称认领业务 DAX.</summary>
    /// <param name="actual">待保留旧项的完整实际表达式, 未知内容保持原样.</param>
    /// <param name="table">旧式实际绑定的参数表名称.</param>
    /// <param name="definition">该旧项最后有效的六字段配置, 包含禁用状态.</param>
    /// <param name="expression">匹配成功时返回完整独立 DAX, 图像仅内嵌配置值并保留原条件分支, 否则为 null.</param>
    /// <param name="sourceRowExists">实际来源是否有该键行; false 内嵌 BLANK(), true 将空字符串行保留为空字符串.</param>
    /// <returns>仅完整词元匹配成功时为 true; 格式化失败视为未知业务式.</returns>
    public static bool TryMaterializeConfigExpression(string? actual, string table, TemplateMeasureDefinition definition, out string? expression, bool sourceRowExists = true)
    {
        expression = null;
        if (!MatchesConfigLookup(actual, table, definition, out var variable)) return false;
        try
        {
            // 零行 CONCATENATEX 返回 BLANK, 存在空值行返回空字符串; 不以六字段中的哨兵值混淆两者.
            var value = sourceRowExists ? DaxLiterals.Text(ConfigSourceValue(definition)) : "BLANK()";
            // 图像的 SEARCH/LEFT 由模型继续求值, 不用 C# 的 StartsWith 近似 DAX 通配符及排序规则.
            expression = definition.DataCategory == "ImageUrl" ? ConfigExpression(table, definition, variable, materializedValue: value)
                : sourceRowExists ? LiteralMeasure(definition.Value) : "\nBLANK ()";
            return true;
        }
        catch (AppException) { return false; }
    }

    /// <summary>完整匹配当前配置查值模板, 返回已验证的变量名称映射, 读取草稿时无需物化配置文本.</summary>
    internal static bool MatchesConfigLookup(string? actual, string table, TemplateMeasureDefinition definition, out Func<string, string> variable)
    {
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        variable = preferred => names.GetValueOrDefault(preferred, preferred);
        if (definition.IsExpression || string.IsNullOrWhiteSpace(actual)) return false;
        // 后缀来自实际声明, 即使模型后来增加表名也能识别原查值模板.
        foreach (Match match in ConfigVariable().Matches(actual))
            if (!names.TryAdd(match.Groups["basis"].Value, match.Groups["name"].Value)) return false;
        try { return DaxFormatter.FormatMeasure(actual) == ConfigExpression(table, definition, variable); }
        catch (AppException) { return false; }
    }

    /// <summary>生成直接保存的度量正文; 公式走共享 Long 格式化, 普通文本沿用分类与转义规则.</summary>
    /// <param name="definition">显式标记文本或 DAX 的模板项.</param>
    /// <returns>带起始 LF 的模型度量正文.</returns>
    /// <exception cref="AppException">公式为空、结构不完整或格式化超限.</exception>
    public static string ForModel(TemplateMeasureDefinition definition) => definition.IsExpression
        ? DaxFormatter.FormatMeasure(definition.Value) : ForTmdl(definition.Value, definition.DataCategory);

    /// <summary>按既有 TMDL 分类规则生成字符串常量, SVG 补前缀且已有 URI 原样保留.</summary>
    /// <param name="value">本轮模板文本或已核验的内置模板原值.</param>
    /// <param name="dataCategory">真实配置或原度量的分类, ImageUrl 使用图像规则.</param>
    /// <returns>已转义并统一换行的完整 DAX 字符串常量.</returns>
    public static string ForTmdl(string value, string? dataCategory)
    {
        return LiteralMeasure(dataCategory == "ImageUrl" ? ImageValue(value) : value);
    }

    /// <summary>保留配置表的业务文本, 仅将声明为 Base64 SVG 的图像文本转为显示地址, 与 Config 分区刷新一致.</summary>
    /// <param name="definition">带数据分类和公式标记的配置行.</param>
    /// <returns>可写入参数表快照或物化查值的文本.</returns>
    public static string ConfigSourceValue(TemplateMeasureDefinition definition) =>
        definition.DataCategory == "ImageUrl" && !definition.IsExpression ? DecodeSvgUri(definition.Value) : definition.Value;

    /// <summary>为裸 SVG 添加图片前缀, 允许 XML 声明和注释在根元素之前.</summary>
    /// <param name="value">模板中的完整图像文本, 不解析外部资源或执行 XML.</param>
    /// <returns>SVG 使用文本数据 URI, 其他地址保留原文.</returns>
    private static string ImageValue(string value) => !value.StartsWith("data:", StringComparison.OrdinalIgnoreCase)
        && !Uri.TryCreate(value, UriKind.Absolute, out _) && RawSvg().IsMatch(value)
        ? SvgTextUri(value) : DecodeSvgUri(value);

    /// <summary>解码完整的 Base64 SVG 地址, 无效 Base64 或其他地址保留原文.</summary>
    private static string DecodeSvgUri(string value)
    {
        if (!value.StartsWith(SvgBase64Prefix, StringComparison.OrdinalIgnoreCase)) return value;
        try
        {
            var bytes = Convert.FromBase64String(value[SvgBase64Prefix.Length..]);
            return SvgTextUri(Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF'));
        }
        catch (FormatException) { return value; }
    }

    /// <summary>保留 SVG 的可读 XML, 转义可能被 URL 解析为转义序列或片段的字符.</summary>
    private static string SvgTextUri(string svg) => SvgTextPrefix + svg.Replace("%", "%25", StringComparison.Ordinal).Replace("#", "%23", StringComparison.Ordinal);

    /// <summary>只识别根元素前的空白、XML 声明与完整注释, 不把注释内的 SVG 字样当作根元素.</summary>
    [GeneratedRegex(@"\A\s*(?:<\?xml\s[^<>]*\?>\s*)?(?:<!--(?:(?!-->).)*-->\s*)*<svg(?:\s|/?>)", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex RawSvg();

    /// <summary>公式直接生成 DAX 正文; 文本按名称读取配置行, 完整 SVG 在返回处补前缀.</summary>
    /// <param name="table">宿主确定的参数表名, 按 DAX 标识符规则转义.</param>
    /// <param name="definition">本轮模板项, 文本从参数表读取, 公式使用其 Value 正文.</param>
    /// <param name="tableNames">当前及本轮稍后生成的完整表名集合, 按大小写无关规则查询.</param>
    /// <returns>本地格式化的多行 DAX; ImageUrl 保留已有 data URI, 其他值按配置表原文返回.</returns>
    /// <exception cref="AppException">生成表达式无法安全格式化时拒绝返回未格式化结果.</exception>
    public static string ForConfig(string table, TemplateMeasureDefinition definition, IReadOnlySet<string> tableNames)
        => definition.IsExpression ? ForModel(definition) : ConfigExpression(table, definition, preferred => Variable(preferred, tableNames));

    /// <summary>生成和整式识别共用固定 DAX 模板, 变量名由已核实的当前表集合或旧式声明提供.</summary>
    /// <param name="table">实际参数表名称, 按 DAX 标识符转义.</param>
    /// <param name="definition">完整模板键及分类, 配置值不内嵌进查值表达式.</param>
    /// <param name="variable">只返回当前工具允许的变量基名及数字后缀, 不接受任意用户 DAX.</param>
    /// <param name="materializedValue">完整旧式核实后内嵌的已转义 DAX 字符串常量或 BLANK(), null 生成正常查值, 保留图像原条件语义.</param>
    /// <returns>经过本地格式化的完整当前生成式.</returns>
    /// <exception cref="AppException">生成表达式无法安全格式化.</exception>
    private static string ConfigExpression(string table, TemplateMeasureDefinition definition, Func<string, string> variable, string? materializedValue = null)
    {
        var name = DaxIdentifiers.Table(table);
        var configTable = variable("ConfigTable");
        var configValue = variable("ConfigValue");
        var result = variable("Result");
        // 限定 value 列, 避免模型中的同名度量覆盖行上下文里的配置值.
        var basis = materializedValue is not null ? $"""
            VAR {configValue} =
                {materializedValue}
            """ : $"""
            VAR {configTable} =
                FILTER (
                    {name},
                    {name}[name] = {DaxLiterals.Text(definition.Name)}
                )

            VAR {configValue} =
                CONCATENATEX (
                    {configTable},
                    {name}[value]
                )
            """;
        var expression = $"""
            {basis}
            VAR {result} =
                {configValue}

            RETURN
                {result}
            """;
        if (definition.DataCategory == "ImageUrl")
        {
            var svgStart = variable("SvgStartImage");
            var svgMatchPosition = variable("SvgMatchPosition");
            // Status 被引擎拒绝作为变量名; SEARCH 也会命中 URI 内的 SVG, 已有地址必须原样保留.
            expression = $"""
                VAR {svgStart} =
                    "{SvgTextPrefix}"

                {basis}

                VAR {svgMatchPosition} =
                    COALESCE (
                        SEARCH (
                            "<svg*</svg>",
                            {configValue},
                            1,
                            BLANK ()
                        ),
                        SEARCH (
                            "<svg*/>",
                            {configValue},
                            1,
                            BLANK ()
                        )
                    )

                VAR {result} =
                    IF (
                        ISBLANK ( {svgMatchPosition} )
                            || LEFT (
                                {configValue},
                                5
                            ) = "data:"
                            || LEFT (
                                {configValue},
                                7
                            ) = "http://"
                            || LEFT (
                                {configValue},
                                8
                            ) = "https://",
                        {configValue},
                        {svgStart} & SUBSTITUTE ( SUBSTITUTE ( {configValue}, "%", "%25" ), "#", "%23" )
                    )

                RETURN
                    {result}
                """;
        }
        return DaxFormatter.FormatMeasure(expression);
    }

    [GeneratedRegex(@"^\s*VAR\s+(?<name>(?<basis>ConfigTable|ConfigValue|SvgStartImage|SvgMatchPosition|Result)(?:[1-9][0-9]*)?)\s*=", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex ConfigVariable();

    /// <summary>为 DAX 变量选择未被表占用的确定名称; 当前及同批后续表名均参与, 不改业务对象名.</summary>
    /// <param name="preferred">生成模板使用的合法变量基名.</param>
    /// <param name="tableNames">大小写无关的已占用表名, 调用方负责包含尚未创建的表.</param>
    /// <returns>基名或首个空闲数字后缀名称, 相同表集合的结果保持一致.</returns>
    private static string Variable(string preferred, IReadOnlySet<string> tableNames)
    {
        var name = preferred;
        var suffix = 1;
        while (tableNames.Contains(name)) name = preferred + (suffix++).ToString(CultureInfo.InvariantCulture);
        return name;
    }
}
