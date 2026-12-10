// FilePath    : pbi-utils\src\PbiUtils.Application\SampleData\SampleDataGenerator.Orders.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 流式生成订单与折扣, 结算库存并累计门店销售实绩.

using System.Globalization;

namespace PbiUtils.Application.SampleData;

public sealed partial class SampleDataGenerator
{
    private const int DailyOrderScale = 4;
    private const int ItemKindScale = 5;

    /// <summary>按注册日排列客户后流式写出三张事实表, 从指定订单号续编. 全量与追加均包含结束日和关店日, 中途失败释放写入器.</summary>
    private void GenerateOrders(ISampleTableStorage storage, bool incremental, int startingOrderNumber)
    {
        using var inventory = incremental ? storage.Append(SampleTables.FileInventory) : storage.Create(SampleTables.FileInventory, SampleTables.HeaderInventory);
        using var order = incremental ? storage.Append(SampleTables.FileOrder) : storage.Create(SampleTables.FileOrder, SampleTables.HeaderOrder);
        using var item = incremental ? storage.Append(SampleTables.FileOrderItem) : storage.Create(SampleTables.FileOrderItem, SampleTables.HeaderOrderItem);
        GenerateFacts(inventory, order, item, incremental, startingOrderNumber);
    }

    /// <summary>在每家门店实际营业区间生成事实并上报进度. 容量预演时三个写入器均为空, 复用相同抽样和续号检查, 错误或取消直接传播.</summary>
    private void GenerateFacts(ISampleRowWriter? inventory, ISampleRowWriter? order, ISampleRowWriter? item, bool incremental, int orderNumber)
    {
        _customers.Sort((left, right) =>
        {
            var byDate = left.Registration.CompareTo(right.Registration);
            return byDate != 0 ? byDate : left.Id.CompareTo(right.Id);
        });
        for (var i = 0; i < _stores.Count; i++)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            var store = _stores[i];
            var (from, to) = OrderWindow(store);
            GenerateStoreOrders(inventory, order, item, store, from, to, ref orderNumber);
            Report(incremental ? (i + 1) * 100.0 / _stores.Count : 55 + (i + 1) * 35.0 / _stores.Count, "stageOrders");
        }
    }

    /// <summary>取请求和营业期交集, 返回包含两端的日期, 起日晚于止日表示本次不出单.</summary>
    private (DateOnly From, DateOnly To) OrderWindow(Store store) =>
        (store.OpenDate > _start ? store.OpenDate : _start, store.CloseDate is { } close && close < _end ? close : _end);

    /// <summary>在门店有效日期闭区间生成订单, 每满配置天数结算销量, 期末只结算一次剩余批量. 空写入器预演同样的结算, 失败直接传播.</summary>
    private void GenerateStoreOrders(ISampleRowWriter? inventory, ISampleRowWriter? order, ISampleRowWriter? item, Store store,
        DateOnly from, DateOnly to, ref int orderNumber)
    {
        Dictionary<string, int> quantities = [];
        List<string> keys = [];
        var day = 0;
        for (var dayNumber = from.DayNumber; dayNumber <= to.DayNumber; dayNumber++)
        {
            var date = DateOnly.FromDayNumber(dayNumber);
            day++;
            GenerateDayOrders(order, item, store, date, day, ref orderNumber, quantities, keys);
            if (day % _options.InventoryCycle == 0 || date == to)
            {
                var extra = date == to ? RoundInt(_random.NextDouble() * 5) : 0;
                FlushInventory(inventory, store, date, quantities, keys, extra);
                quantities.Clear(); keys.Clear();
            }
        }
    }

    /// <summary>按门店及日期抽取订单数, 从此前已注册的客户中分配订单, 无人符合时写空客户编号. 预演和实际写入均先检查当日两种编号容量.</summary>
    private void GenerateDayOrders(ISampleRowWriter? order, ISampleRowWriter? item, Store store, DateOnly date, int day, ref int orderNumber, Dictionary<string, int> quantities, List<string> keys)
    {
        _cancellationToken.ThrowIfCancellationRequested();
        var month = date.Month;
        var count = StochasticFloor(_random.NextDouble() * DailyOrderScale * MonthTrend[month - 1] * CityOrderFactor(store.CityId) * OrderVolumeFactor(store, date));
        RequireCapacity(SampleTables.FileOrder, 0, _idOrder, count);
        RequireCapacity(SampleTables.FileOrder, 1, orderNumber, count);
        var customerMax = RegisteredBefore(date) - 1;
        for (var i = 1; i <= count; i++)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            orderNumber = checked(orderNumber + 1);
            var code = "OC_" + Pad(orderNumber, 7);
            var sj = (_random.NextDouble() + CustomerDistribution[day * i % 12]) / 2;
            var customerIndex = customerMax < 0 ? -1 : RoundInt(customerMax * sj);
            var customerCode = customerIndex >= 0 ? _customers[customerIndex].Code : "";
            var delivery = date.AddDays(RoundInt(4 * sj + 8) + 1);
            _idOrder = checked(_idOrder + 1);
            order?.Write([I(_idOrder), code, store.Code, D(date), D(delivery), customerCode, sj >= 0.7 ? "线下" : "线上"]);
            _nOrders = checked(_nOrders + 1);
            GenerateOrderItems(item, store, customerIndex, code, date, quantities, keys);
        }
    }

    /// <summary>按去重后的实际种类检查编号, 不足即失败. 种类数、人气和分类/行业季节共同决定销量, 折扣允许超过 1 的旺季溢价. 预演不写入或累计实绩.</summary>
    private void GenerateOrderItems(ISampleRowWriter? writer, Store store, int customerIndex, string orderCode, DateOnly date, Dictionary<string, int> quantities, List<string> keys)
    {
        var productMax = _products.Count - 1;
        var year = date.Year;
        var month = date.Month;
        var kinds = RoundInt(ItemKindScale * _random.NextDouble() * IndustrySeasonFactor(customerIndex, year, month) * RegionOrderSeasonFactor(store, year, month)) + 1;
        HashSet<int> selected = [];
        List<int> selectionOrder = [];
        for (var n = 1; n <= kinds; n++)
        {
            var productIndex = kinds < 4 ? RoundInt(productMax * _random.NextDouble() / 5) : RoundInt(productMax * _random.NextDouble());
            if (selected.Add(productIndex)) selectionOrder.Add(productIndex);
        }
        RequireCapacity(SampleTables.FileOrderItem, 0, _idItem, selectionOrder.Count);
        foreach (var sku in selectionOrder)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            var product = _products[sku];
            var quantity = RoundInt(5 * _random.NextDouble() * UnitCountFactor[StoreFactorIndex(store.Id, UnitCountFactor.Length)] * UnitCountFactor[sku % 5] * ProductPopularity[sku % 29] *
                CategorySeasonFactor(product.Category, year, month) * IndustrySeasonFactor(customerIndex, year, month)) + 1;
            var seasonalDiscount = Discount(store.DiscountClass, sku, customerIndex, month) * DiscountSeasonFactor(store, product.Category, year, month);
            var discount = decimal.Round((decimal)seasonalDiscount, 2, MidpointRounding.AwayFromZero);
            var amount = SaleAmount(product.SalePrice, discount, quantity);
            _idItem = checked(_idItem + 1);
            writer?.Write([I(_idItem), orderCode, product.Code, F(product.SalePrice), F(discount), I(quantity), F(amount)]);
            _nItems = checked(_nItems + 1);
            if (!quantities.ContainsKey(product.Code)) keys.Add(product.Code);
            quantities[product.Code] = checked(quantities.GetValueOrDefault(product.Code) + quantity);
            if (writer is not null) AccumulateStoreSales(store.Code, date, amount);
        }
    }

    /// <summary>按明细单价、成交折扣和件数正向计价, 仅在行总额上四舍五入到分.</summary>
    private static decimal SaleAmount(decimal unitPrice, decimal discount, long quantity) =>
        decimal.Round(unitPrice * discount * quantity, 2, MidpointRounding.AwayFromZero);

    /// <summary>按历史明细自身的单价、折扣和已核验数量复算成交额, 不一致或超出范围时报告 CSV 行列.</summary>
    private decimal ValidateHistoricalSale(string[] row, int line, long quantity)
    {
        const string file = SampleTables.FileOrderItem;
        var price = ReadMoney(row, 3, file, line);
        if (!decimal.TryParse(row[4], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var discount) ||
            discount != decimal.Round(discount, 2))
            throw InvalidField(file, line, 4, "折扣比例须为最多两位小数的非负数", "The discount must be nonnegative with at most two decimal places");
        var amount = ReadMoney(row, 6, file, line);
        try
        {
            if (SaleAmount(price, discount, quantity) == amount) return amount;
        }
        catch (OverflowException)
        {
            throw InvalidField(file, line, 6, "复算销售金额超出范围", "The calculated sales amount is out of range");
        }
        throw InvalidField(file, line, 6, "销售金额与单价 × 折扣比例 × 数量四舍五入到分的结果不一致", "The sales amount differs from unit price × discount × quantity rounded to cents");
    }

    /// <summary>折扣优先级为门店类别, 产品索引, 客户行业, 职业, 默认无折扣.</summary>
    private double Discount(int storeClass, int sku, int customerIndex, int month)
    {
        var coefficient = DiscountMonth[month - 1];
        if (storeClass > 30) return Discounts[0] * coefficient;
        if (storeClass < 10) return Discounts[5] * coefficient;
        if (sku % 8 < 1) return Discounts[1] * coefficient;
        if (sku % 8 > 5) return Discounts[3] * coefficient;
        if (customerIndex >= 0 && customerIndex < _customers.Count)
        {
            var customer = _customers[customerIndex];
            if (DiscountIndustries.Contains(customer.Industry)) return Discounts[2] * coefficient;
            if (DiscountProfessions.Contains(customer.Profession)) return Discounts[4] * coefficient;
        }
        return 1;
    }

    /// <summary>在按注册日排序的客户列表中二分定位下单日前已注册的人数, 相同注册日整体排除.</summary>
    private int RegisteredBefore(DateOnly orderDate)
    {
        var lower = 0;
        var upper = _customers.Count;
        while (lower < upper)
        {
            var middle = lower + (upper - lower) / 2;
            if (_customers[middle].Registration < orderDate) lower = middle + 1;
            else upper = middle;
        }
        return lower;
    }

    /// <summary>按本批实际产品数检查入库编号, 不足即失败. 累计销量结算为入库, 末批每种产品增加相同随机缓冲量, 预演只续号.</summary>
    private void FlushInventory(ISampleRowWriter? writer, Store store, DateOnly date, Dictionary<string, int> quantities, List<string> keys, int extra)
    {
        RequireCapacity(SampleTables.FileInventory, 0, _idInventory, keys.Count);
        foreach (var code in keys)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            _idInventory = checked(_idInventory + 1);
            writer?.Write([I(_idInventory), code, I(checked(quantities[code] + extra)), store.Code, D(date)]);
            _nInventory = checked(_nInventory + 1);
        }
    }

    /// <summary>年景 x 月度噪声 x 星期 x 客流 x 大区季节 x 省份双通道权重.</summary>
    private double OrderVolumeFactor(Store store, DateOnly date) => YearTrend[date.Year % YearTrend.Length] * MonthNoise[(date.Year * 12 + date.Month) % MonthNoise.Length] *
        WeekdayFactor[(int)date.DayOfWeek] * store.Traffic * RegionOrderSeasonFactor(store, date.Year, date.Month) * ProvinceBaseFactor(store);
}
