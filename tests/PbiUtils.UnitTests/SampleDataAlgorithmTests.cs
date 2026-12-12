// FilePath    : pbi-utils\tests\PbiUtils.UnitTests\SampleDataAlgorithmTests.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 验证 Go 数理金标, 五梯队, 数据关联, 日期边界, 库存和目标规则.

using System.Globalization;
using PbiUtils.Application.SampleData;
using PbiUtils.Core;
using PbiUtils.Infrastructure.SampleData;
using Xunit;

namespace PbiUtils.UnitTests;

/// <summary>真实资源与独立输出聚合验证纯业务迁移, 不依赖 UI 或 Go 运行时.</summary>
public sealed class SampleDataAlgorithmTests
{
    private static readonly SampleDataset Dataset = SampleResources.Load();
    private static readonly SampleDataOptions Options = new("zh-cn", 8, 9, 14, "2021-01-01", "2025-06-01", 42);
    private static readonly string[] collection = ["线上", "线下"];

    /// <summary>数值来自上游固定提交的 Go overlay 实测, 验证银行家舍入和 uint64 溢出兼容.</summary>
    [Fact]
    public void MathMatchesIndependentGoGoldenNumbers()
    {
        // 197aaf4b6c3fac28990814851640c21796d49263 的 TestCSharpGolden, 2026-10-14 本机执行.
        int[] ids = [1, 2, 7, 55, 10000];
        int[] indices = [0, 4, 3, 2, 3];
        for (var i = 0; i < ids.Length; i++) Assert.Equal(indices[i], SampleDataGenerator.StoreFactorIndex(ids[i], 5));
        (int Pid, int Ym, double Expected)[] targets = [(110000, 202501, 0.2389912830261509), (440000, 202608, 0.34639496081511756), (820000, 203012, 0.8265055204834385)];
        foreach (var (pid, ym, expected) in targets) AssertClose(expected, SampleDataGenerator.TargetFactorUniform(pid, ym));
        (int Dim, int Year, double Amp, double Expected)[] drift = [(0, 2025, 0.4, 0.7455483633549099), (100, 2026, 0.1, 1.0862986411040767), (200, 2024, 0.2, 0.9302760091719725), (300, 2026, 0.06, 1.0360681117956645), (400, 2026, 0.05, 1.0191535925392223)];
        foreach (var (dim, year, amp, expected) in drift) AssertClose(expected, SampleDataGenerator.SeasonYearDrift(dim, year, amp));
        double[] values = [-3, -1, 0, 0.5, 1, 3, 6];
        double[] probabilities = [0.0013498980316301035, 0.15865525393145707, 0.5, 0.6914624612740131, 0.8413447460685429, 0.9986501019683699, 0.9999999990134123];
        for (var i = 0; i < values.Length; i++) AssertClose(probabilities[i], SampleDataGenerator.StandardNormalCdf(values[i]));
        Assert.Equal(new[] { -2, -2, 0, 2, 2, 4 }, new[] { -2.5, -1.5, 0.5, 1.5, 2.5, 3.5 }.Select(SampleDataGenerator.RoundInt));
        Assert.Equal(1.12, SampleDataGenerator.Round(1.125, 2));
        Assert.Equal(1.38, SampleDataGenerator.Round(1.375, 2));
        AssertClose(1.2599632622692485, SampleDataGenerator.CategorySeasonFactor("A类", 2026, 1));
        AssertClose(0.710006427980716, SampleDataGenerator.CategorySeasonFactor("J类", 2025, 11));
        Assert.Equal(1, SampleDataGenerator.CategorySeasonFactor("未知", 2025, 1));
    }

