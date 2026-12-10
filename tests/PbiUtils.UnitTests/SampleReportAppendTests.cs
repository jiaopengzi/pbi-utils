// FilePath    : pbi-utils\tests\PbiUtils.UnitTests\SampleReportAppendTests.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 从独立示例入口核对跨年送货、真实报表目录和实际引用 CSV 对事务的约束.

using System.Globalization;
using PbiUtils.Application.SampleData;
using PbiUtils.Core;
using PbiUtils.Infrastructure.Calendar;
using PbiUtils.Infrastructure.Code.PowerQuery;
using PbiUtils.Infrastructure.SampleData;
using TOM = Microsoft.AnalysisServices.Tabular;
using Xunit;

namespace PbiUtils.UnitTests;

/// <summary>以隔离生成的完整 PBIP 和 CSV 验证独立示例的生成/追加行为, 不连接 Desktop.</summary>
public sealed class SampleReportAppendTests : IDisposable
{
    private readonly string workspace = Path.Combine(Path.GetTempPath(), "pbi-sample-report-" + Guid.NewGuid().ToString("N"));
    private readonly SampleDataService service = new(new SampleDataAdapter());
    private static readonly SampleDataOptions Initial = new("zh-cn", 8, 9, 17, "2023-09-01", "2024-03-13", 261125);
    private static readonly SampleDataOptions Append = Initial with { StartDate = "2024-03-14", EndDate = "2024-12-31" };

    /// <summary>末段零订单仍有目标及库存时, 早于覆盖结束日的请求拒绝且次日可正常追加.</summary>
    [Fact]
    public async Task ObservedCoverageRejectsReplayingAlreadySimulatedDays()
    {
        var root = Path.Combine(workspace, "无订单尾段");
        var generated = await service.GenerateAsync(root, Initial with { StoreCount = 1, Seed = 261126 });
        Assert.Equal("2024-03-09", generated.State.LastFactDate);
        Assert.Equal("2024-03-13", generated.State.CoveredThrough);
        Assert.Equal(generated.State.CoveredThrough, (await new SampleDataService(new SampleDataAdapter()).GetAsync(root)).CoveredThrough);
        var before = SampleDataPublication.Fingerprint(root, default);
        var early = Append with { StartDate = "2024-03-10", EndDate = "2024-06-30" };
        var error = await Assert.ThrowsAsync<AppException>(() => service.IncrementAsync(root, early));
        Assert.Equal("SAMPLE_DATE_CONFLICT", error.Code);
        Assert.Contains("2024-03-13", error.Message);
        Assert.Equal(before, SampleDataPublication.Fingerprint(root, default));
        Assert.True((await service.IncrementAsync(root, Append)).Result.Orders > 0);
    }

    /// <summary>纯 CSV 缺少可选的目标表时, 仍然按入库截止日拒绝重叠的追加.</summary>
    [Fact]
    public async Task InventoryDeterminesCoverageWithoutTheOptionalTargetTable()
    {
        var root = Path.Combine(workspace, "只有库存尾段");
        await service.GenerateAsync(root, Initial with { StoreCount = 1, Seed = 261126 });
        Directory.Delete(Path.Combine(root, "pbip"), true);
        File.Delete(Path.Combine(root, "data", SampleTables.FileSaleTarget));
        var before = SampleDataPublication.Fingerprint(root, default);
        Assert.Equal("2024-03-13", (await service.GetAsync(root)).CoveredThrough);
        var error = await Assert.ThrowsAsync<AppException>(() => service.IncrementAsync(root, Append with { StartDate = "2024-03-13", Locale = "en-us" }));
        Assert.Equal("SAMPLE_DATE_CONFLICT", error.Code);
        Assert.Contains("after 2024-03-13", error.Message);
        Assert.Equal(before, SampleDataPublication.Fingerprint(root, default));
        Assert.True((await service.IncrementAsync(root, Append)).Result.Orders > 0);
    }

