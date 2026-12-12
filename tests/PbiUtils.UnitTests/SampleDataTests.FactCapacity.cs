// FilePath    : pbi-utils\tests\PbiUtils.UnitTests\SampleDataTests.FactCapacity.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 核验历史入库日期与事实续号边界, 失败时不得发布部分追加.

using System.Globalization;
using PbiUtils.Application.SampleData;
using PbiUtils.Core;
using PbiUtils.Infrastructure.SampleData;
using Xunit;

namespace PbiUtils.UnitTests;

public sealed partial class SampleDataTests
{
    /// <summary>在纯 CSV 和带报表工程中分别追加空日期及不存在的日期, 核对双语定位、文件哈希与事务清理.</summary>
    [Theory]
    [InlineData(true, "", "zh-cn")]
    [InlineData(true, "2024-02-30", "en-us")]
    [InlineData(false, "", "en-us")]
    [InlineData(false, "2024-02-30", "zh-cn")]
    [InlineData(true, "   ", "zh-cn")]
    public async Task InvalidInventoryDateRejectsAppendBeforePublication(bool report, string date, string locale)
    {
        var root = Root("历史入库日期");
        await service.GenerateAsync(root, HistoricalOptions);
        if (!report) Directory.Delete(Path.Combine(root, "pbip"), true);
        var storage = new SampleCsvStorage(Path.Combine(root, "data"));
        RewriteFacts(storage, SampleTables.FileInventory, rows => rows[0][4] = date);

        var error = await AssertRejectedSampleUnchanged(root, HistoricalOptions with { Locale = locale });
        Assert.Equal(3, error.ExitCode);
        Assert.Contains(SampleTables.FileInventory, error.Message, StringComparison.Ordinal);
        Assert.Contains(SampleTables.HeaderInventory[4], error.Message, StringComparison.Ordinal);
        Assert.Contains(locale == "en-us" ? "row 2" : "第 2 行", error.Message, StringComparison.Ordinal);
        Assert.Contains("yyyy-MM-dd", error.Message, StringComparison.Ordinal);
    }

    /// <summary>历史校验和报表日历扫描均接受有效日期两侧空白, 保留开业前备货的原始日期字段.</summary>
    [Fact]
    public async Task InventoryDateWhitespaceIsConsistentWithReportCalendar()
    {
        var root = Root("入库日期空白");
        await service.GenerateAsync(root, HistoricalOptions);
        var storage = new SampleCsvStorage(Path.Combine(root, "data"));
        const string date = " 2022-12-31 ";
        RewriteFacts(storage, SampleTables.FileInventory, rows => rows[0][4] = date);
        await service.IncrementAsync(root, HistoricalOptions with { StartDate = "2024-02-16", EndDate = "2024-10-31" });
        Assert.Equal(date, storage.Read(SampleTables.FileInventory).First()[4]);
    }

