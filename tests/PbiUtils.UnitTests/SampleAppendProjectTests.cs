// FilePath    : pbi-utils\tests\PbiUtils.UnitTests\SampleAppendProjectTests.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 跨年追加时独立回读脚手架的日期角色、样例配置与模型归属, 验证不支持或冲突时保持原资产.

using System.Text.Json.Nodes;
using PbiUtils.Application.SampleData;
using PbiUtils.Application.Scaffolding;
using PbiUtils.Core;
using PbiUtils.Infrastructure.Calendar;
using PbiUtils.Infrastructure.Models.Configuration;
using PbiUtils.Infrastructure.Models.Pbip;
using PbiUtils.Infrastructure.Projects;
using PbiUtils.Infrastructure.SampleData;
using PbiUtils.Infrastructure.Scaffolding;
using PbiUtils.Infrastructure.Scaffolding.Templates;
using TOM = Microsoft.AnalysisServices.Tabular;
using Xunit;

namespace PbiUtils.UnitTests;

/// <summary>仅操作测试拥有的临时工程, 通过产品入口生成、追加并准备下一轮配置.</summary>
public sealed class SampleAppendProjectTests : IDisposable
{
    private readonly string workspace = Path.Combine(Path.GetTempPath(), "pbi-append-" + Guid.NewGuid().ToString("N"));
    private static readonly SampleDataOptions Sample = new("zh-cn", 3, 5, 17, "2023-09-01", "2024-03-13", 261125);
    private static readonly SampleDataOptions Append = Sample with { StartDate = "2024-03-14", EndDate = "2025-02-28" };

    /// <summary>追加使用报表绑定定位重命名的模型目录, 与独立示例产生完全相同的 CSV, 配置可继续预览.</summary>
    [Fact]
    public async Task AppendUpdatesBoundCalendarAndAssetHashesTogether()
    {
        var root = await CreateProject();
        var pbip = Path.Combine(root, "pbip");
        var definition = Path.Combine(pbip, "Bound.SemanticModel", "definition");
        var config = Path.Combine(root, "pbi-utils", "config.json");
        var existingConfig = await File.ReadAllBytesAsync(config);
        var relationshipPath = Path.Combine(definition, "relationships.tmdl");
        var relationships = await File.ReadAllBytesAsync(relationshipPath);
        var sampleService = new SampleDataService(new SampleDataAdapter());
        var control = Path.Combine(workspace, "独立副本");
        await sampleService.GenerateAsync(control, Sample);
        await sampleService.IncrementAsync(control, Append);
        var objects = Directory.CreateDirectory(Path.Combine(pbip, ".git", "objects", "ab"));
        var gitObject = Path.Combine(objects.FullName, "012345");
        await File.WriteAllTextAsync(gitObject, "committed bytes");
        File.SetAttributes(gitObject, FileAttributes.ReadOnly);
        SampleDataResponse response;
        FileStream? pinned = null;
        try
        {
            response = await sampleService.IncrementAsync(root, Append,
                beginCommit: () => pinned = File.Open(gitObject, FileMode.Open, FileAccess.Read, FileShare.Read));
            Assert.Equal("committed bytes", await File.ReadAllTextAsync(gitObject));
            Assert.True(File.GetAttributes(gitObject).HasFlag(FileAttributes.ReadOnly));
            Assert.Empty(Directory.GetDirectories(workspace, ".pbi-utils-sample-*"));
        }
        finally { pinned?.Dispose(); File.SetAttributes(gitObject, FileAttributes.Normal); }
        Assert.True(response.Result.Orders > 0);
        Assert.Equal(existingConfig, await File.ReadAllBytesAsync(config));
        Assert.Equal(relationships, await File.ReadAllBytesAsync(relationshipPath));
        using var actual = TOM.TmdlSerializer.DeserializeDatabaseFromFolder(definition);
        var dateTable = actual.Model.Tables["营业 日期"];
        Assert.True(ScaffoldCalendarWriter.IsSelfContained(dateTable));
        var options = ScaffoldCalendarWriter.ReadOptions(dateTable);
        Assert.Equal((2023, 2025, true), (options.StartYear, options.EndYear, options.NumberedColumns));
        Assert.Same(dateTable.Columns["C01_Dates"], actual.Model.Relationships.OfType<TOM.SingleColumnRelationship>()
            .Single(relation => relation.FromTable.Name == "T04_订单主表" && relation.FromColumn.Name == "F_03_下单日期").ToColumn);
        var roles = ModelConfigurationOwnership.ReadRoles(actual.Model);
        foreach (var file in SampleTables.AllFiles)
        {
            var path = Path.Combine(root, "data", file);
            Assert.Equal(await File.ReadAllBytesAsync(Path.Combine(control, "data", file)), await File.ReadAllBytesAsync(path));
            Assert.Equal(ModelConfigurationOwnership.FileHash(path), roles.Assets["data/" + file]);
        }
        var snapshot = await new ProjectReader().ReadAsync(Path.Combine(pbip, "retail.pbip"), default);
        using var compiler = new ModelConfigurationCompiler();
        using var prepared = (await compiler.PrepareAsync(new(Sample: Sample), snapshot, default)).Configuration;
        Assert.NotNull(prepared);
    }

