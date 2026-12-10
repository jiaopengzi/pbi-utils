// FilePath    : pbi-utils\src\PbiUtils.Application\SampleData\SampleDataGenerator.Targets.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 依照观察期内的门店月实绩分配销售目标, 保持各级完成率和金额可加总.

using PbiUtils.Core;

namespace PbiUtils.Application.SampleData;

public sealed partial class SampleDataGenerator
{
    // Currency.Type 以 64 位有符号整数保存万分位. 对仅有整分的目标取其正向上限的整分部分.
    private const long MaxTargetCents = long.MaxValue / 100;

    /// <summary>累计一条订单明细的已舍入销售金额, 门店编号和订单月份共同确定目标粒度.</summary>
    private void AccumulateStoreSales(string storeCode, DateOnly orderDate, decimal amount)
    {
        var key = (storeCode, new DateOnly(orderDate.Year, orderDate.Month, 1));
        _storeSales[key] = _storeSales.GetValueOrDefault(key) + amount;
    }

    /// <summary>逐月分配全国、省份与门店目标, 写出门店营业期和观察期相交的唯一店月明细.</summary>
    /// <param name="storage">本轮暂存区, 写入失败或取消由外层事务处理.</param>
    /// <param name="observedThrough">已生成数据的截止日期, 包括当月无订单的情况.</param>
    /// <exception cref="AppException">实际分配的店月目标超出报表可表示范围时报告门店、月份和输出字段.</exception>
    private void GenerateSaleTargets(ISampleTableStorage storage, DateOnly observedThrough)
    {
        using var writer = storage.Create(SampleTables.FileSaleTarget, SampleTables.HeaderSaleTarget);
        if (_stores.Count == 0) return;
        var first = _stores.Min(store => store.OpenDate);
        var id = 0;
        for (var month = new DateOnly(first.Year, first.Month, 1); month <= observedThrough; month = month.AddMonths(1))
        {
            var monthEnd = month.AddMonths(1).AddDays(-1);
            var last = observedThrough < monthEnd ? observedThrough : monthEnd;
            List<(Store Store, DateOnly From, DateOnly To, TargetBudget Budget)> rows = [];
            foreach (var store in _stores)
            {
                _cancellationToken.ThrowIfCancellationRequested();
                var from = store.OpenDate > month ? store.OpenDate : month;
                var to = store.CloseDate is { } close && close < last ? close : last;
                if (from > to) continue;
                var salesCents = _storeSales.GetValueOrDefault((store.Code, month)) * 100m;
                var budget = new TargetBudget(salesCents, 0.70m, 1.40m, PerformanceScore(store.CityId, store.Id, month));
                rows.Add((store, from, to, budget));
            }

            // 城市汇总门店, 大区汇总省份. 同一区间内金额相加后仍满足该级完成率上下界.
            var provinces = rows.GroupBy(row => _cityToProvince.GetValueOrDefault(row.Store.CityId, -1))
                .Select(group => TargetBudget.Combine([.. group.Select(row => row.Budget)], 0.90m, 1.20m,
                    PerformanceScore(_provinceToRegion.GetValueOrDefault(group.Key, -1), group.Key, month)))
                .ToArray();
            var national = TargetBudget.Combine(provinces, 0.98m, 1.10m, PerformanceScore(0, 0, month));
            national.Distribute();
            foreach (var row in rows)
            {
                _cancellationToken.ThrowIfCancellationRequested();
                var amount = row.Budget.Amount;
                if (amount is < 0 or > MaxTargetCents)
                {
                    var storeMonth = $"{row.Store.Code} {D(month)}";
                    var limit = F(MaxTargetCents / 100m);
                    throw InvalidField(SampleTables.FileSaleTarget, checked(id + 2), 4,
                        $"门店月份 {storeMonth} 的目标金额须在 0 到 {limit} 之间",
                        $"The target amount for store and month {storeMonth} must be between 0 and {limit}");
                }
                writer.Write([I(checked(++id)), row.Store.Code, row.Store.Name, D(month), F(amount / 100m), D(row.From), D(row.To)]);
            }
        }
    }

    /// <summary>结合上级年度表现、本级季度变化和当月扰动, 返回可从维度编号和年月重建的 [0,1) 系数.</summary>
    private static decimal PerformanceScore(long parentId, long id, DateOnly month)
    {
        var year = month.Year;
        var quarter = (month.Month - 1) / 3 + 1;
        return (decimal)(0.45 * TargetFactorUniform(parentId, year) +
            0.45 * TargetFactorUniform(id, year * 10 + quarter) +
            0.10 * TargetFactorUniform(id, year * 100 + month.Month));
    }

    /// <summary>以整数分记录一个月的实绩、目标和可分配区间, 逐层保持父子金额相等.</summary>
    private sealed class TargetBudget
    {
        private readonly TargetBudget[] _children;
        private readonly decimal _sales;
        private readonly decimal _minimum;
        private readonly decimal _maximum;
        public decimal Amount { get; private set; }

        /// <summary>按实绩分、完成率区间和偏好系数生成目标, 并取子项舍入后仍能实现的边界.</summary>
        public TargetBudget(decimal sales, decimal minRate, decimal maxRate, decimal score, TargetBudget[]? children = null)
        {
            _children = children ?? [];
            _sales = sales;
            _minimum = decimal.Ceiling(sales / maxRate);
            _maximum = decimal.Floor(sales / minRate);
            if (_children.Length > 0)
            {
                _minimum = Math.Max(_minimum, _children.Sum(child => child._minimum));
                _maximum = Math.Min(_maximum, _children.Sum(child => child._maximum));
            }
            var rate = minRate + (maxRate - minRate) * score;
            Amount = Math.Clamp(decimal.Round(sales / rate), _minimum, _maximum);
        }

        /// <summary>从子项实绩和本级完成率范围建立父级目标, 空组的实绩和目标均为零.</summary>
        public static TargetBudget Combine(TargetBudget[] children, decimal minRate, decimal maxRate, decimal score) =>
            new(children.Sum(child => child._sales), minRate, maxRate, score, children);

        /// <summary>按各子项到边界的剩余空间分配差额, 逐项扣除已分配的整分使末项精确承接尾差.</summary>
        public void Distribute()
        {
            if (_children.Length == 0) return;
            var difference = Amount - _children.Sum(child => child.Amount);
            var increase = difference > 0;
            decimal Room(TargetBudget child) => increase ? child._maximum - child.Amount : child.Amount - child._minimum;
            var capacity = _children.Sum(Room);
            foreach (var child in _children)
            {
                var room = Room(child);
                if (room > 0 && difference != 0)
                {
                    var adjustment = decimal.Round(difference / capacity * room);
                    child.Amount += adjustment;
                    difference -= adjustment;
                }
                capacity -= room;
                child.Distribute();
            }
        }
    }

    /// <summary>门店/年月确定性目标系数, 保留上游无符号 64 位溢出语义.</summary>
    internal static double TargetFactorUniform(long storeId, int ym)
    {
        var x = unchecked((ulong)storeId * 2654435761 + (ulong)ym * 40503);
        x ^= x >> 13;
        x = unchecked(x * 1274126177);
        x ^= x >> 16;
        return (x % 1000003) / 1000003.0;
    }
}
