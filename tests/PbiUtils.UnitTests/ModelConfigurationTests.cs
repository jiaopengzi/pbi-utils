// FilePath    : pbi-utils\tests\PbiUtils.UnitTests\ModelConfigurationTests.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 真实 PBIP 的持续配置、文件归属、整批失败与大数据保存边界.

using PbiUtils.Infrastructure.Projects;
using PbiUtils.Infrastructure.Models.Pbip;
using PbiUtils.Application.Models.Editing;
using PbiUtils.Infrastructure.Udf.Model;
using PbiUtils.Infrastructure.Models.Configuration;
using PbiUtils.Infrastructure.Models;
using PbiUtils.Infrastructure.Calendar;
using PbiUtils.Application.Models.Configuration;
using PbiUtils.Application.Calendar.TimeIntelligence;
using PbiUtils.Application.Calendar;
using PbiUtils.Application;
using PbiUtils.Infrastructure;
using PbiUtils.Application.Scaffolding;
using PbiUtils.Infrastructure.Scaffolding;
using PbiUtils.Core;
using TOM = Microsoft.AnalysisServices.Tabular;
using PbiUtils.Application.Udf;
using System.Text.Json;
using Xunit;

namespace PbiUtils.UnitTests;

public sealed class ModelConfigurationTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "pbi-configuration-" + Guid.NewGuid().ToString("N"));
    private static readonly string[] AliasColumns = ["日期", "Dates", "Year", "Month"];
    private static readonly string[] MixedColumns = ["C01_Dates", "C34_Year", "C14_Month"];
    private static readonly string[] NewColumns = ["Dates", "Month", "Year"];

    /// <summary>整批后项冲突不会留下前项, 空段不删除; 模板度量的明确后续请求覆盖人工更改.</summary>
    [Fact]
    public async Task ConflictsAndNullSectionsPreserveActualProject()
    {
        var entry = PbipFixture.Create(Path.Combine(root, "project"));
        var reader = new ProjectReader();
        var snapshot = await reader.ReadAsync(entry, default);
        using var compiler = new ModelConfigurationCompiler();
        var source = File.ReadAllBytes(Path.Combine(root, "project", "model", "model.bim"));
        var collision = new ModelConfigurationRequest(Measures: [new("new-first", "value", "Uncategorized", true, "", "")], Calendar: new("simple", 2024, 2024, "销售"));
        Assert.Equal("CONFIGURATION_OBJECT_CONFLICT", (await Assert.ThrowsAsync<AppException>(() => compiler.PrepareAsync(collision, snapshot, default))).Code);
        Assert.Equal(source, File.ReadAllBytes(Path.Combine(root, "project", "model", "model.bim")));
        using var workspace = new ChangeWorkspace(Path.Combine(root, "user"));
        using var edits = new ModelEditService(reader, workspace); edits.Select(snapshot);

        var prepared = await compiler.PrepareAsync(new(Measures: [new("owned", "v1", "Uncategorized", true, "", "")]), snapshot, default);
        snapshot = await edits.EditConfigurationAndSaveAsync(prepared, default);
        var empty = await compiler.PrepareAsync(new(), snapshot, default);
        var saved = await edits.EditConfigurationAndSaveAsync(empty, default, () => throw new InvalidOperationException("empty commit"));
        compiler.Release(empty);
        Assert.Equal(snapshot.BaselineId, saved.BaselineId);
        Assert.Contains(saved.Model.Measures, measure => measure.Name == "owned");
        var modelFile = Path.Combine(root, "project", "model", "model.bim");
        using (var db = TOM.JsonSerializer.DeserializeDatabase(File.ReadAllText(modelFile)))
        {
            db.Model.Tables["Measure"].Measures["owned"].Expression = "\"manual\"";
            File.WriteAllText(modelFile, TOM.JsonSerializer.SerializeDatabase(db));
        }
        snapshot = await reader.ReadAsync(entry, default);
        edits.Select(snapshot);
        var overwrite = await compiler.PrepareAsync(new(Measures: [new("owned", "v2", "Uncategorized", true, "", "")]), snapshot, default);
        snapshot = await edits.EditConfigurationAndSaveAsync(overwrite, default, beforeCommit: token => compiler.VerifyAsync(overwrite, token));
        Assert.Equal("\n\"v2\"", snapshot.Model.Measures.Single(measure => measure.Name == "owned").Expression);
    }

    /// <summary>离线工程显式替换日期表后, 重新读取实际文件核验日期源与原列身份; 缺少 dates 键和非导入分区不得覆盖.</summary>
    [Theory]
    [InlineData(TOM.ModeType.Import, false)]
    [InlineData(TOM.ModeType.Import, true)]
    [InlineData(TOM.ModeType.DirectQuery, false)]
    public async Task OfflineCalendarReplacementRequiresApprovalAndPreservesExistingKeys(TOM.ModeType mode, bool hasFactColumn)
    {
        var entry = PbipFixture.Create(Path.Combine(root, "project"));
        var modelFile = Path.Combine(root, "project", "model", "model.bim");
        const string keyLineage = "a5452b35-b398-41dd-a715-a27a90800045";
        const string partitionName = "Original date query";
        using (var database = TOM.JsonSerializer.DeserializeDatabase(await File.ReadAllTextAsync(modelFile)))
        {
            var table = new TOM.Table { Name = "Calendar", Description = "业务日期表", DataCategory = hasFactColumn ? null : "Time" };
            table.Columns.Add(new TOM.DataColumn { Name = hasFactColumn ? "Date" : "dates", SourceColumn = "dates", DataType = TOM.DataType.DateTime, IsKey = !hasFactColumn, LineageTag = keyLineage });
            table.Columns.Add(new TOM.DataColumn { Name = "Year", SourceColumn = "Year", DataType = TOM.DataType.Int64 });
            if (hasFactColumn) table.Columns.Add(new TOM.DataColumn { Name = "Amount", SourceColumn = "Amount", DataType = TOM.DataType.Double });
            var expression = hasFactColumn ? """#table({"dates", "Year", "Amount"}, {{#date(2024, 1, 1), 2024, 100}})"""
                : """#table({"dates", "Year"}, {{#date(2024, 1, 1), 2024}})""";
            table.Partitions.Add(new TOM.Partition
            {
                Name = partitionName,
                Mode = mode,
                Source = new TOM.MPartitionSource { Expression = expression }
            });
            database.Model.Tables.Add(table);
            await File.WriteAllTextAsync(modelFile, TOM.JsonSerializer.SerializeDatabase(database));
        }

        var reader = new ProjectReader();
        var snapshot = await reader.ReadAsync(entry, default);
        var source = await File.ReadAllBytesAsync(modelFile);
        var request = new ModelConfigurationRequest(Calendar: new("simple", 2025, 2025, Fields: ["Dates", "Year"], NumberedColumns: true));
        using var compiler = new ModelConfigurationCompiler();
        var capability = snapshot.Model.Tables.Single(table => table.Name == "Calendar").CalendarCapability;
        if (hasFactColumn || mode != TOM.ModeType.Import)
        {
            Assert.Null(capability?.OutputColumns);
            var conflict = await Assert.ThrowsAsync<AppException>(() => compiler.PrepareAsync(request with { AllowCalendarReplacement = true }, snapshot, default));
            Assert.Equal("CONFIGURATION_OBJECT_CONFLICT", conflict.Code);
            Assert.Equal(source, await File.ReadAllBytesAsync(modelFile));
            return;
        }

        Assert.Equal("replace", capability?.Mode);
        var approval = await Assert.ThrowsAsync<AppException>(() => compiler.PrepareAsync(request, snapshot, default));
        Assert.Equal("CONFIGURATION_CALENDAR_REPLACEMENT_REQUIRED", approval.Code);
        Assert.Equal(source, await File.ReadAllBytesAsync(modelFile));
        var prepared = await compiler.PrepareAsync(request with { AllowCalendarReplacement = true }, snapshot, default);
        var output = Assert.Single(prepared.Configuration!.CalendarOutputs);
        Assert.Equal(source, await File.ReadAllBytesAsync(modelFile));

        using var workspace = new ChangeWorkspace(Path.Combine(root, "user"));
        using var edits = new ModelEditService(reader, workspace);
        edits.Select(snapshot);
        var saved = await edits.EditConfigurationAndSaveAsync(prepared, default, beforeCommit: token => compiler.VerifyAsync(prepared, token));
        Assert.False(saved.HasPendingChanges);
        Assert.Null(saved.SaveResult);
        Assert.Contains("当前 PBIP 文件已保存", saved.Warnings);
        Assert.NotEqual(snapshot.BaselineId, saved.BaselineId);
        var observed = await reader.ReadAsync(entry, default);
        Assert.Equal(saved.BaselineId, observed.BaselineId);
        Assert.Equal("existing", observed.Model.Tables.Single(table => table.Name == "Calendar").CalendarCapability?.Mode);

        using var persisted = TOM.JsonSerializer.DeserializeDatabase(await File.ReadAllTextAsync(modelFile));
        var calendar = persisted.Model.Tables["Calendar"];
        Assert.Equal("业务日期表", calendar.Description);
        Assert.Equal("Time", calendar.DataCategory);
        Assert.True(calendar.Columns["dates"].IsKey);
        Assert.Equal(keyLineage, calendar.Columns["dates"].LineageTag);
        Assert.Equal(2025, ScaffoldCalendarWriter.ReadOptions(calendar).StartYear);
        Assert.True(ScaffoldCalendarWriter.IsSelfContained(calendar));
        var partition = Assert.Single(calendar.Partitions);
        Assert.Equal(partitionName, partition.Name);
        Assert.Equal(TOM.ModeType.Import, partition.Mode);
        var invocation = Assert.IsType<TOM.MPartitionSource>(partition.Source).Expression;
        Assert.Equal(output.Function!.InvocationHash, CalendarProgramPlanner.CodeHash(invocation));
        Assert.Equal(output.Function.DefinitionHash, CalendarProgramPlanner.CodeHash(persisted.Model.Expressions[output.Function.FunctionName].Expression));
    }

    /// <summary>预览人工修改后的日期表接管, 核实默认及显式编号下的源列、关系和预览代码.</summary>
    /// <param name="removeAll">解除全部冲突关系, 否则重绑月份标签并解除其余冲突.</param>
    /// <param name="numbered">本次覆盖是否使用编号, null 表示使用默认规则.</param>
    [Theory]
    [InlineData(true, null)]
    [InlineData(false, null)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task SampleCalendarPreviewMatchesExplicitReplacement(bool removeAll, bool? numbered)
    {
        var (entry, definition) = CreateCalendarProject(Path.Combine(root, "project"));
        var reader = new ProjectReader();
        var snapshot = await reader.ReadAsync(entry, default);
        using var original = TOM.TmdlSerializer.DeserializeDatabaseFromFolder(definition);
        var calendar = original.Model.Tables["Calendar"];
        var capability = Assert.Single(snapshot.Model.Tables, table => table.Name == calendar.Name).CalendarCapability!;
        Assert.Equal("replace", capability.Mode);
        Assert.Equal("dates", Assert.Single(capability.OutputColumns!).Name);
        var options = new ScaffoldCalendarOptions("full", 2022, 2026, calendar.Name, Fields: [.. ScaffoldCalendarFields.Recommended], NumberedColumns: numbered);
        var preview = CalendarProgramPlanner.Preview(original, options, "zh-cn", default, previewReplacement: true);
        Assert.Equal("PbiUtilsCalendar", preview.FunctionName);
        var request = new ModelConfigurationRequest(Calendar: options);
        using var compiler = new ModelConfigurationCompiler();
        var denied = await Assert.ThrowsAsync<AppException>(() => compiler.PrepareAsync(request, snapshot, default));
        Assert.Equal("CONFIGURATION_CALENDAR_REPLACEMENT_REQUIRED", denied.Code);
        var before = snapshot.BaselineId;
        var blocked = await Assert.ThrowsAsync<AppException>(() => compiler.PrepareAsync(request with { AllowCalendarReplacement = true }, snapshot, default));
        Assert.Equal("CONFIGURATION_CALENDAR_RELATIONSHIPS_IN_USE", blocked.Code);
        var links = original.Model.Relationships.OfType<TOM.SingleColumnRelationship>()
            .Where(link => link.FromTable == calendar && link.FromColumn != calendar.Columns["dates"]).ToArray();
        Assert.Equal(["FY00", "HalfOfYearEN", "MonthM", "QuarterQ"], links.Select(link => link.FromColumn.Name).Order(StringComparer.Ordinal));
        Assert.Equal(links.Length, preview.RelationshipConflicts.Count);
        foreach (var link in links)
        {
            Assert.Contains($"{link.Name}: {link.FromTable.Name}[{link.FromColumn.Name}] → {link.ToTable.Name}[{link.ToColumn.Name}]", blocked.Message, StringComparison.Ordinal);
            var conflict = Assert.Single(preview.RelationshipConflicts, item => item.Name == link.Name);
            Assert.Equal(TOM.TmdlSerializer.SerializeObject(link, qualifyObject: false), conflict.DefinitionTmdl);
            Assert.StartsWith("relationship ", conflict.DefinitionTmdl, StringComparison.Ordinal);
            Assert.Contains("fromColumn:", conflict.DefinitionTmdl, StringComparison.Ordinal);
            Assert.Equal(ScaffoldCalendarFields.All.Select(field => field.Id == "Dates" ? "dates" : ScaffoldCalendarFields.ColumnName(field.Id, numbered == true)), conflict.From.Candidates);
            Assert.Null(conflict.To.Candidates);
        }
        var rebound = preview.RelationshipConflicts.Single(item => item.From.Column == "MonthM");
        var target = ScaffoldCalendarFields.ColumnName("MonthM", numbered == true);
        Assert.Contains(target, rebound.From.Candidates!);
        var choices = preview.RelationshipConflicts.Select(item => item == rebound && !removeAll
            ? new CalendarRelationshipResolution(item.Name, "replace", FromColumn: target)
            : new CalendarRelationshipResolution(item.Name, "remove")).ToArray();
        var confirmed = request with { AllowCalendarReplacement = true, CalendarRelationships = choices };
        var invalid = await Assert.ThrowsAsync<AppException>(() => compiler.PrepareAsync(confirmed with
        {
            CalendarRelationships = [.. choices.Skip(1)],
        }, snapshot, default));
        Assert.Equal("INVALID_CALENDAR_RELATIONSHIPS", invalid.Code);
        Assert.Equal(before, (await reader.ReadAsync(entry, default)).BaselineId);
        var edit = await compiler.PrepareAsync(confirmed, snapshot, default);
        using var workspace = new ChangeWorkspace(Path.Combine(root, "user"));
        using var edits = new ModelEditService(reader, workspace);
        edits.Select(snapshot);
        await edits.EditConfigurationAndSaveAsync(edit, default, beforeCommit: token => compiler.VerifyAsync(edit, token));

        using var saved = TOM.TmdlSerializer.DeserializeDatabaseFromFolder(definition);
        var replaced = saved.Model.Tables[calendar.Name];
        var effective = removeAll ? options : options with { Fields = [.. ScaffoldCalendarFields.Recommended, "MonthM"] };
        var expectedPreview = CalendarProgramPlanner.Preview(original, effective, "zh-cn", default, previewReplacement: true);
        Assert.Equal(expectedPreview.FunctionExpression, saved.Model.Expressions[preview.FunctionName].Expression);
        Assert.Equal(expectedPreview.InvocationExpression, Assert.IsType<TOM.MPartitionSource>(replaced.Partitions[calendar.Partitions[0].Name].Source).Expression);
        Assert.True(replaced.Columns["dates"].IsKey);
        Assert.True(ScaffoldCalendarWriter.IsSelfContained(replaced));
        var expectedNames = ScaffoldCalendarFields.Resolve(effective).Select(column => column.Field == "Dates" ? "dates" : column.Name);
        Assert.Equal(expectedNames.Order(StringComparer.Ordinal), replaced.Columns.OfType<TOM.DataColumn>().Select(column => column.Name).Order(StringComparer.Ordinal));
        Assert.Equal(calendar.Columns["dates"].LineageTag, replaced.Columns["dates"].LineageTag);
        Assert.Same(replaced.Columns["dates"], Assert.IsType<TOM.SingleColumnRelationship>(saved.Model.Relationships["OrderDate"]).ToColumn);
        foreach (var relationship in original.Model.Relationships.OfType<TOM.SingleColumnRelationship>())
        {
            var choice = choices.SingleOrDefault(item => item.Name == relationship.Name);
            if (choice?.Action == "remove")
            {
                Assert.Null(saved.Model.Relationships.Find(relationship.Name));
                continue;
            }
            var actual = Assert.IsType<TOM.SingleColumnRelationship>(saved.Model.Relationships[relationship.Name]);
            if (choice is null) Assert.Equal(relationship.FromColumn.LineageTag, actual.FromColumn.LineageTag);
            else Assert.Equal(target, actual.FromColumn.Name);
            Assert.Equal(relationship.CrossFilteringBehavior, actual.CrossFilteringBehavior);
            Assert.Equal(relationship.IsActive, actual.IsActive);
            Assert.Equal(relationship.ToColumn.LineageTag, actual.ToColumn.LineageTag);
        }
    }

    /// <summary>在测试独占的 PBIP 生成真实日历与配套函数, 保留日期键关系并设置四个可分别解除的标签关系.</summary>
    /// <param name="project">当前用例新建的临时目录.</param>
    /// <returns>临时工程入口及 TMDL 定义目录. TOM 或文件错误直接使测试失败.</returns>
    private static (string Entry, string Definition) CreateCalendarProject(string project)
    {
        var entry = PbipFixture.Create(project);
        var model = Path.Combine(project, "model");
        var bim = Path.Combine(model, "model.bim");
        var definition = Path.Combine(model, "definition");
        using var database = TOM.JsonSerializer.DeserializeDatabase(File.ReadAllText(bim));
        var calendar = new TOM.Table { Name = "Calendar" };
        database.Model.Tables.Add(calendar);
        calendar.Columns.Add(new TOM.DataColumn
        {
            Name = "dates",
            SourceColumn = "dates",
            DataType = TOM.DataType.DateTime,
            IsKey = true,
            LineageTag = Guid.NewGuid().ToString()
        });
        calendar.Partitions.Add(new TOM.Partition
        {
            Name = "OriginalCalendar",
            Mode = TOM.ModeType.Import,
            Source = new TOM.MPartitionSource { Expression = "#table(type table [dates = date], {})" }
        });
        string[] labels = ["MonthM", "QuarterQ", "HalfOfYearEN", "FY00"];
        var options = new ScaffoldCalendarOptions("full", 2024, 2024, calendar.Name, Fields: ["Dates", .. labels], NumberedColumns: false);
        ScaffoldCalendarWriter.Write(calendar, options, true, null, [], [], default, replacement: CalendarTableReplacement.Read(calendar));
        ModelConfigurationOwnership.Mark(calendar, calendar.Annotations);
        // 仅表归属失效, 固定函数仍须通过独立的归属和调用核验.
        calendar.Description = "用户修改的日历";

        var sales = database.Model.Tables["销售"];
        sales.Columns.Add(new TOM.DataColumn
        {
            Name = "OrderDate",
            SourceColumn = "OrderDate",
            DataType = TOM.DataType.DateTime,
            LineageTag = Guid.NewGuid().ToString()
        });
        sales.Partitions.Add(new TOM.Partition
        {
            Name = sales.Name,
            Mode = TOM.ModeType.Import,
            Source = new TOM.MPartitionSource { Expression = "#table(type table [OrderDate = date], {})" }
        });
        database.Model.Relationships.Add(new TOM.SingleColumnRelationship
        {
            Name = "OrderDate",
            FromColumn = sales.Columns["OrderDate"],
            ToColumn = calendar.Columns["dates"]
        });
        var lookup = new TOM.Table { Name = "Labels" };
        database.Model.Tables.Add(lookup);
        lookup.Columns.Add(new TOM.DataColumn
        {
            Name = "Caption",
            SourceColumn = "Caption",
            DataType = TOM.DataType.String,
            LineageTag = Guid.NewGuid().ToString()
        });
        lookup.Partitions.Add(new TOM.Partition
        {
            Name = lookup.Name,
            Mode = TOM.ModeType.Import,
            Source = new TOM.MPartitionSource { Expression = "#table(type table [Caption = text], {})" }
        });
        foreach (var label in labels)
            database.Model.Relationships.Add(new TOM.SingleColumnRelationship
            {
                Name = "By" + label,
                FromColumn = calendar.Columns[label],
                ToColumn = lookup.Columns["Caption"],
                IsActive = label == "MonthM",
                CrossFilteringBehavior = TOM.CrossFilteringBehavior.BothDirections
            });

        TOM.TmdlSerializer.SerializeDatabaseToFolder(database, definition);
        File.Delete(bim);
        File.WriteAllText(Path.Combine(model, "definition.pbism"), """{"version":"4.2"}""");
        return (entry, definition);
    }

    /// <summary>未知同名原始 CSV 不覆盖, 已归属 CSV 外部改写后也不覆盖.</summary>
    [Fact]
    public async Task UnknownAssetAndChangedFrozenAssetAreRejected()
    {
        var entry = PbipFixture.Create(Path.Combine(root, "project"));
        var reader = new ProjectReader(); var snapshot = await reader.ReadAsync(entry, default);
        using var compiler = new ModelConfigurationCompiler();
        var file = Path.Combine(root, "project", "data", "T00_产品表.csv");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!); File.WriteAllText(file, "manual");
        var request = new ModelConfigurationRequest(Sample: new("zh-cn", 2, 1, 7, "2024-01-01", "2024-04-01", 42));
        Assert.Equal("CONFIGURATION_ASSET_CONFLICT", (await Assert.ThrowsAsync<AppException>(() => compiler.PrepareAsync(request, snapshot, default))).Code);
        Assert.Equal("manual", File.ReadAllText(file)); File.Delete(file);
        var prepared = await compiler.PrepareAsync(request, snapshot, default);
        File.WriteAllText(file, "external");
        Assert.Equal("STALE_BASELINE", (await Assert.ThrowsAsync<AppException>(() => compiler.VerifyAsync(prepared, default))).Code);
        compiler.Release(prepared);
    }

    /// <summary>Config 业务 JSON 归属跟随同一模型候选与保存, 冻结资产摘要进入完整指纹.</summary>
    [Fact]
    public async Task FrozenAssetsAreOwnedByCandidateAndPersistedModel()
    {
        Directory.CreateDirectory(Path.Combine(root, "project", "pbi-utils"));
        var entry = PbipFixture.Create(Path.Combine(root, "project", "pbip"));
        var modelFile = Path.Combine(root, "project", "pbip", "model", "model.bim");
        var reader = new ProjectReader(); var snapshot = await reader.ReadAsync(entry, default);
        using var compiler = new ModelConfigurationCompiler();
        using var workspace = new ChangeWorkspace(Path.Combine(root, "user"));
        using var edits = new ModelEditService(reader, workspace); edits.Select(snapshot);
        var prepared = await compiler.PrepareAsync(new(Measures: [new("owned", "v1", "Uncategorized", true, "", "")], MeasuresMode: "config"), snapshot, default);
        var asset = Assert.Single(prepared.Configuration!.Assets);
        Assert.Equal("pbi-utils/config.json", asset.RelativePath);
        using (var candidate = TOM.JsonSerializer.DeserializeDatabase(File.ReadAllText(modelFile)))
        {
            ModelMutation.Apply(candidate, prepared);
            Assert.Equal(asset.AfterHash, ModelConfigurationOwnership.ReadRoles(candidate.Model).Assets[asset.RelativePath]);
            var before = ModelConfigurationReadback.Fingerprint(candidate);
            var changed = ModelConfigurationOwnership.ReadRoles(candidate.Model);
            changed.Assets[asset.RelativePath] = new string('0', 64);
            ModelConfigurationOwnership.SetRoles(candidate.Model, changed);
            Assert.NotEqual(before, ModelConfigurationReadback.Fingerprint(candidate));
        }

        snapshot = await edits.EditConfigurationAndSaveAsync(prepared, default, beforeCommit: ct => compiler.VerifyAsync(prepared, ct));
        using (var saved = TOM.JsonSerializer.DeserializeDatabase(File.ReadAllText(modelFile)))
            Assert.Equal(asset.AfterHash, ModelConfigurationOwnership.ReadRoles(saved.Model).Assets[asset.RelativePath]);
        Assert.True(File.Exists(Path.Combine(root, "project", "pbi-utils", "config.json")));
        var config = Path.Combine(root, "project", asset.RelativePath);
        File.AppendAllText(config, "manual");
        var fallback = await compiler.PrepareAsync(new(Measures: [new("owned", "v2", "Uncategorized", true, "", "")], MeasuresMode: "config"), snapshot, default);
        Assert.Equal("tmdl", fallback.Configuration!.Request.MeasuresMode);
        Assert.DoesNotContain(fallback.Configuration.Assets, asset => asset.RelativePath == "pbi-utils/config.json");
        compiler.Release(fallback);
        Assert.EndsWith("manual", File.ReadAllText(config), StringComparison.Ordinal);
    }

    /// <summary>逐包安装在同一模型持久化函数归属、精确锁与原始许可, 不生成附加配置文件或重解析 latest.</summary>
    [Fact]
    public async Task SequentialPackagesPreserveLocksLicensesAndNeverResolveLatestAtCommit()
    {
        var entry = PbipFixture.Create(Path.Combine(root, "project"));
        using var runtime = new ScaffoldRuntime(Path.Combine(root, "user"));
        var provider = new TestPackages();
        using var compiler = new ModelConfigurationCompiler(new UdfDependencyResolver(provider, runtime.Local));
        var reader = new ProjectReader(); var snapshot = await reader.ReadAsync(entry, default);
        using var workspace = new ChangeWorkspace(Path.Combine(root, "user"));
        using var edits = new ModelEditService(reader, workspace); edits.Select(snapshot);

        foreach (var id in new[] { "PkgA", "PkgB" })
        {
            var prepared = await compiler.PrepareAsync(new(Udfs: [new("daxlib", id, "latest", [id + ".Answer"])], AllowCompatibilityUpgrade: true), snapshot, default);
            snapshot = await edits.EditConfigurationAndSaveAsync(prepared, default, beforeCommit: ct => compiler.VerifyAsync(prepared, ct));
        }
        Assert.Equal(2, provider.VersionRequests);
        Assert.Equal(2, snapshot.Model.Functions.Count);
        var installedLock = ReadInstalledLock();
        using (var document = JsonDocument.Parse(installedLock))
        {
            Assert.Equal(2, document.RootElement.GetProperty("packages").GetArrayLength());
            Assert.Equal(2, document.RootElement.GetProperty("functions").GetArrayLength());
        }
        var licenses = ModelConfigurationUdfLocks.Read(installedLock).Packages.SelectMany(package => package.LicenseFiles.Values).ToArray();
        Assert.Equal(2, licenses.Length);
        Assert.Contains("License-PkgA", licenses); Assert.Contains("License-PkgB", licenses);
        using (var database = TOM.JsonSerializer.DeserializeDatabase(File.ReadAllText(Path.Combine(root, "project", "model", "model.bim"))))
        {
            Assert.Contains("License-PkgA", ModelConfigurationOwnership.ReadSection(database.Model.Annotations, ModelConfigurationUdfLocks.LockSection)!.ToJsonString());
            Assert.Null(database.Model.Annotations.Find("PbiUtils.Configuration.UdfLock.v1"));
            Assert.All(database.Model.Functions, function =>
            {
                Assert.DoesNotContain(function.Annotations, annotation => annotation.Name is "PbiUtils.Configuration.v1" or "PbiUtils.Configuration.v2");
                Assert.Equal(Product.ReleaseTag, function.Annotations["PbiUtils.Version"].Value);
                Assert.Matches(@"\A[0-9a-f]{64}\z", function.Annotations["PbiUtils.UDF.SHA-256"].Value);
            });
        }
        Assert.False(Directory.Exists(Path.Combine(root, "project", "config")));
    }

    /// <summary>首次提交前失败后重试保存仍复核来源, 来源改变不绕过冻结校验也不修改文件.</summary>
    [Fact]
    public async Task SaveRetryRevalidatesFrozenSources()
    {
        var entry = PbipFixture.Create(Path.Combine(root, "project"));
        using var runtime = new ScaffoldRuntime(Path.Combine(root, "user")); var provider = new TestPackages();
        using var compiler = new ModelConfigurationCompiler(new UdfDependencyResolver(provider, runtime.Local));
        var reader = new ProjectReader(); var snapshot = await reader.ReadAsync(entry, default);
        using var workspace = new ChangeWorkspace(Path.Combine(root, "user"));
        using var edits = new ModelEditService(reader, workspace); edits.Select(snapshot);

        var prepared = await compiler.PrepareAsync(new(Udfs: [new("daxlib", "PkgA", "latest", ["PkgA.Answer"])], AllowCompatibilityUpgrade: true), snapshot, default);
        var calls = 0;
        await Assert.ThrowsAsync<IOException>(() => edits.EditConfigurationAndSaveAsync(prepared, default, beforeCommit: async ct =>
        {
            if (calls++ == 0) throw new IOException("precommit fault");
            await compiler.VerifyAsync(prepared, ct);
        }));
        Assert.True(edits.HasPendingChanges);
        provider.Changed = true;
        Assert.Equal("UDF_PACKAGE_CHANGED", (await Assert.ThrowsAsync<AppException>(() => edits.SaveAsync(default))).Code);
        Assert.Equal(2, calls);
        Assert.Equal(snapshot.BaselineId, (await reader.ReadAsync(entry, default)).BaselineId);
        await edits.DiscardAsync(default);
        Assert.False(edits.HasPendingChanges);
    }

    /// <summary>全部51期间复用同一生成器, 更新和重复提交只触及已归属对象.</summary>
    [Fact]
    public async Task FullPeriodBatchCanUpdateWithoutRecreatingObjects()
    {
        var entry = PbipFixture.Create(Path.Combine(root, "project")); var reader = new ProjectReader();
        using var compiler = new ModelConfigurationCompiler(); using var workspace = new ChangeWorkspace(Path.Combine(root, "user"));
        using var edits = new ModelEditService(reader, workspace);
        var snapshot = await reader.ReadAsync(entry, default); edits.Select(snapshot);

        var periods = new ScaffoldPeriodOptions("Dates", ScaffoldCalendar.Generate(new("simple", 2024, 2024, "Dates")).DateColumn, "销售", ["销售额"], [.. ScaffoldTimeIntelligence.Templates.Select(template => template.Id)]);
        var request = new ModelConfigurationRequest(Calendar: new("simple", 2024, 2024, "Dates"), Periods: periods);
        var prepared = await compiler.PrepareAsync(request, snapshot, default);
        snapshot = await edits.EditConfigurationAndSaveAsync(prepared, default);
        Assert.Equal(52, snapshot.Model.Measures.Count);
        prepared = await compiler.PrepareAsync(new(Periods: periods with { Folder = "updated" }), snapshot, default);
        snapshot = await edits.EditConfigurationAndSaveAsync(prepared, default);
        Assert.Equal(52, snapshot.Model.Measures.Count);
        Assert.All(snapshot.Model.Measures.Where(measure => measure.Name != "销售额"), measure => Assert.Contains("updated", measure.DisplayFolder));
        var baseline = snapshot.BaselineId;
        prepared = await compiler.PrepareAsync(new(Periods: periods with { Folder = "updated" }), snapshot, default);
        snapshot = await edits.EditConfigurationAndSaveAsync(prepared, default, () => throw new InvalidOperationException("unchanged period commit"));
        compiler.Release(prepared); Assert.Equal(baseline, snapshot.BaselineId);
    }

    /// <summary>无目录 Desktop 允许纯模型日期与受信宿主批准的 UDF 升级, 文件资产仍被禁止.</summary>
    [Fact]
    public async Task DesktopConfigurationKeepsPureModelBoundary()
    {
        var entry = PbipFixture.Create(Path.Combine(root, "project")); var snapshot = await new ProjectReader().ReadAsync(entry, default);
        snapshot = snapshot with { ProjectPath = "model://desktop-fixture", Connection = new("desktop", "fixture") };
        using var runtime = new ScaffoldRuntime(Path.Combine(root, "user")); var provider = new TestPackages();
        using var compiler = new ModelConfigurationCompiler(new UdfDependencyResolver(provider, runtime.Local));
        Assert.Equal("CONFIGURATION_ASSETS_UNSUPPORTED", (await Assert.ThrowsAsync<AppException>(() => compiler.PrepareAsync(new(Sample: new("zh-cn", 2, 1, 7, "2024-01-01", "2024-04-01", 42)), snapshot, default))).Code);
        Assert.Equal("CONFIGURATION_COMPATIBILITY_APPROVAL_REQUIRED", (await Assert.ThrowsAsync<AppException>(() => compiler.PrepareAsync(new(Udfs: [new("daxlib", "PkgA", "latest", ["PkgA.Answer"])]), snapshot, default))).Code);
        var udfPrepared = await compiler.PrepareAsync(new(Udfs: [new("daxlib", "PkgA", "latest", ["PkgA.Answer"])], AllowCompatibilityUpgrade: true), snapshot, default);
        Assert.Empty(udfPrepared.Configuration!.Assets);
        Assert.Null(udfPrepared.Configuration.AssetRoot);
        compiler.Release(udfPrepared);
        var prepared = await compiler.PrepareAsync(new(Calendar: new("full", 2024, 2024, "Dates")), snapshot, default);
        Assert.Empty(prepared.Configuration!.Assets);
        using var database = TOM.JsonSerializer.DeserializeDatabase(File.ReadAllText(Path.Combine(root, "project", "model", "model.bim")));
        ModelMutation.Apply(database, prepared);
        var source = ((TOM.MPartitionSource)database.Model.Tables["Dates"].Partitions[0].Source).Expression;
        var function = database.Model.Expressions[ScaffoldCalendarWriter.FunctionBinding(database.Model.Tables["Dates"])!.FunctionName];
        Assert.Contains("List.Dates", function.Expression); Assert.DoesNotContain("File.Contents", function.Expression);
        Assert.Contains(function.Name, source); Assert.DoesNotContain("List.Dates", source);
        Assert.Equal(ScaffoldCalendarFields.All.Count, database.Model.Tables["Dates"].Columns.Count);
        Assert.Equal(1606, database.CompatibilityLevel);
    }

    /// <summary>冻结摘要必须逐项匹配候选表的真实名称和源列, 保留别名与混合编号.</summary>
    [Theory]
    [InlineData(true, "aliases")]
    [InlineData(false, "aliases")]
    [InlineData(true, "mixed")]
    [InlineData(false, "mixed")]
    [InlineData(true, "new")]
    [InlineData(false, "new")]
    public async Task CalendarConfirmationFreezesActualColumns(bool fileBased, string scenario)
    {
        var entry = PbipFixture.Create(Path.Combine(root, "project"));
        var modelFile = Path.Combine(root, "project", "model", "model.bim");
        using var database = TOM.JsonSerializer.DeserializeDatabase(await File.ReadAllTextAsync(modelFile));
        if (scenario != "new")
        {
            var table = new TOM.Table { Name = "Dates" }; database.Model.Tables.Add(table);
            if (scenario == "aliases") table.Columns.Add(new TOM.DataColumn { Name = "日期", SourceColumn = "日期", DataType = TOM.DataType.DateTime });
            table.Columns.Add(new TOM.DataColumn { Name = "C01_Dates", SourceColumn = "C01_Dates", DataType = TOM.DataType.DateTime });
            table.Columns.Add(new TOM.DataColumn { Name = "Year", SourceColumn = "ActualYearSource", DataType = TOM.DataType.Int64 });
            ScaffoldCalendarWriter.Write(table, new("full", 2024, 2024, "Dates", Fields: ["Dates", "Year"], NumberedColumns: false), true, null, [], [], default);
            ModelConfigurationOwnership.Mark(table, table.Annotations);
            await File.WriteAllTextAsync(modelFile, TOM.JsonSerializer.SerializeDatabase(database));
        }
        var before = database.Model.Tables.Find("Dates")?.Columns.Select(column => column.Name).ToHashSet(StringComparer.Ordinal) ?? [];
        var snapshot = await new ProjectReader().ReadAsync(entry, default);
        if (!fileBased) snapshot = snapshot with { ProjectPath = "model://desktop-fixture", Connection = new("desktop", "fixture") };
        using var compiler = new ModelConfigurationCompiler();
        var options = new ScaffoldCalendarOptions("full", 2024, 2025, "Dates", Fields: ["Dates", "Year", "Month"], NumberedColumns: scenario == "mixed");
        var prepared = await compiler.PrepareAsync(new(Calendar: options), snapshot, default);
        var output = Assert.Single(prepared.Configuration!.CalendarOutputs);
        using var unchanged = database.Clone();
        ModelMutation.Apply(database, prepared);
        var actual = database.Model.Tables["Dates"].Columns.OfType<TOM.DataColumn>().ToArray();
        Assert.Equal("Dates", output.TableName);
        Assert.Equal(actual.Select(column => column.Name), output.Columns.Select(column => column.Name));
        Assert.Equal(actual.Select(column => column.SourceColumn), output.Columns.Select(column => column.SourceColumn));
        Assert.All(output.Columns, column => Assert.Equal(!before.Contains(column.Name), column.Added));
        if (scenario != "new") Assert.Equal("ActualYearSource", output.Columns.Single(column => column.Field == "Year").SourceColumn);
        if (scenario == "aliases") Assert.Equal(AliasColumns, output.Columns.Select(column => column.Name));
        if (scenario == "mixed") Assert.Equal(MixedColumns, output.Columns.Select(column => column.Name));
        if (scenario == "new") Assert.Equal(NewColumns, output.Columns.Select(column => column.Name));
        var again = await compiler.PrepareAsync(new(Calendar: options), snapshot, default);
        Assert.Equal(prepared.Value, again.Value);
        if (!fileBased && scenario != "new")
        {
            var table = snapshot.Model.Tables.Single(value => value.Name == "Dates");
            var capability = table.CalendarCapability!;
            var modified = capability.OutputColumns!.Select(column => column.Field == "Year" ? column with { SourceColumn = "DifferentFrozenSource" } : column).ToArray();
            var different = snapshot with { Model = snapshot.Model with { Tables = snapshot.Model.Tables.Select(value => value.Name == "Dates" ? value with { CalendarCapability = capability with { OutputColumns = modified } } : value).ToArray() } };
            var mismatched = await compiler.PrepareAsync(new(Calendar: options), different, default);
            Assert.NotEqual(prepared.Value, mismatched.Value);
            using var candidate = new MemoryModelDraft(snapshot, unchanged.Clone(), (_, _, _) => throw new InvalidOperationException("不得进入保存"));
            Assert.Equal("CONFIGURATION_CALENDAR_MAPPING_CHANGED", (await Assert.ThrowsAsync<AppException>(() => candidate.ApplyAsync(mismatched, default))).Code);
            Assert.False(candidate.Snapshot.HasPendingChanges);
        }
    }

    /// <summary>工具向已归属日期表写期间后, 后续日期更新不应被当成人工冲突.</summary>
    [Fact]
    public async Task PeriodMeasuresPreserveVerifiedParentOwnership()
    {
        var entry = PbipFixture.Create(Path.Combine(root, "project")); var reader = new ProjectReader();
        using var compiler = new ModelConfigurationCompiler(); using var workspace = new ChangeWorkspace(Path.Combine(root, "user"));
        using var edits = new ModelEditService(reader, workspace); var snapshot = await reader.ReadAsync(entry, default); edits.Select(snapshot);

        async Task Apply(ModelConfigurationRequest request)
        {
            var prepared = await compiler.PrepareAsync(request, snapshot, default);
            snapshot = await edits.EditConfigurationAndSaveAsync(prepared, default);
        }
        var date = ScaffoldCalendar.Generate(new("simple", 2024, 2024, "Dates")).DateColumn;
        await Apply(new(Calendar: new("simple", 2024, 2024, "Dates")));
        await Apply(new(Periods: new("Dates", date, "Dates", ["销售额"], [ScaffoldTimeIntelligence.Templates[0].Id])));
        await Apply(new(Calendar: new("simple", 2025, 2025, "Dates")));
        Assert.Contains(snapshot.Model.Measures, measure => measure.Table == "Dates");
    }

    /// <summary>不同包同名函数不得借用旧生成归属替换旧依赖的语义.</summary>
    [Fact]
    public async Task CrossPackageFunctionCollisionPreservesModelLockAndLicense()
    {
        var entry = PbipFixture.Create(Path.Combine(root, "project")); var reader = new ProjectReader();
        using var runtime = new ScaffoldRuntime(Path.Combine(root, "user"));
        using var compiler = new ModelConfigurationCompiler(new UdfDependencyResolver(new CollisionPackages(), runtime.Local));
        using var workspace = new ChangeWorkspace(Path.Combine(root, "user")); using var edits = new ModelEditService(reader, workspace);
        var snapshot = await reader.ReadAsync(entry, default); edits.Select(snapshot);

        var prepared = await compiler.PrepareAsync(new(Udfs: [new("daxlib", "PkgA", "1.0.0", ["PkgA.Caller"])], AllowCompatibilityUpgrade: true), snapshot, default);
        snapshot = await edits.EditConfigurationAndSaveAsync(prepared, default);
        var originalLock = ReadInstalledLock();
        Assert.Equal("UDF_NAME_CONFLICT", (await Assert.ThrowsAsync<AppException>(() => compiler.PrepareAsync(new(Udfs: [new("daxlib", "PkgB", "1.0.0", ["Shared.F"])]), snapshot, default))).Code);
        Assert.Equal(originalLock, ReadInstalledLock());
        Assert.Equal(snapshot.BaselineId, (await reader.ReadAsync(entry, default)).BaselineId);
        Assert.Equal("License-PkgA", Assert.Single(ModelConfigurationUdfLocks.Read(ReadInstalledLock()).Packages).LicenseFiles["LICENSE.txt"]);
        Assert.False(Directory.Exists(Path.Combine(root, "project", "config")));
    }

    /// <summary>展示模型形状相同不代表新分区或锁已落盘, 安全指纹必须识别旧文件.</summary>
    [Fact]
    public async Task ConfigurationReadbackRejectsOldPartitionAndAnnotations()
    {
        var entry = PbipFixture.Create(Path.Combine(root, "project")); var modelFile = Path.Combine(root, "project", "model", "model.bim");
        using var current = TOM.JsonSerializer.DeserializeDatabase(File.ReadAllText(modelFile));
        current.Model.Tables["销售"].Partitions.Add(new TOM.Partition { Name = "data", Mode = TOM.ModeType.Import, Source = new TOM.MPartitionSource { Expression = "#table({\"Date\"}, {{#date(2024,1,1)}})" } });
        File.WriteAllText(modelFile, TOM.JsonSerializer.SerializeDatabase(current));
        var snapshot = await new ProjectReader().ReadAsync(entry, default);
        Assert.Equal(ModelConfigurationReadback.Fingerprint(current), await ModelConfigurationReadback.FingerprintFileAsync(snapshot, default));
        using var expected = current.Clone();
        ((TOM.MPartitionSource)expected.Model.Tables["销售"].Partitions[0].Source).Expression = "#table({\"Date\"}, {{#date(2025,1,1)}})";
        Assert.Equal(JsonSerializer.Serialize(ModelSnapshotMapper.Map(current)), JsonSerializer.Serialize(ModelSnapshotMapper.Map(expected)));
        Assert.NotEqual(ModelConfigurationReadback.Fingerprint(expected), await ModelConfigurationReadback.FingerprintFileAsync(snapshot, default));
        ((TOM.MPartitionSource)expected.Model.Tables["销售"].Partitions[0].Source).Expression = ((TOM.MPartitionSource)current.Model.Tables["销售"].Partitions[0].Source).Expression;
        ModelConfigurationUdfLocks.PersistModel(expected.Model, new([], []));
        Assert.NotEqual(ModelConfigurationReadback.Fingerprint(expected), await ModelConfigurationReadback.FingerprintFileAsync(snapshot, default));
    }

    /// <summary>同来源同包完整已安装子集可切换精确tag与回退, 不重复创建函数.</summary>
    [Fact]
    public async Task CompleteInstalledPackageSubsetCanSwitchExactVersions()
    {
        var entry = PbipFixture.Create(Path.Combine(root, "project")); var reader = new ProjectReader();
        using var runtime = new ScaffoldRuntime(Path.Combine(root, "user"));
        using var compiler = new ModelConfigurationCompiler(new UdfDependencyResolver(new TestPackages(), runtime.Local));
        using var workspace = new ChangeWorkspace(Path.Combine(root, "user")); using var edits = new ModelEditService(reader, workspace);
        var snapshot = await reader.ReadAsync(entry, default); edits.Select(snapshot);

        foreach (var version in new[] { "1.0.0", "2.0.0", "1.0.0" })
        {
            var prepared = await compiler.PrepareAsync(new(Udfs: [new("daxlib", "PkgA", version, ["PkgA.Answer"])], AllowCompatibilityUpgrade: true), snapshot, default);
            snapshot = await edits.EditConfigurationAndSaveAsync(prepared, default, beforeCommit: ct => compiler.VerifyAsync(prepared, ct));
            Assert.Single(snapshot.Model.Functions);
            using var document = JsonDocument.Parse(ReadInstalledLock());
            Assert.Equal(version, document.RootElement.GetProperty("packages")[0].GetProperty("version").GetString());
        }
    }

    /// <summary>缺少旧已安装函数或其他库仍依赖旧版本时, 完整项目保持原字节.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PackageVersionSwitchRejectsPartialCoverageAndDependentLock(bool dependency)
    {
        var entry = PbipFixture.Create(Path.Combine(root, "project")); var reader = new ProjectReader();
        using var runtime = new ScaffoldRuntime(Path.Combine(root, "user")); var provider = new VersionPackages();
        using var compiler = new ModelConfigurationCompiler(new UdfDependencyResolver(provider, runtime.Local));
        using var workspace = new ChangeWorkspace(Path.Combine(root, "user")); using var edits = new ModelEditService(reader, workspace);
        var snapshot = await reader.ReadAsync(entry, default); edits.Select(snapshot);

        var selection = dependency ? new UdfSelection("daxlib", "PkgB", "1.0.0", ["PkgB.Caller"]) : new UdfSelection("daxlib", "PkgA", "1.0.0", ["PkgA.One", "PkgA.Two"]);
        var prepared = await compiler.PrepareAsync(new(Udfs: [selection], AllowCompatibilityUpgrade: true), snapshot, default);
        snapshot = await edits.EditConfigurationAndSaveAsync(prepared, default);
        var originalLock = ReadInstalledLock();
        provider.Latest = "2.0.0";
        Assert.Equal("UDF_VERSION_CONFLICT", (await Assert.ThrowsAsync<AppException>(() => compiler.PrepareAsync(new(Udfs: [new("daxlib", "PkgA", "2.0.0", ["PkgA.One"])]), snapshot, default))).Code);
        Assert.Equal(originalLock, ReadInstalledLock());
        Assert.Equal(snapshot.BaselineId, (await reader.ReadAsync(entry, default)).BaselineId);
    }

    /// <summary>远端切tag必须重解析全部已安装本地函数, 旧依赖拒绝, 无依赖同批重选可通过.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PackageVersionSwitchRequiresReparsedLocalFunctions(bool dependency)
    {
        var entry = PbipFixture.Create(Path.Combine(root, "project")); var reader = new ProjectReader();
        using var runtime = new ScaffoldRuntime(Path.Combine(root, "user")); var provider = new VersionPackages();
        using var compiler = new ModelConfigurationCompiler(new UdfDependencyResolver(provider, runtime.Local));
        using var workspace = new ChangeWorkspace(Path.Combine(root, "user")); using var edits = new ModelEditService(reader, workspace);
        var snapshot = await reader.ReadAsync(entry, default); edits.Select(snapshot);

        var local = await runtime.Local.CreateAsync(new(1, "Local.Caller", "1.0.0", "function 'Local.Caller' =\n\t\t" + (dependency ? "() => PkgA.One()" : "() => 42"), "caller",
            dependency ? [new("daxlib", "PkgA", "1.0.0", "PkgA.One")] : []), default);
        var localSelection = new UdfSelection("local", local.Id, local.Definition.Version, [local.Definition.Name], Baseline: local.Baseline);
        var prepared = await compiler.PrepareAsync(new(Udfs: [new("daxlib", "PkgA", "1.0.0", ["PkgA.One"]), localSelection], AllowCompatibilityUpgrade: true), snapshot, default);
        snapshot = await edits.EditConfigurationAndSaveAsync(prepared, default);
        var originalLock = ReadInstalledLock();
        provider.Latest = "2.0.0";
        var remote = new UdfSelection("daxlib", "PkgA", "2.0.0", ["PkgA.One"]);
        Assert.Equal("UDF_VERSION_CONFLICT", (await Assert.ThrowsAsync<AppException>(() => compiler.PrepareAsync(new(Udfs: [remote]), snapshot, default))).Code);
        Assert.Equal(originalLock, ReadInstalledLock());
        Assert.Equal(snapshot.BaselineId, (await reader.ReadAsync(entry, default)).BaselineId);
        Assert.False(Directory.Exists(Path.Combine(root, "project", "config")));
        if (dependency)
        {
            Assert.Equal("UDF_VERSION_CONFLICT", (await Assert.ThrowsAsync<AppException>(() => compiler.PrepareAsync(new(Udfs: [remote, localSelection]), snapshot, default))).Code);
            Assert.Equal(originalLock, ReadInstalledLock());
        }
        else
        {
            prepared = await compiler.PrepareAsync(new(Udfs: [remote, localSelection]), snapshot, default);
            snapshot = await edits.EditConfigurationAndSaveAsync(prepared, default, beforeCommit: ct => compiler.VerifyAsync(prepared, ct));
            Assert.Equal(2, snapshot.Model.Functions.Count);
            using var document = JsonDocument.Parse(ReadInstalledLock());
            Assert.Equal("2.0.0", document.RootElement.GetProperty("packages")[0].GetProperty("version").GetString());
        }
    }

    /// <summary>坏归属仍阻止相邻日期操作; 纯模板明确覆盖可重建本段状态, 准备阶段不写原文件.</summary>
    [Theory]
    [InlineData("null")]
    [InlineData("{\"SchemaVersion\":1,\"Roles\":{},\"Retail\":false,\"Assets\":[]}")]
    [InlineData("{\"SchemaVersion\":2,\"Roles\":{},\"Retail\":false,\"Assets\":{}}")]
    [InlineData("{\"SchemaVersion\":1,\"SchemaVersion\":1,\"Roles\":{},\"Retail\":false,\"Assets\":{}}")]
    [InlineData("{\"SchemaVersion\":1,\"Roles\":{},\"Retail\":false,\"Assets\":{\"data/a.csv\":\"invalid\"}}")]
    [InlineData("{\"SchemaVersion\":1,\"Roles\":{},\"Retail\":false,\"Assets\":{\"../data/a.csv\":\"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\"}}")]
    public async Task InvalidOwnershipBlocksCalendarButAllowsExplicitTemplateRecovery(string text)
    {
        var entry = PbipFixture.Create(Path.Combine(root, "project"));
        var model = Path.Combine(root, "project", "model", "model.bim");
        var lockPayload = ModelConfigurationUdfLocks.Serialize(new([], []));
        using (var database = TOM.JsonSerializer.DeserializeDatabase(File.ReadAllText(model)))
        {
            database.Model.Annotations.Add(new TOM.Annotation
            {
                Name = ModelConfigurationOwnership.Version,
                Value = "{\"Version\":" + JsonSerializer.Serialize(Product.ReleaseTag) + ",\"Roles\":" + text + ",\"UdfLock\":" + lockPayload + "}"
            });
            File.WriteAllText(model, TOM.JsonSerializer.SerializeDatabase(database));
        }
        var before = File.ReadAllBytes(model);
        using var compiler = new ModelConfigurationCompiler();
        var reader = new ProjectReader();
        var snapshot = await reader.ReadAsync(entry, default);
        Assert.Equal("CONFIGURATION_OWNERSHIP_INVALID", (await Assert.ThrowsAsync<AppException>(() =>
            compiler.PrepareAsync(new(Calendar: new("simple", 2024, 2024)), snapshot, default))).Code);
        var prepared = await compiler.PrepareAsync(new(Measures: [new("owned", "text", "Uncategorized", true, "", "")]), snapshot, default);
        Assert.Equal(before, File.ReadAllBytes(model));
        using var workspace = new ChangeWorkspace(Path.Combine(root, "user"));
        using var edits = new ModelEditService(reader, workspace); edits.Select(snapshot);

        var saved = await edits.EditConfigurationAndSaveAsync(prepared, default, beforeCommit: token => compiler.VerifyAsync(prepared, token));
        Assert.Equal("\n\"text\"", saved.Model.Measures.Single(measure => measure.Name == "owned").Expression);
        using var recovered = TOM.JsonSerializer.DeserializeDatabase(File.ReadAllText(model));
        Assert.Empty(ModelConfigurationOwnership.ReadRoles(recovered.Model).Roles);
        Assert.Equal(lockPayload, ModelConfigurationOwnership.ReadSection(recovered.Model.Annotations, ModelConfigurationUdfLocks.LockSection)!.ToJsonString());
    }

    /// <summary>外部删除/改名/编辑旧已装函数后刷新, 不能由旧锁在安装B时静默恢复A.</summary>
    [Theory]
    [InlineData("delete")]
    [InlineData("rename")]
    [InlineData("edit")]
    public async Task ChangedInstalledFunctionCannotBeResurrectedFromOldLock(string change)
    {
        var entry = PbipFixture.Create(Path.Combine(root, "project")); var reader = new ProjectReader();
        using var runtime = new ScaffoldRuntime(Path.Combine(root, "user"));
        using var compiler = new ModelConfigurationCompiler(new UdfDependencyResolver(new TestPackages(), runtime.Local));
        using var workspace = new ChangeWorkspace(Path.Combine(root, "user")); using var edits = new ModelEditService(reader, workspace);
        var snapshot = await reader.ReadAsync(entry, default); edits.Select(snapshot);

        var prepared = await compiler.PrepareAsync(new(Udfs: [new("daxlib", "PkgA", "1.0.0", ["PkgA.Answer"])], AllowCompatibilityUpgrade: true), snapshot, default);
        await edits.EditConfigurationAndSaveAsync(prepared, default);
        var model = Path.Combine(root, "project", "model", "model.bim");
        using (var database = TOM.JsonSerializer.DeserializeDatabase(File.ReadAllText(model)))
        {
            var function = database.Model.Functions["PkgA.Answer"];
            if (change == "delete") database.Model.Functions.Remove(function);
            else if (change == "rename") function.Name = "Manual.Renamed";
            else function.Expression = "() => 99";
            File.WriteAllText(model, TOM.JsonSerializer.SerializeDatabase(database));
        }
        snapshot = await reader.ReadAsync(entry, default);
        var before = File.ReadAllBytes(model); var oldLock = ReadInstalledLock();
        Assert.Equal("CONFIGURATION_OBJECT_CONFLICT", (await Assert.ThrowsAsync<AppException>(() => compiler.PrepareAsync(new(Udfs: [new("daxlib", "PkgB", "1.0.0", ["PkgB.Answer"])]), snapshot, default))).Code);
        Assert.Equal(before, File.ReadAllBytes(model)); Assert.Equal(oldLock, ReadInstalledLock());
        Assert.Equal("License-PkgA", Assert.Single(ModelConfigurationUdfLocks.Read(oldLock).Packages).LicenseFiles["LICENSE.txt"]);
        Assert.False(Directory.Exists(Path.Combine(root, "project", "config")));
    }

    /// <summary>读取真实已保存 BIM 的安装锁, 测试不以附加文件替代模型提交事实.</summary>
    private string ReadInstalledLock()
    {
        using var database = TOM.JsonSerializer.DeserializeDatabase(File.ReadAllText(Path.Combine(root, "project", "model", "model.bim")));
        return ModelConfigurationOwnership.ReadSection(database.Model.Annotations, ModelConfigurationUdfLocks.LockSection)!.ToJsonString();
    }

    private sealed class VersionPackages : IUdfPackageProvider
    {
        internal string Latest { get; set; } = "1.0.0";
        public Task<IReadOnlyList<UdfPackageSummary>> SearchAsync(string query, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<UdfPackageSummary>>([]);
        public Task<IReadOnlyList<string>> GetVersionsAsync(string packageId, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<string>>([Latest]);
        public Task<UdfPackage> GetAsync(string packageId, string version, CancellationToken cancellationToken) => Task.FromResult(new UdfPackage(packageId, version, new string('a', 64), "fixture", "fixture",
            new Dictionary<string, string> { ["LICENSE.txt"] = "License-" + packageId }, packageId == "PkgB" ? [new("PkgA", "1.0.0")] : [], packageId == "PkgA"
                ? [new("PkgA.One", "() => 1", "", new Dictionary<string, string>()), new("PkgA.Two", "() => 2", "", new Dictionary<string, string>())]
                : [new("PkgB.Caller", "() => PkgA.One()", "", new Dictionary<string, string>())], DateTimeOffset.UnixEpoch));
    }

    private sealed class CollisionPackages : IUdfPackageProvider
    {
        public Task<IReadOnlyList<UdfPackageSummary>> SearchAsync(string query, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<UdfPackageSummary>>([]);
        public Task<IReadOnlyList<string>> GetVersionsAsync(string packageId, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<string>>(["1.0.0"]);
        public Task<UdfPackage> GetAsync(string packageId, string version, CancellationToken cancellationToken) => Task.FromResult(new UdfPackage(packageId, version, new string('a', 64), "fixture", "fixture",
            new Dictionary<string, string> { ["LICENSE.txt"] = "License-" + packageId }, [], packageId == "PkgA"
                ? [new("Shared.F", "() => 1", "", new Dictionary<string, string>()), new("PkgA.Caller", "() => Shared.F()", "", new Dictionary<string, string>())]
                : [new("Shared.F", "() => 2", "", new Dictionary<string, string>())], DateTimeOffset.UnixEpoch));
    }

    private sealed class TestPackages : IUdfPackageProvider
    {
        internal int VersionRequests { get; private set; }
        internal bool Changed { get; set; }
        public Task<IReadOnlyList<UdfPackageSummary>> SearchAsync(string query, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<UdfPackageSummary>>([]);
        public Task<IReadOnlyList<string>> GetVersionsAsync(string packageId, CancellationToken cancellationToken) { VersionRequests++; return Task.FromResult<IReadOnlyList<string>>(["1.0.0"]); }
        public Task<UdfPackage> GetAsync(string packageId, string version, CancellationToken cancellationToken) => Task.FromResult(new UdfPackage(packageId, version,
            new string(Changed ? 'b' : 'a', 64), "fixture", "fixture", new Dictionary<string, string> { ["LICENSE.txt"] = "License-" + packageId }, [],
            [new(packageId + ".Answer", "() => 42", "answer", new Dictionary<string, string>())], DateTimeOffset.UnixEpoch));
    }

    public void Dispose() { if (Directory.Exists(root)) Directory.Delete(root, true); }
}