    /// <summary>提交时模型注解文件被占用, 先前已移动的 CSV 及日期定义按逆序恢复到原字节.</summary>
    [Fact]
    public async Task LockedModelRollsBackChangedCsvAndCalendar()
    {
        var root = await CreateProject();
        var baseline = SampleDataPublication.Fingerprint(root, default);
        var service = new SampleDataService(new SampleDataAdapter());
        FileStream? locked = null;
        try
        {
            var model = Path.Combine(root, "pbip", "Bound.SemanticModel", "definition", "model.tmdl");
            var error = await Assert.ThrowsAsync<AppException>(() => service.IncrementAsync(root, Append,
                beginCommit: () => locked = File.Open(model, FileMode.Open, FileAccess.Read, FileShare.Read)));
            Assert.Equal(SampleDataPublication.RolledBack, error.Code);
        }
        finally { locked?.Dispose(); }
        Assert.Equal(baseline, SampleDataPublication.Fingerprint(root, default));
        Assert.Empty(Directory.GetDirectories(workspace, ".pbi-utils-sample-*"));
    }

    /// <summary>业务提交回调中改写靠后发布的文件, 之前的事实和日期恢复, 并发内容原样保留.</summary>
    [Theory]
    [InlineData("data/T06_销售目标表.csv")]
    [InlineData("pbip/Bound.SemanticModel/definition/model.tmdl")]
    public async Task ConcurrentChangeAfterCommitStartsIsPreserved(string relative)
    {
        var root = await CreateProject();
        var target = Path.Combine(root, relative);
        var before = Directory.GetFiles(root, "*", SearchOption.AllDirectories)
            .ToDictionary(path => path, path => ModelConfigurationOwnership.FileHash(path), StringComparer.OrdinalIgnoreCase);
        var service = new SampleDataService(new SampleDataAdapter());
        var error = await Assert.ThrowsAsync<AppException>(() => service.IncrementAsync(root, Append,
            beginCommit: () => File.WriteAllText(target, "external edit")));
        Assert.Equal(SampleDataPublication.RolledBack, error.Code);
        Assert.Equal("external edit", await File.ReadAllTextAsync(target));
        before.Remove(Path.GetFullPath(target));
        foreach (var (path, hash) in before) Assert.Equal(hash, ModelConfigurationOwnership.FileHash(path));
        Assert.Empty(Directory.GetDirectories(workspace, ".pbi-utils-sample-*"));
    }

