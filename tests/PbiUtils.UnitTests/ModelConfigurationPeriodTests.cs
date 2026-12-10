// FilePath    : pbi-utils\tests\PbiUtils.UnitTests\ModelConfigurationPeriodTests.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 验证时间智能集合缩减、依赖保留与真实 PBIP 保存的原子保护.

using System.Text.Json;
using System.Text.Json.Nodes;
using PbiUtils.Infrastructure.Projects;
using PbiUtils.Infrastructure.Models.Pbip;
using PbiUtils.Application.Models.Editing;
using PbiUtils.Application.Models;
using PbiUtils.Infrastructure.Calendar.TimeIntelligence;
using PbiUtils.Infrastructure.TemplateMeasures;
using PbiUtils.Infrastructure.Models.Configuration;
using PbiUtils.Infrastructure.Models;
using PbiUtils.Application.Models.Configuration;
using PbiUtils.Application.Calendar.TimeIntelligence;
using PbiUtils.Application.Calendar;
using PbiUtils.Application;
using PbiUtils.Application.Scaffolding;
using PbiUtils.Core;
using PbiUtils.Infrastructure;
using PbiUtils.Infrastructure.Scaffolding;
using TOM = Microsoft.AnalysisServices.Tabular;
using Xunit;

namespace PbiUtils.UnitTests;

public sealed class ModelConfigurationPeriodTests : IDisposable
{
    private static readonly string[] BaseOnly = ["销售额"];
    private readonly string root = Path.Combine(Path.GetTempPath(), "pbi-period-sync-" + Guid.NewGuid().ToString("N"));

    /// <summary>模型重读须返回用户明确选择的期间配置, 仅回填实际生成的期间.</summary>
    [Fact]
    public void AppliedPeriodConfigurationIsReadBackWithExactSelections()
    {
        using var database = Database();
        var options = Options(["ΔPD", "MTD"]) with { NumberDigits = 3, PercentDigits = 1, Folder = "Configured" };
        ModelConfigurationOwnership.SetRoles(database.Model, new(1, [], true, []));
        ScaffoldPeriodMeasures.Apply(database.Model, options, configuration: true);
        using var copy = TOM.JsonSerializer.DeserializeDatabase(TOM.JsonSerializer.SerializeDatabase(database));
        using var modelMetadata = JsonDocument.Parse(copy.Model.Annotations["PbiUtils.Version"].Value);
        var recordedOptions = modelMetadata.RootElement.GetProperty("TimeIntelligenceOptions");
        Assert.Equal(1, recordedOptions.GetProperty("SchemaVersion").GetInt32());
        Assert.True(ModelConfigurationOwnership.ReadRoles(copy.Model).Retail);
        var json = System.Text.Json.JsonSerializer.SerializeToElement(ModelSnapshotMapper.Map(copy), System.Text.Json.JsonSerializerOptions.Web);
        Assert.True(json.TryGetProperty("periods", out var periods));
        Assert.Equal("Dates", periods.GetProperty("dateColumn").GetString());
        Assert.Equal(options.Templates, periods.GetProperty("templates").EnumerateArray().Select(value => value.GetString()).ToArray());
        Assert.Equal(3, periods.GetProperty("numberDigits").GetInt32());
        Assert.Equal(1, periods.GetProperty("percentDigits").GetInt32());
        Assert.False(periods.TryGetProperty("enableUnitMarker", out _));
        Assert.False(periods.TryGetProperty("unitMarker", out _));
        var output = copy.Model.Tables["销售"].Measures["销售额.02.ΔPD"];
        using var metadata = JsonDocument.Parse(output.Annotations["PbiUtils.Version"].Value);
        Assert.Equal(Product.ReleaseTag, metadata.RootElement.GetProperty("Version").GetString());
        var origin = metadata.RootElement.GetProperty("TimeIntelligence");
        Assert.False(origin.TryGetProperty("EnableUnitMarker", out _));
        Assert.False(origin.TryGetProperty("UnitMarker", out _));
    }

    /// <summary>混合基础度量写入后, 比例的当期和差值沿用百分比精度, 无选项注解时也可从实际定义核验两类精度.</summary>
    [Fact]
    public void PercentageBaseKeepsNumericValuesAndPercentPrecisionAcrossPeriods()
    {
        using var database = Database();
        var model = database.Model;
        var measures = model.Tables["销售"].Measures;
        measures.Add(new TOM.Measure { Name = "毛利率.%", Expression = "0.25" });
        var options = Options(["AC", "ΔPD", "DOD.%"]) with { BaseMeasures = ["销售额", "毛利率.%"], NumberDigits = 0, PercentDigits = 1 };
        ScaffoldPeriodMeasures.Apply(model, options, configuration: true);
        Assert.Equal("#,0", measures["销售额.00.AC"].FormatString);
        Assert.Equal("#,0", measures["销售额.02.ΔPD"].FormatString);
        Assert.Equal("#,0.0%", measures["销售额.03.DOD.%"].FormatString);
        foreach (var name in new[] { "毛利率.00.AC.%", "毛利率.02.ΔPD.%", "毛利率.03.DOD.%" })
        {
            var measure = measures[name];
            Assert.Equal("#,0.0%", measure.FormatString);
            Assert.Contains("[毛利率.%]", measure.Expression);
            Assert.DoesNotContain("FORMAT (", measure.Expression);
            Assert.DoesNotContain("* 100", measure.Expression);
        }
        Assert.Equal(1, ScaffoldPeriodConfiguration.Read(model)!.PercentDigits);
        ModelConfigurationOwnership.SetSection(model.Annotations, "TimeIntelligenceOptions", null);
        var inferred = ScaffoldPeriodConfiguration.Read(model);
        Assert.NotNull(inferred);
        Assert.Equal(0, inferred.NumberDigits);
        Assert.Equal(1, inferred.PercentDigits);
    }

