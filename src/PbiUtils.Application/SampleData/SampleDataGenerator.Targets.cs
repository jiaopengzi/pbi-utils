// FilePath    : pbi-utils\src\PbiUtils.Application\SampleData\SampleDataGenerator.Targets.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 按门店营业月份生成可加总的销售目标及年内计划.

using System.Globalization;

namespace PbiUtils.Application.SampleData;

public sealed partial class SampleDataGenerator
{
    /// <summary>累计一条订单明细的已舍入销售金额, 门店编号和订单月份共同确定目标粒度.</summary>
    private void AccumulateStoreSales(string storeCode, DateOnly orderDate, decimal amount)
    {
        var key = (storeCode, new DateOnly(orderDate.Year, orderDate.Month, 1));
        _storeSales[key] = _storeSales.GetValueOrDefault(key) + amount;
    }

    /// <summary>从开店月写到关店月或观察期年末, 上级地理目标由模型关系汇总这些唯一明细.</summary>
    /// <param name="storage">本轮暂存区, 写入失败或取消由外层事务处理.</param>
    /// <param name="observedThrough">已生成数据的截止日期, 包括当月无订单的情况.</param>
    private void GenerateSaleTargets(ISampleTableStorage storage, DateOnly observedThrough)
    {
        using var writer = storage.Create(SampleTables.FileSaleTarget, SampleTables.HeaderSaleTarget);
        var observedMonth = new DateOnly(observedThrough.Year, observedThrough.Month, 1);
        var yearEnd = new DateOnly(observedThrough.Year, 12, 1);
        var id = 0;
        foreach (var store in _stores)
        {
            var first = new DateOnly(store.OpenDate.Year, store.OpenDate.Month, 1);
            var last = store.CloseDate is { } close && close < yearEnd ? close : yearEnd;
            var forecast = last > observedMonth ? ForecastMonthlySales(store.Code, observedMonth) : 0;
            for (var month = first; month <= last; month = month.AddMonths(1))
            {
                _cancellationToken.ThrowIfCancellationRequested();
                var sales = month <= observedMonth ? _storeSales.GetValueOrDefault((store.Code, month)) : forecast * (decimal)MonthTrend[month.Month - 1];
                var completion = 0.81m + 0.38m * (decimal)TargetFactorUniform(store.Id, month.Year * 100 + month.Month);
                var target = decimal.Round(sales / completion);
                writer.Write([I(++id), store.Code, store.Name, D(month), target.ToString(CultureInfo.InvariantCulture)]);
            }
        }
    }

    /// <summary>以最近十二个月中有实绩月份的月均销售额估算门店计划, 无成交样本时用一个示例产品的售价起算.</summary>
    private decimal ForecastMonthlySales(string storeCode, DateOnly observedMonth)
    {
        decimal total = 0;
        var count = 0;
        for (var offset = 0; offset < 12; offset++)
        {
            if (_storeSales.TryGetValue((storeCode, observedMonth.AddMonths(-offset)), out var sales) && sales > 0)
            {
                total += sales;
                count++;
            }
        }
        return count > 0 ? total / count : (decimal)_products[0].SalePrice;
    }

    /// <summary>门店/年月确定性目标系数, 保留上游无符号 64 位溢出语义.</summary>
    internal static double TargetFactorUniform(int storeId, int ym)
    {
        var x = unchecked((ulong)storeId * 2654435761 + (ulong)ym * 40503);
        x ^= x >> 13;
        x = unchecked(x * 1274126177);
        x ^= x >> 16;
        return (x % 1000003) / 1000003.0;
    }
}
