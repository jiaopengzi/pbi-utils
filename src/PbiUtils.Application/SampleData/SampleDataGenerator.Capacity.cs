// FilePath    : pbi-utils\src\PbiUtils.Application\SampleData\SampleDataGenerator.Capacity.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 在打开追加写入器前核验事实编号容量, 仅在保守上界可能耗尽时按实际抽样预演.

using PbiUtils.Core;

namespace PbiUtils.Application.SampleData;

public sealed partial class SampleDataGenerator
{
    /// <summary>从相同暂存维度和种子预演可能越界的追加. 复用地区绑定、权重抽样和事实生成顺序, 不写表或上报进度. 取消或容量不足直接传播.</summary>
    private void CheckAppendCapacity(ISampleTableStorage storage, bool verifyReportGeography, int orderNumber)
    {
        if (CapacityCoversUpperBound(orderNumber)) return;

        var probe = new SampleDataGenerator(_options with { Seed = _seed }, _dataset)
        {
            _idInventory = _idInventory,
            _idOrder = _idOrder,
            _idItem = _idItem
        };
        probe.Begin(_cancellationToken);
        probe.LoadExistingDimensions(storage, verifyReportGeography);
        probe.GenerateFacts(null, null, null, true, orderNumber);
    }

    /// <summary>按营业天数和各订单系数峰值估算上界. 每单明细不超过产品数及抽取种类数, 每行入库至少对应一行明细.
    /// 上界仅用于跳过预演, 不据此拒绝请求. 使用浮点累计避免大窗口乘积发生整数溢出, 逐日上限额外向上留一行覆盖舍入误差.</summary>
    private bool CapacityCoversUpperBound(int orderNumber)
    {
        var region = (1 + RegionSeasonParameters.Max(p => p.Amp)) * (1 + RegionOrderDrift);
        var industry = (1 + IndustrySeasonParameters.Max(p => p.Amp)) * (1 + IndustryDrift);
        var maxKinds = Math.Min(_products.Count, Math.Ceiling(ItemKindScale * industry * region) + 1);
        var daily = DailyOrderScale * MonthTrend.Max() * YearTrend.Max() * MonthNoise.Max() * WeekdayFactor.Max() * region;
        var orderRoom = int.MaxValue - Math.Max(orderNumber, _idOrder);
        var detailRoom = int.MaxValue - Math.Max(_idItem, _idInventory);
        double orders = 0;
        foreach (var store in _stores)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            var (from, to) = OrderWindow(store);
            if (from > to) continue;
            var peak = daily * CityOrderFactor(store.CityId) * store.Traffic * ProvinceBaseFactor(store);
            orders += (to.DayNumber - from.DayNumber + 1) * (Math.Ceiling(peak) + 1);
            if (orders > orderRoom || orders * maxKinds > detailRoom) return false;
        }
        return true;
    }

    /// <summary>按文件和字段检查本批实际所需的连续编号, 允许用到最后一个编号及无新增行的情况. 不足时报告具体列和上限.</summary>
    private void RequireCapacity(string file, int column, int last, int count)
    {
        if (count <= int.MaxValue - last) return;
        var field = SampleTables.Header(file)[column];
        throw new AppException("SAMPLE_DATA_INVALID", _options.Locale == "en-us"
            ? $"{file} ({field}): Insufficient identifiers for this operation. The limit is {I(int.MaxValue)}."
            : $"{file} ({field}): 本次生成可用编号不足, 编号上限为 {I(int.MaxValue)}.", 3);
    }
}