    /// <summary>旧命名只在明确应用时原位更新, 发生新旧引用冲突前保留旧定义.</summary>
    [Theory]
    [InlineData(1, false)]
    [InlineData(1, true)]
    [InlineData(2, false)]
    [InlineData(2, true)]
    public void ReapplyUpdatesVerifiedPreviousNamesAndProtectsModelReferences(int schemaVersion, bool referenced)
    {
        using var database = Database();
        var options = Options(["AC"]) with { BaseMeasures = ["销售额.单位"] };
        var table = database.Model.Tables["销售"];
        table.Measures["销售额"].Name = "销售额.单位";
        ScaffoldPeriodMeasures.Apply(database.Model, options, configuration: true);
        const string currentName = "销售额.00.AC.单位";
        var output = table.Measures[currentName];
        var previousName = schemaVersion == 1 ? "00_AC_销售额.单位" : "销售额.单位.00.AC";
        output.Name = previousName;
        output.Description = "保留说明";
        if (schemaVersion == 1) output.DisplayFolder = "时间智能\\销售额.单位";
        ModelConfigurationOwnership.SetSection(output.Annotations, "TimeIntelligence",
            JsonNode.Parse($$"""{"SchemaVersion":{{schemaVersion}},"BaseMeasure":"销售额.单位","TemplateId":"AC","UnitMarker":".单位","EnableUnitMarker":true}"""));
        ModelConfigurationOwnership.Mark(output, output.Annotations);
        var lineage = output.LineageTag;
        Assert.Equal(options.BaseMeasures, ModelSnapshotMapper.Map(database).Periods!.BaseMeasures);

        if (referenced)
        {
            table.Measures.Add(new TOM.Measure { Name = "Consumer", Expression = $"[{previousName}]" });
            var before = TOM.JsonSerializer.SerializeDatabase(database);
            Assert.Equal("CONFIGURATION_PERIOD_REFERENCED", Assert.Throws<AppException>(() => ScaffoldPeriodMeasures.Apply(database.Model, options, configuration: true)).Code);
            Assert.Equal(before, TOM.JsonSerializer.SerializeDatabase(database));
            return;
        }

        ScaffoldPeriodMeasures.Apply(database.Model, options, configuration: true);
        Assert.Null(table.Measures.Find(previousName));
        Assert.Same(output, table.Measures[currentName]);
        Assert.Equal("时间智能\\销售额", output.DisplayFolder);
        Assert.Equal("保留说明", output.Description);
        Assert.Equal(lineage, output.LineageTag);
        Assert.Equal(options.BaseMeasures, ModelSnapshotMapper.Map(database).Periods!.BaseMeasures);
    }