    /// <summary>外部改写、删除或替换已发布文件时, 回滚保留实际状态和原件. 健康对照可恢复到原值.</summary>
    [Theory]
    [InlineData("edited")]
    [InlineData("deleted")]
    [InlineData("new-at-gap")]
    [InlineData("unchanged")]
    public void RestorePreservesContentThatIsNoLongerThePublishedFile(string scenario)
    {
        var root = Path.Combine(workspace, "project");
        var stage = Path.Combine(workspace, ".pbi-utils-sample-test");
        const string relative = "data/fact.csv";
        var target = Path.Combine(root, relative);
        var backup = Path.Combine(stage, "rollback", relative);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
        File.WriteAllText(backup, "original");
        File.WriteAllText(target, "published");
        var change = new FileChange(relative, ModelConfigurationOwnership.FileHash(backup), ModelConfigurationOwnership.FileHash(target));
        if (scenario == "deleted") File.Delete(target);
        if (scenario is "edited" or "new-at-gap") File.WriteAllText(target, "external");
        Assert.Equal(scenario == "unchanged", SampleAppendPublication.Restore(root, stage, change, installed: scenario != "new-at-gap"));
        if (scenario == "deleted") Assert.False(File.Exists(target));
        else Assert.Equal(scenario == "unchanged" ? "original" : "external", File.ReadAllText(target));
        Assert.Equal("original", File.ReadAllText(backup));
    }

    /// <summary>文件发布与回滚各有实际占用时报告待核验, 保留前后摘要和已经移走的真实原件.</summary>
    [Fact]
    public async Task IncompleteFileRollbackRetainsManifestAndOriginalBytes()
    {
        var root = await CreateProject();
        var original = await File.ReadAllBytesAsync(Path.Combine(root, "data", SampleTables.FileOrderItem));
        var model = Path.Combine(root, "pbip", "Bound.SemanticModel", "definition", "model.tmdl");
        var service = new SampleDataService(new SampleDataAdapter());
        FileStream? locked = null;
        try
        {
            var error = await Assert.ThrowsAsync<AppException>(() => service.IncrementAsync(root, Append, beginCommit: () =>
            {
                var stage = Assert.Single(Directory.GetDirectories(workspace, ".pbi-utils-sample-*"));
                File.WriteAllText(Path.Combine(stage, "restore"), "occupied");
                locked = File.Open(model, FileMode.Open, FileAccess.Read, FileShare.Read);
            }));
            Assert.Equal("SAMPLE_RECOVERY_REQUIRED", error.Code);
            var retained = Assert.Single(Directory.GetDirectories(workspace, ".pbi-utils-sample-*"));
            Assert.Contains(retained, error.Message, StringComparison.Ordinal);
            var relative = "data/" + SampleTables.FileOrderItem;
            var backup = Path.Combine(retained, "rollback", relative);
            Assert.Equal(original, await File.ReadAllBytesAsync(backup));
            var manifest = JsonNode.Parse(await File.ReadAllTextAsync(Path.Combine(retained, "append-changes.json")))!.AsArray();
            var item = Assert.Single(manifest, node => node!["Path"]!.GetValue<string>() == relative)!;
            Assert.Equal(ModelConfigurationOwnership.FileHash(backup), item["BeforeHash"]!.GetValue<string>());
            Assert.Equal(ModelConfigurationOwnership.FileHash(Path.Combine(root, relative)), item["AfterHash"]!.GetValue<string>());
        }
        finally { locked?.Dispose(); }
    }

