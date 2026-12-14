// FilePath    : pbi-utils\tests\PbiUtils.UnitTests\ScaffoldPeriodTests.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 验证51项声明式时间智能及安全引用、依赖和期间边界定义.

using PbiUtils.Application.Calendar.TimeIntelligence;
using PbiUtils.Application.Scaffolding;
using PbiUtils.Core;
using Microsoft.AnalysisServices.Tabular.Serialization;
using System.Text;
using System.Text.Json;
using TOM = Microsoft.AnalysisServices.Tabular;
using Xunit;

namespace PbiUtils.UnitTests;

/// <summary>验证生成定义; 没有真实DAX引擎计算结论.</summary>
public sealed class ScaffoldPeriodTests
{
    /// <summary>51个原始状态全部可选并按六组分布, 带单位和百分比的名称按文本排序后仍按期间编号排列.</summary>
    [Fact]
    public void ContainsAll51OriginalDefinitions()
    {
        Assert.Equal(51, ScaffoldTimeIntelligence.Templates.Count);
        Assert.Equal([7, 10, 10, 10, 10, 4], ScaffoldTimeIntelligence.Templates.GroupBy(t => t.Group).Select(g => g.Count()));
        Assert.Equal(51, ScaffoldTimeIntelligence.Templates.Select(t => t.Id).Distinct().Count());
        var options = Options([.. ScaffoldTimeIntelligence.Templates.Select(t => t.Id)]) with { BaseMeasures = ["销售.单位"] };
        var generated = ScaffoldTimeIntelligence.Generate("销售.单位", options);
        Assert.Equal(51, generated.Count);
        Assert.Equal(generated.Select(item => item.Name), generated.Select(item => item.Name).Order(StringComparer.Ordinal));
        Assert.All(generated, item => { Assert.DoesNotContain("SELECTEDMEASURE", item.Expression); Assert.DoesNotContain("Calendar", item.Expression); });
    }