    /// <summary>历史自定义标记仍支持目录与配置回读, 重用对象并按当前基础名称规则替换.</summary>
    [Theory]
    [InlineData("销售额", "销售额.00.AC", true, false)]
    [InlineData("销售额.Amount", "销售额.Amount.00.AC", false, false)]
    [InlineData("销售额.Amount", "销售额.Amount.00.AC", true, true)]
    public void HistoricalCustomUnitRetainsOwnedPeriodAndProtectsReferences(string basis, string currentName, bool hasStoredOptions, bool referenced)
    {
        using var database = Database();
        var table = database.Model.Tables["销售"];
        if (basis != "销售额") table.Measures["销售额"].Name = basis;
        var options = Options(["AC"]) with { BaseMeasures = [basis] };
        ModelConfigurationOwnership.SetRoles(database.Model, new(1, [], true, []));
        ScaffoldPeriodMeasures.Apply(database.Model, options, configuration: true);
        const string previousName = "销售额.00.AC.Amount";
        var output = table.Measures[currentName];
        output.Name = previousName;
        output.DisplayFolder = "时间智能\\销售额";
        ModelConfigurationOwnership.SetSection(output.Annotations, "TimeIntelligence",
            JsonNode.Parse($$"""{"SchemaVersion":3,"BaseMeasure":"{{basis}}","TemplateId":"AC","UnitMarker":".Amount","EnableUnitMarker":true}"""));
        ModelConfigurationOwnership.Mark(output, output.Annotations);
        var storedOptions = hasStoredOptions
            ? JsonNode.Parse($$$"""{"SchemaVersion":1,"Options":{"DateTable":"Dates","DateColumn":"Dates","MeasureTable":"销售","BaseMeasures":["{{{basis}}}"],"Templates":["AC"],"UnitMarker":".Amount","EnableUnitMarker":true}}""")
            : null;
        ModelConfigurationOwnership.SetSection(database.Model.Annotations, "TimeIntelligenceOptions", storedOptions);
        Assert.True(ModelConfigurationOwnership.ReadRoles(database.Model).Retail);

        var snapshot = ModelSnapshotMapper.Map(database);
        Assert.Equal(previousName, Assert.Single(snapshot.PeriodMeasures!).Name);
        Assert.Equal(options.BaseMeasures, snapshot.Periods!.BaseMeasures);
        if (referenced)
        {
            table.Measures.Add(new TOM.Measure { Name = "Consumer", Expression = $"[{previousName}]" });
            var before = TOM.JsonSerializer.SerializeDatabase(database);
            Assert.Equal("CONFIGURATION_PERIOD_REFERENCED", Assert.Throws<AppException>(() => ScaffoldPeriodMeasures.Apply(database.Model, options, configuration: true)).Code);
            Assert.Equal(before, TOM.JsonSerializer.SerializeDatabase(database));
            return;
        }

        ScaffoldPeriodMeasures.Apply(database.Model, options, configuration: true);
        Assert.Same(output, table.Measures[currentName]);
        Assert.Null(table.Measures.Find(previousName));
        Assert.Equal($"时间智能\\{basis}", output.DisplayFolder);
        Assert.Equal(options.BaseMeasures, ModelSnapshotMapper.Map(database).Periods!.BaseMeasures);
    }

    /// <summary>标记归一化可能产生真实重名, 生成整组前先拒绝冲突.</summary>
    [Fact]
    public void RejectsSharedStemAndPeriodBeforeEditingModel()
    {
        using var database = Database();
        var table = database.Model.Tables["销售"];
        table.Measures.Add(new TOM.Measure { Name = "销售额.单位", Expression = "2" });
        var options = Options(["DOD.%"]) with { BaseMeasures = ["销售额", "销售额.单位"] };
        var before = TOM.JsonSerializer.SerializeDatabase(database);
        Assert.Equal("SCAFFOLD_OBJECT_CONFLICT", Assert.Throws<AppException>(() => ScaffoldPeriodMeasures.Apply(database.Model, options, configuration: true)).Code);
        Assert.Equal(before, TOM.JsonSerializer.SerializeDatabase(database));

        ScaffoldPeriodMeasures.Apply(database.Model, options with { BaseMeasures = ["销售额"] }, configuration: true);
        before = TOM.JsonSerializer.SerializeDatabase(database);
        Assert.Equal("CONFIGURATION_OBJECT_CONFLICT", Assert.Throws<AppException>(() => ScaffoldPeriodMeasures.Apply(database.Model,
            options with { BaseMeasures = ["销售额.单位"] }, configuration: true)).Code);
        Assert.Equal(before, TOM.JsonSerializer.SerializeDatabase(database));
    }

    /// <summary>没有基础指标时拒绝写入, 已生成度量和读回方案均保持.</summary>
    [Fact]
    public void EmptyBaseSelectionCannotDeleteGeneratedOutputs()
    {
        using var database = Database();
        var options = Options(["AC", "PD"]);
        ScaffoldPeriodMeasures.Apply(database.Model, options, configuration: true);
        Assert.Throws<AppException>(() => ScaffoldPeriodMeasures.Apply(database.Model, options with { BaseMeasures = [] }, configuration: true));
        Assert.Equal(3, database.Model.Tables["销售"].Measures.Count);
        Assert.Equal(options.BaseMeasures, ModelSnapshotMapper.Map(database).Periods!.BaseMeasures);
    }

    /// <summary>模型配置和新建工程都拒绝把已核验的期间输出用作基础度量, 并在整批写入前验证.</summary>
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public void GeneratedPeriodCannotBeSelectedAsBase(bool configuration, bool orphan)
    {
        using var database = Database();
        var table = database.Model.Tables["销售"];
        var sales = new TOM.Measure { Name = "Sales", Expression = "42" };
        table.Measures.Add(sales);
        ScaffoldPeriodMeasures.Apply(database.Model, Options(["AC"]) with { BaseMeasures = ["Sales"] }, configuration: true);
        if (orphan) table.Measures.Remove(sales);

        var before = TOM.JsonSerializer.SerializeDatabase(database);
        var batch = Options(["PD"]) with { BaseMeasures = ["销售额", "sales.00.ac"] };
        var error = Assert.Throws<AppException>(() => ScaffoldPeriodMeasures.Apply(database.Model, batch, configuration));
        Assert.Equal("SCAFFOLD_PERIOD_BINDING", error.Code);
        Assert.Equal(before, TOM.JsonSerializer.SerializeDatabase(database));
    }