    /// <summary>用同种子纯 CSV 追加实测所需编号, 三表分别少一个时不发布, 同时恰够时均可用到最后一个编号.</summary>
    [Fact]
    public async Task AppendChecksActualCapacityForEachFactTable()
    {
        var root = Root("事实续号");
        await service.GenerateAsync(root, HistoricalOptions);
        var data = Path.Combine(root, "data");
        var storage = new SampleCsvStorage(data);
        var probe = Root("续号对照");
        var copy = Directory.CreateDirectory(Path.Combine(probe, "data"));
        foreach (var file in Directory.GetFiles(data)) File.Copy(file, Path.Combine(copy.FullName, Path.GetFileName(file)));
        var append = HistoricalOptions with { StartDate = "2024-02-16", EndDate = "2024-10-31" };
        var counts = (await service.IncrementAsync(probe, append)).Result;
        foreach (var (file, count, locale) in new[]
        {
            (SampleTables.FileInventory, counts.Inventory, "zh-cn"),
            (SampleTables.FileOrder, counts.Orders, "en-us"),
            (SampleTables.FileOrderItem, counts.OrderItem, "zh-cn")
        })
        {
            Assert.True(count > 1);
            var last = int.MaxValue - count;
            RewriteFacts(storage, file, rows => rows[0][0] = (last + 1).ToString(CultureInfo.InvariantCulture));
            var error = await AssertRejectedSampleUnchanged(root, append with { Locale = locale });
            Assert.Equal(3, error.ExitCode);
            Assert.Contains(file, error.Message, StringComparison.Ordinal);
            Assert.Contains(SampleTables.AutoId, error.Message, StringComparison.Ordinal);
            Assert.Contains(locale == "en-us" ? "limit" : "上限", error.Message, StringComparison.Ordinal);
            Assert.Contains("2147483647", error.Message, StringComparison.Ordinal);
            RewriteFacts(storage, file, rows => rows[0][0] = last.ToString(CultureInfo.InvariantCulture));
        }

        Assert.Equal(counts, (await service.IncrementAsync(root, append)).Result);
        foreach (var file in new[] { SampleTables.FileInventory, SampleTables.FileOrder, SampleTables.FileOrderItem })
            Assert.Equal("2147483647", storage.Read(file).Last()[0]);
    }

    /// <summary>未指定种子的追加在库存编号耗尽时不得打开任何写入器. 同一历史在开业前的空窗口不消耗编号.</summary>
    [Fact]
    public void ExhaustedInventoryFailsBeforeOpeningWritersOnlyWhenRowsAreNeeded()
    {
        var dataset = SampleResources.Load();
        var storage = new SampleTestStorage();
        new SampleDataGenerator(HistoricalOptions, dataset).GenerateAll(storage);
        storage.Tables[SampleTables.FileInventory][0][0] = "2147483647";
        var append = HistoricalOptions with { Seed = null, StartDate = "2024-02-16", EndDate = "2024-10-31" };
        var error = Assert.Throws<AppException>(() => new SampleDataGenerator(append, dataset).AppendIncremental(storage));
        Assert.Contains(SampleTables.FileInventory, error.Message, StringComparison.Ordinal);
        Assert.Equal(0, storage.AppendCount);

        var earlier = append with { StartDate = "2021-01-01", EndDate = "2021-04-01" };
        var inactive = Assert.Throws<AppException>(() => new SampleDataGenerator(earlier, dataset).AppendIncremental(storage));
        Assert.Equal("SAMPLE_NO_ACTIVE_STORE", inactive.Code);
        Assert.Equal(0, storage.AppendCount);
    }

    /// <summary>业务订单号与主表自动编号独立续编, 前者耗尽时应准确指出订单编号列并保留全部文件.</summary>
    [Fact]
    public async Task OrderCodeLimitIsDistinctFromRowIdLimit()
    {
        var root = Root("订单编号耗尽");
        await service.GenerateAsync(root, HistoricalOptions);
        var storage = new SampleCsvStorage(Path.Combine(root, "data"));
        var oldCode = storage.Read(SampleTables.FileOrder).First()[1];
        foreach (var file in new[] { SampleTables.FileOrder, SampleTables.FileOrderItem })
            RewriteFacts(storage, file, rows =>
            {
                foreach (var row in rows.Where(row => row[1] == oldCode)) row[1] = "OC_2147483647";
            });
        var error = await AssertRejectedSampleUnchanged(root, HistoricalOptions);
        Assert.Contains(SampleTables.HeaderOrder[1], error.Message, StringComparison.Ordinal);
        Assert.Contains("2147483647", error.Message, StringComparison.Ordinal);
    }

    /// <summary>读取指定测试表并应用行修改后按原表头写回. 读取、修改及写入错误均直接传给测试.</summary>
    private static void RewriteFacts(SampleCsvStorage storage, string file, Action<string[][]> change)
    {
        var rows = storage.Read(file).ToArray();
        change(rows);
        using var writer = storage.Create(file, SampleTables.Header(file));
        foreach (var row in rows) writer.Write(row);
    }
}