    /// <summary>谐波均值严格为 1, 各旺月不同, 全部年度漂移在给定范围内.</summary>
    [Fact]
    public void SeasonalityRetainsPositiveUnitMeanAndDimensionDifferences()
    {
        (double Amp, double Peak)[][] groups =
        [
            [(0.24, 9.5), (0.22, 10.5), (0.20, 1), (0.19, 3), (0.18, 7), (0.17, 5), (0.15, 8.5), (0.13, 4), (0.10, 2.5), (0.07, 11)],
            [(0.55, 9), (0.50, 4), (0.45, 11), (0.60, 7.5), (0.50, 2.5), (0.55, 1)],
            [(0.60, 4.4), (0.45, 7.9), (0.55, 6.1), (0.50, 9.6), (0.70, 1), (0.60, 11.3), (0.50, 2.7)],
        ];
        foreach (var parameters in groups)
            for (var i = 0; i < parameters.Length; i++)
            {
                var values = Enumerable.Range(1, 12).Select(m => SampleDataGenerator.SeasonHarmonic(parameters[i].Amp, parameters[i].Peak, m)).ToArray();
                Assert.All(values, v => Assert.True(v > 0));
                AssertClose(1, values.Average());
                for (var j = i + 1; j < parameters.Length; j++)
                    Assert.True(Enumerable.Range(1, 12).Max(m => Math.Abs(values[m - 1] - SampleDataGenerator.SeasonHarmonic(parameters[j].Amp, parameters[j].Peak, m))) > 0.02);
            }
        for (var dimension = 0; dimension < 500; dimension++)
            for (var year = 2020; year <= 2030; year++) Assert.InRange(SampleDataGenerator.SeasonYearDrift(dimension, year, 0.05), 0.95, 1.05);
    }

    /// <summary>五梯队覆盖 34 省, 50 种子下双权重正值, 配额均值为 1, 块间严格有序.</summary>
    [Fact]
    public void ProvinceWeightModelKeepsCoverageNormalizationAndBoundaryExchange()
    {
        var uniqueBlocks = new HashSet<string>();
        int[] sizes = [8, 5, 7, 8, 6];
        for (var seed = 1; seed <= 50; seed++)
        {
            var model = new SampleDataGenerator(Options with { Seed = seed }, Dataset).ProvinceWeights;
            Assert.Equal(Dataset.Provinces.Select(p => p.ProvinceId).Order(), model.Quota.Keys.Order());
            AssertClose(1, model.Quota.Values.Average());
            Assert.All(model.Quota.Values, q => Assert.True(q > 0));
            Assert.All(model.Volume.Values, v => Assert.True(v > 0));
            var effective = model.Quota.Sum(p => p.Value / model.CityFactor[p.Key]);
            var effectiveVolume = model.Quota.Sum(p => p.Value / model.CityFactor[p.Key] * model.Volume[p.Key]);
            AssertClose(effective / effectiveVolume, model.VolumeScale);
            for (var b = 0; b < sizes.Length; b++)
            {
                Assert.Equal(sizes[b], model.Blocks[b].Length);
                if (b < sizes.Length - 1)
                {
                    var low = model.Blocks[b].Min(pid => model.Quota[pid] * model.Volume[pid]);
                    var nextHigh = model.Blocks[b + 1].Max(pid => model.Quota[pid] * model.Volume[pid]);
                    Assert.True(low > nextHigh, $"种子 {seed}, 梯队 {b}: {low} <= {nextHigh}");
                }
            }
            uniqueBlocks.Add(string.Join(',', model.Blocks.SelectMany(b => b)));
        }
        Assert.True(uniqueBlocks.Count > 40);
    }