    /// <summary>基础度量已删除时, 仍回传经完整归属核验的实际输出供选择器过滤.</summary>
    [Fact]
    public void OrphanOwnedPeriodRemainsInModelInventory()
    {
        using var database = Database();
        var table = database.Model.Tables["销售"];
        ScaffoldPeriodMeasures.Apply(database.Model, Options(["AC"]), configuration: true);
        table.Measures.Remove(table.Measures["销售额"]);

        var snapshot = ModelSnapshotMapper.Map(database);
        Assert.Equal("销售额.00.AC", Assert.Single(snapshot.Measures).Name);
        Assert.Equal(new ScaffoldPeriodMeasureInfo("销售额", "AC", "销售额.00.AC"), Assert.Single(snapshot.PeriodMeasures));
    }

    /// <summary>已删除的输出或人工改过的表达式不能被陈旧选项重新背书, 普通模型读取仍可完成.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ChangedPeriodOutputsDoNotReportVerifiedConfiguration(bool delete)
    {
        using var database = Database();
        ScaffoldPeriodMeasures.Apply(database.Model, Options(["AC", "PD"]), configuration: true);
        var output = database.Model.Tables["销售"].Measures.First(measure => measure.Name != "销售额");
        if (delete) output.Table.Measures.Remove(output);
        else output.Expression = "999";
        var json = System.Text.Json.JsonSerializer.SerializeToElement(ModelSnapshotMapper.Map(database), System.Text.Json.JsonSerializerOptions.Web);
        Assert.True(json.TryGetProperty("periods", out var periods));
        Assert.Equal(System.Text.Json.JsonValueKind.Null, periods.ValueKind);
        var inventory = Assert.Single(json.GetProperty("periodMeasures").EnumerateArray());
        Assert.Equal("销售额", inventory.GetProperty("baseMeasure").GetString());
        Assert.NotEqual(output.Name, inventory.GetProperty("name").GetString());
        Assert.False(string.IsNullOrWhiteSpace(inventory.GetProperty("templateId").GetString()));
    }

    /// <summary>全量保存后回读每个期间说明, 缩减、增加、空集与禁用共享同一保存链路.</summary>
    [Fact]
    public async Task SavedPeriodSelectionReplacesOldOutputsWithOnlyExplicitSelections()
    {
        var entry = PbipFixture.Create(Path.Combine(root, "project"));
        var reader = new ProjectReader();
        using var compiler = new ModelConfigurationCompiler();
        using var workspace = new ChangeWorkspace(Path.Combine(root, "user"));
        using var edits = new ModelEditService(reader, workspace);
        var snapshot = await reader.ReadAsync(entry, default);
        edits.Select(snapshot);

        var options = Options([.. ScaffoldTimeIntelligence.Templates.Select(template => template.Id)]);
        snapshot = await Apply(new(Calendar: new("simple", 2024, 2024, "Dates", Fields: [.. ScaffoldCalendarFields.Simple], NumberedColumns: false), Periods: options));
        Assert.Equal(52, snapshot.Model.Measures.Count);
        var saved = await reader.ReadAsync(entry, default);
        var descriptions = ScaffoldTimeIntelligence.Templates.ToDictionary(item => item.Id, item => item.Description);
        var savedMeasures = saved.Model.Measures.ToDictionary(item => item.Name);
        Assert.Equal(descriptions.Count, saved.Model.PeriodMeasures.Count);
        Assert.All(saved.Model.PeriodMeasures, item => Assert.Equal(descriptions[item.TemplateId], savedMeasures[item.Name].Description));
        options = options with { Templates = ["ΔPD"] };
        var error = await Assert.ThrowsAsync<AppException>(() => Apply(new(Periods: options)));
        Assert.Equal("CONFIGURATION_PERIOD_REMOVAL_REQUIRED", error.Code);
        Assert.Equal(snapshot.BaselineId, (await reader.ReadAsync(entry, default)).BaselineId);
        snapshot = await Apply(new(Periods: options, AllowPeriodRemoval: true));
        Assert.Equal(BaseOnly.Append("销售额.02.ΔPD").Order(), snapshot.Model.Measures.Select(value => value.Name).Order());
        Assert.Equal(snapshot.BaselineId, (await reader.ReadAsync(entry, default)).BaselineId);
        var baseline = snapshot.BaselineId;
        snapshot = await Apply(new(Periods: options));
        Assert.Equal(baseline, snapshot.BaselineId);
        options = options with { Templates = ["ΔPD", "MTD"] };
        snapshot = await Apply(new(Periods: options));
        Assert.Equal(3, snapshot.Model.Measures.Count);
        snapshot = await Apply(new(Periods: options with { Templates = [] }, AllowPeriodRemoval: true));
        Assert.Equal("销售额", Assert.Single(snapshot.Model.Measures).Name);
        snapshot = await Apply(new(Periods: options));
        baseline = snapshot.BaselineId;
        snapshot = await Apply(new());
        Assert.Equal(baseline, snapshot.BaselineId);

        /// <summary>冻结当前权威基线并经共享编辑器保存, 不直接写测试模型.</summary>
        async Task<ProjectSnapshot> Apply(ModelConfigurationRequest request)
        {
            var prepared = await compiler.PrepareAsync(request, snapshot, default);
            try { return await edits.EditConfigurationAndSaveAsync(prepared, default); }
            finally { compiler.Release(prepared); }
        }
    }

