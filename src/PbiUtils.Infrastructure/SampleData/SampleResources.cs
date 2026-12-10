// FilePath    : pbi-utils\src\PbiUtils.Infrastructure\SampleData\SampleResources.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 加载上游地理与姓名资源, 完整释放经清单验证的 PBIP 模板.

using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AnalysisServices.Tabular.Serialization;
using PbiUtils.Application.SampleData;
using PbiUtils.Core;
using PbiUtils.Infrastructure.Calendar;
using PbiUtils.Infrastructure.Code.PowerQuery;
using TOM = Microsoft.AnalysisServices.Tabular;

namespace PbiUtils.Infrastructure.SampleData;

/// <summary>固定上游提交资源; 不加载本机 Desktop 缓存或运行时远程资源.</summary>
internal static partial class SampleResources
{
    private const string Prefix = "PbiUtils.Sample/";
    private const string DemoPrefix = "pbip/demo/";
    private const string DefinitionPath = "demo.SemanticModel/definition";
    private const string SourceRoot = DemoPrefix + DefinitionPath + "/";
    internal const string CalendarPath = DefinitionPath + "/tables/Calendar.tmdl";
    private const string ExpressionPath = DefinitionPath + "/expressions.tmdl";
    private static readonly string[] CalendarDocuments = ["database", "model", "expressions", "tables/Calendar"];
    private static readonly Assembly Assembly = typeof(SampleResources).Assembly;
    private static readonly IReadOnlyDictionary<string, string> ResourceNames = Assembly.GetManifestResourceNames()
        .Where(name => name.StartsWith(Prefix, StringComparison.Ordinal))
        .ToDictionary(name => name[Prefix.Length..].Replace('\\', '/'), name => name, StringComparer.Ordinal);
    private static readonly Lazy<SampleDataset> Dataset = new(LoadDataset);

    /// <summary>线程安全地取得完整地理与姓名基础数据.</summary>
    internal static SampleDataset Load() => Dataset.Value;

    /// <summary>验证独立报表的请求或实际日期范围, 越界时提供日期供用户调整请求.</summary>
    /// <param name="first">请求或实际日期的最早一天.</param>
    /// <param name="last">请求或实际日期的最后一天, 包含跨年送货等日期.</param>
    /// <param name="locale">诊断文案语言.</param>
    /// <exception cref="AppException">日期超出内置农历年份范围.</exception>
    internal static void RequireDemoDateRange(DateOnly first, DateOnly last, string locale)
    {
        if (first.Year >= 2000 && last.Year <= 2099) return;
        var dates = FormattableString.Invariant($"{first:yyyy-MM-dd} – {last:yyyy-MM-dd}");
        throw new AppException("INVALID_DATE_RANGE", locale == "en-us"
            ? $"Standalone sample dates must be within 2000-01-01 – 2099-12-31. The requested or actual calendar dates, including deliveries, span {dates}. Adjust the sample date range."
            : $"独立示例日期须在 2000-01-01 至 2099-12-31 之间. 所请求或实际日历日期（含送货）为 {dates}. 请调整示例日期范围.");
    }

    /// <summary>将准备好的日期表与模板写入本轮暂存目录; 增量只写需要扩张的日期表.</summary>
    /// <param name="directory">本轮隔离的 PBIP 目录.</param>
    /// <param name="dataDirectory">全量生成后供 Path 参数引用的数据目录.</param>
    /// <param name="calendarContent">按实际模型验证后生成的日期表, null 表示保持原字节.</param>
    /// <param name="incremental">是否仅更新现有日期表.</param>
    /// <param name="cancellationToken">写入过程中检查取消.</param>
    internal static void WriteTemplate(string directory, string dataDirectory, byte[]? calendarContent, bool incremental, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (incremental)
        {
            if (calendarContent is not null) File.WriteAllBytes(Path.Combine(directory, CalendarPath), calendarContent);
            return;
        }
        WriteTemplateFiles(directory, DemoPrefix, PrepareContent, cancellationToken);

        // 仅为零售示例绑定输出路径及按需调整日期表.
        byte[] PrepareContent(string relative, byte[] content)
        {
            if (relative == ExpressionPath)
            {
                var text = Encoding.UTF8.GetString(content);
                var match = PathExpression().Match(text);
                if (!match.Success) throw TemplateError();
                // M 的 #(...) 为转义序列, 路径内的 # 必须保留为字面值.
                var value = PowerQueryLiterals.Text(dataDirectory);
                text = text[..match.Groups[1].End()] + value + text[match.End()..];
                content = Encoding.UTF8.GetBytes(text);
            }
            else if (relative == CalendarPath && calendarContent is not null) content = calendarContent;
            return content;
        }
    }

