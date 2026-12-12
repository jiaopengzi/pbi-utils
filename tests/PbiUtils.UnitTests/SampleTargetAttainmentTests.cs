// FilePath    : pbi-utils\tests\PbiUtils.UnitTests\SampleTargetAttainmentTests.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 从样例订单与地理表独立汇总, 验证各期间的目标完成率与有效日期.

using System.Globalization;
using PbiUtils.Application.SampleData;
using PbiUtils.Infrastructure.SampleData;
using Xunit;

namespace PbiUtils.UnitTests;

public sealed class SampleTargetAttainmentTests
{
    private static readonly SampleDataset Dataset = SampleResources.Load();
    private static readonly SampleDataOptions Options = new("zh-cn", 8, 35, 14, "2025-07-17", "2026-09-10", 42);

    private sealed record StoreMonth(string Region, string Province, string City, string Store, DateOnly Month, decimal Sales, decimal Target);

    /// <summary>全量与同月续加后均从订单明细重新计算. 每级地理分组必须在月, 季, 年和全期满足各自的完成率区间.</summary>
    [Fact]
    public void FullAndIncrementalTargetsMeetGeographicBandsThroughTheRequestedDay()
    {
        var storage = new SampleTestStorage();
        new SampleDataGenerator(Options, Dataset).GenerateAll(storage);
        AssertAttainment(storage, Date(Options.EndDate));

        var append = Options with { StartDate = "2026-09-11", EndDate = "2026-11-25" };
        var result = new SampleDataGenerator(append, Dataset).AppendIncremental(storage);
        Assert.True(result.Orders > 0);
        AssertAttainment(storage, Date(append.EndDate));
    }

    /// <summary>跨年首日没有全量订单, 前置追加保留已观察的零销售日及其截止日期.</summary>
    [Fact]
    public void EarlierAppendPreservesObservedDayWithoutSales()
    {
        var storage = new SampleTestStorage();
        // 单店固定种子在元旦恰好没有订单, 观察截止日只能从目标表恢复.
        new SampleDataGenerator(Options with { StoreCount = 1, StartDate = "2025-06-01", EndDate = "2026-01-01" }, Dataset).GenerateAll(storage);
        Assert.DoesNotContain(storage.Read(SampleTables.FileOrder), row => row[3] == "2026-01-01");
        var january = storage.Read(SampleTables.FileSaleTarget).Where(row => row[3] == "2026-01-01").ToArray();
        Assert.NotEmpty(january);
        Assert.All(january, row =>
        {
            Assert.Equal(0m, Amount(row[4]));
            Assert.Equal("2026-01-01", row[5]);
            Assert.Equal("2026-01-01", row[6]);
        });
        storage.Tables[SampleTables.FileStore][0][4] = "2025-01-01";
        var added = new SampleDataGenerator(Options with { StartDate = "2025-01-01", EndDate = "2025-03-31" }, Dataset).AppendIncremental(storage);
        Assert.True(added.Orders > 0);
        var after = storage.Read(SampleTables.FileSaleTarget).Where(row => Date(row[3]).Year == 2026).ToArray();
        Assert.Equal(january.Select(row => row[1..]), after.Select(row => row[1..]));
    }

    /// <summary>更换北京的省和大区为有效的 64 位键后, 重算历史目标须按实际地区分组, 各级具名汇总仍覆盖全部实绩和目标.</summary>
    [Fact]
    public void AppendUsesReportGeographyForHistoricalTargets()
    {
        var storage = new SampleTestStorage();
        new SampleDataGenerator(Options, Dataset).GenerateAll(storage);
        var previous = storage.Read(SampleTables.FileSaleTarget).Select(row => row[4]).ToArray();
        var city = storage.Tables[SampleTables.FileCity].Single(row => row[2] == "110000");
        var province = storage.Tables[SampleTables.FileProvince].Single(row => row[2] == city[1]);
        var region = storage.Tables[SampleTables.FileRegion].Single(row => row[1] == province[1]);
        foreach (var row in storage.Tables[SampleTables.FileCity].Where(row => row[1] == province[2])) row[1] = "5000000000";
        province[2] = "5000000000";
        foreach (var row in storage.Tables[SampleTables.FileProvince].Where(row => row[1] == region[1])) row[1] = "6000000000";
        region[1] = "6000000000";

        // 从下一月开始追加, 保持历史月份销售不变, 只比较原有店月的目标.
        var append = Options with { StartDate = "2026-10-01", EndDate = "2026-12-31" };
        new SampleDataGenerator(append, Dataset).AppendIncremental(storage, true);
        string[] updated = [.. storage.Read(SampleTables.FileSaleTarget).Where(row => Date(row[3]) < Date(append.StartDate)).Select(row => row[4])];
        Assert.Equal(previous.Length, updated.Length);
        Assert.NotEqual(previous, updated);
        AssertAttainment(storage, Date(append.EndDate));
    }