    /// <summary>重应用补齐已核验输出的空说明, 同时保留有说明的生成对象及其原有文字.</summary>
    [Fact]
    public void ReapplyingVerifiedPeriodsFillsMissingDescriptionAndPreservesCustomDescription()
    {
        using var database = Database();
        var model = database.Model;
        var options = Options(["AC", "PD"]);
        ScaffoldPeriodMeasures.Apply(model, options, configuration: true);
        var measures = model.Tables["销售"].Measures;
        var outputs = ScaffoldTimeIntelligence.Generate("销售额", options).ToDictionary(item => item.TemplateId, item => measures[item.Name]);
        var empty = outputs["AC"];
        var customized = outputs["PD"];
        empty.Description = "";
        customized.Description = "保留已有业务说明";
        ModelConfigurationOwnership.Mark(empty, empty.Annotations);
        ModelConfigurationOwnership.Mark(customized, customized.Annotations);

        ScaffoldPeriodMeasures.Apply(model, options, configuration: true);

        Assert.Same(empty, measures[empty.Name]);
        Assert.Equal(ScaffoldTimeIntelligence.Templates.Single(item => item.Id == "AC").Description, empty.Description);
        Assert.Same(customized, measures[customized.Name]);
        Assert.Equal("保留已有业务说明", customized.Description);
    }

    /// <summary>名称和表达式均等于期间输出但缺少明确来源时, 缩减不能删除这些未知对象.</summary>
    [Fact]
    public void UnattributedGeneratedShapesRemainProtected()
    {
        using var database = Database();
        var table = database.Model.Tables["销售"];
        var options = Options(["AC", "PD"]);
        foreach (var output in ScaffoldTimeIntelligence.Generate("销售额", options))
        {
            var unknown = new TOM.Measure { Name = output.Name, Expression = output.Expression, FormatString = output.FormatString, DisplayFolder = output.Folder };
            table.Measures.Add(unknown);
            ModelConfigurationOwnership.Mark(unknown, unknown.Annotations);
        }
        var before = table.Measures.Select(measure => (measure.Name, measure.Expression)).ToArray();
        ScaffoldPeriodMeasures.Apply(database.Model, options with { Templates = [] }, configuration: true);
        Assert.Equal(before, table.Measures.Select(measure => (measure.Name, measure.Expression)));
    }

    /// <summary>单选缩减及换表仅影响所选基础度量, 未选基础度量的完整定义保持.</summary>
    [Fact]
    public void ChangedBaseSelectionAndOutputTablePreserveUnselectedBase()
    {
        using var database = Database();
        var model = database.Model;
        model.Tables["销售"].Measures.Add(new TOM.Measure { Name = "数量", Expression = "2" });
        model.Tables.Add(new TOM.Table { Name = "输出" });
        var options = Options(["AC", "PD"]) with { BaseMeasures = ["销售额", "数量"] };
        ScaffoldPeriodMeasures.Apply(model, options, configuration: true);
        ScaffoldPeriodMeasures.Apply(model, options with { BaseMeasures = ["销售额"], MeasureTable = "输出", Templates = ["AC"] }, configuration: true, allowRemoval: true);
        Assert.Equal(4, model.Tables["销售"].Measures.Count);
        Assert.Single(model.Tables["输出"].Measures);
    }

    /// <summary>两项从 51 个期间缩减为 3 个需要确认, 第三项的完整定义和同角色对象身份保持.</summary>
    [Fact]
    public void MultiBaseApplyReplacesFiftyOnePeriodsWithThreeForEachSelectedBase()
    {
        using var database = Database();
        var model = database.Model;
        var table = model.Tables["销售"];
        table.Measures.Add(new TOM.Measure { Name = "数量", Expression = "2" });
        table.Measures.Add(new TOM.Measure { Name = "库存", Expression = "3" });
        var previous = Options([.. ScaffoldTimeIntelligence.Templates.Select(item => item.Id)]) with { BaseMeasures = ["销售额", "数量", "库存"] };
        ScaffoldPeriodMeasures.Apply(model, previous, configuration: true);
        var before = TOM.JsonSerializer.SerializeDatabase(database);
        var untouched = ScaffoldTimeIntelligence.Generate("库存", previous).Select(item => table.Measures[item.Name])
            .ToDictionary(measure => measure, ModelConfigurationOwnership.Fingerprint);
        Assert.Equal(51, untouched.Count);

        var batch = Options(["AC", "MTD", "YTD"]) with { BaseMeasures = ["销售额", "数量"], NumberDigits = 3 };
        var retained = ScaffoldTimeIntelligence.Generate("销售额", batch).Select(item => table.Measures[item.Name]).ToArray();
        var error = Assert.Throws<AppException>(() => ScaffoldPeriodMeasures.Apply(model, batch, configuration: true));
        Assert.Equal("CONFIGURATION_PERIOD_REMOVAL_REQUIRED", error.Code);
        Assert.Equal(before, TOM.JsonSerializer.SerializeDatabase(database));

        ScaffoldPeriodMeasures.Apply(model, batch, configuration: true, allowRemoval: true);
        var snapshot = ModelSnapshotMapper.Map(database);
        Assert.Equal(batch.Templates, snapshot.Periods!.Templates);
        foreach (var basis in batch.BaseMeasures)
            Assert.Equal(batch.Templates, snapshot.PeriodMeasures.Where(item => item.BaseMeasure == basis).Select(item => item.TemplateId).Order());
        Assert.All(retained, measure =>
        {
            Assert.Same(measure, table.Measures.Find(measure.Name));
            Assert.Equal("#,0.000", measure.FormatString);
        });
        Assert.All(untouched, entry =>
        {
            Assert.Same(entry.Key, table.Measures.Find(entry.Key.Name));
            Assert.Equal(entry.Value, ModelConfigurationOwnership.Fingerprint(entry.Key));
        });
        Assert.Equal(51 + 2 * 3, snapshot.PeriodMeasures.Count);
        Assert.Equal(3 + snapshot.PeriodMeasures.Count, table.Measures.Count);
    }

