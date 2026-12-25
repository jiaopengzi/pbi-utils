// FilePath    : pbi-utils\tests\PbiUtils.UnitTests\ModelConfigurationFilesystemTests.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 独立验证真实 PBIP 大文件保存边界与跨节连续配置.

using System.Security.Cryptography;
using PbiUtils.Application.Calendar;
using PbiUtils.Application.SampleData;
using PbiUtils.Application.Models.Configuration;
using PbiUtils.Application.Models.Editing;
using PbiUtils.Infrastructure.Models.Configuration;
using PbiUtils.Infrastructure.Models.Pbip;
using PbiUtils.Infrastructure.Projects;
using PbiUtils.Infrastructure.SampleData;
using PbiUtils.Infrastructure.Scaffolding;
using TOM = Microsoft.AnalysisServices.Tabular;
using Xunit;

namespace PbiUtils.UnitTests;

/// <summary>实际 PBIP 操作在本用例专属目录进行, 与其他配置夹具独立调度.</summary>
[Collection(ModelConfigurationFilesystemTests.CollectionName)]
public sealed class ModelConfigurationFilesystemTests : IDisposable
{
    internal const string CollectionName = "Model configuration filesystem";
    private readonly string root = Path.Combine(Path.GetTempPath(), "pbi-configuration-files-" + Guid.NewGuid().ToString("N"));

    /// <summary>未涉及的大 CSV 超过原 128MiB 限制仍可保存小定义, 原 CSV 字节和时间戳保持.</summary>
    [Fact]
    public async Task SmallModelEditPreservesLargeUnchangedCsv()
    {
        var entry = PbipFixture.Create(Path.Combine(root, "project"));
        var csv = Path.Combine(root, "project", "data", "large.csv");
        Directory.CreateDirectory(Path.GetDirectoryName(csv)!);
        using (var output = File.Create(csv)) output.SetLength(129L * 1024 * 1024);
        var stamp = File.GetLastWriteTimeUtc(csv);
        string Hash() { using var input = File.OpenRead(csv); return Convert.ToHexString(SHA256.HashData(input)); }
        var before = Hash();
        var reader = new ProjectReader();
        using var workspace = new ChangeWorkspace(Path.Combine(root, "user"));
        using var edits = new ModelEditService(reader, workspace);
        edits.Select(await reader.ReadAsync(entry, default));
        await edits.StageAsync(new("table.set", "销售", "description", "持续配置"), default);
        var saved = await edits.SaveAsync(default);
        Assert.Equal("持续配置", saved.Model.Tables.Single().Description);
        Assert.Equal(before, Hash());
        Assert.Equal(stamp, File.GetLastWriteTimeUtc(csv));
    }

    /// <summary>离线预览仅借用冻结文件; 每个计划独立保留暂存内容至释放, 原 PBIP 不发生写入.</summary>
    [Fact]
    public async Task PreviewBorrowsConfigAndSampleAssetsUntilTheirOwnPlansAreReleased()
    {
        var entry = PbipFixture.Create(Path.Combine(root, "project", "pbip"));
        var reader = new ProjectReader();
        var baseline = await reader.ReadAsync(entry, default);
        using var workspace = new ChangeWorkspace(Path.Combine(root, "user"));
        using var compiler = new ModelConfigurationCompiler();
        var config = await compiler.PrepareAsync(new(Measures: [new("Caption", "Frozen", "Uncategorized", true, "", "")],
            MeasuresMode: "config"), baseline, default);
        var sample = await compiler.PrepareAsync(new(Sample: new("zh-cn", 2, 1, 7, "2024-01-01", "2024-04-01", 42)), baseline, default);
        var configPlan = config.Configuration!;
        var samplePlan = sample.Configuration!;
        var configFile = Assert.Single(configPlan.Assets).SourceFile!;
        var sampleFiles = samplePlan.Assets.Select(asset => asset.SourceFile!).ToArray();
        Assert.NotEmpty(sampleFiles);
        var preview = await workspace.PreviewConfigurationAsync(baseline, configPlan, default);
        Assert.Contains(preview.Measures, measure => measure.Name == "Caption");
        await workspace.PreviewConfigurationAsync(baseline, samplePlan, default);
        await compiler.VerifyAsync(config, default);
        await compiler.VerifyAsync(sample, default);
        Assert.True(File.Exists(configFile));
        Assert.All(sampleFiles, file => Assert.True(File.Exists(file)));
        Assert.Equal(baseline.BaselineId, (await reader.ReadAsync(entry, default)).BaselineId);
        Assert.False(Directory.Exists(Path.Combine(root, "project", "pbi-utils")));
        Assert.False(Directory.Exists(Path.Combine(root, "project", "data")));
        compiler.Release(config);
        Assert.False(File.Exists(configFile));
        await compiler.VerifyAsync(sample, default);
        compiler.Release(sample);
        Assert.All(sampleFiles, file => Assert.False(File.Exists(file)));
    }