    /// <summary>全量输出验证所有关联, 自增编号, 城市匹配, 日期范围与库存涵盖销售数量.</summary>
    [Fact]
    public void FullOutputPreservesRelationsFieldsBusinessDatesAndInventory()
    {
        var storage = new SampleTestStorage();
        var result = new SampleDataGenerator(Options, Dataset).GenerateAll(storage);
        Assert.Equal(11, storage.Tables.Count);
        Assert.Equal(result.Orders, storage.Tables[SampleTables.FileOrder].Count);
        foreach (var (file, rows) in storage.Tables)
            for (var i = 0; i < rows.Count; i++)
            {
                Assert.Equal(SampleTables.Header(file).Count, rows[i].Length);
                Assert.Equal((i + 1).ToString(CultureInfo.InvariantCulture), rows[i][0]);
            }
        var products = storage.Tables[SampleTables.FileProduct].ToDictionary(r => r[1]);
        var stores = storage.Tables[SampleTables.FileStore].ToDictionary(r => r[1]);
        var customers = storage.Tables[SampleTables.FileCustomer].ToDictionary(r => r[1]);
        var orders = storage.Tables[SampleTables.FileOrder].ToDictionary(r => r[1]);
        var cityNames = Dataset.Cities.ToDictionary(c => c.CityId, c => c.Name);
        foreach (var row in stores.Values) Assert.Equal(cityNames[Integer(row[5])], row[6]);
        var sold = new Dictionary<(string Store, string Product), int>();
        foreach (var row in orders.Values)
        {
            var store = stores[row[2]];
            var date = Date(row[3]);
            Assert.True(date >= Date(store[4]));
            Assert.True(date <= Date(Options.EndDate));
            if (store[9].Length > 0) Assert.True(date <= Date(store[9]));
            Assert.InRange(Date(row[4]).DayNumber - date.DayNumber, 9, 13);
            if (row[5].Length > 0) Assert.True(Date(Assert.Contains(row[5], customers)[5]) < date);
            Assert.Contains(row[6], collection);
        }
        foreach (var row in storage.Tables[SampleTables.FileOrderItem])
        {
            var order = Assert.Contains(row[1], orders);
            var product = Assert.Contains(row[2], products);
            Assert.Equal(Number(product[4]), Number(row[3]));
            Assert.True(Integer(row[5]) >= 1);
            var key = (order[2], row[2]);
            sold[key] = sold.GetValueOrDefault(key) + Integer(row[5]);
        }
        var received = storage.Tables[SampleTables.FileInventory].GroupBy(r => (Store: r[3], Product: r[1])).ToDictionary(g => g.Key, g => g.Sum(r => Integer(r[2])));
        foreach (var (key, quantity) in sold) Assert.InRange(received[key] - quantity, 0, 5);
        Assert.Equal(products.Count, products.Values.Select(r => r[3]).Distinct().Count());
        foreach (var row in products.Values)
        {
            Assert.Matches("^产品[A-Z0-9]{3}$", row[3]);
            Assert.Contains(row[3][2..], char.IsDigit);
            Assert.Contains(row[3][2..], char.IsAsciiLetter);
        }
    }

    /// <summary>1000 个产品保持价格截断, 右偏, 成本低于售价和 A–J 基本覆盖.</summary>
    [Fact]
    public void ProductPricesRetainLognormalDistributionAndCategoryCoverage()
    {
        var storage = new SampleTestStorage();
        new SampleDataGenerator(Options with { ProductCount = 1000, StoreCount = 1, StartDate = "2025-01-01", EndDate = "2025-03-02" }, Dataset).GenerateAll(storage);
        var rows = storage.Tables[SampleTables.FileProduct];
        foreach (var row in rows)
        {
            Assert.InRange(Number(row[4]), 1000, 30000);
            Assert.InRange(Number(row[5]), 0, Number(row[4]));
        }
        var prices = rows.Select(r => Number(r[4])).Order().ToArray();
        Assert.True(prices.Average() > prices[prices.Length / 2] * 1.2);
        Assert.True(rows.Select(r => r[2]).Distinct().Count() >= 8);
    }

    /// <summary>固定种子同时产生在营和已关门店, 验证全量订单、末批入库及目标均可覆盖各自最后一天.</summary>
    [Fact]
    public void FullWindowIncludesEndAndStoreClosingDay()
    {
        var storage = new SampleTestStorage();
        new SampleDataGenerator(Options with { Seed = 2 }, Dataset).GenerateAll(storage);
        var stores = storage.Tables[SampleTables.FileStore].ToDictionary(row => row[1]);
        var orders = storage.Tables[SampleTables.FileOrder];
        var inventory = storage.Tables[SampleTables.FileInventory];
        var targets = storage.Tables[SampleTables.FileSaleTarget];
        Assert.Contains(orders, row => row[3] == Options.EndDate);
        Assert.Contains(orders, row => row[3] == stores[row[2]][9]);
        foreach (var store in stores.Values)
        {
            var end = store[9].Length == 0 ? Options.EndDate : store[9];
            // 末批没有销量时不产生入库行. 端点有订单的门店必须在当天结算.
            if (orders.Any(row => row[2] == store[1] && row[3] == end))
                Assert.Contains(inventory, row => row[3] == store[1] && row[4] == end);
            Assert.Contains(targets, row => row[1] == store[1] && row[6] == end);
        }
    }