    /// <summary>批量选择默认的空期间不能写入, 即使传入缩减确认也保留原模型.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EmptyMultiBaseSelectionCannotApply(bool allowRemoval)
    {
        using var database = Database();
        var model = database.Model;
        model.Tables["销售"].Measures.Add(new TOM.Measure { Name = "数量", Expression = "2" });
        var options = Options(["AC"]) with { BaseMeasures = ["销售额", "数量"] };
        ScaffoldPeriodMeasures.Apply(model, options, configuration: true);
        var before = TOM.JsonSerializer.SerializeDatabase(database);
        var error = Assert.Throws<AppException>(() => ScaffoldPeriodMeasures.Apply(model, options with { Templates = [] }, configuration: true, allowRemoval: allowRemoval));
        Assert.Equal("INVALID_PERIOD_OPTIONS", error.Code);
        Assert.Equal(before, TOM.JsonSerializer.SerializeDatabase(database));
    }

    /// <summary>已人工改动的其他基础度量输出仍受保护, 不阻塞更新或回读本轮基础度量.</summary>
    [Fact]
    public void UnrelatedChangedPeriodOutputDoesNotBlockApplyOrInventory()
    {
        using var database = Database();
        var model = database.Model;
        var table = model.Tables["销售"];
        table.Measures.Add(new TOM.Measure { Name = "数量", Expression = "2" });
        var batch = Options(["PD"]) with { BaseMeasures = ["销售额", "数量"] };
        ScaffoldPeriodMeasures.Apply(model, batch, configuration: true);
        var quantityOutput = table.Measures[ScaffoldTimeIntelligence.Generate("数量", batch).Single().Name];
        quantityOutput.Expression = "999";
        ScaffoldPeriodMeasures.Apply(model, Options(["AC"]), configuration: true, allowRemoval: true);
        var period = Assert.Single(ModelSnapshotMapper.Map(database).PeriodMeasures);
        Assert.Equal("销售额", period.BaseMeasure);
        Assert.Equal("AC", period.TemplateId);
        Assert.Same(quantityOutput, table.Measures.Find(quantityOutput.Name));
        Assert.Equal("999", quantityOutput.Expression);
    }

    /// <summary>未选的归属输出仍参与引用核验, 禁止移除其依赖的已选期间.</summary>
    [Fact]
    public void RetainedOwnedPeriodProtectsReferenceToRemovedRole()
    {
        using var database = Database();
        var model = database.Model;
        var first = Options(["PD"]);
        ScaffoldPeriodMeasures.Apply(model, first, configuration: true);
        var period = ScaffoldTimeIntelligence.Generate("销售额", first).Single();
        // 用旧版允许的链状输出作为现有模型数据, 验证仍保留之前建立的依赖保护.
        var chained = ScaffoldTimeIntelligence.Generate(period.Name, Options(["AC"]) with { BaseMeasures = [period.Name] }).Single();
        var retained = new TOM.Measure { Name = chained.Name, Expression = chained.Expression, FormatString = chained.FormatString, DisplayFolder = chained.Folder };
        ModelConfigurationOwnership.SetSection(retained.Annotations, "TimeIntelligence",
            JsonNode.Parse("""{"SchemaVersion":3,"BaseMeasure":"销售额.01.PD","TemplateId":"AC","UnitMarker":".单位","EnableUnitMarker":false}"""));
        model.Tables["销售"].Measures.Add(retained);
        ModelConfigurationOwnership.Mark(retained, retained.Annotations);
        Assert.Contains(ModelSnapshotMapper.Map(database).PeriodMeasures, value => value.Name == retained.Name);
        var before = TOM.JsonSerializer.SerializeDatabase(database);
        var error = Assert.Throws<AppException>(() => ScaffoldPeriodMeasures.Apply(model, first with { Templates = [] }, configuration: true, allowRemoval: true));
        Assert.Equal("CONFIGURATION_PERIOD_REFERENCED", error.Code);
        Assert.Equal(before, TOM.JsonSerializer.SerializeDatabase(database));
    }