    /// <summary>创建后同目录依次配置四段, 不重新创建工程, 重复配置不保存.</summary>
    [Theory]
    [InlineData("blank")]
    public async Task CreatedProjectSupportsSequentialSectionsAndNoChange(string kind)
    {
        var user = Path.Combine(root, "user");
        using var runtime = new ScaffoldRuntime(user);
        var template = await runtime.Catalog.GetAsync("builtin:" + kind, default);
        var project = Path.Combine(root, "project"); Directory.CreateDirectory(project);
        var composition = await new ScaffoldModelWriter().ComposeAsync(template,
            new(1, template.Info.Id, template.Info.Baseline, "project", "zh-cn", null, null, null, null, null), project, project, null, default);
        var entry = Path.GetFullPath(Path.Combine(project, composition.EntryFile));
        var reader = new ProjectReader();
        using var workspace = new ChangeWorkspace(user);
        using var edits = new ModelEditService(reader, workspace);
        using var compiler = new ModelConfigurationCompiler(runtime.Resolver);
        var snapshot = await reader.ReadAsync(entry, default); edits.Select(snapshot);
        var commits = 0;
        async Task Apply(ModelConfigurationRequest request)
        {
            var prepared = await compiler.PrepareAsync(request, snapshot, default);
            try { snapshot = await edits.EditConfigurationAndSaveAsync(prepared, default, () => commits++, ct => compiler.VerifyAsync(prepared, ct)); }
            finally { if (!edits.HasPendingChanges) compiler.Release(prepared); }
            Assert.False(edits.HasPendingChanges);
            Assert.Equal(entry, snapshot.ProjectPath);
        }
        await Apply(new(Sample: new("zh-cn", 2, 1, 7, "2024-01-01", "2024-04-01", 42)));
        var firstSampleCommits = commits;
        var originalCsv = Path.Combine(project, "data", "T00_产品表.csv");
        var originalStamp = File.GetLastWriteTimeUtc(originalCsv);
        await Apply(new(Sample: new("zh-cn", 2, 1, 7, "2024-01-01", "2024-04-01", 42)));
        Assert.Equal(firstSampleCommits, commits);
        Assert.Equal(originalStamp, File.GetLastWriteTimeUtc(originalCsv));
        var unchanged = snapshot.Model.TemplateMeasureConfiguration?.Measures.Where(value => value.Name != "author") ?? [];
        await Apply(new(Measures: [.. unchanged, new("author", "continuous", "Uncategorized", true, "说明", "模板")]));
        Assert.Equal("\n\"continuous\"", snapshot.Model.Measures.Single(measure => measure.Name == "author").Expression);
        var priorCalendar = snapshot.Model.Tables.SingleOrDefault(table => table.Name == "Calendar")?.CalendarCapability?.OutputColumns;
        await Apply(new(Calendar: new("full", 2024, 2024)));
        var calendar = snapshot.Model.Tables.Single(table => table.Name == "Calendar");
        var mapping = calendar.CalendarCapability!.OutputColumns!;
        Assert.Equal(ScaffoldCalendarFields.All.Select(field => field.Id).Order(), mapping.Select(column => column.Field).Order());
        Assert.Equal(ScaffoldCalendarFields.All.Count, mapping.Select(column => column.Field).Distinct(StringComparer.Ordinal).Count());
        if (priorCalendar is not null)
            Assert.All(priorCalendar, prior => Assert.Contains(mapping, column => column.Name == prior.Name && column.SourceColumn == prior.SourceColumn && column.Field == prior.Field));
        var local = await runtime.Local.CreateAsync(new(1, "Configuration.Answer", "1.0.0", "function 'Configuration.Answer' =\n\t\t() => 42", "answer", []), default);
        var udf = new ModelConfigurationRequest(Udfs: [new("local", local.Id, local.Definition.Version, [local.Definition.Name], Baseline: local.Baseline)], AllowCompatibilityUpgrade: true);
        await Apply(udf);
        Assert.Equal(1702, snapshot.Model.CompatibilityLevel);
        Assert.Contains(snapshot.Model.Functions, function => function.Name == "Configuration.Answer");
        var before = snapshot.BaselineId;
        var count = commits;
        await Apply(udf);
        Assert.Equal(before, snapshot.BaselineId);
        Assert.Equal(count, commits);
        Assert.False(Directory.Exists(Path.Combine(project, "data", "sample")));
        Assert.Single(Directory.GetFiles(project, "*.pbip", SearchOption.AllDirectories));
    }