    /// <summary>长区间原种子分别触发出生前交易和全体关店. 核对全量日期顺序以及后续实际可追加.</summary>
    [Theory]
    [InlineData(16, 91216, 2030)]
    [InlineData(5, 91212, 2026)]
    [InlineData(1, 91212, 2050)]
    public void LongSamplesKeepCustomersAndOpenStores(int stores, int seed, int endYear)
    {
        var options = new SampleDataOptions("zh-cn", 3, stores, 90, "2001-01-01", $"{endYear}-12-31", seed);
        var storage = new SampleTestStorage();
        new SampleDataGenerator(options, Dataset).GenerateAll(storage);
        var active = storage.Tables[SampleTables.FileStore].Where(row => row[9].Length == 0).Select(row => row[1]).ToHashSet();
        Assert.NotEmpty(active);
        var customers = storage.Tables[SampleTables.FileCustomer].ToDictionary(row => row[1]);
        Assert.NotEmpty(customers);
        Assert.All(customers.Values, row => Assert.True(Date(row[3]) <= Date(row[5])));
        var orders = storage.Tables[SampleTables.FileOrder];
        var before = orders.Count;
        var next = options with { StartDate = $"{endYear + 1}-01-01", EndDate = $"{endYear + 1}-12-31" };
        new SampleDataGenerator(next, Dataset).AppendIncremental(storage);
        Assert.Contains(orders.Skip(before), row => active.Contains(row[2]));
        foreach (var row in orders.Where(row => row[5].Length != 0))
            Assert.True(Date(customers[row[5]][5]) < Date(row[3]));
    }

    /// <summary>增量支持前置或后置窗口, 端点包含, 全部已关时不打开写入器.</summary>
    [Fact]
    public void IncrementalWindowIncludesEndAndClosedStoreIntersection()
    {
        var storage = new SampleTestStorage();
        new SampleDataGenerator(Options with { StoreCount = 1, ProductCount = 1, StartDate = "2025-01-01", EndDate = "2025-05-01" }, Dataset).GenerateAll(storage);
        var store = storage.Tables[SampleTables.FileStore][0];
        store[4] = "2024-01-01";
        store[9] = "2025-07-15";
        var baseline = storage.Tables.ToDictionary(p => p.Key, p => p.Value.Select(r => r.ToArray()).ToList());
        var before = storage.Tables[SampleTables.FileOrder].Count;
        var options = Options with { StoreCount = 1, ProductCount = 1, StartDate = "2025-05-02", EndDate = "2025-08-31", Seed = 1 };
        new SampleDataGenerator(options, Dataset).AppendIncremental(storage);
        var added = storage.Tables[SampleTables.FileOrder].Skip(before).ToArray();
        Assert.NotEmpty(added);
        Assert.All(added, row => Assert.InRange(Date(row[3]), Date(options.StartDate), Date("2025-07-15")));
        // 单店省份低量级可在任意一天无单, 因此先定位同种子的第一个已知有订单日.
        // 将关店日缩到该日再重放独立基线, 其前每日无订单, 随机序列一致, 可精确验证端点包含.
        var endpoint = added.Min(r => Date(r[3]));
        var endpointStorage = new SampleTestStorage();
        foreach (var (file, rows) in baseline) endpointStorage.Tables[file] = [.. rows.Select(r => r.ToArray())];
        endpointStorage.Tables[SampleTables.FileStore][0][9] = endpoint.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        new SampleDataGenerator(options, Dataset).AppendIncremental(endpointStorage);
        Assert.Contains(endpointStorage.Tables[SampleTables.FileOrder].Skip(before), row => Date(row[3]) == endpoint);
        var targetDates = storage.Tables[SampleTables.FileSaleTarget].Select(row => Date(row[3])).ToArray();
        Assert.Equal(new DateOnly(2024, 1, 1), targetDates.Min());
        Assert.Equal(new DateOnly(2025, 7, 1), targetDates.Max());
        var writes = storage.AppendCount;
        var closed = options with { StartDate = "2025-09-01", EndDate = "2025-11-15" };
        var error = Assert.Throws<AppException>(() => new SampleDataGenerator(closed, Dataset).AppendIncremental(storage));
        Assert.Equal("SAMPLE_NO_ACTIVE_STORE", error.Code);
        Assert.Equal(writes, storage.AppendCount);
        var prior = new SampleDataGenerator(options with { StartDate = "2024-01-01", EndDate = "2024-05-01" }, Dataset).AppendIncremental(storage);
        Assert.True(prior.Orders > 0);
    }