    /// <summary>按资源清单逐文件释放指定模板到私有暂存目录. 可选择转换文件内容, 清单不完整时拒绝发布.</summary>
    /// <param name="directory">调用者控制的私有暂存目录.</param>
    /// <param name="prefix">内嵌模板目录及末尾斜杠.</param>
    /// <param name="prepareContent">可选的内容转换, 接收模板内相对路径及原始字节.</param>
    /// <param name="cancellationToken">每次写入资源前检查取消.</param>
    internal static void WriteTemplateFiles(string directory, string prefix, Func<string, byte[], byte[]>? prepareContent, CancellationToken cancellationToken)
    {
        using var manifest = JsonDocument.Parse(Read("manifest.json"));
        var resources = manifest.RootElement.GetProperty("files").EnumerateArray().Select(entry => entry.GetProperty("path").GetString()!)
            .Where(name => name.StartsWith(prefix, StringComparison.Ordinal)).ToArray();
        if (resources.Length == 0 || !resources.ToHashSet(StringComparer.Ordinal).SetEquals(ResourceNames.Keys.Where(name => name.StartsWith(prefix, StringComparison.Ordinal))))
            throw TemplateError();
        foreach (var resource in resources)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var relative = resource[prefix.Length..];
            var content = Read(resource);
            if (prepareContent is not null) content = prepareContent(relative, content);
            var target = Path.Combine(directory, relative.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.WriteAllBytes(target, content);
        }
    }

    /// <summary>验证请求或事实日期范围和模型绑定, 仅准备受影响的日期表字节.</summary>
    /// <param name="directory">增量时从本轮隔离的 PBIP 目录读取, 全量读取内嵌模型.</param>
    /// <param name="start">日历需要覆盖的首个年份.</param>
    /// <param name="end">日历需要覆盖的末个年份.</param>
    /// <param name="incremental">全量精确设定年份, 增量只扩张现有范围.</param>
    /// <param name="token">回读和编译时检查取消.</param>
    /// <returns>需要写入的 TMDL 字节; 范围未变或增量日历缺失时返回 null. 无效归属或年份导致失败.</returns>
    internal static byte[]? PrepareCalendar(string directory, int start, int end, bool incremental, CancellationToken token)
    {
        if (incremental && !File.Exists(Path.Combine(directory, CalendarPath))) return null;
        token.ThrowIfCancellationRequested();
        using var database = LoadModel(CalendarDocuments, incremental ? Path.Combine(directory, DefinitionPath) : null);
        var calendar = database.Model.Tables.Find("Calendar") ?? throw TemplateError();
        return ScaffoldCalendarWriter.SetSampleYears(calendar, start, end, incremental, token)
            ? Encoding.UTF8.GetBytes(TOM.TmdlSerializer.SerializeObject(calendar, qualifyObject: false)) : null;
    }

    /// <summary>使用官方 TMDL 上下文读取内嵌元数据, 不释放额外工程或执行资源中的 M/DAX.</summary>
    /// <param name="documents">不带扩展名的逻辑文档路径; 省略时读取内嵌模型全部定义.</param>
    /// <param name="definitionDirectory">增量时从暂存目录读取实际日历及函数, 其余情况读取内嵌资源.</param>
    /// <returns>由调用者释放的独立资源数据库; 资源缺失或引用不完整时抛出加载错误.</returns>
    internal static TOM.Database LoadModel(IEnumerable<string>? documents = null, string? definitionDirectory = null)
    {
        var context = MetadataSerializationContext.Create(MetadataSerializationStyle.Tmdl);
        documents ??= ResourceNames.Keys.Where(path => path.StartsWith(SourceRoot, StringComparison.Ordinal) && path.EndsWith(".tmdl", StringComparison.Ordinal))
            .Select(path => path[SourceRoot.Length..^5]);
        foreach (var document in documents)
        {
            var file = document + ".tmdl";
            using Stream stream = definitionDirectory is null ? new MemoryStream(Read(SourceRoot + file), false)
                : File.OpenRead(Path.Combine(definitionDirectory, file));
            context.ReadFromDocument(document, stream);
        }
        return context.ToDatabase();
    }