    /// <summary>两种入口都须按已写事实使非活动送货关系覆盖次年, 同时回读分区和生成归属.</summary>
    [Theory]
    [InlineData(false, 70)]
    [InlineData(true, 75)]
    public async Task CalendarCoversActualNewYearDeliveries(bool incremental, int expectedDeliveries)
    {
        var root = Path.Combine(workspace, "跨年");
        if (incremental)
        {
            await service.GenerateAsync(root, Initial);
            await service.IncrementAsync(root, Append);
        }
        else await service.GenerateAsync(root, Initial with { EndDate = Append.EndDate });

        var orders = new SampleCsvStorage(Path.Combine(root, "data")).Read(SampleTables.FileOrder);
        var deliveries = orders.Select(row => DateOnly.ParseExact(row[4], "yyyy-MM-dd", CultureInfo.InvariantCulture)).ToArray();
        Assert.Equal(expectedDeliveries, deliveries.Count(date => date.Year == 2025));
        using var db = TOM.TmdlSerializer.DeserializeDatabaseFromFolder(Path.Combine(root, "pbip", "demo.SemanticModel", "definition"));
        var calendar = db.Model.Tables["Calendar"];
        Assert.True(ScaffoldCalendarWriter.IsSelfContained(calendar));
        var years = ScaffoldCalendarWriter.ReadOptions(calendar);
        Assert.Equal((2023, deliveries.Max().Year), (years.StartYear, years.EndYear));
        Assert.Same(calendar.Columns["dates"], db.Model.Relationships.OfType<TOM.SingleColumnRelationship>()
            .Single(relation => !relation.IsActive && relation.FromColumn.Name == SampleTables.HeaderOrder[4]).ToColumn);
    }

    /// <summary>复制后的旧绑定须指出原件与副本的数据目录. 用户手动改为副本后追加只更新副本.</summary>
    [Fact]
    public async Task CopyRequiresMatchingDecodedDataPathBeforeAppend()
    {
        var original = Path.Combine(workspace, "原件#(测试)");
        var copy = Path.Combine(workspace, "副本");
        await service.GenerateAsync(original, Initial);
        SampleOutputDirectory.CopyTree(original, copy, default);
        var originalHash = SampleDataPublication.Fingerprint(original, default);
        var copyHash = SampleDataPublication.Fingerprint(copy, default);
        var error = await Assert.ThrowsAsync<AppException>(() => service.IncrementAsync(copy, Append));
        Assert.Equal("SAMPLE_PROJECT_BINDING", error.Code);
        Assert.Contains(Path.Combine(original, "data"), error.Message);
        Assert.Contains(Path.Combine(copy, "data"), error.Message);
        Assert.Equal(copyHash, SampleDataPublication.Fingerprint(copy, default));
        var file = Path.Combine(copy, "pbip", "demo.SemanticModel", "definition", "expressions.tmdl");
        var text = await File.ReadAllTextAsync(file);
        await File.WriteAllTextAsync(file, text.Replace(PowerQueryLiterals.Text(Path.Combine(original, "data")),
            PowerQueryLiterals.Text(Path.Combine(copy, "data")), StringComparison.Ordinal));
        var result = await service.IncrementAsync(copy, Append);
        Assert.True(result.Result.Orders > 0);
        Assert.Equal(originalHash, SampleDataPublication.Fingerprint(original, default));
    }

    /// <summary>报表仍引用任一缺失文件时阻止追加, 未发布其他 CSV 或报表改动.</summary>
    [Theory]
    [InlineData(SampleTables.FileSaleTarget, "zh-cn", "报表引用的 CSV 缺失")]
    [InlineData(SampleTables.FileCity, "en-us", "The report references missing CSV files")]
    public async Task MissingReferencedCsvStopsPublication(string file, string locale, string explanation)
    {
        var root = Path.Combine(workspace, "缺失");
        await service.GenerateAsync(root, Initial);
        File.Delete(Path.Combine(root, "data", file));
        var before = SampleDataPublication.Fingerprint(root, default);
        var error = await Assert.ThrowsAsync<AppException>(() => service.IncrementAsync(root, Append with { Locale = locale }));
        Assert.Equal("SAMPLE_REPORT_CSV_MISSING", error.Code);
        Assert.Contains(explanation, error.Message);
        Assert.Contains(file, error.Message);
        Assert.Equal(before, SampleDataPublication.Fingerprint(root, default));
        Assert.Empty(Directory.GetDirectories(workspace, ".pbi-utils-sample-*"));
    }

