// FilePath    : pbi-utils\src\PbiUtils.Application\SampleData\SampleDataGenerator.Incremental.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 核验增量历史日期、金额和订单所属关系后复用维度, 续编事实并重算目标.

using System.Globalization;
using PbiUtils.Core;

namespace PbiUtils.Application.SampleData;

public sealed partial class SampleDataGenerator
{
    /// <summary>历史主表行在本次扫描中的归属与明细匹配状态, 行号包含表头.</summary>
    private readonly record struct HistoricalOrder(string Store, DateOnly Date, int Line, bool HasItem = false);

    /// <summary>复用既有产品/门店/客户, 追加窗口内事实, 从全部实绩重建已有目标表.</summary>
    /// <param name="storage">staging 中的既有示例表存储, 调用方负责整体发布/回滚.</param>
    /// <param name="verifyStoreCities">独立报表已经核实 T01 和 D02 的分区绑定时, 按实际城市表验证门店外键.</param>
    /// <param name="cancellationToken">取消读取或生成; 不将部分 staging 宣布为成功.</param>
    /// <returns>既有维度数和本次新增事实行数.</returns>
    /// <exception cref="SampleDateConflictException">增量窗口与已有订单日期区间交叉.</exception>
    public SampleGenerationResult AppendIncremental(ISampleTableStorage storage, bool verifyStoreCities = false, CancellationToken cancellationToken = default)
    {
        Begin(cancellationToken);
        SampleTables.RequireAppendFiles(storage, _options.Locale);
        var (stores, registrations, productLines) = LoadExistingDimensions(storage, verifyStoreCities);
        var locations = new Dictionary<string, HistoricalOrder>(StringComparer.OrdinalIgnoreCase);
        var (number, min, max) = ScanExistingOrders(storage, stores, registrations, locations);
        if (min is { } existingMin && max is { } existingMax && _start <= existingMax && _end >= existingMin)
            throw new SampleDateConflictException(existingMin, existingMax);
        foreach (var (row, line) in ReadRows(storage, SampleTables.FileInventory))
        {
            const string file = SampleTables.FileInventory;
            RequireProduct(productLines, row[1], file, line, 1);
            ReadQuantity(row, 2, file, line);
            RequireStore(stores, row[3], file, line, 3);
            _idInventory = Math.Max(_idInventory, ReadAutoId(row, file, line));
        }
        var hasTargets = storage.Exists(SampleTables.FileSaleTarget);
        LoadOrderItems(storage, locations, productLines, hasTargets);
        var observedThrough = max is { } latest && latest > _end ? latest : _end;
        if (hasTargets) observedThrough = ReadTargetWindow(storage, stores, observedThrough);
        GenerateOrders(storage, true, number);
        if (hasTargets) GenerateSaleTargets(storage, observedThrough);
        Report(100, "stageDone");
        return Result();
    }