    /// <summary>读取内嵌资源原始字节, 缺失视为打包失败.</summary>
    internal static byte[] Read(string relative)
    {
        if (!ResourceNames.TryGetValue(relative.Replace('\\', '/'), out var resourceName)) throw TemplateError();
        using var stream = Assembly.GetManifestResourceStream(resourceName) ?? throw TemplateError();
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return buffer.ToArray();
    }

    /// <summary>解析内嵌 CSV 与逗号姓名表, 原六大区信息逐条等价迁移.</summary>
    private static SampleDataset LoadDataset()
    {
        var provinces = Rows("province.csv").Select(row => new SampleProvince(Int(row[0]), Int(row[1]), row[2], row[3], row[4], Number(row[5]), Number(row[6]))).ToArray();
        var cities = Rows("city.csv").Select(row => new SampleCity(Int(row[0]), Int(row[1]), row[2], Number(row[3]), Number(row[4]))).ToArray();
        var districts = Rows("district.csv").Select(row => new SampleDistrict(Int(row[0]), Int(row[1]), row[2], Number(row[3]), Number(row[4]))).ToArray();
        SampleRegion[] regions = [new(1, "东区", "欧阳经往", 310000, "上海", 31.231518, 121.471518),
            new(2, "西区", "焦阿灰", 510100, "成都", 30.659518, 104.065518),
            new(3, "南区", "左丘垂漫", 440100, "广州", 23.125518, 113.280518),
            new(4, "北区", "左烈佐", 210100, "沈阳", 41.796518, 123.429518),
            new(5, "中区", "焦仔耘", 110000, "北京", 39.901518, 116.401518),
            new(6, "港澳台", "安修谊", 810000, "香港", 22.320518, 114.173518)];
        return new(regions, provinces, cities, districts, Names("first_name.txt"), Names("last_name.txt"));
    }

    /// <summary>资源 CSV 无带引号逗号字段, 沿用上游逐行拆分且跳过表头.</summary>
    private static IEnumerable<string[]> Rows(string name) => Encoding.UTF8.GetString(Read(name)).Split('\n').Skip(1)
        .Select(line => line.Trim()).Where(line => line.Length > 0).Select(line => line.Split(','));

    /// <summary>保留内嵌姓名的顺序及重名权重, 仅过滤空值.</summary>
    private static string[] Names(string name) => [.. Encoding.UTF8.GetString(Read(name)).Trim().Split(',').Select(value => value.Trim()).Where(value => value.Length > 0)];

    /// <summary>按上游宽松整数转换, 解析失败返回零.</summary>
    private static int Int(string value) => int.TryParse(value.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var result) ? result : 0;
    /// <summary>按上游宽松小数转换, 解析失败返回零.</summary>
    private static double Number(string value) => double.TryParse(value.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var result) ? result : 0;
    /// <summary>模板损坏错误不携带内部目录或原始内容.</summary>
    private static AppException TemplateError() => new("SAMPLE_TEMPLATE_INVALID", "内嵌示例模板不完整或日历表达式已改变.", 4);
    /// <summary>匹配固定 Path 参数前缀与旧引号值.</summary>
    [GeneratedRegex("(expression\\s+Path\\s*=\\s*)\"[^\"]*\"", RegexOptions.CultureInvariant)]
    private static partial Regex PathExpression();
    /// <summary>计算捕获段末尾, 便于按位置保留未修改文本.</summary>
    private static int End(this Capture capture) => capture.Index + capture.Length;
}
