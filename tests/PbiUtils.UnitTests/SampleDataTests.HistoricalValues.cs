// FilePath    : pbi-utils\tests\PbiUtils.UnitTests\SampleDataTests.HistoricalValues.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 核验历史自动编号与报表月目标的货币边界, 比较拒绝追加前后的全工程哈希.

using PbiUtils.Application.SampleData;
using PbiUtils.Infrastructure.SampleData;
using Xunit;

namespace PbiUtils.UnitTests;

public sealed partial class SampleDataTests
{
    /// <summary>复制历史事实编号, 订单主表保留不同的业务编号. 前导零不影响判重, 拒绝后保留原工程.</summary>
    [Theory]
    [InlineData(SampleTables.FileInventory, true, "1", "zh-cn")]
    [InlineData(SampleTables.FileInventory, false, "0001", "en-us")]
    [InlineData(SampleTables.FileOrder, true, "1", "zh-cn")]
    [InlineData(SampleTables.FileOrder, false, "0001", "en-us")]
    [InlineData(SampleTables.FileOrderItem, true, "1", "zh-cn")]
    [InlineData(SampleTables.FileOrderItem, false, "0001", "en-us")]
    public async Task DuplicateFactAutoIdRejectsAppendBeforePublication(string file, bool report, string duplicateId, string locale)
    {
        var root = Root("历史事实重复编号");
        await service.GenerateAsync(root, HistoricalOptions);
        if (!report) Directory.Delete(Path.Combine(root, "pbip"), true);
        var storage = new SampleCsvStorage(Path.Combine(root, "data"));
        var rows = storage.Read(file).ToArray();
        var duplicate = rows[0];
        Assert.Equal("1", duplicate[0]);
        if (file == SampleTables.FileOrder) duplicate[1] = "OC_9999999";
        duplicate[0] = duplicateId;
        using (var writer = storage.Append(file)) writer.Write(duplicate);

        var error = await AssertRejectedSampleUnchanged(root, HistoricalOptions with { Locale = locale });
        var duplicateLine = rows.Length + 2;
        Assert.Equal(3, error.ExitCode);
        Assert.Contains(locale == "en-us" ? $"{file}, row {duplicateLine} ({SampleTables.AutoId})" :
            $"{file} 第 {duplicateLine} 行 ({SampleTables.AutoId})", error.Message, StringComparison.Ordinal);
        Assert.Contains(locale == "en-us" ? "identifier 1" : "编号 1", error.Message, StringComparison.Ordinal);
        Assert.Contains(locale == "en-us" ? "first seen on row 2" : "首次出现于第 2 行", error.Message, StringComparison.Ordinal);
    }

    /// <summary>仅破坏首行门店的自动编号, 核对双语诊断定位该字段且保持全部文件不变.</summary>
    [Theory]
    [InlineData(true, "zh-cn")]
    [InlineData(false, "en-us")]
    public async Task InvalidStoreAutoIdRejectsAppendBeforePublication(bool report, string locale)
    {
        var root = Root("历史门店无效编号");
        await service.GenerateAsync(root, HistoricalOptions);
        if (!report) Directory.Delete(Path.Combine(root, "pbip"), true);
        var storage = new SampleCsvStorage(Path.Combine(root, "data"));
        const string file = SampleTables.FileStore;
        RewriteFacts(storage, file, rows => rows[0][0] = "not-a-number");

        var error = await AssertRejectedSampleUnchanged(root, HistoricalOptions with { Locale = locale });
        Assert.Equal(3, error.ExitCode);
        Assert.Contains(locale == "en-us" ? $"{file}, row 2 ({SampleTables.AutoId})" :
            $"{file} 第 2 行 ({SampleTables.AutoId})", error.Message, StringComparison.Ordinal);
        Assert.Contains(locale == "en-us" ? "positive integer" : "正整数", error.Message, StringComparison.Ordinal);
    }

    /// <summary>使用仅一家门店、一个已关闭月份的实际工程, 精确复算可发布的上限及高一分的目标.</summary>
    [Theory]
    [InlineData(true, "zh-cn")]
    [InlineData(false, "en-us")]
    public async Task MonthlyTargetCurrencyLimitAllowsExactCentAndRejectsNextCent(bool report, string locale)
    {
        var options = new SampleDataOptions(locale, 1, 1, 14, "2023-11-01", "2024-01-31", 42);
        var root = Root("店月货币上限");
        await service.GenerateAsync(root, options);
        if (!report) Directory.Delete(Path.Combine(root, "pbip"), true);
        var storage = new SampleCsvStorage(Path.Combine(root, "data"));
        const string store = "SC_0001";
        const string month = "2024-01-01";
        const string end = "2024-01-31";
        const string limit = "922337203685477.58";
        RewriteFacts(storage, SampleTables.FileStore, rows =>
        {
            Assert.Equal(store, Assert.Single(rows)[1]);
            rows[0][4] = month;
            rows[0][9] = end;
        });
        WriteHistoricalRows(storage, SampleTables.FileInventory, ["1", "SKU_000001", "1", store, month]);
        WriteHistoricalRows(storage, SampleTables.FileOrder, ["1", "OC_0000001", store, month, month, "", "线上"]);
        WriteHistoricalRows(storage, SampleTables.FileSaleTarget, ["1", store, "测试门店", month, "0", month, end]);

        // 2024 年 1 月的全国目标按实际金额反推. 单门店分配的两个固定实绩分别对应上限与上限加一分.
        WriteHistoricalRows(storage, SampleTables.FileOrderItem, ["1", "OC_0000001", "SKU_000001", "942070932649418.25", "1", "1", "942070932649418.25"]);
        await service.IncrementAsync(root, options with { StartDate = "2024-02-16", EndDate = "2024-10-31" });
        var target = Assert.Single(storage.Read(SampleTables.FileSaleTarget));
        Assert.Equal(store, target[1]);
        Assert.Equal(month, target[3]);
        Assert.Equal(limit, target[4]);

        WriteHistoricalRows(storage, SampleTables.FileOrderItem, ["1", "OC_0000001", "SKU_000001", "942070932649418.26", "1", "1", "942070932649418.26"]);
        var error = await AssertRejectedSampleUnchanged(root, options);
        Assert.Equal(3, error.ExitCode);
        Assert.Contains(SampleTables.FileSaleTarget, error.Message, StringComparison.Ordinal);
        Assert.Contains(SampleTables.HeaderSaleTarget[4], error.Message, StringComparison.Ordinal);
        Assert.Contains(store, error.Message, StringComparison.Ordinal);
        Assert.Contains("2024-01", error.Message, StringComparison.Ordinal);
        Assert.Contains(limit, error.Message, StringComparison.Ordinal);
    }

    /// <summary>以一条受控记录替换指定的历史测试表, 复用正式表头及 CSV 写入规则.</summary>
    private static void WriteHistoricalRows(SampleCsvStorage storage, string file, string[] row)
    {
        using var writer = storage.Create(file, SampleTables.Header(file));
        writer.Write(row);
    }
}