    /// <summary>原对象生成迁移保留说明、隐藏状态、业务注解和血缘, 不复制完整模型.</summary>
    [Fact]
    public void MovingGeneratedPeriodPreservesApprovedMetadata()
    {
        using var database = Database();
        var model = database.Model;
        model.Tables.Add(new TOM.Table { Name = "输出" });
        var options = Options(["AC"]);
        ScaffoldPeriodMeasures.Apply(model, options, configuration: true);
        var name = ScaffoldTimeIntelligence.Generate("销售额", options).Single().Name;
        var original = model.Tables["销售"].Measures[name];
        original.Description = "保留说明";
        original.IsHidden = true;
        original.Annotations.Add(new TOM.Annotation { Name = "Business", Value = "retained" });
        ModelConfigurationOwnership.Mark(original, original.Annotations);
        var lineage = original.LineageTag;
        ScaffoldPeriodMeasures.Apply(model, options with { MeasureTable = "输出" }, configuration: true);
        var actual = model.Tables["输出"].Measures[name];
        Assert.Null(model.Tables["销售"].Measures.Find(name));
        Assert.Equal("保留说明", actual.Description);
        Assert.True(actual.IsHidden);
        Assert.Equal(lineage, actual.LineageTag);
        Assert.Equal("retained", actual.Annotations["Business"].Value);
        Assert.True(ModelConfigurationOwnership.IsOwned(actual, actual.Annotations));
    }

    /// <summary>SDK 不支持原对象换父时, 无法按生成器等价保留的业务子元数据必须在移除前拒绝.</summary>
    [Fact]
    public void UnknownGeneratedPeriodSubtreeRejectsMoveBeforeRemovingOriginal()
    {
        using var database = Database();
        var model = database.Model;
        model.Tables.Add(new TOM.Table { Name = "输出" });
        var options = Options(["AC"]);
        ScaffoldPeriodMeasures.Apply(model, options, configuration: true);
        var name = ScaffoldTimeIntelligence.Generate("销售额", options).Single().Name;
        var original = model.Tables["销售"].Measures[name];
        original.DetailRowsDefinition = new TOM.DetailRowsDefinition { Expression = "ROW(\"Value\", 1)" };
        ModelConfigurationOwnership.Mark(original, original.Annotations);
        var before = TOM.JsonSerializer.SerializeDatabase(database);
        var error = Assert.Throws<AppException>(() => ScaffoldPeriodMeasures.Apply(model,
            options with { MeasureTable = "输出" }, configuration: true));
        Assert.Equal("CONFIGURATION_PERIOD_MOVE_UNSUPPORTED", error.Code);
        Assert.Same(original, model.Tables["销售"].Measures[name]);
        Assert.Empty(model.Tables["输出"].Measures);
        Assert.Equal(before, TOM.JsonSerializer.SerializeDatabase(database));
    }

    /// <summary>人工修改的旧输出无法回显为可管理期间, 省略时保留, 明确重选也不能覆盖.</summary>
    [Fact]
    public void ModifiedPeriodOutputCannotBeRemoved()
    {
        using var database = Database();
        var options = Options(["AC", "PD"]);
        ScaffoldPeriodMeasures.Apply(database.Model, options, configuration: true);
        var removedName = ScaffoldTimeIntelligence.Generate("销售额", options).Single(value => value.TemplateId == "PD").Name;
        database.Model.Tables["销售"].Measures[removedName].Expression = "123";
        ScaffoldPeriodMeasures.Apply(database.Model, options with { Templates = ["AC", "MTD"] }, configuration: true);
        var inventory = ModelSnapshotMapper.Map(database).PeriodMeasures;
        Assert.DoesNotContain(inventory, item => item.Name == removedName);
        Assert.Contains(inventory, item => item.TemplateId == "MTD");
        var error = Assert.Throws<AppException>(() => ScaffoldPeriodMeasures.Apply(database.Model, options, configuration: true));
        Assert.Equal("CONFIGURATION_OBJECT_CONFLICT", error.Code);
        Assert.Equal("123", database.Model.Tables["销售"].Measures[removedName].Expression);
    }

    /// <summary>普通模板生成对象即便具有完整通用归属, 也不能仅因与期间同名而被覆盖.</summary>
    [Fact]
    public void GenericOwnedSameNameIsNotPeriodOwnership()
    {
        using var database = Database();
        var options = Options(["AC"]);
        var value = ScaffoldTimeIntelligence.Generate("销售额", options).Single();
        var unknown = new TOM.Measure { Name = value.Name, Expression = "42" };
        database.Model.Tables["销售"].Measures.Add(unknown);
        ModelConfigurationOwnership.Mark(unknown, unknown.Annotations);
        var error = Assert.Throws<AppException>(() => ScaffoldPeriodMeasures.Apply(database.Model, options, configuration: true));
        Assert.Equal("CONFIGURATION_OBJECT_CONFLICT", error.Code);
        Assert.Equal("42", unknown.Expression);
    }

