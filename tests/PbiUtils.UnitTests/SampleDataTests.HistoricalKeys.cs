// FilePath    : pbi-utils\tests\PbiUtils.UnitTests\SampleDataTests.HistoricalKeys.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 核对历史 CSV 的模型键比较、库存和销量约束及追加失败后的完整文件内容.

using System.Globalization;
using PbiUtils.Application.SampleData;
using PbiUtils.Infrastructure.SampleData;
using Xunit;

namespace PbiUtils.UnitTests;

public sealed partial class SampleDataTests
{
    private static readonly SampleDataOptions HistoricalOptions = new("zh-cn", 5, 3, 90, "2023-01-01", "2024-02-15", 2605);

    /// <summary>在维度或订单主表追加新的自动编号和大小写变体, 验证错误指向两行及字段, 全工程哈希不变.</summary>
    [Theory]
    [InlineData(SampleTables.FileStore, "zh-cn")]
    [InlineData(SampleTables.FileCustomer, "en-us")]
    [InlineData(SampleTables.FileOrder, "zh-cn")]
    public async Task HistoricalKeyCollisionReportsBothRowsAndPreservesProject(string file, string locale)
    {
        var options = HistoricalOptions with { Locale = locale };
        var root = Root("重复模型键");
        await service.GenerateAsync(root, options);
        var storage = new SampleCsvStorage(Path.Combine(root, "data"));
        var rows = storage.Read(file).ToList();
        var duplicate = rows[0];
        duplicate[0] = (rows.Max(row => int.Parse(row[0], CultureInfo.InvariantCulture)) + 1).ToString(CultureInfo.InvariantCulture);
        duplicate[1] = duplicate[1].ToLowerInvariant();
        using (var writer = storage.Append(file)) writer.Write(duplicate);

        var error = await AssertRejectedSampleUnchanged(root, options);
        Assert.Contains(file, error.Message, StringComparison.Ordinal);
        Assert.Contains(SampleTables.Header(file)[1], error.Message, StringComparison.Ordinal);
        Assert.Contains(locale == "en-us" ? "first seen on row 2" : "首次出现于第 2 行", error.Message, StringComparison.Ordinal);
        Assert.Contains(locale == "en-us" ? $"row {rows.Count + 2} (" : $"第 {rows.Count + 2} 行 (", error.Message, StringComparison.Ordinal);
    }

    /// <summary>向库存或明细各注入一个无效字段, 核验错误行、列、原因和追加前后的全部文件.</summary>
    [Theory]
    [InlineData(SampleTables.FileInventory, 3, "SC_missing", "找不到对应门店")]
    [InlineData(SampleTables.FileInventory, 2, "invalid", "正整数")]
    [InlineData(SampleTables.FileInventory, 2, "0", "正整数")]
    [InlineData(SampleTables.FileInventory, 2, "-1", "正整数")]
    [InlineData(SampleTables.FileInventory, 2, "1.5", "正整数")]
    [InlineData(SampleTables.FileOrderItem, 5, "-2", "正整数")]
    [InlineData(SampleTables.FileOrderItem, 5, "0", "正整数")]
    [InlineData(SampleTables.FileOrderItem, 5, "1.5", "正整数")]
    public async Task InvalidHistoricalInventoryOrSalesQuantityPreservesProject(string file, int column, string value, string reason)
    {
        var root = Root("损坏事实");
        await service.GenerateAsync(root, HistoricalOptions);
        var storage = new SampleCsvStorage(Path.Combine(root, "data"));
        var rows = storage.Read(file).ToList();
        rows[0][column] = value;
        using (var writer = storage.Create(file, SampleTables.Header(file)))
            foreach (var row in rows) writer.Write(row);

        var error = await AssertRejectedSampleUnchanged(root, HistoricalOptions);
        Assert.Contains($"{file} 第 2 行 ({SampleTables.Header(file)[column]})", error.Message, StringComparison.Ordinal);
        Assert.Contains(reason, error.Message, StringComparison.Ordinal);
    }

    /// <summary>大小写不同的合法事实外键及正整数数量可追加, 已完整月份的店月目标仍归入原维度键.</summary>
    [Fact]
    public async Task HistoricalReferencesUseModelCaseComparisonAndPreserveMonthlyTargets()
    {
        var root = Root("大小写外键");
        await service.GenerateAsync(root, HistoricalOptions);
        var storage = new SampleCsvStorage(Path.Combine(root, "data"));
        var oldTargets = storage.Read(SampleTables.FileSaleTarget).ToArray();
        Assert.Contains(oldTargets, row => decimal.Parse(row[4], CultureInfo.InvariantCulture) > 0);
        Assert.Contains(storage.Read(SampleTables.FileOrder), row => row[5].Length != 0);
        foreach (var (file, columns) in new (string, int[])[]
        {
            (SampleTables.FileInventory, [1, 3]),
            (SampleTables.FileOrder, [2, 5]),
            (SampleTables.FileOrderItem, [1, 2]),
            (SampleTables.FileSaleTarget, [1])
        })
        {
            var rows = storage.Read(file).ToArray();
            using var writer = storage.Create(file, SampleTables.Header(file));
            foreach (var row in rows)
            {
                foreach (var column in columns) row[column] = row[column].ToLowerInvariant();
                writer.Write(row);
            }
        }

        var result = await service.IncrementAsync(root, HistoricalOptions with { StartDate = "2024-03-01", EndDate = "2024-10-31" });
        Assert.True(result.Result.Orders > 0);
        var closedMonths = oldTargets.Where(row => string.CompareOrdinal(row[3], "2024-02-01") < 0).ToArray();
        Assert.Contains(closedMonths, row => decimal.Parse(row[4], CultureInfo.InvariantCulture) > 0);
        Assert.Equal(closedMonths, storage.Read(SampleTables.FileSaleTarget).Take(closedMonths.Length));
    }
}