    /// <summary>待写表和生成所用维表即使改绑同目录真实快照, 也须在追加前指出分区及两个文件名, 保留全部文件.</summary>
    [Theory]
    [InlineData(SampleTables.FileInventory, "zh-cn")]
    [InlineData(SampleTables.FileOrder, "en-us")]
    [InlineData(SampleTables.FileOrderItem, "zh-cn")]
    [InlineData(SampleTables.FileSaleTarget, "en-us")]
    [InlineData(SampleTables.FileStore, "zh-cn")]
    [InlineData(SampleTables.FileCity, "en-us")]
    [InlineData(SampleTables.FileProduct, "zh-cn")]
    [InlineData(SampleTables.FileCustomer, "en-us")]
    [InlineData(SampleTables.FileProvince, "zh-cn")]
    [InlineData(SampleTables.FileRegion, "en-us")]
    public async Task ReboundAppendPartitionPreservesWholeProject(string file, string locale)
    {
        var root = Path.Combine(workspace, "分区快照");
        await service.GenerateAsync(root, Initial);
        const string snapshot = "Snapshot.csv";
        File.Copy(Path.Combine(root, "data", file), Path.Combine(root, "data", snapshot));
        var definition = Path.Combine(root, "pbip", "demo.SemanticModel", "definition");
        var table = Path.GetFileNameWithoutExtension(file);
        using var db = TOM.TmdlSerializer.DeserializeDatabaseFromFolder(definition);
        var partition = Assert.Single(db.Model.Tables[table].Partitions);
        var tmdl = Path.Combine(definition, "tables", table + ".tmdl");
        await File.WriteAllTextAsync(tmdl, (await File.ReadAllTextAsync(tmdl)).Replace(file, snapshot, StringComparison.Ordinal));

        var before = SampleDataPublication.Fingerprint(root, default);
        var error = await Assert.ThrowsAsync<AppException>(() => service.IncrementAsync(root, Append with { Locale = locale }));
        Assert.Equal("SAMPLE_PROJECT_BINDING", error.Code);
        Assert.Contains(partition.Name, error.Message);
        Assert.Contains(snapshot, error.Message);
        Assert.Contains(file, error.Message);
        Assert.Equal(before, SampleDataPublication.Fingerprint(root, default));
        Assert.Empty(Directory.GetDirectories(workspace, ".pbi-utils-sample-*"));
    }

    /// <summary>未返回的正确读取步骤不能掩盖另一查询的绑定; 恢复原输入链后注释、括号及空白不影响追加.</summary>
    [Fact]
    public async Task ReturnedPartitionTableMustDependOnTheExpectedFile()
    {
        var root = Path.Combine(workspace, "未使用的源");
        await service.GenerateAsync(root, Initial);
        const string detail = SampleTables.FileOrderItem;
        File.Copy(Path.Combine(root, "data", detail), Path.Combine(root, "data", "Snapshot.csv"));
        var definition = Path.Combine(root, "pbip", "demo.SemanticModel", "definition");
        var expressions = Path.Combine(definition, "expressions.tmdl");
        await File.AppendAllTextAsync(expressions, """

            expression SnapshotQuery = Csv.Document(File.Contents(Path & "\Snapshot.csv"))

            """);
        using var db = TOM.TmdlSerializer.DeserializeDatabaseFromFolder(definition);
        var table = Path.GetFileNameWithoutExtension(detail);
        var partition = Assert.Single(db.Model.Tables[table].Partitions);
        var file = Path.Combine(definition, "tables", table + ".tmdl");
        var text = await File.ReadAllTextAsync(file);
        // 将返回值替换为另一命名查询, 保留完整的标准 CSV 读取与转换步骤.
        const string result = "  更改的类型";
        var resultIndex = text.LastIndexOf(result, StringComparison.Ordinal);
        Assert.True(resultIndex >= 0);
        await File.WriteAllTextAsync(file, text.Remove(resultIndex, result.Length).Insert(resultIndex, "  SnapshotQuery"));

        var before = SampleDataPublication.Fingerprint(root, default);
        var error = await Assert.ThrowsAsync<AppException>(() => service.IncrementAsync(root, Append));
        Assert.Equal("SAMPLE_PROJECT_BINDING", error.Code);
        Assert.Contains(partition.Name, error.Message);
        Assert.Contains(detail, error.Message);
        Assert.Contains("无法核实", error.Message);
        Assert.Equal(before, SampleDataPublication.Fingerprint(root, default));

        await File.WriteAllTextAsync(file, text.Remove(resultIndex, result.Length).Insert(resultIndex, "  ( /* 返回导入结果 */ 更改的类型 )"));
        Assert.True((await service.IncrementAsync(root, Append)).Result.Orders > 0);
    }