    /// <summary>重叠窗口在写入前拒绝, 合法追加续接编号并保持无关维度和历史目标.</summary>
    [Fact]
    public void IncrementalRejectsOverlapThenPreservesFactHistoryAndContinuesIds()
    {
        var storage = new SampleTestStorage();
        new SampleDataGenerator(Options, Dataset).GenerateAll(storage);
        var orders = storage.Tables[SampleTables.FileOrder];
        var count = orders.Count;
        Assert.Throws<SampleDateConflictException>(() => new SampleDataGenerator(Options, Dataset).AppendIncremental(storage));
        Assert.Equal(count, orders.Count);
        Assert.Equal(0, storage.AppendCount);
        var maxOrder = orders.Max(r => Integer(r[1][3..]));
        var maxId = orders.Max(r => Integer(r[0]));
        var before = storage.Tables[SampleTables.FileSaleTarget].ToDictionary(r => (r[1], r[3]), r => r[4]);
        // 追加从六月二日开始, 六月目标随新订单重算, 只比较此前完整月份.
        var append = Options with { StartDate = "2025-06-02", EndDate = "2025-12-01" };
        var firstChangedMonth = Ym(Date(append.StartDate));
        var dimensions = storage.Tables.Where(p => p.Key is not (SampleTables.FileInventory or SampleTables.FileOrder or SampleTables.FileOrderItem or SampleTables.FileSaleTarget)).ToDictionary(p => p.Key, p => p.Value.Select(r => string.Join('|', r)).ToArray());
        var result = new SampleDataGenerator(append, Dataset).AppendIncremental(storage);
        Assert.True(result.Orders > 0);
        Assert.Equal("OC_" + (maxOrder + 1).ToString("D7", CultureInfo.InvariantCulture), orders[count][1]);
        Assert.Equal((maxId + 1).ToString(CultureInfo.InvariantCulture), orders[count][0]);
        foreach (var file in new[] { SampleTables.FileInventory, SampleTables.FileOrder, SampleTables.FileOrderItem })
            Assert.Equal(Enumerable.Range(1, storage.Tables[file].Count), storage.Tables[file].Select(r => Integer(r[0])));
        Assert.Equal(storage.Tables[SampleTables.FileOrder].Count, storage.Tables[SampleTables.FileOrder].Select(r => r[1]).Distinct().Count());
        foreach (var (file, values) in dimensions) Assert.Equal(values, storage.Tables[file].Select(r => string.Join('|', r)));
        var after = storage.Tables[SampleTables.FileSaleTarget].ToDictionary(r => (r[1], r[3]), r => r[4]);
        foreach (var (key, value) in before.Where(p => Ym(Date(p.Key.Item2)) < firstChangedMonth)) Assert.Equal(value, after[key]);
        storage.Tables.Remove(SampleTables.FileSaleTarget);
        new SampleDataGenerator(Options with { StartDate = "2026-01-01", EndDate = "2026-04-01" }, Dataset).AppendIncremental(storage);
        Assert.False(storage.Exists(SampleTables.FileSaleTarget));
    }

    /// <summary>任一事实表缺少自动编号时在追加前拒绝, 不按业务编号或行宽推测旧格式.</summary>
    [Theory]
    [InlineData(SampleTables.FileInventory)]
    [InlineData(SampleTables.FileOrder)]
    [InlineData(SampleTables.FileOrderItem)]
    public void IncrementalRejectsMissingAutoIdBeforeAppend(string file)
    {
        var storage = new SampleTestStorage();
        new SampleDataGenerator(Options, Dataset).GenerateAll(storage);
        Assert.NotEmpty(storage.Tables[file]);
        storage.Tables[file][0] = storage.Tables[file][0][1..];
        var before = storage.Tables.ToDictionary(pair => pair.Key, pair => pair.Value.Select(row => string.Join('|', row)).ToArray());
        var error = Assert.Throws<AppException>(() => new SampleDataGenerator(Options with { StartDate = "2025-06-02", EndDate = "2025-09-01" }, Dataset).AppendIncremental(storage));
        Assert.Equal("SAMPLE_DATA_INVALID", error.Code);
        Assert.Equal(0, storage.AppendCount);
        foreach (var (name, rows) in before) Assert.Equal(rows, storage.Tables[name].Select(row => string.Join('|', row)));
    }

