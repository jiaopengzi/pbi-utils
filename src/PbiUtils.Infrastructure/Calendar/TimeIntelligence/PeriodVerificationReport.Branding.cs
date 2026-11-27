// FilePath    : pbi-utils\src\PbiUtils.Infrastructure\Calendar\TimeIntelligence\PeriodVerificationReport.Branding.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 复用零售示例的主题和本地品牌标识, 为核验矩阵生成页首与手工复算栏.

using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using PbiUtils.Application.TemplateMeasures;
using PbiUtils.Infrastructure.SampleData;

namespace PbiUtils.Infrastructure.Calendar.TimeIntelligence;

internal static partial class PeriodVerificationReport
{
    private const string SampleReport = "pbip/demo.Report/";
    private const string Navy = "#1E2F56";
    private const string Body = "#374660";
    private const string Logo = "jiaopengzi-logo.svg";

    /// <summary>沿示例的主题注册表复制当前基础和自定义主题原件, 登记报表使用的本地 SVG. 缺资源时中止生成.</summary>
    private static void WriteBrandResources(string report)
    {
        var sample = JsonNode.Parse(SampleResources.Read(SampleReport + "definition/report.json"))!.AsObject();
        var themes = sample["themeCollection"]!.AsObject();
        var packages = new JsonArray();
        foreach (var theme in themes.Select(entry => entry.Value!.AsObject()))
        {
            var packageName = theme["type"]!.GetValue<string>();
            var package = sample["resourcePackages"]!.AsArray().Single(node => (string?)node!["name"] == packageName)!;
            var item = package["items"]!.AsArray().Single(node => (string?)node!["name"] == (string?)theme["name"])!;
            var relativePath = "StaticResources/" + packageName + "/" + item["path"]!.GetValue<string>();
            var target = Path.Combine(report, relativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.WriteAllBytes(target, SampleResources.Read(SampleReport + relativePath));
            packages.Add(new JsonObject { ["name"] = packageName, ["type"] = packageName, ["items"] = new JsonArray(item.DeepClone()) });
        }
        var registered = packages.Single(package => (string?)package!["name"] == "RegisteredResources")!;
        registered["items"]!.AsArray().Add(new JsonObject { ["name"] = Logo, ["path"] = Logo, ["type"] = "Image" });
        using var artwork = typeof(TemplateMeasureValidation).Assembly.GetManifestResourceStream("PbiUtils.Branding.Logo.svg")
            ?? throw new InvalidDataException("缺少品牌标识");
        using (var file = File.Create(Path.Combine(report, "StaticResources", "RegisteredResources", Logo))) artwork.CopyTo(file);
        WriteJson(Path.Combine(report, "definition", "report.json"), "item/report/definition/report/3.3.0",
            new { themeCollection = themes, resourcePackages = packages });
    }

    /// <summary>在固定核验页写入品牌页首、核对口径及三项可复算的预设, 结果判定始终由矩阵模型计算.</summary>
    private static void WriteReadingGuide(string page, IReadOnlyDictionary<string, JsonElement> presets)
    {
        WriteTextBox(page, "3acf27a419ec4b47aba1", 40, 32, 1840, 126, 0, Navy,
            Paragraph("时间智能验证", 32, "#FFFFFF", true),
            Paragraph("pbi-utils     /     核对日  2026-11-27     ·     51 项期间度量", 16, "#F1D38C"));
        const string logoId = "6b08320d81454166aa42";
        var imageUrl = new { expr = new { ResourcePackageItem = new { PackageName = "RegisteredResources", PackageType = 1, ItemName = Logo } } };
        WriteJson(Path.Combine(page, "visuals", logoId, "visual.json"), "item/report/definition/visualContainer/2.13.0", new
        {
            name = logoId,
            position = new { x = 1760, y = 49, width = 92, height = 92, z = 2, tabOrder = 1 },
            visual = new
            {
                visualType = "image",
                objects = new { general = Properties(new { imageUrl }), image = Properties(new { sourceFile = new { image = new { name = Literal("'" + Logo + "'"), url = imageUrl } } }) },
                visualContainerObjects = new
                {
                    title = Properties(new { show = Literal("false") }),
                    background = Properties(new { show = Literal("false") }),
                    border = Properties(new { show = Literal("false") }),
                    general = Properties(new { altText = Literal("'焦棚子品牌标识'") })
                }
            }
        });
        WriteTextBox(page, "075df9b244bf42e288b3", 1240, 182, 640, 202, 3, "#F6EFD9",
            Paragraph("核对口径", 22, Navy, true),
            Paragraph("2025-01-01 至 2026-12-31", 18, Body, true),
            Paragraph("每日一笔，首日金额为 1，之后每天加 1。", 16, Body));
        var paragraphs = new List<object> { Paragraph("手算参考", 22, Navy, true) };
        foreach (var (id, label, arithmetic) in new[]
        {
            ("AC", "当日", "365 天 + 当年第 331 天"),
            ("WTD", "本周累计", "(692 + 696) × 5 ÷ 2"),
            ("PYWTD", "去年同周整周", "(328 + 334) × 7 ÷ 2")
        })
        {
            var item = presets[id];
            paragraphs.Add(Paragraph(" ", 8, Body));
            paragraphs.Add(Paragraph(label + "   /   " + id, 16, Body, true));
            paragraphs.Add(Paragraph(item.GetProperty("expected").GetInt32().ToString("N0", CultureInfo.InvariantCulture), 29, Navy, true));
            paragraphs.Add(Paragraph(item.GetProperty("basis").GetString()!, 15, Body));
            paragraphs.Add(Paragraph(arithmetic, 15, Body));
        }
        WriteTextBox(page, "85c879bb7670423a89a4", 1240, 408, 640, 636, 4, "#FFFFFF", [.. paragraphs]);
    }

    /// <summary>生成有明确阅读顺序和内边距的原生报表文本块, 坐标及尺寸均为画布单位.</summary>
    private static void WriteTextBox(string page, string id, int x, int y, int width, int height, int tabOrder, string background, params object[] paragraphs) =>
        WriteJson(Path.Combine(page, "visuals", id, "visual.json"), "item/report/definition/visualContainer/2.13.0", new
        {
            name = id,
            position = new { x, y, width, height, z = tabOrder, tabOrder },
            visual = new
            {
                visualType = "textbox",
                objects = new { general = Properties(new { paragraphs }) },
                visualContainerObjects = new
                {
                    background = Backdrop(background),
                    title = Properties(new { show = Literal("false") }),
                    border = Properties(new { show = Literal("false") }),
                    padding = Properties(new { top = Literal("12D"), bottom = Literal("12D"), left = Literal("24D"), right = Literal("24D") })
                }
            }
        });

    /// <summary>为文本段落保留原生可编辑文字和示例的微软雅黑层级.</summary>
    private static object Paragraph(string value, int points, string color, bool bold = false) =>
        new { textRuns = new[] { new { value, textStyle = new { fontFamily = "Microsoft YaHei", fontSize = points.ToString(CultureInfo.InvariantCulture) + "pt", fontWeight = bold ? "bold" : "normal", color } } } };

    /// <summary>将颜色编码为 PBIR 使用的纯色填充.</summary>
    private static object Color(string color) => new { solid = new { color = Literal("'" + color + "'") } };

    /// <summary>组装用户可继续编辑的原生视觉格式属性实例.</summary>
    private static object[] Properties(object properties) => [new { properties }];

    /// <summary>为读取区域生成不透明背景, 按主题区分标题、说明及数据表面.</summary>
    private static object[] Backdrop(string color) => Properties(new { show = Literal("true"), color = Color(color), transparency = Literal("0D") });
}
