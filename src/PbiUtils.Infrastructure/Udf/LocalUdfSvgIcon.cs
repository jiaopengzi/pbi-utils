// FilePath    : pbi-utils\src\PbiUtils.Infrastructure\Udf\LocalUdfSvgIcon.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 本地 UDF 图标专用的自包含静态 SVG 子集, 不读取外部资源.

using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace PbiUtils.Infrastructure.Udf;

/// <summary>仅允许静态几何和当前文档内的渐变填充. 对整份原文执行白名单验证, 不剥除未知内容后继续接受.</summary>
internal static partial class LocalUdfSvgIcon
{
    private const string Svg = "http://www.w3.org/2000/svg";
    private const int MaxBytes = 16 * 1024;
    private static readonly UTF8Encoding Utf8 = new(false, true);

    /// <summary>核验有界 UTF-8 XML 与图形结构. 无效编码、XML 或未支持内容均返回 false.</summary>
    internal static bool Valid(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length is 0 or > MaxBytes) return false;
        if (bytes.StartsWith(Encoding.UTF8.Preamble)) bytes = bytes[Encoding.UTF8.Preamble.Length..];
        try
        {
            using var text = new StringReader(Utf8.GetString(bytes));
            using var reader = XmlReader.Create(text, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                MaxCharactersInDocument = MaxBytes
            });
            var document = XDocument.Load(reader);
            if (document.Declaration?.Encoding is { } encoding && !encoding.Equals("utf-8", StringComparison.OrdinalIgnoreCase)) return false;
            if (document.Root is not { } root || root.Name != XName.Get("svg", Svg) || !Canvas(root)) return false;
            if (document.DescendantNodes().Any(node => node is XProcessingInstruction)) return false;
            return Contents(root);
        }
        catch (Exception error) when (error is XmlException or DecoderFallbackException) { return false; }
    }

    /// <summary>显式画布必须成对提供正像素尺寸. viewBox 使用矢量坐标, 不按位图像素上限裁剪.</summary>
    private static bool Canvas(XElement root)
    {
        var width = (string?)root.Attribute("width");
        var height = (string?)root.Attribute("height");
        var box = (string?)root.Attribute("viewBox");
        if (width is null && height is null && box is null) return false;
        if ((width is not null || height is not null) && (!PixelSize(width) || !PixelSize(height))) return false;
        if (box is null) return true;
        var values = box.Split([' ', ',', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        return values.Length == 4 && Number(values[0], out _) && Number(values[1], out _) &&
            Number(values[2], out var w) && w > 0 && Number(values[3], out var h) && h > 0;
    }

    /// <summary>只接受无单位或 px 的实际画布尺寸, 上限与本地 PNG 相同.</summary>
    private static bool PixelSize(string? text) => text is not null &&
        Number(text.EndsWith("px", StringComparison.Ordinal) ? text[..^2] : text, out var value) && value is > 0 and <= 512;

    /// <summary>限制节点数量、嵌套层次和命名空间. 所有画笔引用最终都必须绑定当前图标中唯一的渐变.</summary>
    private static bool Contents(XElement root)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var gradients = new HashSet<string>(StringComparer.Ordinal);
        var paints = new HashSet<string>(StringComparer.Ordinal);
        var count = 0;
        var visibleShape = false;
        foreach (var element in root.DescendantsAndSelf())
        {
            if (++count > 512 || element.Ancestors().Take(32).Count() >= 32 || element.Name.NamespaceName != Svg) return false;
            var kind = element.Name.LocalName;
            var gradient = kind is "linearGradient" or "radialGradient";
            var shape = kind is "path" or "rect" or "circle" or "ellipse" or "line" or "polygon" or "polyline";
            if (element != root && !(gradient || shape || kind is "g" or "defs" or "stop" or "title" or "desc")) return false;
            if (shape && !element.Ancestors(XName.Get("defs", Svg)).Any()) visibleShape = true;
            if (kind is not ("title" or "desc") && element.Nodes().OfType<XText>().Any(node => !string.IsNullOrWhiteSpace(node.Value))) return false;
            if (kind is "title" or "desc" && element.HasElements) return false;
            foreach (var attribute in element.Attributes())
            {
                if (attribute.IsNamespaceDeclaration)
                {
                    if (attribute.Value is not (Svg or "http://www.w3.org/1999/xlink")) return false;
                    continue;
                }
                if (attribute.Name.Namespace != XNamespace.None) return false;
                var name = attribute.Name.LocalName;
                var value = attribute.Value.Trim();
                if (name == "id")
                {
                    if (!Identifier().IsMatch(value) || value != attribute.Value || !ids.Add(value)) return false;
                    if (gradient) gradients.Add(value);
                }
                else if (!AttributeAllowed(kind, name, value, paints)) return false;
            }
        }
        return visibleShape && paints.IsSubsetOf(gradients);
    }

    /// <summary>逐属性限定可用语法. 不接受样式表、任意 CSS、事件、链接、脚本或可重用外部对象.</summary>
    private static bool AttributeAllowed(string kind, string name, string value, HashSet<string> paints) => name switch
    {
        "viewBox" => kind == "svg",
        "version" => kind == "svg" && value is "1.0" or "1.1" or "2.0",
        "preserveAspectRatio" => kind == "svg" && Aspect().IsMatch(value),
        "role" => value is "img" or "presentation",
        "focusable" or "aria-hidden" => value is "true" or "false",
        "aria-label" => value.Length <= 256,
        "width" or "height" => kind == "svg" || kind == "rect" && Length(value),
        "x" or "y" or "x1" or "y1" or "x2" or "y2" or "cx" or "cy" or "r" or "rx" or "ry" or "fx" or "fy" or "fr" or
            "offset" or "opacity" or "fill-opacity" or "stroke-opacity" or "stop-opacity" or "stroke-width" or
            "stroke-dashoffset" or "stroke-miterlimit" or "pathLength" => Length(value),
        "d" => kind == "path" && PathData().IsMatch(value) && BoundedNumbers(value),
        "points" or "stroke-dasharray" => NumberList().IsMatch(value) && BoundedNumbers(value),
        "transform" or "gradientTransform" => Transform().IsMatch(value) && BoundedNumbers(value),
        "fill" or "stroke" => Paint(value, paints),
        "stop-color" or "color" => Color().IsMatch(value),
        "fill-rule" or "clip-rule" => value is "nonzero" or "evenodd",
        "stroke-linecap" => value is "butt" or "round" or "square",
        "stroke-linejoin" => value is "miter" or "round" or "bevel" or "arcs" or "miter-clip",
        "vector-effect" => value is "none" or "non-scaling-stroke",
        "gradientUnits" => value is "userSpaceOnUse" or "objectBoundingBox",
        "spreadMethod" => value is "pad" or "reflect" or "repeat",
        _ => false
    };

    /// <summary>只记录精确的文档内渐变标识, 其余画笔必须为纯色或静态颜色关键字.</summary>
    private static bool Paint(string value, HashSet<string> paints)
    {
        if (Color().IsMatch(value)) return true;
        if (!value.StartsWith("url(#", StringComparison.Ordinal) || !value.EndsWith(')')) return false;
        var id = value[5..^1];
        if (!Identifier().IsMatch(id)) return false;
        paints.Add(id);
        return true;
    }

    /// <summary>接受常用图形长度或百分比, 拒绝非有限值和越界坐标.</summary>
    private static bool Length(string value) =>
        Number(value.EndsWith('%') ? value[..^1] : value.EndsWith("px", StringComparison.Ordinal) ? value[..^2] : value, out _);

    /// <summary>统一使用文化不变的有限数值范围.</summary>
    private static bool Number(string value, out double number) =>
        double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out number) && Math.Abs(number) <= 1_000_000;

    /// <summary>路径与变换只检查静态词元和数值预算, 具体绘制由图片解码器负责.</summary>
    private static bool BoundedNumbers(string value)
    {
        var matches = NumericToken().Matches(value);
        return matches.Count is > 0 and <= 4096 && matches.All(match => Number(match.Value, out _));
    }

    [GeneratedRegex(@"\A[A-Za-z_][A-Za-z_0-9.-]{0,127}\z")]
    private static partial Regex Identifier();
    [GeneratedRegex(@"\A(?:none|x(?:Min|Mid|Max)Y(?:Min|Mid|Max)(?: (?:meet|slice))?)\z")]
    private static partial Regex Aspect();
    [GeneratedRegex(@"\A(?:[a-zA-Z]{1,32}|#(?:[0-9a-fA-F]{3,4}|[0-9a-fA-F]{6}|[0-9a-fA-F]{8})|(?:rgb|hsl)a?\([0-9.,%+ /-]+\))\z")]
    private static partial Regex Color();
    [GeneratedRegex(@"\A[Mm][MmZzLlHhVvCcSsQqTtAa0-9eE.,+\s-]+\z")]
    private static partial Regex PathData();
    [GeneratedRegex(@"\A[0-9eE.,+\s-]+\z")]
    private static partial Regex NumberList();
    [GeneratedRegex(@"\A(?:(?:matrix|translate|scale|rotate|skewX|skewY)\([0-9eE.,+\s-]+\)[,\s]*)+\z")]
    private static partial Regex Transform();
    [GeneratedRegex(@"[+-]?(?:[0-9]+(?:\.[0-9]*)?|\.[0-9]+)(?:[eE][+-]?[0-9]+)?")]
    private static partial Regex NumericToken();
}
