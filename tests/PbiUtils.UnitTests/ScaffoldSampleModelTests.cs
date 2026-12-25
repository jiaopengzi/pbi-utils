// FilePath    : pbi-utils\tests\PbiUtils.UnitTests\ScaffoldSampleModelTests.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 验证新建模拟数据的关系、基础度量和模板同名表覆盖边界.

using PbiUtils.Infrastructure.Scaffolding.Templates;
using PbiUtils.Infrastructure.SampleData.Model;
using PbiUtils.Infrastructure.Calendar;
using System.Text;
using System.Text.Json;
using PbiUtils.Application.Calendar.TimeIntelligence;
using PbiUtils.Application.SampleData;
using PbiUtils.Application.Scaffolding;
using PbiUtils.Infrastructure.SampleData;
using PbiUtils.Infrastructure.Scaffolding;
using PbiUtils.Core;
using TOM = Microsoft.AnalysisServices.Tabular;
using Xunit;

namespace PbiUtils.UnitTests;

/// <summary>回读真实隔离产物, 不将元数据测试当作 Power BI 引擎执行.</summary>
public sealed class ScaffoldSampleModelTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "pbi-scaffold-sample-" + Guid.NewGuid().ToString("N"));

    /// <summary>当前空白模板显式配置日期后安装样例业务关系和基础度量, 日期关系绑定最终输出字段.</summary>
    [Theory]
    [InlineData("blank")]
    public async Task EnabledSampleInstallsRelationshipsAndBaseMeasures(string kind)
    {
        var template = await new ScaffoldTemplateCatalog(root).GetAsync("builtin:" + kind, default);
        var request = SampleRequest(template) with { Calendar = new("full", 2024, 2024, NumberedColumns: true) };
        var stage = await Compose(template, request);
        using var sample = SampleResources.LoadModel();
        using var database = ReadDatabase(stage);
        var model = database.Model;
        SampleModelAssert.CsvPartitions(model, SampleTables.AllFiles);
        foreach (var file in SampleTables.AllFiles.Where(file => file != SampleTables.FileSaleTarget))
        {
            var table = model.Tables[Path.GetFileNameWithoutExtension(file)];
            foreach (var name in SampleTables.Header(file)) Assert.True(table.Columns.ContainsName(name));
        }
        var targetTable = model.Tables["T06_销售目标表"];
        var targetDate = targetTable.Columns["F_03_目标日期"];
        var dailyTarget = targetTable.Columns["F_04_每日目标"];
        Assert.Equal(TOM.DataType.DateTime, targetDate.DataType);
        Assert.Equal(TOM.DataType.Double, dailyTarget.DataType);
        var targetPartition = Assert.IsType<TOM.MPartitionSource>(Assert.Single(targetTable.Partitions).Source);
        Assert.Contains("PbiUtilsProjectRoot", targetPartition.Expression, StringComparison.Ordinal);
        Assert.Contains("F_06_目标截止日期", targetPartition.Expression, StringComparison.Ordinal);
        var source = sample.Model.Tables["Measure"].Measures;
        var measures = model.Tables["Measure"].Measures;
        Assert.NotEmpty(source);
        var generateTooltips = sample.Model.Tables.Find(DwmqhyCalculationGroup.Id)?.CalculationGroup is not null;
        var copied = source.Where(item => !generateTooltips || !DwmqhyCalculationGroup.Tooltips.ContainsKey(item.Name)).ToArray();
        var expectedNames = copied.Select(item => item.Name).ToList();
        if (generateTooltips)
        {
            foreach (var (name, expression) in DwmqhyCalculationGroup.Tooltips)
            {
                expectedNames.Add(name);
                DaxAssert.Contains(expression, measures[name].Expression);
            }
        }
        Assert.Equal(expectedNames.Order(StringComparer.Ordinal), measures.Select(item => item.Name).Order(StringComparer.Ordinal));
        foreach (var original in copied)
            SampleModelAssert.CopiedMeasure(original, measures[original.Name]);
        Assert.True(model.Tables["RefreshTime"].Columns.ContainsName("RefreshTime"));
        Assert.True(model.Tables["MQHY"].Columns.ContainsName("MQHY"));
        SampleModelAssert.Relationships(sample.Model, model, request.Calendar!);
    }

    /// <summary>回读生成布局及 TOM 日期关系, 验证各页按示例定位实际表, 保留视口和节点几何.</summary>
    [Fact]
    public async Task SampleDiagramsBindRenamedCalendarAndSelectedAuxiliaries()
    {
        var template = await new ScaffoldTemplateCatalog(root).GetAsync("builtin:blank", default);
        var request = SampleRequest(template) with
        {
            Calendar = new("full", 2024, 2024, TableName: "订单日历", NumberedColumns: true),
            TemplateQueries = ["Unit", "Hour24"]
        };
        var stage = await Compose(template, request);
        using var database = ReadDatabase(stage);
        using var sample = SampleResources.LoadModel();
        SampleModelAssert.Relationships(sample.Model, database.Model, request.Calendar!);
        AssertSampleDiagrams(stage, database.Model, request.Calendar!.TableName);
    }

    /// <summary>对照源视图逐页核对实际存在的表及其几何, 不用固定页号、节点数量或样例视图名称定位.</summary>
    /// <param name="stage">新工程暂存目录.</param>
    /// <param name="model">落盘回读后用于检查名称及标记的模型.</param>
    /// <param name="calendar">样例日历在本轮的实际表名.</param>
    private static void AssertSampleDiagrams(string stage, TOM.Model model, string calendar)
    {
        using var expected = JsonDocument.Parse(SampleResources.Read("pbip/demo/demo.SemanticModel/diagramLayout.json"));
        using var actual = JsonDocument.Parse(File.ReadAllBytes(LayoutPath(stage)));
        foreach (var property in expected.RootElement.EnumerateObject().Where(property => property.Name != "diagrams"))
            Assert.True(JsonElement.DeepEquals(property.Value, actual.RootElement.GetProperty(property.Name)));
        var reference = expected.RootElement.GetProperty("diagrams");
        var diagrams = actual.RootElement.GetProperty("diagrams");
        Assert.NotEmpty(reference.EnumerateArray());
        Assert.Equal(reference.GetArrayLength(), diagrams.GetArrayLength());
        foreach (var (source, output) in reference.EnumerateArray().Zip(diagrams.EnumerateArray()))
        {
            foreach (var property in source.EnumerateObject().Where(property => property.Name != "nodes"))
                Assert.True(JsonElement.DeepEquals(property.Value, output.GetProperty(property.Name)));
            var nodes = output.GetProperty("nodes").EnumerateArray().ToArray();
            var index = 0;
            foreach (var original in source.GetProperty("nodes").EnumerateArray())
            {
                var name = original.GetProperty("nodeIndex").GetString()!;
                var table = model.Tables.Find(name == "Calendar" ? calendar : name);
                if (table is null) continue;
                Assert.True(index < nodes.Length, $"关系视图缺少表 {table.Name}");
                var node = nodes[index++];
                Assert.Equal(table.Name, node.GetProperty("nodeIndex").GetString());
                Assert.Equal(table.LineageTag, node.TryGetProperty("nodeLineageTag", out var tag) ? tag.GetString() : null);
                foreach (var property in original.EnumerateObject().Where(property => property.Name is not ("nodeIndex" or "nodeLineageTag")))
                    Assert.True(JsonElement.DeepEquals(property.Value, node.GetProperty(property.Name)));
            }
            Assert.Equal(index, nodes.Length);
        }
    }

    /// <summary>用户同名表接入本轮样例, 原额外列及度量身份仍可被关系和表达式引用.</summary>
    [Fact]
    public async Task SameNameTemplateTableIsReplacedAndCompatibilityReferencesSurvive()
    {
        var template = await new ScaffoldTemplateCatalog(root).GetAsync("builtin:blank", default);
        var content = Encoding.UTF8.GetBytes("table T00_产品表\n\tcolumn F_01_产品编号\n\t\tdataType: string\n\t\tsourceColumn: F_01_产品编号\n\tcolumn ExistingCode\n\t\tdataType: string\n\t\tsourceColumn: ExistingCode\n\tmeasure ExistingMeasure = COUNTROWS('T00_产品表')\n\tpartition T00_产品表 = m\n\t\tmode: import\n\t\tsource = #table({\"F_01_产品编号\",\"ExistingCode\"}, {{\"old\",\"old\"}})\n");
        template = template with
        {
            Info = template.Info with { Id = "user:collision", Source = "user" },
            Files = [.. template.Files.Where(file => file.RelativePath != "pbi-utils.template.json"),
                new("blank.SemanticModel/definition/tables/T00_产品表.tmdl", content)]
        };
        var stage = await Compose(template, SampleRequest(template));
        using var database = ReadDatabase(stage);
        var table = database.Model.Tables["T00_产品表"];
        Assert.Equal(SampleTables.HeaderProduct.Count + 1, table.Columns.Count);
        Assert.True(table.Columns.ContainsName("ExistingCode"));
        Assert.Equal("COUNTROWS('T00_产品表')", table.Measures["ExistingMeasure"].Expression.Trim());
        var expression = Assert.IsType<TOM.MPartitionSource>(Assert.Single(table.Partitions).Source).Expression;
        Assert.Contains("PbiUtilsProjectRoot", expression, StringComparison.Ordinal);
        Assert.DoesNotContain("\"old\"", expression, StringComparison.Ordinal);
        Assert.Equal(content, template.Files.Single(file => file.RelativePath.EndsWith("/T00_产品表.tmdl", StringComparison.Ordinal)).Content);
        Assert.Contains("ExistingCode", await File.ReadAllTextAsync(Path.Combine(stage, "data", "model", "T00_产品表.csv")), StringComparison.Ordinal);
    }

    /// <summary>同名模板列的顺序和表名大小写不影响固定样例源的接入.</summary>
    [Theory]
    [InlineData("T00_产品表")]
    [InlineData("t00_产品表")]
    public async Task SameNameTableSupportsDifferentColumnOrderAndCase(string name)
    {
        var builtin = await new ScaffoldTemplateCatalog(root).GetAsync("builtin:blank", default);
        var columns = string.Join('\n', SampleTables.HeaderProduct.Select((column, index) =>
            $"\tcolumn {column}\n\t\tdataType: {ScaffoldDataWriter.SampleType(SampleTables.FileProduct, index).ToString().ToLowerInvariant()}\n\t\tsourceColumn: {column}").Reverse());
        var template = builtin with
        {
            Info = builtin.Info with { Id = "user:column-order", Source = "user" },
            Files = [.. builtin.Files.Where(file => file.RelativePath != "pbi-utils.template.json"),
                new($"blank.SemanticModel/definition/tables/{name}.tmdl", Encoding.UTF8.GetBytes($"table {name}\n{columns}\n"))]
        };
        var stage = await Compose(template, SampleRequest(template));
        using var database = ReadDatabase(stage);
        Assert.Equal(SampleTables.HeaderProduct.Count, database.Model.Tables[name].Columns.Count);
        Assert.Equal("F_05_产品成本价格", database.Model.Tables[name].Columns[0].Name);
        AssertSampleDiagrams(stage, database.Model, "Calendar");
        Assert.Contains("PbiUtilsProjectRoot", Assert.IsType<TOM.MPartitionSource>(Assert.Single(database.Model.Tables[name].Partitions).Source).Expression, StringComparison.Ordinal);
    }

    /// <summary>不启用模拟数据时保留模板对象, 不安装样例辅助表、关系或度量.</summary>
    [Fact]
    public async Task DisabledSampleDoesNotInstallSampleModel()
    {
        var template = await new ScaffoldTemplateCatalog(root).GetAsync("builtin:blank", default);
        var stage = await Compose(template, SampleRequest(template) with { Sample = null });
        using var database = ReadDatabase(stage);
        Assert.False(database.Model.Tables.ContainsName("Measure"));
        Assert.False(database.Model.Tables.ContainsName("T00_产品表"));
        Assert.False(database.Model.Tables.ContainsName("MQHY"));
        Assert.Equal(template.Files.Single(file => file.RelativePath.EndsWith("/diagramLayout.json", StringComparison.Ordinal)).Content,
            await File.ReadAllBytesAsync(LayoutPath(stage)));
    }

    /// <summary>基础度量跨表同名按全模型大小写不敏感规则拒绝, 不发布重名模型.</summary>
    /// <param name="changeCase">是否优先使用名称的另一种大小写拼写.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BaseMeasureNameInAnotherTableFailsBeforePublishing(bool changeCase)
    {
        using var sample = SampleResources.LoadModel();
        var name = SampleModelAssert.ConflictMeasure(sample.Model).Name;
        if (changeCase) name = name.Any(char.IsLower) ? name.ToUpperInvariant() : name.ToLowerInvariant();
        var builtin = await new ScaffoldTemplateCatalog(root).GetAsync("builtin:blank", default);
        var content = Encoding.UTF8.GetBytes($"table ExistingMeasures\n\tmeasure '{name.Replace("'", "''", StringComparison.Ordinal)}' = 123\n");
        var template = builtin with
        {
            Info = builtin.Info with { Id = "user:measure-conflict", Source = "user" },
            Files = [.. builtin.Files.Where(file => file.RelativePath != "pbi-utils.template.json"),
                new("blank.SemanticModel/definition/tables/ExistingMeasures.tmdl", content)]
        };
        var error = await Assert.ThrowsAsync<AppException>(() => Compose(template, SampleRequest(template)));
        Assert.Equal("SCAFFOLD_OBJECT_CONFLICT", error.Code);
        Assert.Equal(content, template.Files.Single(file => file.RelativePath.EndsWith("/ExistingMeasures.tmdl", StringComparison.Ordinal)).Content);
        Assert.False(Directory.Exists(Path.Combine(root, "final")));
    }

    /// <summary>同表同名基础度量按需求覆盖, 保留其他模板度量, 不误套跨表拒绝规则.</summary>
    [Fact]
    public async Task BaseMeasureNameInTargetTableIsReplaced()
    {
        using var sample = SampleResources.LoadModel();
        var original = SampleModelAssert.ConflictMeasure(sample.Model);
        var name = original.Name.Replace("'", "''", StringComparison.Ordinal);
        var builtin = await new ScaffoldTemplateCatalog(root).GetAsync("builtin:blank", default);
        var template = builtin with
        {
            Info = builtin.Info with { Id = "user:measure-replace", Source = "user" },
            Files = [.. builtin.Files.Where(file => file.RelativePath != "pbi-utils.template.json"),
                new("blank.SemanticModel/definition/tables/Measure.tmdl",
                    Encoding.UTF8.GetBytes($"table Measure\n\tmeasure '{name}' = 123\n\tmeasure ExistingCustom = 456\n"))]
        };
        var stage = await Compose(template, SampleRequest(template));
        using var database = ReadDatabase(stage);
        SampleModelAssert.CopiedMeasure(original, database.Model.Tables["Measure"].Measures[original.Name]);
        Assert.Equal("456", database.Model.Tables["Measure"].Measures["ExistingCustom"].Expression.Trim());
    }

    /// <summary>仅选择部分日期字段时仍生成可绑定关系, 如实报告省略项且视图没有悬挂节点.</summary>
    [Fact]
    public async Task PartialCalendarReportsSkippedRelationships()
    {
        var builtin = await new ScaffoldTemplateCatalog(root).GetAsync("builtin:blank", default);
        var template = builtin with
        {
            Info = builtin.Info with { Id = "user:unmapped-calendar", Source = "user" },
            Files = builtin.Files.Where(file => file.RelativePath != "pbi-utils.template.json").ToArray()
        };
        var stage = Path.Combine(root, "stage"); Directory.CreateDirectory(stage);
        var request = SampleRequest(template) with { Calendar = new("full", 2024, 2024, Fields: ["Dates", "Year"]) };
        var result = await new ScaffoldModelWriter().ComposeAsync(template, request, stage, Path.Combine(root, "final"), null, default);
        using var database = ReadDatabase(stage);
        using var sample = SampleResources.LoadModel();
        var skipped = SampleModelAssert.Relationships(sample.Model, database.Model, request.Calendar!);
        var warnings = result.Warnings.Where(warning => warning.Contains("条关系未生成", StringComparison.Ordinal));
        if (skipped == 0) Assert.Empty(warnings);
        else Assert.Contains($" {skipped} 条关系未生成", Assert.Single(warnings), StringComparison.Ordinal);
        AssertSampleDiagrams(stage, database.Model, request.Calendar!.TableName);
    }

    /// <summary>未知同名辅助对象缺少真实端点时明确失败, 不生成无法计算的基础度量.</summary>
    [Fact]
    public async Task IncompatibleAuxiliaryTableFailsBeforePublishing()
    {
        var builtin = await new ScaffoldTemplateCatalog(root).GetAsync("builtin:blank", default);
        var template = builtin with
        {
            Files = [.. builtin.Files, new("blank.SemanticModel/definition/tables/RefreshTime.tmdl",
                Encoding.UTF8.GetBytes("table RefreshTime\n\tcolumn Other\n\t\tdataType: string\n\t\tsourceColumn: Other\n"))]
        };
        var error = await Assert.ThrowsAsync<AppException>(() => Compose(template, SampleRequest(template)));
        Assert.Equal("SCAFFOLD_COLUMN_MAPPING", error.Code);
        Assert.False(Directory.Exists(Path.Combine(root, "final")));
    }

    /// <summary>显式配置日期和样例的新建产物再作为用户模板时, 替换数据并扩展已核验日期角色, 关系不重复.</summary>
    [Fact]
    public async Task GeneratedSampleTemplateCanRefreshDataAndCalendarWithoutDuplicateRelationships()
    {
        var catalog = new ScaffoldTemplateCatalog(root);
        var builtin = await catalog.GetAsync("builtin:blank", default);
        var source = Path.Combine(root, "templates", "pbip", "generated"); Directory.CreateDirectory(source);
        await new ScaffoldModelWriter().ComposeAsync(builtin, SampleRequest(builtin) with { Calendar = new("full", 2024, 2024, NumberedColumns: true) }, source, source, null, default);
        var info = Assert.Single(await catalog.ListAsync(default), item => item.Name == "generated");
        var template = await catalog.GetAsync(info.Id, default);
        var before = template.Files.ToDictionary(file => file.RelativePath, file => file.Content.ToArray());
        var stage = await Compose(template, SampleRequest(template) with { Sample = new("zh-cn", 2, 1, 7, "2026-01-01", "2026-04-01", 43) });
        using var database = ReadDatabase(stage);
        var calendar = ScaffoldCalendarWriter.ReadOptions(database.Model.Tables["Calendar"]);
        Assert.True(calendar.EndYear >= 2026);
        using var sample = SampleResources.LoadModel();
        SampleModelAssert.Relationships(sample.Model, database.Model, calendar);
        foreach (var file in before) Assert.Equal(file.Value, await File.ReadAllBytesAsync(Path.Combine(source, file.Key)));
    }

    /// <summary>仅对测试拥有目录组合新工程, 返回可回读的 staging.</summary>
    private async Task<string> Compose(ResolvedPbipTemplate template, ScaffoldRequest request)
    {
        var stage = Path.Combine(root, "stage"); Directory.CreateDirectory(stage);
        await new ScaffoldModelWriter().ComposeAsync(template, request, stage, Path.Combine(root, "final"), null, default);
        return stage;
    }

    /// <summary>构造小规模确定性样例请求, 关闭其他可选生成段.</summary>
    private static ScaffoldRequest SampleRequest(ResolvedPbipTemplate template) => new(1, template.Info.Id, template.Info.Baseline, "project", "zh-cn",
        null, new("zh-cn", 2, 1, 7, "2024-01-01", "2024-04-01", 42), null, null, null);

    /// <summary>获取测试工程绑定的关系视图文件路径.</summary>
    private static string LayoutPath(string stage) => Path.Combine(stage, "pbip", "project.SemanticModel", "diagramLayout.json");

    /// <summary>使用官方反序列化器回读测试唯一语义模型.</summary>
    private static TOM.Database ReadDatabase(string stage) => TOM.TmdlSerializer.DeserializeDatabaseFromFolder(
        Path.Combine(Directory.GetDirectories(stage, "*.SemanticModel", System.IO.SearchOption.AllDirectories).Single(), "definition"));

    /// <summary>仅删除测试自行分配的临时根目录.</summary>
    public void Dispose() { if (Directory.Exists(root)) Directory.Delete(root, true); }
}
