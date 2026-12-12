// FilePath    : pbi-utils\tests\PbiUtils.UnitTests\AuxiliaryModelConfigurationTests.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 通过共享模型编辑和临时 PBIP 核验固定辅助对象的冻结、覆盖授权、提交与回读.

using PbiUtils.Application.Calendar.TimeIntelligence;
using PbiUtils.Application.Models.Configuration;
using PbiUtils.Application.Models.Editing;
using PbiUtils.Application.Scaffolding;
using PbiUtils.Core;
using PbiUtils.Infrastructure.Models.Configuration;
using PbiUtils.Infrastructure.Models.Pbip;
using PbiUtils.Infrastructure.Projects;
using TOM = Microsoft.AnalysisServices.Tabular;
using Xunit;

namespace PbiUtils.UnitTests;

/// <summary>只操作本实例创建的离线 PBIP; 使用真实 TOM 文件序列化与工程事务.</summary>
public sealed class AuxiliaryModelConfigurationTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "pbi-auxiliary-" + Guid.NewGuid().ToString("N"));

    /// <summary>准确识别同名查询, 未获覆盖及工具许可均整批不写; 授权后回读实际计算组、分组与查询原文.</summary>
    [Fact]
    public async Task ExistingQueryAndNewTablesRequireExactApprovalAndPersistTogether()
    {
        var projectRoot = Path.Combine(root, "project");
        var entry = PbipFixture.Create(projectRoot);
        var modelFile = Path.Combine(projectRoot, "model", "model.bim");
        using (var initial = TOM.JsonSerializer.DeserializeDatabase(await File.ReadAllTextAsync(modelFile)))
        {
            initial.Model.Expressions.Add(new TOM.NamedExpression { Name = "TypeDetails", Kind = TOM.ExpressionKind.M, Expression = "123" });
            initial.Model.Expressions.Add(new TOM.NamedExpression { Name = "Unselected", Kind = TOM.ExpressionKind.M, Expression = "456" });
            var calendar = new TOM.Table { Name = "财务日历", DataCategory = "Time" };
            calendar.Columns.Add(new TOM.CalculatedTableColumn
            {
                Name = "日期键",
                SourceColumn = "[Date]",
                DataType = TOM.DataType.DateTime,
                IsKey = true
            });
            calendar.Partitions.Add(new TOM.Partition
            {
                Name = calendar.Name,
                Mode = TOM.ModeType.Import,
                Source = new TOM.CalculatedPartitionSource { Expression = "CALENDAR ( DATE ( 2025, 1, 1 ), DATE ( 2025, 12, 31 ) )" }
            });
            initial.Model.Tables.Add(calendar);
            await File.WriteAllTextAsync(modelFile, TOM.JsonSerializer.SerializeDatabase(initial));
        }
        var reader = new ProjectReader();
        var baseline = await reader.ReadAsync(entry, default);
        Assert.Equal("TypeDetails", Assert.Single(baseline.Model.ExistingAuxiliaryIds!));
        var original = await File.ReadAllBytesAsync(modelFile);
        using var compiler = new ModelConfigurationCompiler();
        using var workspace = new ChangeWorkspace(Path.Combine(root, "user"));
        using var edits = new ModelEditService(reader, workspace);
        edits.Select(baseline);
        var selected = ScaffoldTemplateQueries.All.Select(query => query.Id).ToArray();
        var groups = new Dictionary<string, string>(StringComparer.Ordinal) { ["TypeDetails"] = "My group", ["Hour24"] = "" };
        var markers = new DwmqhyMarkers(".period", ".start", ".end");
        var request = new ModelConfigurationRequest(TemplateQueries: selected, TemplateQueryGroups: groups, UnitMarker: ".revenue",
            DwmqhyMarkers: markers, DwmqhyDate: new("财务日历", "日期键"), CalculationGroupPrecedences: new() { ["Unit"] = 17, ["DWMQHY"] = 42 });
        var unapproved = await compiler.PrepareAsync(request, baseline, default);
        var refusal = await Assert.ThrowsAsync<AppException>(() => edits.EditConfigurationAndSaveAsync(unapproved, default));
        Assert.Equal("CONFIGURATION_AUXILIARY_REPLACEMENT_APPROVAL_REQUIRED", refusal.Code);
        Assert.Equal(original, await File.ReadAllBytesAsync(modelFile));
        Assert.False(edits.HasPendingChanges);

        var prepared = await compiler.PrepareAsync(request with { AllowAuxiliaryReplacement = true }, baseline, default);
        Assert.NotEqual(unapproved.Value, prepared.Value);
        var changedMarker = await compiler.PrepareAsync(request with { AllowAuxiliaryReplacement = true, UnitMarker = ".other" }, baseline, default);
        Assert.NotEqual(changedMarker.Value, prepared.Value);
        var changedDwmqhyMarker = await compiler.PrepareAsync(request with
        {
            AllowAuxiliaryReplacement = true,
            DwmqhyMarkers = markers with { EndDate = ".finish" }
        }, baseline, default);
        Assert.NotEqual(changedDwmqhyMarker.Value, prepared.Value);
        var changedDate = await compiler.PrepareAsync(request with
        {
            AllowAuxiliaryReplacement = true,
            DwmqhyDate = new("财务日历", "另一个日期键")
        }, baseline, default);
        Assert.NotEqual(changedDate.Value, prepared.Value);
        var changedPrecedence = await compiler.PrepareAsync(request with
        {
            AllowAuxiliaryReplacement = true,
            CalculationGroupPrecedences = new() { ["Unit"] = 17, ["DWMQHY"] = 43 }
        }, baseline, default);
        Assert.NotEqual(changedPrecedence.Value, prepared.Value);
        groups["TypeDetails"] = "Changed after preparation";
        selected[0] = "Changed after preparation";
        var denyPlan = await compiler.PrepareAsync(prepared.Configuration!.Request, baseline, default);
        var rejected = await Assert.ThrowsAsync<AppException>(() => edits.EditConfigurationAndSaveAsync(denyPlan, default,
            toolWrite: ("deny-run", new ToolWritePolicy((_, _) => Task.FromResult(false)))));
        Assert.Equal("CANCELLED", rejected.Code);
        Assert.Equal(original, await File.ReadAllBytesAsync(modelFile));
        Assert.False(edits.HasPendingChanges);

        ToolWriteProposal? proposal = null;
        var saved = await edits.EditConfigurationAndSaveAsync(prepared, default, beforeCommit: token => compiler.VerifyAsync(prepared, token),
            toolWrite: ("accepted-run", new ToolWritePolicy((value, _) => { proposal = value; return Task.FromResult(true); })));
        Assert.NotNull(proposal);
        Assert.Equal("accepted-run", proposal.RunId);
        Assert.Equal(baseline.BaselineId, proposal.BaselineId);
        Assert.Equal(prepared.Value, proposal.Request.Value);
        Assert.False(saved.HasPendingChanges);
        var actual = await reader.ReadAsync(entry, default);
        Assert.Equal(saved.BaselineId, actual.BaselineId);
        Assert.Equal(ScaffoldTemplateQueries.All.Select(item => item.Id), actual.Model.ExistingAuxiliaryIds);

        using var persisted = TOM.JsonSerializer.DeserializeDatabase(await File.ReadAllTextAsync(modelFile));
        var definition = Assert.Single(proposal.Changes, change => change.Property == "definition");
        Assert.Equal(ModelConfigurationReadback.Fingerprint(persisted), definition.After);
        Assert.Equal("456", persisted.Model.Expressions["Unselected"].Expression);
        Assert.Equal("My group", persisted.Model.Expressions["TypeDetails"].QueryGroup.Folder);
        Assert.Equal(ScaffoldTemplateQueries.All.Single(item => item.Id == "TypeDetails").Expression.ReplaceLineEndings("\n"),
            persisted.Model.Expressions["TypeDetails"].Expression.ReplaceLineEndings("\n"));
        Assert.Null(Assert.Single(persisted.Model.Tables["Hour24"].Partitions).QueryGroup);
        Assert.Equal(4, persisted.Model.Tables["Unit"].CalculationGroup.CalculationItems.Count);
        Assert.Equal(17, persisted.Model.Tables["Unit"].CalculationGroup.Precedence);
        var amount = persisted.Model.Tables["Unit"].CalculationGroup.CalculationItems["万"];
        Assert.Contains("\".revenue\"", amount.Expression, StringComparison.Ordinal);
        Assert.Contains("\".revenue\"", amount.FormatStringDefinition.Expression, StringComparison.Ordinal);
        Assert.True(persisted.Model.DiscourageImplicitMeasures);
        var dwmqhy = persisted.Model.Tables["DWMQHY"];
        Assert.Equal(51, dwmqhy.CalculationGroup.CalculationItems.Count);
        Assert.Equal(42, dwmqhy.CalculationGroup.Precedence);
        Assert.Contains("'财务日历'[日期键]", dwmqhy.CalculationGroup.CalculationItems["YTD"].Expression, StringComparison.Ordinal);
        Assert.Contains("""SEARCH ( ".period", MeasureName, 1, 0 )""", dwmqhy.CalculationGroup.CalculationItems["YTD"].Expression, StringComparison.Ordinal);
        Assert.Contains("""SEARCH ( ".start", MeasureName, 1, 0 )""", dwmqhy.CalculationGroup.CalculationItems["YTD"].Expression, StringComparison.Ordinal);
        Assert.Contains("""SEARCH ( ".end", MeasureName, 1, 0 )""", dwmqhy.CalculationGroup.CalculationItems["YTD"].Expression, StringComparison.Ordinal);
        Assert.Same(dwmqhy.Columns["期间排序"], dwmqhy.Columns["期间"].SortByColumn);
        Assert.Null(persisted.Model.Tables.Find("G03_P60_DWMQHY_Dim"));

        ModelConfigurationOwnership.SetRoles(persisted.Model, new(1, new() { ["Hour24"] = "sample-helper" }, false, []));
        await File.WriteAllTextAsync(modelFile, TOM.JsonSerializer.SerializeDatabase(persisted));
        var updated = await reader.ReadAsync(entry, default);
        edits.Select(updated);
        var regroup = await compiler.PrepareAsync(new(TemplateQueries: ["Hour24"], TemplateQueryGroups: new() { ["Hour24"] = "Business" },
            AllowAuxiliaryReplacement: true), updated, default);
        await edits.EditConfigurationAndSaveAsync(regroup, default, beforeCommit: token => compiler.VerifyAsync(regroup, token));
        using var regrouped = TOM.JsonSerializer.DeserializeDatabase(await File.ReadAllTextAsync(modelFile));
        Assert.Equal("Business", Assert.Single(regrouped.Model.Tables["Hour24"].Partitions).QueryGroup.Folder);
        Assert.Equal("sample-helper", ModelConfigurationOwnership.ReadRoles(regrouped.Model).Roles["Hour24"]);
    }

    /// <summary>整表替换覆盖不兼容的普通 Unit 表. 外部关系或度量依赖旧列时整批拒绝, 原文件保持完整.</summary>
    /// <param name="dependency">是否构造未选中销售表对旧 Unit 列的关系或 DAX 引用.</param>
    [Theory]
    [InlineData("none")]
    [InlineData("relationship")]
    [InlineData("measure")]
    public async Task WholeTableOverwriteReplacesOriginalColumnsWithoutCascadingIntoOtherTables(string dependency)
    {
        var projectRoot = Path.Combine(root, "project");
        var entry = PbipFixture.Create(projectRoot);
        var modelFile = Path.Combine(projectRoot, "model", "model.bim");
        using (var initial = TOM.JsonSerializer.DeserializeDatabase(await File.ReadAllTextAsync(modelFile)))
        {
            var old = new TOM.Table { Name = "Unit" };
            old.Columns.Add(new TOM.DataColumn { Name = "LegacyKey", SourceColumn = "LegacyKey", DataType = TOM.DataType.Int64 });
            old.Columns.Add(new TOM.CalculatedColumn { Name = "LegacyValue", Expression = "[LegacyKey] * 10", DataType = TOM.DataType.Int64 });
            old.Partitions.Add(new TOM.Partition
            {
                Name = "Original",
                Mode = TOM.ModeType.Import,
                Source = new TOM.MPartitionSource { Expression = """#table({"LegacyKey"}, {{1}})""" }
            });
            initial.Model.Tables.Add(old);
            ModelConfigurationOwnership.SetRoles(initial.Model, new(1,
                new() { ["Unit"] = "calendar", ["销售"] = "sample-direct" }, false, []));
            if (dependency == "relationship")
            {
                var sales = initial.Model.Tables["销售"];
                sales.Columns.Add(new TOM.DataColumn { Name = "UnitKey", SourceColumn = "UnitKey", DataType = TOM.DataType.Int64 });
                initial.Model.Relationships.Add(new TOM.SingleColumnRelationship
                {
                    Name = "SalesUnit",
                    FromColumn = sales.Columns["UnitKey"],
                    ToColumn = old.Columns["LegacyKey"]
                });
            }
            else if (dependency == "measure") initial.Model.Tables["销售"].Measures["销售额"].Expression = "SUM ( 'Unit'[LegacyKey] )";
            await File.WriteAllTextAsync(modelFile, TOM.JsonSerializer.SerializeDatabase(initial));
        }
        var before = await File.ReadAllBytesAsync(modelFile);
        var reader = new ProjectReader();
        var baseline = await reader.ReadAsync(entry, default);
        Assert.Equal("Unit", Assert.Single(baseline.Model.ExistingAuxiliaryIds!));
        using var compiler = new ModelConfigurationCompiler();
        using var workspace = new ChangeWorkspace(Path.Combine(root, "user"));
        using var edits = new ModelEditService(reader, workspace);
        edits.Select(baseline);
        var request = new ModelConfigurationRequest(TemplateQueries: ["TypeDetails", "Unit"]);
        if (dependency == "none")
        {
            var denied = await compiler.PrepareAsync(request, baseline, default);
            var refusal = await Assert.ThrowsAsync<AppException>(() => edits.EditConfigurationAndSaveAsync(denied, default));
            Assert.Equal("CONFIGURATION_AUXILIARY_REPLACEMENT_APPROVAL_REQUIRED", refusal.Code);
            Assert.Equal(before, await File.ReadAllBytesAsync(modelFile));
            Assert.False(edits.HasPendingChanges);
        }

        var prepared = await compiler.PrepareAsync(request with { AllowAuxiliaryReplacement = true }, baseline, default);
        var authorizations = 0;
        var policy = new ToolWritePolicy((proposal, _) =>
        {
            Assert.Equal(baseline.BaselineId, proposal.BaselineId);
            Assert.Equal(prepared.Value, proposal.Request.Value);
            authorizations++;
            return Task.FromResult(true);
        });
        var application = edits.EditConfigurationAndSaveAsync(prepared, default,
            beforeCommit: token => compiler.VerifyAsync(prepared, token), toolWrite: ("replace-unit", policy));
        if (dependency != "none")
        {
            Assert.Equal("CONFIGURATION_AUXILIARY_CONFLICT", (await Assert.ThrowsAsync<AppException>(() => application)).Code);
            Assert.Equal(0, authorizations);
            Assert.False(edits.HasPendingChanges);
            Assert.Equal(before, await File.ReadAllBytesAsync(modelFile));
            using var original = TOM.JsonSerializer.DeserializeDatabase(await File.ReadAllTextAsync(modelFile));
            if (dependency == "relationship")
            {
                var relationship = Assert.IsType<TOM.SingleColumnRelationship>(Assert.Single(original.Model.Relationships));
                Assert.Same(original.Model.Tables["Unit"].Columns["LegacyKey"], relationship.ToColumn);
                Assert.Same(original.Model.Tables["销售"].Columns["UnitKey"], relationship.FromColumn);
            }
            else Assert.Equal("SUM ( 'Unit'[LegacyKey] )", original.Model.Tables["销售"].Measures["销售额"].Expression);
            return;
        }

        var saved = await application;
        Assert.Equal(1, authorizations);
        Assert.Equal(saved.BaselineId, (await reader.ReadAsync(entry, default)).BaselineId);
        using var actual = TOM.JsonSerializer.DeserializeDatabase(await File.ReadAllTextAsync(modelFile));
        var table = actual.Model.Tables["Unit"];
        Assert.False(table.Columns.ContainsName("LegacyKey"));
        Assert.False(table.Columns.ContainsName("LegacyValue"));
        Assert.IsType<TOM.CalculationGroupSource>(Assert.Single(table.Partitions).Source);
        Assert.Equal(4, table.CalculationGroup.CalculationItems.Count);
        Assert.True(actual.Model.Expressions.ContainsName("TypeDetails"));
        Assert.Equal("原说明", actual.Model.Tables["销售"].Description);
        var remainingRoles = ModelConfigurationOwnership.ReadRoles(actual.Model).Roles;
        Assert.Equal("sample-direct", Assert.Single(remainingRoles).Value);
        Assert.False(remainingRoles.ContainsKey("Unit"));

        // 已有计算组也按本次模板完整替换, 不能把原自定义项拼进结果.
        table.CalculationGroup.CalculationItems.Add(new TOM.CalculationItem { Name = "原自定义计算项", Expression = "99", Ordinal = 4 });
        await File.WriteAllTextAsync(modelFile, TOM.JsonSerializer.SerializeDatabase(actual));
        var modified = await reader.ReadAsync(entry, default);
        edits.Select(modified);
        var replaceGroup = await compiler.PrepareAsync(new(TemplateQueries: ["Unit"], AllowAuxiliaryReplacement: true), modified, default);
        var next = await edits.EditConfigurationAndSaveAsync(replaceGroup, default, beforeCommit: token => compiler.VerifyAsync(replaceGroup, token),
            toolWrite: ("replace-group", ToolWritePolicy.AuthenticatedMcp));
        Assert.Equal(next.BaselineId, (await reader.ReadAsync(entry, default)).BaselineId);
        using var restored = TOM.JsonSerializer.DeserializeDatabase(await File.ReadAllTextAsync(modelFile));
        var items = restored.Model.Tables["Unit"].CalculationGroup.CalculationItems;
        Assert.False(items.ContainsName("原自定义计算项"));
        Assert.Equal(4, items.Count);
    }

    /// <summary>覆盖确认绑定授权时的实际原模型; 并发文件修改不得被原批次覆盖.</summary>
    [Fact]
    public async Task ConcurrentChangeWhileAuthorizingPreventsTheEntireBatch()
    {
        var projectRoot = Path.Combine(root, "project");
        var entry = PbipFixture.Create(projectRoot);
        var modelFile = Path.Combine(projectRoot, "model", "model.bim");
        var reader = new ProjectReader();
        var baseline = await reader.ReadAsync(entry, default);
        using var compiler = new ModelConfigurationCompiler();
        using var workspace = new ChangeWorkspace(Path.Combine(root, "user"));
        using var edits = new ModelEditService(reader, workspace);
        edits.Select(baseline);
        var prepared = await compiler.PrepareAsync(new(TemplateQueries: ["Hour24", "TypeDetails"]), baseline, default);
        var policy = new ToolWritePolicy(async (_, token) =>
        {
            using var external = TOM.JsonSerializer.DeserializeDatabase(await File.ReadAllTextAsync(modelFile, token));
            external.Model.Tables["销售"].Description = "external";
            await File.WriteAllTextAsync(modelFile, TOM.JsonSerializer.SerializeDatabase(external), token);
            return true;
        });
        var error = await Assert.ThrowsAsync<AppException>(() => edits.EditConfigurationAndSaveAsync(prepared, default, toolWrite: ("stale", policy)));
        Assert.Equal("WRITE_AUTHORIZATION_INVALID", error.Code);
        var actual = await reader.ReadAsync(entry, default);
        Assert.Empty(actual.Model.ExistingAuxiliaryIds!);
        Assert.Equal("external", Assert.Single(actual.Model.Tables).Description);
        Assert.False(edits.HasPendingChanges);
    }

    /// <summary>拒绝空选、未知或重复 ID、给未选项分组、越段请求及无选择的覆盖权限.</summary>
    [Fact]
    public void InvalidOrCrossSectionSelectionsAreRejectedBeforePreparation()
    {
        ModelConfigurationRequest[] invalid =
        [
            new(TemplateQueries: []), new(TemplateQueries: ["Other"]), new(TemplateQueries: ["Unit", "Unit"]),
            new(TemplateQueries: ["Hour24"], TemplateQueryGroups: new() { ["TypeDetails"] = "unselected" }),
            new(TemplateQueries: ["Hour24"], Measures: []), new(AllowAuxiliaryReplacement: true),
            new(TemplateQueries: ["Unit"], DwmqhyMarkers: new(".period", ".start", ".end")),
            new(DwmqhyMarkers: new(".period", ".start", ".end")),
            new(TemplateQueries: ["Unit"], DwmqhyDate: new("Calendar", "Dates")),
            new(DwmqhyDate: new("Calendar", "Dates")),
            new(TemplateQueries: ["Unit"], CalculationGroupPrecedences: new() { ["DWMQHY"] = 60 }),
            new(TemplateQueries: ["Hour24"], CalculationGroupPrecedences: new() { ["Hour24"] = 0 }),
            new(TemplateQueries: ["Unit"], CalculationGroupPrecedences: new() { ["unit"] = 0 }),
            new(CalculationGroupPrecedences: new() { ["Unit"] = 0 })
        ];
        foreach (var request in invalid)
            Assert.Equal("INVALID_SCAFFOLD_REQUEST", Assert.Throws<AppException>(() => ModelConfigurationValidation.Validate(request)).Code);
    }

    /// <summary>清理本实例创建的独立测试目录.</summary>
    public void Dispose() { if (Directory.Exists(root)) Directory.Delete(root, true); }
}