    /// <summary>从实际订单日期独立归集每批结算日期, 对比每家门店的全量和追加入库记录.</summary>
    [Theory]
    [InlineData(5)]
    [InlineData(90)]
    [InlineData(180)]
    public void FullAndAppendSettleEveryConfiguredCycleAndAtWindowEnd(int cycle)
    {
        var options = new SampleDataOptions("zh-cn", 5, 3, cycle, "2023-01-01", "2024-02-15", 2605);
        var storage = new SampleTestStorage();
        new SampleDataGenerator(options, Dataset).GenerateAll(storage);
        var stores = storage.Tables[SampleTables.FileStore].ToDictionary(row => row[1]);
        var orders = storage.Tables[SampleTables.FileOrder];
        var inventory = storage.Tables[SampleTables.FileInventory];
        AssertDates(orders, inventory, Date(options.StartDate), Date(options.EndDate));
        var orderCount = orders.Count;
        var inventoryCount = inventory.Count;
        var append = options with { StartDate = "2024-02-16", EndDate = "2024-10-31" };
        new SampleDataGenerator(append, Dataset).AppendIncremental(storage);
        AssertDates(orders.Skip(orderCount), inventory.Skip(inventoryCount), Date(append.StartDate), Date(append.EndDate));

        void AssertDates(IEnumerable<string[]> sales, IEnumerable<string[]> receipts, DateOnly start, DateOnly end)
        {
            var expected = sales.Select(row =>
            {
                var open = Date(stores[row[2]][4]);
                var from = open > start ? open : start;
                var batch = (Date(row[3]).DayNumber - from.DayNumber) / cycle + 1;
                return (row[2], Math.Min(end.DayNumber, from.DayNumber + batch * cycle - 1));
            }).ToHashSet();
            Assert.NotEmpty(expected);
            Assert.Equal(expected.Order(), receipts.Select(row => (row[3], Date(row[4]).DayNumber)).Distinct().Order());
        }
    }

    /// <summary>复制同一种子基线, 将唯一客户注册日设为第一笔新增订单当天, 验证仅次日起可关联.</summary>
    [Fact]
    public void AppendAssignsOnlyCustomersRegisteredBeforeEachOrder()
    {
        var options = new SampleDataOptions("zh-cn", 5, 3, 90, "2023-01-01", "2024-02-15", 2605);
        var append = options with { StartDate = "2024-02-16", EndDate = "2024-10-31" };
        var storage = new SampleTestStorage();
        new SampleDataGenerator(options, Dataset).GenerateAll(storage);
        var historical = storage.Tables[SampleTables.FileOrder];
        foreach (var row in historical) row[5] = "";
        var count = historical.Count;
        var probe = new SampleTestStorage();
        foreach (var (file, rows) in storage.Tables) probe.Tables[file] = [.. rows];
        new SampleDataGenerator(append, Dataset).AppendIncremental(probe);
        var registration = probe.Tables[SampleTables.FileOrder][count][3];
        var customer = storage.Tables[SampleTables.FileCustomer][0];
        customer[5] = registration;
        storage.Tables[SampleTables.FileCustomer] = [customer];
        new SampleDataGenerator(append, Dataset).AppendIncremental(storage);
        var added = historical.Skip(count).ToArray();
        Assert.Contains(added, row => row[3] == registration);
        Assert.Contains(added, row => Date(row[3]) > Date(registration));
        Assert.All(added, row => Assert.Equal(Date(row[3]) > Date(registration) ? customer[1] : "", row[5]));
    }