    /// <summary>TOM 回读单表的完整计算项、分类与日期角色, 核验百分比格式和日期标签各自属于正确的项.</summary>
    [Fact]
    public void CalculationGroupRoundTripsItsPeriodsAndDateBinding()
    {
        var context = MetadataSerializationContext.Create(MetadataSerializationStyle.Tmdl);
        using var reader = new StringReader(DwmqhyCalculationGroup.CreateTmdl("日期'表", "日]期",
            new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Result", "SelectedEndDate", "PeriodValue" }, 72));
        context.ReadFromDocument("tables/DWMQHY", reader, Encoding.UTF8);
        using var database = new TOM.Database { CompatibilityLevel = 1606, Model = new TOM.Model() };
        context.UpdateModel(database.Model);
        var group = Assert.Single(database.Model.Tables);
        Assert.Equal("DWMQHY", group.Name);
        Assert.Equal(72, group.CalculationGroup.Precedence);
        Assert.IsType<TOM.CalculationGroupSource>(Assert.Single(group.Partitions).Source);
        Assert.Same(group.Columns["Ordinal"], group.Columns["DWMQHY"].SortByColumn);
        Assert.True(group.Columns["Ordinal"].IsHidden);
        foreach (var name in new[] { "比较类型", "期间", "粒度" })
        {
            var column = Assert.IsType<TOM.CalculatedColumn>(group.Columns[name]);
            Assert.Equal(name + "排序", column.SortByColumn.Name);
            Assert.True(column.SortByColumn.IsHidden);
        }
        Assert.IsType<TOM.CalculatedColumn>(group.Columns["说明"]);
        var items = group.CalculationGroup.CalculationItems.OrderBy(item => item.Ordinal).ToArray();
        Assert.Equal(Enumerable.Range(0, 51), items.Select(item => item.Ordinal));
        Assert.Equal(ScaffoldTimeIntelligence.Templates.Select(template => template.Id.Replace(".%", "%", StringComparison.Ordinal)), items.Select(item => item.Name));
        Assert.All(items, item =>
        {
            Assert.Contains("'日期''表'[日]]期]", item.Expression);
            Assert.Contains("VAR SelectedEndDate1", item.Expression);
            Assert.Contains("VAR PeriodValue1", item.Expression);
            Assert.Contains("VAR Result1", item.Expression);
            Assert.Contains("""FIND ( ".D" & ".", MeasureName & ".", 1, 0 )""", item.Expression);
            Assert.Contains("""FIND ( ".开始日期" & ".", MeasureName & ".", 1, 0 )""", item.Expression);
            Assert.Contains("""FIND ( ".结束日期" & ".", MeasureName & ".", 1, 0 )""", item.Expression);
        });
        Assert.Equal(15, items.Count(item => item.FormatStringDefinition is not null));
        Assert.Contains("0.0%", items[3].FormatStringDefinition.Expression);
        Assert.Contains("""FIND ( ".D" & ".", SELECTEDMEASURENAME () & ".", 1, 0 )""", items[3].FormatStringDefinition.Expression);
        Assert.Contains("SELECTEDMEASUREFORMATSTRING", items[3].FormatStringDefinition.Expression);
        Assert.DoesNotContain("FORMAT (", items[3].Expression);
        Assert.Contains("开始日期:YYYY-MM-DD", items[10].Expression);
        Assert.Contains("结束日期:YYYY-MM-DD", items[10].Expression);
    }

    /// <summary>短期间标记同时约束计算值与比率格式, 模型同名表触发变量避让时仍绑定正确.</summary>
    [Fact]
    public void MatchPeriodSegmentsInCalculationAndFormat()
    {
        var markers = DwmqhyCalculationGroup.DefaultMarkers;
        Assert.Equal(".D", markers.Period);
        var explicitMarker = DwmqhyCalculationGroup.CreateTmdl(markers: markers with { Period = ".D." });
        Assert.Contains("""FIND ( ".D.", MeasureName, 1, 0 )""", explicitMarker);
        var preview = DwmqhyCalculationGroup.CreateTmdl(markers: markers);
        Assert.Contains("""FIND ( ".D" & ".", MeasureName & ".", 1, 0 )""", preview);
        Assert.Contains("""FIND ( ".D" & ".", SELECTEDMEASURENAME () & ".", 1, 0 )""", preview);
        var bound = DwmqhyCalculationGroup.CreateTmdl(tableNames: new HashSet<string> { "MeasureName" }, markers: markers);
        Assert.DoesNotContain("""FIND ( ".D" & ".", MeasureName & ".", 1, 0 )""", bound);
    }

    /// <summary>预览与实际编译共享字面匹配, 特殊字符和业务名中的占位符保持原文.</summary>
    [Fact]
    public void DwmqhyCatalogAndModelPreserveLiteralSearchPatterns()
    {
        var markers = new DwmqhyMarkers(""" ~*?"{{DATE}} """, "{{END_DATE_MARKER}}", "_结束日期");
        var catalog = ScaffoldTemplateQueries.PreviewCatalog(null, markers);
        var preview = catalog.Single(query => query.Id == "DWMQHY").Expression;
        Assert.Equal(DwmqhyCalculationGroup.CreateTmdl(markers: markers), preview);
        Assert.Contains("""FIND ( " ~*?""{{DATE}} ", MeasureName, 1, 0 )""", preview);
        Assert.Contains("""FIND ( " ~*?""{{DATE}} ", SELECTEDMEASURENAME (), 1, 0 )""", preview);
        Assert.Contains("""FIND ( "{{END_DATE_MARKER}}", MeasureName, 1, 0 )""", preview);
        Assert.Contains("""FIND ( "_结束日期", MeasureName, 1, 0 )""", preview);
        Assert.Equal(ScaffoldTemplateQueries.All.Single(query => query.Id == "Unit"), catalog.Single(query => query.Id == "Unit"));
    }

    /// <summary>三个角色的任意一对都不能因相同或包含而遮蔽. 校验预览与最终生成入口.</summary>
    [Theory]
    [InlineData(".D.", ".日期", ".日期结束")]
    [InlineData(".D.", ".D.", ".end")]
    [InlineData("StopNow", ".start", "Stop")]
    [InlineData("?", "Start?", "*")]
    public void RejectsOverlappingMarkers(string period, string start, string end)
    {
        var markers = new DwmqhyMarkers(period, start, end);
        Assert.Equal("INVALID_SCAFFOLD_REQUEST", Assert.Throws<AppException>(() => ScaffoldTemplateQueries.PreviewCatalog(null, markers)).Code);
        Assert.Equal("INVALID_SCAFFOLD_REQUEST", Assert.Throws<AppException>(() => DwmqhyCalculationGroup.CreateTmdl(markers: markers)).Code);
    }

    /// <summary>重复选择差值率仅生成一项, 基础度量名安全转义且结果保持数值.</summary>
    [Fact]
    public void GeneratesSelectedPercentOnceAndKeepsItNumeric()
    {
        var generated = ScaffoldTimeIntelligence.Generate("销售]额", Options(["ΔPMTD.%", "ΔPMTD.%"]));
        var percent = Assert.Single(generated);
        Assert.Equal("ΔPMTD.%", percent.TemplateId);
        Assert.Contains("[销售]]额]", percent.Expression);
        DaxAssert.Contains("DIVIDE ( MonthToDateValue - PreviousMonthToDateValue, PreviousMonthToDateValue, BLANK () )", percent.Expression);
        Assert.Equal("#,0.00%", percent.FormatString);
        Assert.DoesNotContain("FORMAT", percent.Expression);
        Assert.DoesNotContain("* 100", percent.Expression);
    }

    /// <summary>按基础度量、编号和模板生成名称, 标记互斥且文件夹只使用基础名称.</summary>
    [Theory]
    [InlineData("Sales", "Sales", "Sales.00.AC", "Sales.03.DOD.%")]
    [InlineData("Sales.Amount", "Sales.Amount", "Sales.Amount.00.AC", "Sales.Amount.03.DOD.%")]
    [InlineData("销售金额.单位", "销售金额", "销售金额.00.AC.单位", "销售金额.03.DOD.%")]
    [InlineData("Margin.%", "Margin", "Margin.00.AC.%", "Margin.03.DOD.%")]
    [InlineData("Margin.Amount.%", "Margin.Amount", "Margin.Amount.00.AC.%", "Margin.Amount.03.DOD.%")]
    [InlineData("Margin.%.单位.%", "Margin", "Margin.00.AC.%", "Margin.03.DOD.%")]
    [InlineData("Margin.%.单位.FY", "Margin.FY", "Margin.FY.00.AC.%", "Margin.FY.03.DOD.%")]
    [InlineData("Sales.单位成本", "Sales.单位成本", "Sales.单位成本.00.AC", "Sales.单位成本.03.DOD.%")]
    [InlineData("Sales.单位.FY.单位", "Sales.FY", "Sales.FY.00.AC.单位", "Sales.FY.03.DOD.%")]
    public void KeepsOneMarkerAndTheOriginalDaxBinding(string basis, string folder, string ordinary, string percent)
    {
        var options = Options(["AC", "DOD.%"]) with { BaseMeasures = [basis] };
        var result = ScaffoldTimeIntelligence.Generate(basis, options);
        Assert.Equal([ordinary, percent], result.Select(item => item.Name));
        Assert.All(result, item =>
        {
            Assert.Equal($"时间智能\\{folder}", item.Folder);
            Assert.Contains($"[{basis}]", item.Expression);
        });
        Assert.Equal(ordinary.EndsWith('%') ? "#,0.00%" : "#,0.00", result[0].FormatString);
        Assert.Equal("#,0.00%", result[1].FormatString);
    }

    /// <summary>严格业务入口不再接受期间单位设置, 仍接受完整期间选择.</summary>
    [Theory]
    [InlineData("\"enableUnitMarker\":true")]
    [InlineData("\"unitMarker\":\".Amount\"")]
    public void PeriodRequestsRejectRetiredMarkerOptions(string obsoleteOption)
    {
        const string selection = """{"dateTable":"Dates","dateColumn":"Date","measureTable":"Measures","baseMeasures":["Sales"],"templates":["AC"]}""";
        var json = ScaffoldInputJson.Create();
        Assert.NotNull(JsonSerializer.Deserialize<ScaffoldPeriodOptions>(selection, json));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<ScaffoldPeriodOptions>(selection[..^1] + "," + obsoleteOption + "}", json));
    }

    /// <summary>带引号的表名与方括号列名不改变DAX语法边界.</summary>
    [Fact]
    public void EscapesAllObjectNames()
    {
        var result = ScaffoldTimeIntelligence.Generate("销售]额", new("日期'表", "日]期", "指标'表", ["销售]额"], ["AC"]));
        Assert.Contains("'日期''表'[日]]期]", result[0].Expression);
        Assert.Contains("[销售]]额]", result[0].Expression);
    }

    /// <summary>跨年周只依赖所选日期列, 不偷用模板固定周/年列.</summary>
    [Fact]
    public void WeekFormulaUsesGregorianMondayRuleWithoutExtraColumns()
    {
        var previous = ScaffoldTimeIntelligence.Generate("销售", Options(["PYWTD"])).Single();
        Assert.Contains("WEEKNUM (", previous.Expression);
        DaxAssert.Contains(", 2 )", previous.Expression);
        Assert.DoesNotContain("C10_WeekNumber", previous.Expression);
        Assert.DoesNotContain("C34_Year", previous.Expression);
        Assert.Contains("YEAR (", previous.Expression);
    }

    /// <summary>闰日/月末、季度与半年边界保留参考中的截断及整期对齐定义.</summary>
    [Theory]
    [InlineData("WTD", "WEEKDAY ( SelectedEndDate, 3 )")]
    [InlineData("PWTD", "IF ( NOT ISBLANK ( ComparisonEndDate ), CALCULATE ( [销售], ComparisonDates ) )")]
    [InlineData("ΔPWTD", "IF ( NOT ISBLANK ( ComparisonEndDate ), CALCULATE ( [销售], ComparisonDates ) )")]
    [InlineData("ΔPWTD.%", "IF ( NOT ISBLANK ( ComparisonEndDate ), CALCULATE ( [销售], ComparisonDates ) )")]
    [InlineData("PMTD", "ENDOFMONTH")]
    [InlineData("PQTD", "ENDOFQUARTER")]
    [InlineData("PHTD", "MOD ( MONTH ( SelectedEndDate ), 6 ) = 0")]
    [InlineData("PYTD", "DATEADD ( SelectedEndDate, -1, YEAR )")]
    public void PeriodBoundaryDefinitionsRetained(string id, string boundary)
    {
        var measure = ScaffoldTimeIntelligence.Generate("销售", Options([id])).Single();
        DaxAssert.Contains(boundary, measure.Expression);
        Assert.Contains("'日期'[日期]", measure.Expression);
    }

    /// <summary>无效选择、空身份和越界精度必须在生成前失败.</summary>
    [Fact]
    public void RejectsInvalidOptions()
    {
        Assert.Throws<AppException>(() => ScaffoldTimeIntelligence.Generate("销售", Options(["unknown"])));
        Assert.Throws<AppException>(() => ScaffoldTimeIntelligence.Generate("", Options(["AC"])));
        Assert.Throws<AppException>(() => ScaffoldTimeIntelligence.Generate("销售", Options(["AC"]) with { NumberDigits = 9 }));
        Assert.Throws<AppException>(() => ScaffoldTimeIntelligence.Generate("销售", Options(["AC"]) with { PercentDigits = -1 }));
        Assert.Throws<AppException>(() => ScaffoldTimeIntelligence.Generate("销售", Options(["AC"]) with { BaseMeasures = ["别的度量值"] }));
    }

    /// <summary>单项选择与全量选择产生相同定义, 百分比均保留安全零分母处理.</summary>
    [Fact]
    public void EverySelectionGeneratesOneIndependentFormattedMeasure()
    {
        var all = ScaffoldTimeIntelligence.Generate("销售", Options([.. ScaffoldTimeIntelligence.Templates.Select(t => t.Id)])).ToDictionary(m => m.TemplateId);
        foreach (var template in ScaffoldTimeIntelligence.Templates)
        {
            var generated = ScaffoldTimeIntelligence.Generate("销售", Options([template.Id]));
            var measure = Assert.Single(generated);
            Assert.Equal(all[template.Id], measure);
            Assert.Equal(measure.Expression, PbiUtils.Application.Code.Dax.DaxFormatter.FormatMeasure(measure.Expression));
            Assert.Contains("[销售]", measure.Expression);
            Assert.Contains("'日期'[日期]", measure.Expression);
            var remaining = measure.Expression.Replace("'日期'[日期]", "", StringComparison.Ordinal)
                .Replace("[销售]", "", StringComparison.Ordinal);
            Assert.DoesNotContain("[", remaining);
            Assert.Equal(template.Id is "PYWTD" or "ΔPYWTD" or "ΔPYWTD.%", remaining.Contains("'日期'", StringComparison.Ordinal));
            if (template.Id.EndsWith('%'))
            {
                Assert.Contains("DIVIDE (", generated[^1].Expression);
                DaxAssert.Contains(", BLANK () )", generated[^1].Expression);
            }
        }
    }

    /// <summary>未选择期间时返回空集合.</summary>
    [Fact]
    public void EmptySelectionProducesNoMeasures()
    {
        Assert.Empty(ScaffoldTimeIntelligence.Generate("销售", Options([])));
    }

    /// <summary>名称中的占位文本是用户数据, 不允许再次插值成表引用.</summary>
    [Fact]
    public void PlaceholderLikeNamesRemainLiteral()
    {
        var item = ScaffoldTimeIntelligence.Generate("{{DATE}}]额", new("{{MEASURE}}'表", "{{TABLE}}]列", "指标", ["{{DATE}}]额"], ["AC"])).Single();
        Assert.Contains("'{{MEASURE}}''表'[{{TABLE}}]]列]", item.Expression);
        Assert.Contains("[{{DATE}}]]额]", item.Expression);
    }

    private static ScaffoldPeriodOptions Options(string[] templates) => new("日期", "日期", "指标", ["销售", "销售]额"], templates);
}
