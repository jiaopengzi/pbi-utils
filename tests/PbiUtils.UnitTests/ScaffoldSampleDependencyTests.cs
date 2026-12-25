// FilePath    : pbi-utils\tests\PbiUtils.UnitTests\ScaffoldSampleDependencyTests.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 检查新建样例的日期绑定、辅助组去重、内嵌函数闭包及已有模板保护.

using PbiUtils.Application.Calendar.TimeIntelligence;
using PbiUtils.Application.Code.Dax;
using PbiUtils.Application.Scaffolding;
using PbiUtils.Application.Udf;
using PbiUtils.Core;
using PbiUtils.Infrastructure.Calendar;
using PbiUtils.Infrastructure.Models.Configuration;
using PbiUtils.Infrastructure.SampleData;
using PbiUtils.Infrastructure.SampleData.Model;
using PbiUtils.Infrastructure.Scaffolding;
using PbiUtils.Infrastructure.Scaffolding.Templates;
using TOM = Microsoft.AnalysisServices.Tabular;
using Xunit;

namespace PbiUtils.UnitTests;

/// <summary>从新建工程回读实际绑定, 另用独立模型固定函数依赖场景.</summary>
public sealed class ScaffoldSampleDependencyTests
{
    /// <summary>默认日历包含跨年送货. 用户明确指定时仅使用选定的日期键和优先级.</summary>
    /// <param name="custom">是否同时选择改名的编号日历和两个计算组.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NewSampleBindsGroupsAndFunctionsToTheOutputModel(bool custom)
    {
        var root = Directory.CreateTempSubdirectory("pbi-sample-deps-");
        try
        {
            using var original = BlankTemplateFixture.CalendarModel();
            var template = custom ? await BlankTemplateFixture.WithModelAsync(root.FullName, original)
                : await new ScaffoldTemplateCatalog(root.FullName).GetAsync("builtin:blank", default);
            var stage = root.CreateSubdirectory("stage").FullName;
            var request = new ScaffoldRequest(1, template.Info.Id, template.Info.Baseline, "project", "zh-cn", null,
                new("zh-cn", 2, 10, 7, "2024-01-01", "2024-12-31", 42),
                custom ? new("full", 2024, 2025, "订单日期", NumberedColumns: true) : null, null, null,
                TemplateQueries: custom ? ["Unit", "DWMQHY"] : [],
                CalculationGroupPrecedences: custom ? new() { ["Unit"] = 12, ["DWMQHY"] = 23 } : null);
            var result = await new ScaffoldModelWriter().ComposeAsync(template, request, stage, Path.Combine(root.FullName, "output"), null, default);
            using var saved = TOM.TmdlSerializer.DeserializeDatabaseFromFolder(Path.Combine(stage, "pbip", "project.SemanticModel", "definition"));
            var model = saved.Model;
            var calendar = model.Tables[custom ? "订单日期" : "Calendar"];
            if (custom) Assert.Equal("Dates", Assert.Single(model.Tables["Calendar"].Columns.OfType<TOM.DataColumn>()).Name);
            Assert.Equal(2025, ScaffoldCalendarWriter.ReadOptions(calendar).EndYear);
            var key = Assert.Single(calendar.Columns, column => column.IsKey);
            Assert.Equal(custom ? "C01_Dates" : "Dates", key.Name);
            Assert.Contains(model.Relationships.OfType<TOM.SingleColumnRelationship>(), link => link.ToColumn == key);
            using var demo = SampleResources.LoadModel();
            foreach (var name in new[] { "Unit", "DWMQHY" })
            {
                if (!custom && demo.Model.Tables.Find(name)?.CalculationGroup is null) continue;
                var group = model.Tables[name].CalculationGroup;
                Assert.Equal(custom ? request.CalculationGroupPrecedences![name] : ScaffoldTemplateQueries.All.Single(query => query.Id == name).Precedence, group.Precedence);
                if (name != DwmqhyCalculationGroup.Id) continue;
                foreach (var tooltip in DwmqhyCalculationGroup.Tooltips.Keys)
                    Assert.Single(model.Tables.SelectMany(table => table.Measures), measure => measure.Name == tooltip);
                Assert.All(group.CalculationItems, item =>
                {
                    Assert.True(DaxFormatter.TryReadMeasureReferences(item.Expression, out var references));
                    Assert.Contains(references, reference => reference.Table == calendar.Name
                        && key.Name.Equals(reference.Name, StringComparison.OrdinalIgnoreCase));
                });
            }
            Assert.Equal(saved.CompatibilityLevel, result.CompatibilityLevel);
            Assert.Equal(model.Functions.Select(item => item.Name).Order(), result.UdfFunctions!.Select(item => item.Name).Order());
            foreach (var function in model.Functions)
            {
                Assert.True(saved.CompatibilityLevel >= 1702);
                Assert.Equal(demo.Model.Functions[function.Name].Expression, function.Expression);
                Assert.True(ModelConfigurationOwnership.IsOwned(function, function.Annotations));
            }
            foreach (var body in model.Tables["Measure"].Measures.Select(item => item.Expression).Concat(model.Functions.Select(item => item.Expression)))
            {
                Assert.True(DaxFormatter.TryReadFunctionCalls(body, out var calls));
                Assert.All(calls.Where(demo.Model.Functions.ContainsName), name => Assert.True(model.Functions.ContainsName(name)));
            }
        }
        finally { root.Delete(true); }
    }