    /// <summary>损坏事实时在打开任何追加写入器之前报告固定表、行、字段, 缺少可选目标表也必须核验.</summary>
    [Theory]
    [InlineData(SampleTables.FileOrderItem, 6, "invalid", true, "zh-cn")]
    [InlineData(SampleTables.FileOrderItem, 6, "", true, "zh-cn")]
    [InlineData(SampleTables.FileOrderItem, 6, "NaN", false, "zh-cn")]
    [InlineData(SampleTables.FileOrderItem, 6, "Infinity", true, "zh-cn")]
    [InlineData(SampleTables.FileOrderItem, 6, "0.01", false, "zh-cn")]
    [InlineData(SampleTables.FileOrderItem, 3, "100.001", true, "zh-cn")]
    [InlineData(SampleTables.FileOrderItem, 4, "0.999", true, "zh-cn")]
    [InlineData(SampleTables.FileOrderItem, 1, "OC_missing", true, "zh-cn")]
    [InlineData(SampleTables.FileOrderItem, 1, "", false, "zh-cn")]
    [InlineData(SampleTables.FileOrderItem, 2, "SKU_999999", false, "zh-cn")]
    [InlineData(SampleTables.FileInventory, 1, "SKU_999999", false, "zh-cn")]
    [InlineData(SampleTables.FileOrder, 1, "OC_0000001", true, "zh-cn")]
    [InlineData(SampleTables.FileOrder, 2, "SC_missing", true, "zh-cn")]
    [InlineData(SampleTables.FileOrder, 3, "2024-02-31", true, "zh-cn")]
    [InlineData(SampleTables.FileOrder, 4, "2024-02-31", true, "zh-cn")]
    [InlineData(SampleTables.FileOrder, 4, "2020-12-31", true, "zh-cn")]
    [InlineData(SampleTables.FileProduct, 4, "not-a-price", true, "zh-cn")]
    [InlineData(SampleTables.FileProduct, 1, "SKU_000001", false, "zh-cn")]
    [InlineData(SampleTables.FileProduct, 4, "-1", false, "zh-cn")]
    [InlineData(SampleTables.FileProduct, 4, "Infinity", true, "zh-cn")]
    [InlineData(SampleTables.FileSaleTarget, 1, "SC_missing", true, "zh-cn")]
    [InlineData(SampleTables.FileSaleTarget, 3, "2024-01-28", true, "zh-cn")]
    [InlineData(SampleTables.FileSaleTarget, 5, "2024-02-31", true, "zh-cn")]
    [InlineData(SampleTables.FileSaleTarget, 5, "2020-01-01", true, "zh-cn")]
    [InlineData(SampleTables.FileSaleTarget, 6, "2030-12-31", true, "zh-cn")]
    [InlineData(SampleTables.FileOrder, 5, "CC_missing", true, "zh-cn")]
    [InlineData(SampleTables.FileOrderItem, 1, "OC_missing", true, "en-us")]
    public void RejectsInvalidHistoricalFactWithLocationBeforeWriting(string file, int column, string value, bool hasTargets, string locale)
    {
        var options = new SampleDataOptions(locale, 5, 3, 90, "2023-01-01", "2024-02-15", 2605);
        var storage = new SampleTestStorage();
        new SampleDataGenerator(options, Dataset).GenerateAll(storage);
        if (!hasTargets) storage.Tables.Remove(SampleTables.FileSaleTarget);
        storage.Tables[file][1][column] = value;
        var error = Assert.Throws<AppException>(() => new SampleDataGenerator(options with { StartDate = "2024-02-16", EndDate = "2024-10-31" }, Dataset).AppendIncremental(storage));
        Assert.Equal("SAMPLE_DATA_INVALID", error.Code);
        Assert.Contains(file, error.Message, StringComparison.Ordinal);
        Assert.Contains(locale == "en-us" ? "row 3" : "第 3 行", error.Message, StringComparison.Ordinal);
        if (locale == "en-us") Assert.Contains("The referenced order does not exist", error.Message, StringComparison.Ordinal);
        if (file == SampleTables.FileProduct) Assert.Contains(storage.Tables[file][1][1], error.Message, StringComparison.Ordinal);
        Assert.Contains(SampleTables.Header(file)[column], error.Message, StringComparison.Ordinal);
        Assert.Equal(0, storage.AppendCount);
    }

