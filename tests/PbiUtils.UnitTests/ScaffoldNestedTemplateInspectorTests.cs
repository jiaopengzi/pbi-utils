// FilePath    : pbi-utils\tests\PbiUtils.UnitTests\ScaffoldNestedTemplateInspectorTests.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 验证实际新建工程复用为用户模板后, 检查和日期预览按嵌套 PBIP 入口解析绑定.

using PbiUtils.Infrastructure.Scaffolding.Templates;
using PbiUtils.Application.Calendar;
using PbiUtils.Application.Calendar.TimeIntelligence;
using PbiUtils.Application.Scaffolding;
using PbiUtils.Application.TemplateMeasures;
using PbiUtils.Infrastructure.Scaffolding;
using TOM = Microsoft.AnalysisServices.Tabular;
using Xunit;

namespace PbiUtils.UnitTests;

/// <summary>只使用本轮生成的独立工程和真实模板目录, 不模拟报表或模型路径解析.</summary>
public sealed class ScaffoldNestedTemplateInspectorTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "pbi-nested-template-inspector-" + Guid.NewGuid().ToString("N"));
    private string UserRoot => Path.Combine(root, "user");

    /// <summary>同一嵌套生成模板支持纯内存日期预览及模型字段检查, 相对绑定与源基线正确.</summary>
    [Fact]
    public async Task GeneratedUserTemplateSupportsReadOnlyPreviewAndInspectionFromNestedEntry()
    {
        var (catalog, template) = await CreateGeneratedUserTemplateAsync();
        var inspector = new ScaffoldTemplateInspector(catalog, UserRoot);
        var inspectionRoot = Path.Combine(UserRoot, "scaffold", "inspect");
        var preview = await inspector.PreviewCalendarAsync(template.Info.Id, template.Info.Baseline, Options(), "zh-cn", default);
        using var database = TOM.TmdlSerializer.DeserializeDatabaseFromFolder(Path.Combine(UserRoot, "templates", "pbip", "Generated", "pbip", "Generated.SemanticModel", "definition"));
        Assert.Equal(database.Model.Expressions["PbiUtilsCalendar"].Expression, preview.FunctionExpression);
        Assert.Equal(Assert.IsType<TOM.MPartitionSource>(Assert.Single(database.Model.Tables["Calendar"].Partitions).Source).Expression, preview.InvocationExpression);
        Assert.False(Directory.Exists(inspectionRoot));
        Assert.Equal(template.Info.Baseline, (await catalog.GetAsync(template.Info.Id, default)).Info.Baseline);

        var details = await inspector.InspectAsync(template.Info.Id, template.Info.Baseline, default);
        Assert.Equal("Calendar", details.DefaultDateTable);
        Assert.Equal("Dates", details.DefaultDateColumn);
        var table = Assert.Single(details.Tables);
        Assert.Equal("Calendar", table.Name);
        Assert.Equal(["Dates", "Year"], table.Columns.Select(column => column.Name));
        Assert.Empty(Directory.GetDirectories(inspectionRoot));
        Assert.Equal(template.Info.Baseline, (await catalog.GetAsync(template.Info.Id, default)).Info.Baseline);
    }

    /// <summary>仅过滤自定义模板中已核验的时间智能输出, 保留名称相似的普通度量.</summary>
    [Fact]
    public async Task GeneratedUserTemplateOffersOnlyEligibleBaseMeasures()
    {
        var (catalog, template) = await CreateGeneratedUserTemplateAsync(includePeriods: true);
        var inspector = new ScaffoldTemplateInspector(catalog, UserRoot);
        var details = await inspector.InspectAsync(template.Info.Id, template.Info.Baseline, default);
        Assert.Equal("Measure", details.DefaultMeasureTable);
        Assert.Equal(["Sales", "User.00.AC"], details.Tables.Single(table => table.Name == "Measure").Measures.Order(StringComparer.Ordinal));
    }

    /// <summary>把真实创建结果直接放入独立用户模板目录, 返回同一目录重新发现并冻结的模板.</summary>
    /// <param name="includePeriods">是否同时生成一个期间项和两个普通度量.</param>
    private async Task<(ScaffoldTemplateCatalog Catalog, ResolvedPbipTemplate Template)> CreateGeneratedUserTemplateAsync(bool includePeriods = false)
    {
        var catalog = new ScaffoldTemplateCatalog(UserRoot);
        var source = await catalog.GetAsync("builtin:blank", default);
        var project = Path.Combine(UserRoot, "templates", "pbip", "Generated");
        Directory.CreateDirectory(project);
        TemplateMeasureDefinition[]? measures = includePeriods
            ? [new("Sales", "2", "Uncategorized", true, "", "", IsExpression: true), new("User.00.AC", "3", "Uncategorized", true, "", "", IsExpression: true)] : null;
        var periods = includePeriods ? new ScaffoldPeriodOptions("Calendar", "Dates", "Measure", ["Sales"], ["AC"]) : null;
        var composition = await new ScaffoldModelWriter().ComposeAsync(source,
            new(1, source.Info.Id, source.Info.Baseline, "Generated", "zh-cn", measures, null, Options(), periods, null), project, project, null, default);
        Assert.Equal("pbip/Generated.pbip", composition.EntryFile);
        var info = (await catalog.ListAsync(default)).Single(entry => entry.Source == "user");
        Assert.NotEmpty(info.Baseline);
        return (catalog, await catalog.GetAsync(info.Id, default));
    }

    /// <summary>固定两个日期字段和无编号名称, 让断言来自独立且明确的生成选项.</summary>
    private static ScaffoldCalendarOptions Options() => new("simple", 2024, 2024, Fields: ["Dates", "Year"], NumberedColumns: false);

    /// <summary>仅移除本测试随机创建的临时工程.</summary>
    public void Dispose() { if (Directory.Exists(root)) Directory.Delete(root, true); }
}