    /// <summary>名称和生成公式相同但带业务元数据的对象没有完整期间证明, 缩减时保持.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void UnattributedShapeWithBusinessMetadataIsPreserved(bool annotation)
    {
        using var database = Database();
        var options = Options(["PD"]);
        var value = ScaffoldTimeIntelligence.Generate("销售额", options).Single();
        var unknown = new TOM.Measure { Name = value.Name, Expression = value.Expression, FormatString = value.FormatString, DisplayFolder = value.Folder };
        if (annotation) unknown.Annotations.Add(new TOM.Annotation { Name = "Business", Value = "owned by template" });
        else unknown.Description = "业务说明";
        database.Model.Tables["销售"].Measures.Add(unknown);
        ModelConfigurationOwnership.Mark(unknown, unknown.Annotations);
        ScaffoldPeriodMeasures.Apply(database.Model, options with { Templates = ["AC"] }, configuration: true);
        Assert.Same(unknown, database.Model.Tables["销售"].Measures[value.Name]);
    }

    /// <summary>移动期间输出前拒绝仍绑定旧表的存活表达式, 原表与完整定义保持.</summary>
    [Fact]
    public void ReferencedPeriodCannotMoveToAnotherTable()
    {
        using var database = Database();
        var options = Options(["AC"]);
        ScaffoldPeriodMeasures.Apply(database.Model, options, configuration: true);
        database.Model.Tables.Add(new TOM.Table { Name = "输出" });
        var name = ScaffoldTimeIntelligence.Generate("销售额", options).Single().Name;
        database.Model.Tables["销售"].Measures.Add(new TOM.Measure { Name = "业务引用", Expression = CalendarTemplates.TableReference("销售") + CalendarTemplates.ColumnReference(name) });
        var before = TOM.JsonSerializer.SerializeDatabase(database);
        var error = Assert.Throws<AppException>(() => ScaffoldPeriodMeasures.Apply(database.Model, options with { MeasureTable = "输出" }, configuration: true));
        Assert.Equal("CONFIGURATION_PERIOD_REFERENCED", error.Code);
        Assert.Equal(before, TOM.JsonSerializer.SerializeDatabase(database));
    }

    /// <summary>存活度量引用待删除输出时准备阶段拒绝, 权威文件与基线保持不变.</summary>
    [Fact]
    public async Task ReferencedOutputRejectsPreparationWithoutSaving()
    {
        var entry = PbipFixture.Create(root);
        var file = Path.Combine(root, "model", "model.bim");
        using (var database = TOM.JsonSerializer.DeserializeDatabase(File.ReadAllText(file)))
        {
            database.Model.Tables.Add(new TOM.Table { Name = "Dates" });
            database.Model.Tables["Dates"].Columns.Add(new TOM.DataColumn { Name = "Dates", SourceColumn = "Dates", DataType = TOM.DataType.DateTime });
            var options = Options(["AC", "PD"]);
            ScaffoldPeriodMeasures.Apply(database.Model, options, configuration: true);
            var name = ScaffoldTimeIntelligence.Generate("销售额", options).Single(value => value.TemplateId == "PD").Name;
            database.Model.Tables["销售"].Measures.Add(new TOM.Measure { Name = "业务引用", Expression = CalendarTemplates.ColumnReference(name) });
            File.WriteAllText(file, TOM.JsonSerializer.SerializeDatabase(database));
        }
        var before = File.ReadAllText(file);
        var reader = new ProjectReader();
        var snapshot = await reader.ReadAsync(entry, default);
        using var compiler = new ModelConfigurationCompiler();
        var error = await Assert.ThrowsAsync<AppException>(() => compiler.PrepareAsync(new(Periods: Options(["AC"]), AllowPeriodRemoval: true), snapshot, default));
        Assert.Equal("CONFIGURATION_PERIOD_REFERENCED", error.Code);
        Assert.Equal(before, File.ReadAllText(file));
        Assert.Equal(snapshot.BaselineId, (await reader.ReadAsync(entry, default)).BaselineId);
    }

    /// <summary>构造实际 TOM 私有模型, 不代替真实 Desktop 引擎执行验收.</summary>
    private TOM.Database Database()
    {
        var entry = PbipFixture.Create(root);
        var database = TOM.JsonSerializer.DeserializeDatabase(File.ReadAllText(Path.Combine(Path.GetDirectoryName(entry)!, "model", "model.bim")));
        database.Model.Tables.Add(new TOM.Table { Name = "Dates" });
        database.Model.Tables["Dates"].Columns.Add(new TOM.DataColumn { Name = "Dates", SourceColumn = "Dates", DataType = TOM.DataType.DateTime });
        return database;
    }

    /// <summary>返回独立期间选项, 不读取用户偏好.</summary>
    private static ScaffoldPeriodOptions Options(string[] templates) => new("Dates", "Dates", "销售", ["销售额"], templates);

    /// <summary>只删除本测试随机创建的临时根, 不触及用户工程.</summary>
    public void Dispose()
    {
        if (Directory.Exists(root)) Directory.Delete(root, true);
    }
}