    /// <summary>只复制被调用的函数及传递依赖. 已有模型没有依赖时不提级, 同名异义时新建失败并保留定义.</summary>
    [Fact]
    public void EmbeddedFunctionsRespectCallGraphAndExistingDefinitions()
    {
        using var source = Fixture(1702);
        source.Model.Functions.Add(new TOM.Function { Name = "Test.Color", Expression = "() => Test.Trim ()" });
        source.Model.Functions.Add(new TOM.Function { Name = "Test.Trim", Expression = "() => 1" });
        source.Model.Functions.Add(new TOM.Function { Name = "Test.Unused", Expression = "() => 0" });
        using var target = Fixture(1606);
        var definitions = source.Model.Tables["Measure"].Measures.ToArray();
        target.Model.Tables["Measure"].Measures.Clear();
        Assert.Empty(ScaffoldSampleDependencies.AvailableMeasures(target.Model, source.Model, definitions, [], default));
        var pending = new UdfResolution([.. source.Model.Functions.Select(function => new ResolvedUdfFunction(
            new(function.Name, function.Expression, "", new Dictionary<string, string>()), "local", "fixture", "1.0.0", new string('a', 64), false))], []);
        Assert.Same(Assert.Single(definitions),
            Assert.Single(ScaffoldSampleDependencies.AvailableMeasures(target.Model, source.Model, definitions, [], default, pending)));
        Assert.Equal(1606, target.CompatibilityLevel);
        Assert.Empty(target.Model.Functions);
        target.Model.Tables["Measure"].Measures.Add(definitions[0].Clone());
        var added = ScaffoldSampleDependencies.AddFunctions(target.Model, source.Model, default);
        Assert.Equal(["Test.Color", "Test.Trim"], added);
        Assert.Equal(1702, target.CompatibilityLevel);
        Assert.Empty(ScaffoldSampleDependencies.AddFunctions(target.Model, source.Model, default));
        target.Model.Functions["Test.Trim"].Expression = "() => 42";
        var error = Assert.Throws<AppException>(() => ScaffoldSampleDependencies.AddFunctions(target.Model, source.Model, default));
        Assert.Equal("SCAFFOLD_OBJECT_CONFLICT", error.Code);
        Assert.Equal("() => 42", target.Model.Functions["Test.Trim"].Expression);
    }

    /// <summary>返回指定兼容级别的最小度量模型. 注释和字符串中的调用均不构成依赖.</summary>
    private static TOM.Database Fixture(int level)
    {
        var database = new TOM.Database { CompatibilityLevel = level, Model = new TOM.Model() };
        var table = new TOM.Table { Name = "Measure" };
        database.Model.Tables.Add(table);
        table.Measures.Add(new TOM.Measure { Name = "Value", Expression = "Test.Color () & \"Test.Unused()\" /* Test.Unused () */" });
        return database;
    }
}
