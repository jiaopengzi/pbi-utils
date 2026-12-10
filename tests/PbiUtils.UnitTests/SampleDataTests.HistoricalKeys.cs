// FilePath    : pbi-utils\tests\PbiUtils.UnitTests\SampleDataTests.HistoricalKeys.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 核对历史 CSV 的模型键比较、库存和销量约束及追加失败后的完整文件内容.

using System.Globalization;
using PbiUtils.Application.SampleData;
using PbiUtils.Core;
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

    /// <summary>分别破坏历史商品、门店、入库或明细字段, 核验错误行、列、原因和追加前后的全部文件.</summary>
    [Theory]
    [InlineData(SampleTables.FileInventory, 3, "SC_missing", "找不到对应门店")]
    [InlineData(SampleTables.FileInventory, 2, "invalid", "正整数")]
    [InlineData(SampleTables.FileInventory, 2, "0", "正整数")]
    [InlineData(SampleTables.FileInventory, 2, "-1", "正整数")]
    [InlineData(SampleTables.FileInventory, 2, "1.5", "正整数")]
    [InlineData(SampleTables.FileOrderItem, 5, "-2", "正整数")]
    [InlineData(SampleTables.FileOrderItem, 5, "0", "正整数")]
    [InlineData(SampleTables.FileOrderItem, 5, "1.5", "正整数")]
    [InlineData(SampleTables.FileProduct, 5, "invalid", "SKU_000001")]
    [InlineData(SampleTables.FileProduct, 5, "1E999", "有限数值")]
    [InlineData(SampleTables.FileStore, 5, "999999", SampleTables.FileCity)]
    [InlineData(SampleTables.FileCity, 1, "999999", SampleTables.FileProvince)]
    [InlineData(SampleTables.FileProvince, 1, "999999", SampleTables.FileRegion)]
    [InlineData(SampleTables.FileRegion, 1, "", "64 位整数")]
    [InlineData(SampleTables.FileProvince, 2, "9223372036854775808", "64 位整数")]
    [InlineData(SampleTables.FileCity, 1, "1.5", "64 位整数")]
    public async Task InvalidHistoricalFieldPreservesProject(string file, int column, string value, string reason)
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

    /// <summary>带前导零的同值地区键也会导致模型一端重复, 英文诊断定位两条记录并保持全工程不变.</summary>
    [Theory]
    [InlineData(SampleTables.FileRegion, 1)]
    [InlineData(SampleTables.FileProvince, 2)]
    [InlineData(SampleTables.FileCity, 2)]
    public async Task DuplicateGeographyKeyPreservesProject(string file, int column)
    {
        var root = Root("重复地区");
        await service.GenerateAsync(root, HistoricalOptions);
        var storage = new SampleCsvStorage(Path.Combine(root, "data"));
        var rows = storage.Read(file).ToArray();
        rows[1][column] = "0" + rows[0][column];
        using (var writer = storage.Create(file, SampleTables.Header(file)))
            foreach (var row in rows) writer.Write(row);

        var error = await AssertRejectedSampleUnchanged(root, HistoricalOptions with { Locale = "en-us" });
        Assert.Contains($"{file}, row 3 ({SampleTables.Header(file)[column]})", error.Message, StringComparison.Ordinal);
        Assert.Contains("first seen on row 2", error.Message, StringComparison.Ordinal);
    }

    /// <summary>从真实城市表移除门店所用键后拒绝报表追加. 仅保留六张必需表时仍可追加, 地理和目标表保持缺失.</summary>
    [Fact]
    public async Task StoreCityMustExistInReportCsvOnly()
    {
        var root = Root("城市外键");
        await service.GenerateAsync(root, HistoricalOptions);
        var data = Path.Combine(root, "data");
        var storage = new SampleCsvStorage(data);
        var city = storage.Read(SampleTables.FileStore).First()[5];
        var cities = storage.Read(SampleTables.FileCity).Where(row => row[2] != city).ToArray();
        using (var writer = storage.Create(SampleTables.FileCity, SampleTables.HeaderCity))
            foreach (var row in cities) writer.Write(row);
        var error = await AssertRejectedSampleUnchanged(root, HistoricalOptions with { Locale = "en-us" });
        Assert.Contains($"{SampleTables.FileStore}, row 2 ({SampleTables.HeaderStore[5]})", error.Message, StringComparison.Ordinal);
        Assert.Contains(SampleTables.FileCity, error.Message, StringComparison.Ordinal);

        Directory.Delete(Path.Combine(root, "pbip"), true);
        foreach (var file in new[] { SampleTables.FileSaleTarget, SampleTables.FileRegion, SampleTables.FileProvince, SampleTables.FileCity, SampleTables.FileDistrict })
            File.Delete(Path.Combine(data, file));
        var result = await service.IncrementAsync(root, HistoricalOptions with { StartDate = "2024-02-16", EndDate = "2024-10-31" });
        Assert.True(result.Result.Orders > 0);
        Assert.Equal(6, result.State.Tables.Count);
    }

    /// <summary>合法零成本、多位小数成本、开业前备货及文本不同但相等的 64 位城市键均可追加, 并保留原始历史行.</summary>
    [Fact]
    public async Task ZeroCostPreopeningStockAndEquivalentInt64CityKeysCanAppend()
    {
        var root = Root("合法历史");
        await service.GenerateAsync(root, HistoricalOptions);
        var storage = new SampleCsvStorage(Path.Combine(root, "data"));
        var stores = storage.Read(SampleTables.FileStore).ToArray();
        var firstCity = stores[0][5];
        foreach (var store in stores.Where(row => row[5] == firstCity)) store[5] = "05000000000";
        var products = storage.Read(SampleTables.FileProduct).ToArray();
        products[0][5] = "0.00";
        products[1][5] = "12.34567";
        var stock = storage.Read(SampleTables.FileInventory).ToArray();
        var opening = stores.Single(row => row[1] == stock[0][3])[4];
        stock[0][4] = Date(DateOnly.ParseExact(opening, "yyyy-MM-dd", CultureInfo.InvariantCulture).AddDays(-1));
        var cities = storage.Read(SampleTables.FileCity).ToArray();
        cities.Single(row => row[2] == firstCity)[2] = "5000000000";
        foreach (var (file, rows) in new[] { (SampleTables.FileCity, cities), (SampleTables.FileStore, stores),
            (SampleTables.FileProduct, products), (SampleTables.FileInventory, stock) })
        {
            using var writer = storage.Create(file, SampleTables.Header(file));
            foreach (var row in rows) writer.Write(row);
        }

        var result = await service.IncrementAsync(root, HistoricalOptions with { StartDate = "2024-02-16", EndDate = "2024-10-31" });
        Assert.True(result.Result.Orders > 0);
        Assert.Equal(stock[0], storage.Read(SampleTables.FileInventory).First());
        Assert.Equal(products, storage.Read(SampleTables.FileProduct));
    }

    /// <summary>真实独占锁返回 I/O 错误; 同目录移除两张必需表后一次列出全部缺表并保留其余文件.</summary>
    [Fact]
    public async Task LockedAndMissingCsvFilesHaveDistinctAppendDiagnostics()
    {
        var root = Root("缺表与占用");
        await service.GenerateAsync(root, HistoricalOptions);
        Directory.Delete(Path.Combine(root, "pbip"), true);
        var inventory = Path.Combine(root, "data", SampleTables.FileInventory);
        var items = Path.Combine(root, "data", SampleTables.FileOrderItem);
        var append = HistoricalOptions with { Locale = "en-us", StartDate = "2024-02-16", EndDate = "2024-10-31" };
        var before = SampleDataPublication.Fingerprint(root, default);
        using (var locked = new FileStream(inventory, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var blocked = await Assert.ThrowsAsync<AppException>(() => service.IncrementAsync(root, append));
            Assert.Equal("SAMPLE_IO_FAILED", blocked.Code);
            Assert.Equal(4, blocked.ExitCode);
        }
        Assert.Equal(before, SampleDataPublication.Fingerprint(root, default));
        File.Delete(inventory);
        File.Delete(items);
        var remaining = SampleDataPublication.Fingerprint(root, default);
        var missing = await Assert.ThrowsAsync<AppException>(() => service.IncrementAsync(root, append));
        Assert.Equal("SAMPLE_NO_BASE_DATA", missing.Code);
        Assert.Equal(3, missing.ExitCode);
        Assert.Contains($"{SampleTables.FileInventory}, {SampleTables.FileOrderItem}", missing.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(SampleTables.FileOrder, missing.Message, StringComparison.Ordinal);
        Assert.Equal(remaining, SampleDataPublication.Fingerprint(root, default));
        AssertNoStage();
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
