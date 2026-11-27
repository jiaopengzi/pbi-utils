// FilePath    : pbi-utils\src\PbiUtils.Infrastructure\Calendar\TimeIntelligence\PeriodVerificationProject.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 在私有暂存目录中生成固定日期、事实、正式期间度量和独立预设的可移动验证工程.

using System.Text.Json;
using PbiUtils.Application.Calendar;
using PbiUtils.Application.Calendar.TimeIntelligence;
using PbiUtils.Application.Code.Dax;
using TOM = Microsoft.AnalysisServices.Tabular;

namespace PbiUtils.Infrastructure.Calendar.TimeIntelligence;

/// <summary>同一组固定定义用于版本控制中的 PBIP 及三端按需生成的副本.</summary>
public static class PeriodVerificationProject
{
    internal const string Project = "TimeIntelligence";
    internal const string Dates = "日期";
    internal const string Facts = "事实";
    internal const string Group = "核验";
    internal const string ComparisonColumn = "核验列";
    private const string BaseMeasure = "销售额";
    private const string CalendarExpression = "CALENDAR ( DATE ( 2025, 1, 1 ), DATE ( 2026, 12, 31 ) )";

    /// <summary>在调用方独占的空目录中写入定义, 不访问任何用户模型或外部数据源.</summary>
    /// <param name="stagingDirectory">调用方已创建的私有空目录, 由调用方负责发布及失败清理.</param>
    /// <param name="cancellationToken">各生成阶段之间检查取消, TOM 同步序列化结束后再次检查.</param>
    /// <exception cref="IOException">目录非空或写入文件失败.</exception>
    /// <exception cref="InvalidDataException">冻结预设与当前期间目录不一致.</exception>
    public static void Write(string stagingDirectory, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (Directory.EnumerateFileSystemEntries(stagingDirectory).Any())
            throw new IOException("验证工程暂存目录必须为空");
        string[] ids = [.. ScaffoldTimeIntelligence.Templates.Select(template => template.Id)];
        var measures = ScaffoldTimeIntelligence.Generate(BaseMeasure, new(Dates, Dates, Facts, [BaseMeasure], ids), [Dates, Facts, Group]);
        var presets = ReadPresets(ids);
        using var database = new TOM.Database
        {
            Name = Project,
            CompatibilityLevel = 1606,
            CompatibilityMode = Microsoft.AnalysisServices.CompatibilityMode.PowerBI,
            Model = new TOM.Model { Name = "Model", Culture = "zh-CN", DiscourageImplicitMeasures = true }
        };
        var model = database.Model;
        model.Annotations.Add(new TOM.Annotation { Name = "__PBI_TimeIntelligenceEnabled", Value = "0" });
        var dates = CalculatedTable(Dates, $"SELECTCOLUMNS ( {CalendarExpression}, \"日期\", [Date] )");
        dates.DataCategory = "Time";
        var dateKey = DateColumn();
        dateKey.IsKey = true;
        dates.Columns.Add(dateKey);
        model.Tables.Add(dates);

        var facts = CalculatedTable(Facts, $"""
            SELECTCOLUMNS (
                {CalendarExpression},
                "日期", [Date],
                "金额", INT ( [Date] - DATE ( 2025, 1, 1 ) ) + 1
            )
            """);
        facts.Columns.Add(DateColumn());
        facts.Columns.Add(new TOM.CalculatedTableColumn { Name = "金额", DataType = TOM.DataType.Int64, SourceColumn = "[金额]" });
        facts.Measures.Add(new TOM.Measure { Name = BaseMeasure, Expression = DaxFormatter.FormatMeasure("SUM ( '事实'[金额] )", cancellationToken: cancellationToken), FormatString = "#,0" });
        foreach (var measure in measures)
        {
            cancellationToken.ThrowIfCancellationRequested();
            facts.Measures.Add(new TOM.Measure
            {
                Name = measure.Name,
                Expression = measure.Expression,
                FormatString = measure.FormatString,
                DisplayFolder = measure.Folder,
                Description = presets[measure.TemplateId].GetProperty("basis").GetString()
            });
        }
        model.Tables.Add(facts);
        model.Relationships.Add(new TOM.SingleColumnRelationship
        {
            Name = "225076de-3dea-4bb1-9f4b-2ed05aa714ad",
            FromColumn = facts.Columns[Dates],
            ToColumn = dateKey,
            FromCardinality = TOM.RelationshipEndCardinality.Many,
            ToCardinality = TOM.RelationshipEndCardinality.One,
            CrossFilteringBehavior = TOM.CrossFilteringBehavior.OneDirection,
            IsActive = true
        });
        model.Tables.Add(ComparisonGroup(measures, presets));
        var definition = Path.Combine(stagingDirectory, Project + ".SemanticModel", "definition");
        Directory.CreateDirectory(definition);
        TOM.TmdlSerializer.SerializeDatabaseToFolder(database, definition);
        cancellationToken.ThrowIfCancellationRequested();
        PeriodVerificationReport.Write(stagingDirectory, measures, presets);
        cancellationToken.ThrowIfCancellationRequested();
    }