    /// <summary>缺失的区县 CSV 默认没有报表引用, 在实际查询新增该文件引用后同一追加应拒绝.</summary>
    [Fact]
    public async Task NamedQueryCanReferenceAnOtherwiseOptionalCsv()
    {
        var root = Path.Combine(workspace, "实际绑定");
        await service.GenerateAsync(root, Initial);
        File.Delete(Path.Combine(root, "data", SampleTables.FileDistrict));
        var file = Path.Combine(root, "pbip", "demo.SemanticModel", "definition", "expressions.tmdl");
        var text = await File.ReadAllTextAsync(file);
        await File.WriteAllTextAsync(file, text + """

            expression District = Csv.Document(File.Contents(/* csv */ Path & "\D03_区县表.csv"))

            """);
        var before = SampleDataPublication.Fingerprint(root, default);
        var error = await Assert.ThrowsAsync<AppException>(() => service.IncrementAsync(root, Append));
        Assert.Equal("SAMPLE_REPORT_CSV_MISSING", error.Code);
        Assert.Contains(SampleTables.FileDistrict, error.Message);
        Assert.Equal(before, SampleDataPublication.Fingerprint(root, default));
        await File.WriteAllTextAsync(file, text);
        Assert.True((await service.IncrementAsync(root, Append)).Result.Orders > 0);
        Assert.False(File.Exists(Path.Combine(root, "data", SampleTables.FileDistrict)));
    }

    /// <summary>提交回执期间用户修改 Path, 原目录的新绑定保留且追加结果不会覆盖原事实.</summary>
    [Fact]
    public async Task RebindDuringAppendPreservesConcurrentPathAndOriginalOrders()
    {
        var root = Path.Combine(workspace, "并发绑定");
        await service.GenerateAsync(root, Initial);
        var file = Path.Combine(root, "pbip", "demo.SemanticModel", "definition", "expressions.tmdl");
        var orders = Path.Combine(root, "data", SampleTables.FileOrder);
        var before = await File.ReadAllBytesAsync(orders);
        var changed = (await File.ReadAllTextAsync(file)).Replace(PowerQueryLiterals.Text(Path.Combine(root, "data")),
            PowerQueryLiterals.Text(Path.Combine(workspace, "其他数据")), StringComparison.Ordinal);
        var error = await Assert.ThrowsAsync<AppException>(() => new SampleDataAdapter().GenerateAsync(root, Append, incremental: true, overwrite: false,
            progress: null, beginCommit: null, cancellationToken: default, beforeCommit: token => File.WriteAllTextAsync(file, changed, token)));
        Assert.Equal("SAMPLE_BASELINE_CHANGED", error.Code);
        Assert.Equal(changed, await File.ReadAllTextAsync(file));
        Assert.Equal(before, await File.ReadAllBytesAsync(orders));
        Assert.Empty(Directory.GetDirectories(workspace, ".pbi-utils-sample-*"));
    }

    /// <summary>请求年份合法但实际送货超出农历上限时, 整个全量发布失败并保留原工程.</summary>
    [Fact]
    public async Task OutOfRangeActualDeliveryPreventsFullOverwrite()
    {
        var root = Path.Combine(workspace, "农历边界");
        await service.GenerateAsync(root, Initial);
        var before = SampleDataPublication.Fingerprint(root, default);
        var error = await Assert.ThrowsAsync<AppException>(() => service.GenerateAsync(root,
            Initial with { StartDate = "2098-09-01", EndDate = "2099-12-31" }, overwrite: true));
        Assert.Equal("INVALID_DATE_RANGE", error.Code);
        Assert.Contains("2100-01-", error.Message);
        Assert.Contains("2099-12-31", error.Message);
        Assert.Equal(before, SampleDataPublication.Fingerprint(root, default));
    }

    /// <summary>移除本用例创建的独立工作区, 清理失败向测试宿主传播.</summary>
    public void Dispose() { if (Directory.Exists(workspace)) Directory.Delete(workspace, true); }
}