    /// <summary>首次配置实际落盘的样例关系使用最终编号日期键, 同批显式模板在基础度量创建后应用.</summary>
    [Fact]
    public async Task FirstSampleConfigurationInstallsRelationshipsAndHonorsExplicitMeasures()
    {
        var user = Path.Combine(root, "user");
        var project = Path.Combine(root, "project");
        Directory.CreateDirectory(project);
        using var runtime = new ScaffoldRuntime(user);
        var template = await runtime.Catalog.GetAsync("builtin:blank", default);
        var result = await new ScaffoldModelWriter().ComposeAsync(template,
            new(1, template.Info.Id, template.Info.Baseline, "project", "zh-cn", null, null, null, null, null),
            project, project, null, default);
        var entry = Path.Combine(project, result.EntryFile);
        var reader = new ProjectReader();
        var baseline = await reader.ReadAsync(entry, default);
        using var compiler = new ModelConfigurationCompiler();
        using var workspace = new ChangeWorkspace(user);
        using var edits = new ModelEditService(reader, workspace);
        edits.Select(baseline);
        using var sample = SampleResources.LoadModel();
        var original = SampleModelAssert.ConflictMeasure(sample.Model);
        var request = new ModelConfigurationRequest(
            Sample: new("zh-cn", 2, 1, 7, "2024-01-01", "2024-04-01", 42),
            Calendar: new("full", 2024, 2024, TableName: "营业 日期", NumberedColumns: true, Fields: ["Dates", "Year", "Status", "Description"]),
            Measures: [new(original.Name, "", "Uncategorized", false, "", ""), new("Caption", "门店", "Uncategorized", true, "", "")],
            MeasuresMode: "config");
        var prepared = await compiler.PrepareAsync(request, baseline, default);
        var saved = await edits.EditConfigurationAndSaveAsync(prepared, default, beforeCommit: token => compiler.VerifyAsync(prepared, token));
        compiler.Release(prepared);
        Assert.Equal(saved.BaselineId, (await reader.ReadAsync(entry, default)).BaselineId);
        using var database = TOM.TmdlSerializer.DeserializeDatabaseFromFolder(Path.Combine(project, "pbip", "project.SemanticModel", "definition"));
        SampleModelAssert.Relationships(sample.Model, database.Model, request.Calendar!);
        var measures = database.Model.Tables["Measure"].Measures;
        Assert.True(measures[original.Name].IsHidden);
        SampleModelAssert.CopiedMeasure(original, measures[original.Name]);
        Assert.Contains("Caption", measures["Caption"].Expression, StringComparison.Ordinal);
        foreach (var measure in measures.Where(item => item.Name != "Caption" && item.Name != original.Name))
            SampleModelAssert.CopiedMeasure(sample.Model.Tables["Measure"].Measures[measure.Name], measure);
        Assert.True(database.Model.Tables.ContainsName("RefreshTime"));
    }

    /// <summary>已有用户度量在首次导入及更换样例数据时均保留定义, 所在用户表不被标作样例整表.</summary>
    [Fact]
    public async Task FirstSamplePreservesExistingMeasureAndItsParentOwnership()
    {
        var project = Path.Combine(root, "project");
        var entry = PbipFixture.Create(project);
        var modelFile = Path.Combine(project, "model", "model.bim");
        using var sample = SampleResources.LoadModel();
        var name = SampleModelAssert.ConflictMeasure(sample.Model).Name;
        using (var original = TOM.JsonSerializer.DeserializeDatabase(await File.ReadAllTextAsync(modelFile)))
        {
            var userTable = new TOM.Table { Name = "Measure" };
            original.Model.Tables.Add(userTable);
            userTable.Measures.Add(new TOM.Measure { Name = name, Expression = "42", Description = "用户定义" });
            await File.WriteAllTextAsync(modelFile, TOM.JsonSerializer.SerializeDatabase(original));
        }
        var reader = new ProjectReader();
        using var compiler = new ModelConfigurationCompiler();
        using var workspace = new ChangeWorkspace(Path.Combine(root, "user"));
        using var edits = new ModelEditService(reader, workspace);
        var snapshot = await reader.ReadAsync(entry, default);
        edits.Select(snapshot);
        foreach (var seed in new[] { 42, 43 })
        {
            var prepared = await compiler.PrepareAsync(new(Sample: new("zh-cn", 2, 1, 7, "2024-01-01", "2024-04-01", seed)), snapshot, default);
            snapshot = await edits.EditConfigurationAndSaveAsync(prepared, default, beforeCommit: token => compiler.VerifyAsync(prepared, token));
            compiler.Release(prepared);
            using var saved = TOM.JsonSerializer.DeserializeDatabase(await File.ReadAllTextAsync(modelFile));
            SampleModelAssert.CsvPartitions(saved.Model, SampleTables.AllFiles);
            var table = saved.Model.Tables["Measure"];
            var copied = table.Measures.Where(item => item.Name != name).ToArray();
            Assert.NotEmpty(copied);
            foreach (var measure in copied)
                SampleModelAssert.CopiedMeasure(sample.Model.Tables["Measure"].Measures[measure.Name], measure);
            Assert.Equal("42", table.Measures[name].Expression);
            Assert.Equal("用户定义", table.Measures[name].Description);
            Assert.False(ModelConfigurationOwnership.IsOwned(table, table.Annotations));
        }
    }

    /// <summary>仅删除当前用例拥有的工程和用户目录.</summary>
    public void Dispose() { if (Directory.Exists(root)) Directory.Delete(root, true); }
}