    /// <summary>配置边界保持上游范围, 预取消不写任何表, 同生成器不允许重放.</summary>
    [Fact]
    public void ConfigurationCancellationAndSingleRunBoundaries()
    {
        Assert.Throws<AppException>(() => (Options with { ProductCount = 0 }).Validate());
        Assert.Throws<AppException>(() => (Options with { StoreCount = 10001 }).Validate());
        Assert.Throws<AppException>(() => (Options with { InventoryCycle = 4 }).Validate());
        Assert.Throws<AppException>(() => (Options with { InventoryCycle = 181 }).Validate());
        Assert.Throws<AppException>(() => (Options with { StartDate = "2025-05-01", EndDate = "2025-06-01" }).Validate());
        Assert.Throws<AppException>(() => (Options with { StartDate = "2025-02-29" }).Validate());
        var storage = new SampleTestStorage();
        Assert.ThrowsAny<OperationCanceledException>(() => new SampleDataGenerator(Options, Dataset).GenerateAll(storage, new CancellationToken(true)));
        Assert.Empty(storage.Tables);
        var generator = new SampleDataGenerator(Options with { ProductCount = 1, StoreCount = 1, StartDate = "2025-01-01", EndDate = "2025-03-02" }, Dataset);
        generator.GenerateAll(storage);
        Assert.Throws<InvalidOperationException>(() => generator.GenerateAll(storage));
    }

    /// <summary>全量固定种子可复现 C# 产物, 上游与 C# 的随机序列不要求逐字节相同.</summary>
    [Fact]
    public void FixedSeedReproducesAllTables()
    {
        var first = new SampleTestStorage(); var second = new SampleTestStorage();
        new SampleDataGenerator(Options, Dataset).GenerateAll(first);
        new SampleDataGenerator(Options, Dataset).GenerateAll(second);
        foreach (var file in SampleTables.AllFiles) Assert.Equal(first.Tables[file].Select(r => string.Join('|', r)), second.Tables[file].Select(r => string.Join('|', r)));
    }

    /// <summary>误差限制为双精度计算误差, 不用舍入隐藏散列规则差异.</summary>
    private static void AssertClose(double expected, double actual) => Assert.True(Math.Abs(expected - actual) < 1e-13, $"expected {expected:R}, actual {actual:R}");
    /// <summary>按文化不变格式解析测试 CSV 日期.</summary>
    private static DateOnly Date(string value) => DateOnly.ParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture);
    /// <summary>解析测试 CSV 数字.</summary>
    private static double Number(string value) => double.Parse(value, CultureInfo.InvariantCulture);
    /// <summary>解析测试 CSV 整数.</summary>
    private static int Integer(string value) => int.Parse(value, CultureInfo.InvariantCulture);
    /// <summary>转换年月键.</summary>
    private static int Ym(DateOnly date) => date.Year * 100 + date.Month;
}

/// <summary>小规模逻辑验收用表存储, 与生产流式接口一致.</summary>
internal sealed class SampleTestStorage : ISampleTableStorage
{
    public Dictionary<string, List<string[]>> Tables { get; } = [];
    public int AppendCount { get; private set; }
    /// <inheritdoc/>
    public ISampleRowWriter Create(string fileName, IReadOnlyList<string> header) { Tables[fileName] = []; return new SampleTestRowWriter(row => Tables[fileName].Add([.. row])); }
    /// <inheritdoc/>
    public ISampleRowWriter Append(string fileName) { AppendCount++; return new SampleTestRowWriter(row => Tables[fileName].Add([.. row])); }
    /// <inheritdoc/>
    public IEnumerable<string[]> Read(string fileName) => Tables[fileName];
    /// <inheritdoc/>
    public bool Exists(string fileName) => Tables.ContainsKey(fileName);
}

/// <summary>测试行接收器. 生产路径由独立真实 CSV 存储测试验证.</summary>
/// <param name="write">逐行记录或聚合输出的同步回调.</param>
internal sealed class SampleTestRowWriter(Action<IReadOnlyList<string>> write) : ISampleRowWriter
{
    /// <inheritdoc/>
    public void Write(IReadOnlyList<string> row) => write(row);
    /// <inheritdoc/>
    public void Dispose() { }
}