    /// <summary>根据固定 DAX 建立无需凭据或机器路径的计算表, 返回未挂载的表.</summary>
    private static TOM.Table CalculatedTable(string name, string expression)
    {
        var table = new TOM.Table { Name = name };
        table.Partitions.Add(new TOM.Partition
        {
            Name = name,
            Mode = TOM.ModeType.Import,
            Source = new TOM.CalculatedPartitionSource { Expression = DaxFormatter.Format(expression) }
        });
        return table;
    }

    /// <summary>建立匹配计算表输出的日期列, 两端同为午夜日期值.</summary>
    private static TOM.CalculatedTableColumn DateColumn() => new()
    {
        Name = Dates,
        SourceColumn = "[日期]",
        DataType = TOM.DataType.DateTime,
        FormatString = "yyyy-MM-dd",
        SummarizeBy = TOM.AggregateFunction.None
    };

    /// <summary>读取独立冻结的数值和依据, 重复、缺失或多余的标识均拒绝生成.</summary>
    private static Dictionary<string, JsonElement> ReadPresets(string[] ids)
    {
        using var stream = typeof(PeriodVerificationProject).Assembly.GetManifestResourceStream("PbiUtils.PeriodVerification.Expected.json")
            ?? throw new InvalidDataException("缺少时间智能固定预设");
        using var document = JsonDocument.Parse(stream);
        var entries = document.RootElement.EnumerateArray().ToDictionary(
            row => row.GetProperty("id").GetString()!, row => row.Clone(), StringComparer.Ordinal);
        if (!entries.Keys.ToHashSet(StringComparer.Ordinal).SetEquals(ids))
            throw new InvalidDataException("固定预设与当前时间智能标识不一致");
        return entries;
    }

    /// <summary>按当前度量对象选择独立预设, 用原始数值判定, 严格区分零和空白.</summary>
    private static TOM.Table ComparisonGroup(IReadOnlyList<GeneratedMeasure> measures, Dictionary<string, JsonElement> presets)
    {
        var table = new TOM.Table { Name = Group, CalculationGroup = new TOM.CalculationGroup { Precedence = 10 } };
        var ordinal = new TOM.DataColumn { Name = "Ordinal", DataType = TOM.DataType.Int64, SourceColumn = "Ordinal", IsHidden = true };
        table.Columns.Add(ordinal);
        table.Columns.Add(new TOM.DataColumn { Name = ComparisonColumn, DataType = TOM.DataType.String, SourceColumn = "Name", SortByColumn = ordinal });
        table.Partitions.Add(new TOM.Partition { Name = Group, Mode = TOM.ModeType.Import, Source = new TOM.CalculationGroupSource() });

        var branches = measures.Select(measure =>
        {
            var value = presets[measure.TemplateId].GetProperty("expected");
            var literal = value.ValueKind switch
            {
                JsonValueKind.Null => "BLANK ()",
                JsonValueKind.Number => value.GetRawText(),
                _ => throw new InvalidDataException("期间预设值必须为数值或空白")
            };
            return $"ISSELECTEDMEASURE ( {CalendarTemplates.ColumnReference(measure.Name)} ), {literal}";
        });
        var expected = $"SWITCH ( TRUE (), {string.Join(", ", branches)}, BLANK () )";
        var items = table.CalculationGroup.CalculationItems;
        items.Add(new TOM.CalculationItem { Name = "实际值", Expression = "SELECTEDMEASURE ()", Ordinal = 0 });
        items.Add(new TOM.CalculationItem { Name = "预设值", Expression = DaxFormatter.Format(expected), Ordinal = 1 });
        items.Add(new TOM.CalculationItem
        {
            Name = "判定",
            Ordinal = 2,
            Expression = DaxFormatter.Format($"""
                VAR ActualValue = SELECTEDMEASURE ()
                VAR PresetValue = {expected}
                VAR IsMatch =
                    IF (
                        ISBLANK ( ActualValue ) || ISBLANK ( PresetValue ),
                        ISBLANK ( ActualValue ) && ISBLANK ( PresetValue ),
                        ABS ( ActualValue - PresetValue ) <= 0.000000001
                    )
                VAR Result = IF ( IsMatch, "通过", "失败" )
                RETURN Result
                """)
        });
        return table;
    }
}
