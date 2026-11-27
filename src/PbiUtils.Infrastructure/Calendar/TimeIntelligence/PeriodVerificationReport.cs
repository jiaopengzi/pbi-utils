// FilePath    : pbi-utils\src\PbiUtils.Infrastructure\Calendar\TimeIntelligence\PeriodVerificationReport.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 生成固定日期页和原生矩阵的 PBIR, 显式绑定正式度量值及计算组列.

using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using PbiUtils.Application.Calendar;
using static PbiUtils.Infrastructure.Calendar.TimeIntelligence.PeriodVerificationProject;

namespace PbiUtils.Infrastructure.Calendar.TimeIntelligence;

/// <summary>固定核验日期保存在页面级筛选中, 矩阵三列由模型计算组产生.</summary>
internal static partial class PeriodVerificationReport
{
    private const string SchemaRoot = "https://developer.microsoft.com/json-schemas/fabric/";
    private const string Page = "c01ace204f3e4dc88e11";
    private const string Matrix = "d3a9b712655c44ba83d8";
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>将独立报表绑定到相对路径模型, 在调用方私有目录中写入矩阵、固定筛选及入口文件.</summary>
    /// <param name="directory">工程生成器持有的私有目录.</param>
    /// <param name="measures">正式生成器返回的度量名称与顺序, 与模型中写入的定义一致.</param>
    /// <param name="presets">独立预设数值及日期依据, 供人工复算栏显示.</param>
    internal static void Write(string directory, IReadOnlyList<GeneratedMeasure> measures, IReadOnlyDictionary<string, JsonElement> presets)
    {
        var report = Path.Combine(directory, Project + ".Report");
        var definition = Path.Combine(report, "definition");
        var pages = Path.Combine(definition, "pages");
        var page = Path.Combine(pages, Page);
        WriteJson(Path.Combine(directory, Project + ".pbip"), "pbip/pbipProperties/1.0.0", new
        {
            version = "1.0",
            artifacts = new[] { new { report = new { path = Project + ".Report" } } }
        });
        WriteJson(Path.Combine(directory, Project + ".SemanticModel", "definition.pbism"), "item/semanticModel/definitionProperties/1.0.0",
            new { version = "4.2", settings = new { } });
        WriteJson(Path.Combine(report, "definition.pbir"), "item/report/definitionProperties/2.0.0",
            new { version = "4.0", datasetReference = new { byPath = new { path = "../" + Project + ".SemanticModel" } } });
        WriteJson(Path.Combine(definition, "version.json"), "item/report/definition/versionMetadata/1.0.0", new { version = "2.0.0" });
        WriteBrandResources(report);
        WriteJson(Path.Combine(pages, "pages.json"), "item/report/definition/pagesMetadata/1.1.0", new { pageOrder = new[] { Page }, activePageName = Page });
        WriteJson(Path.Combine(page, "page.json"), "item/report/definition/page/2.1.0", new
        {
            name = Page,
            displayName = "时间智能核验 · 2026-11-27",
            displayOption = "ActualSize",
            height = 1080,
            width = 1920,
            filterConfig = new { filters = new[] { DateFilter() } }
        });
        WriteReadingGuide(page, presets);
        WriteJson(Path.Combine(page, "visuals", Matrix, "visual.json"), "item/report/definition/visualContainer/2.13.0", new
        {
            name = Matrix,
            position = new { x = 40, y = 182, z = 1, width = 1176, height = 862, tabOrder = 2 },
            visual = new
            {
                visualType = "pivotTable",
                query = new
                {
                    queryState = new
                    {
                        Columns = new { projections = new[] { new { field = Column(Group, ComparisonColumn), queryRef = Group + "." + ComparisonColumn, nativeQueryRef = ComparisonColumn, active = true } } },
                        Values = new { projections = measures.Select(measure => new { field = new { Measure = Reference(Facts, measure.Name) }, queryRef = Facts + "." + measure.Name, nativeQueryRef = measure.Name }) }
                    }
                },
                objects = new
                {
                    grid = Properties(new { rowPadding = Literal("3D"), gridVertical = Literal("false"), gridHorizontal = Literal("false") }),
                    columnHeaders = Properties(new { columnAdjustment = Literal("'growToFit'"), fontColor = Color("#FFFFFF"), backColor = Color(Navy), fontSize = Literal("15D"), alignment = Literal("'Center'") }),
                    rowHeaders = Properties(new { fontColor = Color(Navy), fontSize = Literal("15D"), showExpandCollapseButtons = Literal("false") }),
                    values = Properties(new { valuesOnRow = Literal("true"), fontSize = Literal("15D"), backColorPrimary = Color("#FFFFFF"), backColorSecondary = Color("#F1F4F8") }),
                    subTotals = new[] { new { properties = new { rowSubtotals = Literal("false"), columnSubtotals = Literal("false") } } }
                },
                visualContainerObjects = new
                {
                    title = Properties(new { show = Literal("true"), text = Literal("'期间核对明细'"), fontColor = Color(Navy), fontSize = Literal("21D"), bold = Literal("true") }),
                    background = Backdrop("#FFFFFF"),
                    border = Properties(new { show = Literal("false") })
                }
            }
        });
    }

    /// <summary>页面维度字段使用实体名, 筛选谓词在 From 中定义并引用同一个别名.</summary>
    private static object DateFilter() => new
    {
        name = "CheckDate",
        ordinal = 0,
        field = Column(Dates, Dates),
        type = "Categorical",
        howCreated = "User",
        isLockedInViewMode = true,
        filter = new
        {
            Version = 2,
            From = new[] { new { Name = "d", Entity = Dates, Type = 0 } },
            Where = new[]
            {
                new
                {
                    Condition = new
                    {
                        In = new
                        {
                            Expressions = new[] { new { Column = new { Expression = new { SourceRef = new { Source = "d" } }, Property = Dates } } },
                            Values = new[] { new[] { new { Literal = new { Value = "datetime'2026-11-27T00:00:00'" } } } }
                        }
                    }
                }
            }
        }
    };

    /// <summary>构造语义查询的实体字段, 由调用者指定列或度量角色.</summary>
    private static object Reference(string entity, string property) => new { Expression = new { SourceRef = new { Entity = entity } }, Property = property };

    /// <summary>生成页面筛选和矩阵共用的列投影表达式.</summary>
    private static object Column(string entity, string property) => new { Column = Reference(entity, property) };

    /// <summary>将已编码的 PBIR 布尔或文本常量装入格式对象.</summary>
    private static object Literal(string value) => new { expr = new { Literal = new { Value = value } } };

    /// <summary>为指定定义写入对应的官方 schema 标识和 UTF-8 JSON; 文件错误交由暂存事务处理.</summary>
    private static void WriteJson(string path, string schema, object definition)
    {
        var json = JsonSerializer.SerializeToNode(definition)!.AsObject();
        json.Insert(0, "$schema", SchemaRoot + schema + "/schema.json");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, json.ToJsonString(JsonOptions) + "\n");
    }
}