    /// <summary>读取历史维度, 校验商品、门店和客户的唯一编号和商品金额. 独立报表另按实际城市维度核验门店, 返回事实索引.</summary>
    private (Dictionary<string, (Store Store, int Line)> Stores, Dictionary<string, (DateOnly Date, int Line)> Registrations, Dictionary<string, int> ProductLines)
        LoadExistingDimensions(ISampleTableStorage storage, bool verifyStoreCities)
    {
        var stores = new Dictionary<string, (Store Store, int Line)>(StringComparer.OrdinalIgnoreCase);
        var registrations = new Dictionary<string, (DateOnly Date, int Line)>(StringComparer.OrdinalIgnoreCase);
        var productLines = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var (r, line) in ReadRows(storage, SampleTables.FileProduct))
        {
            const string file = SampleTables.FileProduct;
            var code = r[1];
            if (string.IsNullOrWhiteSpace(code)) throw InvalidField(file, line, 1, "产品编号为空", "The product code is empty");
            if (!productLines.TryAdd(code, line))
            {
                var sku = SkuLabel(code);
                throw DuplicateCode(file, line, productLines[code], sku);
            }
            var price = ReadMoney(r, 4, file, line);
            // 成本列在报表中为 type number, 不参与销售按分归集, 保留可表示的成本精度.
            if (!double.TryParse(r[5], NumberStyles.Float, CultureInfo.InvariantCulture, out var cost) || !double.IsFinite(cost))
                throw InvalidField(file, line, 5, SkuLabel(code) + "成本价必须为有限数值", SkuLabel(code) + "The cost price must be a finite number");
            _products.Add(new(ParseInt(r[0]), r[1], r[2], r[3], price, cost));
        }
        var cityLines = verifyStoreCities ? ReadCityKeys(storage) : null;
        foreach (var (r, line) in ReadRows(storage, SampleTables.FileStore))
        {
            const string file = SampleTables.FileStore;
            var store = new Store
            {
                Id = ParseInt(r[0]),
                Code = r[1],
                Name = r[2],
                Manager = r[3],
                OpenDate = ReadDate(r, 4, file, line),
                CityId = cityLines is null ? ParseInt(r[5]) : ReadCityId(r, 5, file, line),
                City = r[6],
                Lat = ParseFloat(r[7]),
                Lng = ParseFloat(r[8]),
                CloseDate = string.IsNullOrWhiteSpace(r[9]) ? null : ReadDate(r, 9, file, line)
            };
            if (cityLines is not null && !cityLines.ContainsKey(store.CityId))
                throw InvalidField(file, line, 5, $"在 {SampleTables.FileCity} 中找不到对应城市", $"The referenced city does not exist in {SampleTables.FileCity}");
            if (string.IsNullOrWhiteSpace(store.Code)) throw InvalidField(file, line, 1, "门店编号为空", "The store code is empty");
            if (!stores.TryAdd(store.Code, (store, line))) throw DuplicateCode(file, line, stores[store.Code].Line);
            _stores.Add(store);
        }
        AssignStoreTraffic();
        AssignProvinceStoreComp();
        AssignDiscountClasses();
        foreach (var (r, line) in ReadRows(storage, SampleTables.FileCustomer))
        {
            const string file = SampleTables.FileCustomer;
            var registration = ReadDate(r, 5, file, line);
            if (string.IsNullOrWhiteSpace(r[1])) throw InvalidField(file, line, 1, "客户编号为空", "The customer code is empty");
            if (!registrations.TryAdd(r[1], (registration, line))) throw DuplicateCode(file, line, registrations[r[1]].Line);
            _customers.Add(new(ParseInt(r[0]), r[1], r[2], ReadDate(r, 3, file, line), r[4], registration, r[6], r[7]));
        }
        if (_products.Count == 0) throw new AppException("SAMPLE_NO_BASE_DATA", "现有产品表为空, 请先全量生成.", 3);
        return (stores, registrations, productLines);
    }

    /// <summary>读取报表实际绑定的 D02 城市键, 按模型整数语义比较, 空值、非法值或重复键定位到 CSV 行列.</summary>
    private Dictionary<long, int> ReadCityKeys(ISampleTableStorage storage)
    {
        const string file = SampleTables.FileCity;
        Dictionary<long, int> lines = [];
        foreach (var (row, line) in ReadRows(storage, file))
        {
            var key = ReadCityId(row, 2, file, line);
            if (!lines.TryAdd(key, line))
                throw InvalidField(file, line, 2, $"城市 ID 重复, 首次出现于第 {lines[key]} 行", $"Duplicate city ID, first seen on row {lines[key]}");
        }
        return lines;
    }

    /// <summary>按模型的 Int64 类型解析 CSV 城市键, 有效的前导零和符号不影响关联, 无效时报告文件、行与字段.</summary>
    private long ReadCityId(string[] row, int column, string file, int line) =>
        long.TryParse(row[column], NumberStyles.Integer, CultureInfo.InvariantCulture, out var id) ? id :
            throw InvalidField(file, line, column, "城市 ID 必须为 64 位整数", "The city ID must be a 64-bit integer");

    /// <summary>核验 T04 的订单号、门店、日期及客户资格, 一次扫描同时获得续号、日期范围和明细关联索引.</summary>
    private (int OrderNumber, DateOnly? Min, DateOnly? Max) ScanExistingOrders(ISampleTableStorage storage, Dictionary<string, (Store Store, int Line)> stores,
        Dictionary<string, (DateOnly Date, int Line)> registrations, Dictionary<string, HistoricalOrder> locations)
    {
        const string file = SampleTables.FileOrder;
        var orderMax = 0;
        DateOnly? min = null, max = null;
        foreach (var (row, line) in ReadRows(storage, file))
        {
            var code = row[1];
            if (!code.StartsWith("OC_", StringComparison.OrdinalIgnoreCase) ||
                !int.TryParse(code.AsSpan(3), NumberStyles.None, CultureInfo.InvariantCulture, out var number) || number < 1)
                throw InvalidField(file, line, 1, "订单编号应为 OC_ 加正整数", "An order code must start with OC_ followed by a positive integer");
            var date = ReadDate(row, 3, file, line);
            if (ReadDate(row, 4, file, line) < date) throw InvalidField(file, line, 4, "送货日不能早于下单日", "The delivery date precedes the order date");
            var store = RequireStore(stores, row[2], file, line, 2);
            if (date < store.OpenDate || store.CloseDate is { } close && date > close)
                throw InvalidField(file, line, 3, "下单日不在门店营业期间", "The order date falls outside the store's operating period");
            if (row[5].Length != 0 && (!registrations.TryGetValue(row[5], out var registered) || registered.Date >= date))
                throw InvalidField(file, line, 5, "找不到对应客户或客户注册日未早于下单日", "The customer does not exist or registered on or after the order date");
            if (!locations.TryAdd(code, new(store.Code, date, line))) throw DuplicateCode(file, line, locations[code].Line);
            orderMax = Math.Max(orderMax, number);
            _idOrder = Math.Max(_idOrder, ReadAutoId(row, file, line));
            if (min is null || date < min) min = date;
            if (max is null || date > max) max = date;
        }
        return (orderMax, min, max);
    }

    /// <summary>核对历史明细的订单、商品、正整数销量及成交金额, 要求每笔订单至少有一行明细. 同时记录最大自动编号, 有目标时累计店月实绩.</summary>
    private void LoadOrderItems(ISampleTableStorage storage, Dictionary<string, HistoricalOrder> locations, Dictionary<string, int> productLines, bool hasTargets)
    {
        const string file = SampleTables.FileOrderItem;
        foreach (var (row, line) in ReadRows(storage, file))
        {
            if (!locations.TryGetValue(row[1], out var location))
                throw InvalidField(file, line, 1, "找不到对应的订单主表记录", "The referenced order does not exist in the order header table");
            RequireProduct(productLines, row[2], file, line, 2);
            var quantity = ReadQuantity(row, 5, file, line);
            var amount = ValidateHistoricalSale(row, line, quantity);
            _idItem = Math.Max(_idItem, ReadAutoId(row, file, line));
            if (hasTargets) AccumulateStoreSales(location.Store, location.Date, amount);
            if (!location.HasItem) locations[row[1]] = location with { HasItem = true };
        }
        foreach (var (code, order) in locations)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            if (!order.HasItem)
                throw InvalidField(SampleTables.FileOrder, order.Line, 1, $"{code} 没有对应的订单明细", $"{code} has no order items");
        }
    }

    /// <summary>核对历史事实的产品外键, 缺失时定位事实表行列及生成的 SKU.</summary>
    private void RequireProduct(Dictionary<string, int> productLines, string code, string file, int line, int column)
    {
        if (!productLines.ContainsKey(code))
        {
            var sku = SkuLabel(code);
            throw InvalidField(file, line, column, $"{sku}找不到对应产品", $"{sku}The referenced product does not exist");
        }
    }

    /// <summary>按模型键查找事实关联的门店, 返回维度中的原始拼写供店月归集. 缺失时报告引用所在的 CSV 行列.</summary>
    private Store RequireStore(Dictionary<string, (Store Store, int Line)> stores, string code, string file, int line, int column) =>
        stores.TryGetValue(code, out var entry) ? entry.Store :
            throw InvalidField(file, line, column, "找不到对应门店", "The referenced store does not exist");

    /// <summary>库存和明细数量须为与模型列一致的 64 位正整数, 无效时以当前 CSV 行列报告错误.</summary>
    private long ReadQuantity(string[] row, int column, string file, int line) =>
        long.TryParse(row[column], NumberStyles.None, CultureInfo.InvariantCulture, out var quantity) && quantity > 0 ? quantity :
            throw InvalidField(file, line, column, "数量必须为正整数", "The quantity must be a positive integer");

    /// <summary>在业务编号字段上定位当前和首次出现的 CSV 行, 可附带已核实格式的 SKU.</summary>
    private AppException DuplicateCode(string file, int line, int first, string sku = "") =>
        InvalidField(file, line, 1, $"{sku}编号重复, 首次出现于第 {first} 行", $"{sku}Duplicate code, first seen on row {first}");

    /// <summary>仅以通过门店、月份及有效营业区间核验的目标延长观察期, 包括期末无订单的日期.</summary>
    /// <param name="storage">当前暂存历史表.</param>
    /// <param name="stores">经核验且编号唯一的门店.</param>
    /// <param name="observedThrough">订单与请求已覆盖的截止日.</param>
    /// <returns>含有效历史目标的最后一天. 店月重复或日期越界时报告具体行列.</returns>
    private DateOnly ReadTargetWindow(ISampleTableStorage storage, Dictionary<string, (Store Store, int Line)> stores, DateOnly observedThrough)
    {
        const string file = SampleTables.FileSaleTarget;
        HashSet<(string, DateOnly)> seen = [];
        foreach (var (row, line) in ReadRows(storage, file))
        {
            var store = RequireStore(stores, row[1], file, line, 1);
            var month = ReadDate(row, 3, file, line);
            if (month.Day != 1 || !seen.Add((store.Code, month)))
                throw InvalidField(file, line, 3, "月份须为月初且每家门店每月只能有一条目标", "Each store must have a single target per month dated on the first day");
            var from = ReadDate(row, 5, file, line);
            var through = ReadDate(row, 6, file, line);
            if (from.Year != month.Year || from.Month != month.Month || from < store.OpenDate)
                throw InvalidField(file, line, 5, "目标开始日期须在本月且不早于开店日", "The target start must be in this month and on or after store opening");
            if (through.Year != month.Year || through.Month != month.Month || through < from || store.CloseDate is { } close && through > close)
                throw InvalidField(file, line, 6, "目标截止日期须在本月, 不早于目标开始且不晚于关店日", "The target end must be in this month, on or after the start and on or before store closure");
            if (through > observedThrough) observedThrough = through;
        }
        return observedThrough;
    }

    /// <summary>读取历史单价或实绩, 仅接受可按非负整数分表示的十进制数. 无效值按 CSV 行列定位.</summary>
    private decimal ReadMoney(string[] row, int column, string file, int line)
    {
        if (decimal.TryParse(row[column], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var amount)
            && amount == decimal.Round(amount, 2) && amount <= long.MaxValue / 100m) return amount;
        var sku = file == SampleTables.FileProduct ? SkuLabel(row[1]) : "";
        throw InvalidField(file, line, column, sku + "金额必须为可按分计数的非负十进制数", sku + "The amount must be a nonnegative decimal amount representable in whole cents");
    }

    /// <summary>只回显标准 SKU 的前缀及六位数字, 其他外部字段仍按行列定位.</summary>
    private static string SkuLabel(string code) => code.Length == 10 && code.StartsWith("SKU_", StringComparison.OrdinalIgnoreCase)
        && code.AsSpan(4).IndexOfAnyExceptInRange('0', '9') < 0 ? code + " " : "";

    /// <summary>逐条检查取消和字段数, 返回含表头的 CSV 记录序号供业务诊断定位.</summary>
    private IEnumerable<(string[] Row, int Line)> ReadRows(ISampleTableStorage storage, string file)
    {
        var count = SampleTables.Header(file).Count;
        var line = 1;
        foreach (var row in storage.Read(file))
        {
            _cancellationToken.ThrowIfCancellationRequested();
            line++;
            if (row.Length != count)
                throw new AppException("SAMPLE_DATA_INVALID", _options.Locale == "en-us"
                    ? $"{file}, row {line}: The field count does not match the header."
                    : $"{file} 第 {line} 行字段数与表头不一致.", 3);
            yield return (row, line);
        }
    }

    /// <summary>读取事实续号所需的正整数自动编号, 无效时给出表和字段位置.</summary>
    private int ReadAutoId(string[] row, string file, int line) =>
        int.TryParse(row[0], NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id > 0 ? id :
            throw InvalidField(file, line, 0, "自动编号必须为正整数", "The row identifier must be a positive integer");

    /// <summary>按固定格式解析指定列的有效日期, 拒绝让缺失或无效日期参与范围判断或计算.</summary>
    private DateOnly ReadDate(string[] row, int column, string file, int line) =>
        DateOnly.TryParseExact(row[column].Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date :
            throw InvalidField(file, line, column, "日期必须为有效的 yyyy-MM-dd", "The date must be a valid yyyy-MM-dd date");

    /// <summary>只包含固定表名、行号、表头及原因的业务错误, 不回显外部路径或行内容.</summary>
    private AppException InvalidField(string file, int line, int column, string chinese, string english)
    {
        var field = SampleTables.Header(file)[column];
        var message = _options.Locale == "en-us"
            ? $"{file}, row {line} ({field}): {english}."
            : $"{file} 第 {line} 行 ({field}): {chinese}.";
        return new AppException("SAMPLE_DATA_INVALID", message, 3);
    }

    /// <summary>按固定文化宽松解析维度整数, 无效输入返回 0.</summary>
    private static int ParseInt(string text) => int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : 0;

    /// <summary>宽松解析维度浮点值, 非有限输入不进入计算.</summary>
    private static double ParseFloat(string text) => double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var n) && double.IsFinite(n) ? n : 0;
}