    /// <summary>缺少唯一绑定、存在查询草稿或已有 CSV 归属失效时, 原 CSV 与模型字节完整保留.</summary>
    [Theory]
    [InlineData("ambiguous", "SAMPLE_PROJECT_UNSUPPORTED")]
    [InlineData("draft", "UNAPPLIED_CHANGES")]
    [InlineData("changedAsset", "CONFIGURATION_ASSET_CONFLICT")]
    [InlineData("reverseDate", "SAMPLE_PROJECT_UNSUPPORTED")]
    public async Task AppendRejectsUnverifiableProjectWithoutPublishing(string scenario, string expected)
    {
        var root = await CreateProject();
        var pbip = Path.Combine(root, "pbip");
        if (scenario == "ambiguous") File.Copy(Path.Combine(pbip, "retail.pbip"), Path.Combine(pbip, "other.pbip"));
        if (scenario == "draft")
        {
            var drafts = Directory.CreateDirectory(Path.Combine(pbip, "Bound.SemanticModel", ".pbi"));
            await File.WriteAllTextAsync(Path.Combine(drafts.FullName, "unappliedChanges.json"), "{}");
        }
        if (scenario == "changedAsset") await File.AppendAllTextAsync(Path.Combine(root, "data", SampleTables.FileOrderItem), "\n");
        if (scenario == "reverseDate")
        {
            var definition = Path.Combine(pbip, "Bound.SemanticModel", "definition");
            using var database = TOM.TmdlSerializer.DeserializeDatabaseFromFolder(definition);
            var other = new TOM.Table { Name = "OtherDate" };
            database.Model.Tables.Add(other);
            var dates = new TOM.DataColumn { Name = "Dates", SourceColumn = "Dates", DataType = TOM.DataType.DateTime };
            other.Columns.Add(dates);
            other.Partitions.Add(new TOM.Partition
            {
                Name = other.Name,
                Mode = TOM.ModeType.Import,
                Source = new TOM.MPartitionSource { Expression = "#table(type table [Dates = date], {})" }
            });
            database.Model.Relationships.Add(new TOM.SingleColumnRelationship
            {
                Name = "OtherDateBinding",
                FromColumn = dates,
                ToColumn = database.Model.Tables["T04_订单主表"].Columns["F_03_下单日期"],
                ToCardinality = TOM.RelationshipEndCardinality.Many,
                IsActive = false
            });
            TOM.TmdlSerializer.SerializeDatabaseToFolder(database, definition);
        }
        var before = SampleDataPublication.Fingerprint(root, default);
        var service = new SampleDataService(new SampleDataAdapter());
        var error = await Assert.ThrowsAsync<AppException>(() => service.IncrementAsync(root, Append));
        Assert.Equal(expected, error.Code);
        Assert.Equal(before, SampleDataPublication.Fingerprint(root, default));
        Assert.Empty(Directory.GetDirectories(workspace, ".pbi-utils-sample-*"));
    }

    /// <summary>按正式新建流程组合编号日期与 Config 工程, 再移动模型目录并修改对应报表的真实绑定.</summary>
    private async Task<string> CreateProject()
    {
        var root = Path.Combine(workspace, "数据 #");
        var template = await new ScaffoldTemplateCatalog(workspace).GetAsync("builtin:blank", default);
        var request = new ScaffoldRequest(1, template.Info.Id, template.Info.Baseline, "retail", "zh-cn",
            [new("Caption", "日期", "Uncategorized", true, "", "")], Sample, new("full", 2023, 2024, "营业 日期", NumberedColumns: true),
            null, null, MeasuresMode: "config");
        Directory.CreateDirectory(root);
        await new ScaffoldModelWriter().ComposeAsync(template, request, root, root, null, default);
        var pbip = Path.Combine(root, "pbip");
        Directory.Move(Path.Combine(pbip, "retail.SemanticModel"), Path.Combine(pbip, "Bound.SemanticModel"));
        var binding = Path.Combine(pbip, "retail.Report", "definition.pbir");
        var json = JsonNode.Parse(await File.ReadAllTextAsync(binding))!;
        json["datasetReference"]!["byPath"]!["path"] = "../Bound.SemanticModel";
        await File.WriteAllTextAsync(binding, json.ToJsonString());
        return root;
    }

    /// <summary>仅删除该测试生成的目录.</summary>
    public void Dispose() { if (Directory.Exists(workspace)) Directory.Delete(workspace, true); }
}