    /// <summary>一分销售额也能获得正目标并满足整体区间, 零成交门店保留零目标.</summary>
    [Fact]
    public void PennyOfSalesSurvivesTargetRounding()
    {
        var storage = new SampleTestStorage();
        new SampleDataGenerator(Options with { StoreCount = 2, StartDate = "2026-05-01", EndDate = "2026-08-31" }, Dataset).GenerateAll(storage);
        var orders = storage.Tables[SampleTables.FileOrder];
        var items = storage.Tables[SampleTables.FileOrderItem];
        var item = items[0];
        var order = orders.Single(row => row[1] == item[1]);
        // 保留明细归属, 将其余行的折扣设为零; 唯一成交按一件单价 0.05 的商品打一折, 半分进一分.
        foreach (var row in items)
        {
            row[4] = "0";
            row[6] = "0";
        }
        item[3] = "0.05";
        item[4] = "0.10";
        item[5] = "1";
        item[6] = "0.01";
        // 跨月追加以触发历史重算, 排除新月份的销售.
        var append = Options with { StartDate = "2026-09-01", EndDate = "2026-11-30" };
        new SampleDataGenerator(append, Dataset).AppendIncremental(storage);
        var target = Assert.Single(storage.Read(SampleTables.FileSaleTarget), row => Date(row[3]) < Date(append.StartDate) && Amount(row[4]) > 0);
        Assert.Equal(order[2], target[1]);
        Assert.Equal(order[3][..7], target[3][..7]);
        Assert.Equal(0.01m, Amount(target[4]));
    }

    /// <summary>从输出的地理键与订单明细连接店月目标, 核对唯一性, 营业日期与每个汇总区间. 缺行或越界使断言失败.</summary>
    /// <param name="storage">本次全量或增量完成的业务表.</param>
    /// <param name="cutoff">含当日的目标有效上限.</param>
    private static void AssertAttainment(SampleTestStorage storage, DateOnly cutoff)
    {
        var orders = storage.Read(SampleTables.FileOrder).ToDictionary(row => row[1]);
        var items = storage.Read(SampleTables.FileOrderItem).ToArray();
        Assert.All(items, row => Assert.Equal(Amount(row[6]),
            decimal.Round(Amount(row[3]) * Amount(row[4]) * Amount(row[5]), 2, MidpointRounding.AwayFromZero)));
        var sales = items
            .GroupBy(row => (orders[row[1]][2], orders[row[1]][3][..7]))
            .ToDictionary(group => group.Key, group => group.Sum(row => Amount(row[6])));
        var targets = storage.Read(SampleTables.FileSaleTarget).ToDictionary(row => (row[1], Date(row[3])));
        var cities = storage.Read(SampleTables.FileCity).ToDictionary(row => row[2], row => row[1]);
        var provinces = storage.Read(SampleTables.FileProvince).ToDictionary(row => row[2], row => row[1]);
        var regions = storage.Read(SampleTables.FileRegion).ToDictionary(row => row[1], row => row[2]);
        var observations = new List<StoreMonth>();
        foreach (var store in storage.Read(SampleTables.FileStore))
        {
            var code = store[1];
            var city = store[5];
            var province = cities[city];
            var open = Date(store[4]);
            var last = store[9].Length > 0 && Date(store[9]) < cutoff ? Date(store[9]) : cutoff;
            for (var month = new DateOnly(open.Year, open.Month, 1); month <= last; month = month.AddMonths(1))
            {
                var row = targets[(code, month)];
                var endOfMonth = month.AddMonths(1).AddDays(-1);
                Assert.Equal(store[2], row[2]);
                Assert.Equal(month < open ? open : month, Date(row[5]));
                Assert.Equal(endOfMonth > last ? last : endOfMonth, Date(row[6]));
                var actual = sales.GetValueOrDefault((code, row[3][..7]));
                var target = Amount(row[4]);
                Assert.Equal(decimal.Round(target, 2), target);
                if (actual == 0) Assert.Equal(0m, target);
                else Assert.True(target > 0);
                observations.Add(new(regions[provinces[province]], province, city, code, month, actual, target));
            }
        }
        Assert.Equal(targets.Count, observations.Count);
        Assert.Equal(sales.Values.Sum(), observations.Sum(row => row.Sales));
        Assert.Equal(targets.Values.Sum(row => Amount(row[4])), observations.Sum(row => row.Target));
        Assert.All(observations, row => Assert.False(string.IsNullOrWhiteSpace(row.Region)));
        var active = observations.Where(row => row.Sales > 0).ToList();
        Assert.Contains(active, row => row.Sales > row.Target);
        Assert.Contains(active, row => row.Sales < row.Target);
        Func<DateOnly, int>[] periods = [month => month.Year * 100 + month.Month, month => month.Year * 10 + (month.Month - 1) / 3 + 1, month => month.Year, _ => 0];
        (Func<StoreMonth, string> Key, decimal Min, decimal Max)[] levels =
        [
            (_ => "总计", 0.98m, 1.10m),
            (row => row.Region, 0.90m, 1.20m),
            (row => row.Province, 0.90m, 1.20m),
            (row => row.City, 0.70m, 1.40m),
            (row => row.Store, 0.70m, 1.40m)
        ];
        foreach (var period in periods)
            foreach (var (key, min, max) in levels)
                foreach (var group in active.GroupBy(row => (period(row.Month), key(row))))
                {
                    var rate = group.Sum(row => row.Sales) / group.Sum(row => row.Target);
                    Assert.True(rate >= min && rate <= max, $"{group.Key}: {rate:P4} 应位于 [{min:P0}, {max:P0}].");
                }
    }

    /// <summary>按示例 CSV 的固定格式解析必需日期, 无效值使测试失败.</summary>
    private static DateOnly Date(string value) => DateOnly.ParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>按固定文化精确解析 CSV 金额, 无效值使测试失败.</summary>
    private static decimal Amount(string value) => decimal.Parse(value, CultureInfo.InvariantCulture);
}
