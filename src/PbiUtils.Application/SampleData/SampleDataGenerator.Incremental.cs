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
    /// <param name="verifyReportGeography">报表已核实分区绑定时, 以实际地区表验证关系并重算目标. 纯 CSV 可省略地区表.</param>
    /// <param name="cancellationToken">取消读取或生成; 不将部分 staging 宣布为成功.</param>
    /// <returns>既有维度数和本次新增事实行数.</returns>
    /// <exception cref="SampleDateConflictException">增量日期与已覆盖的下单、入库或目标区间重叠.</exception>
    /// <exception cref="AppException">历史记录无效、事实表内自动编号重复或没有营业期相交的门店, 不发布本次追加.</exception>
    public SampleGenerationResult AppendIncremental(ISampleTableStorage storage, bool verifyReportGeography = false, CancellationToken cancellationToken = default)
    {
        Begin(cancellationToken);
        SampleTables.RequireAppendFiles(storage, _options.Locale);
        var (stores, registrations, productLines) = LoadExistingDimensions(storage, verifyReportGeography);
        var locations = new Dictionary<string, HistoricalOrder>(StringComparer.OrdinalIgnoreCase);
        var (number, coveredFrom, coveredThrough) = ScanExistingOrders(storage, stores, registrations, locations);
        var inventoryLines = new Dictionary<int, int>();
        foreach (var (row, line) in ReadRows(storage, SampleTables.FileInventory))
        {
            const string file = SampleTables.FileInventory;
            RequireProduct(productLines, row[1], file, line, 1);
            ReadQuantity(row, 2, file, line);
            RequireStore(stores, row[3], file, line, 3);
            // 历史允许开业前备货, 但必须能按真实入库日期关联日历.
            var received = ReadDate(row, 4, file, line);
            if (coveredFrom is null || received < coveredFrom) coveredFrom = received;
            if (coveredThrough is null || received > coveredThrough) coveredThrough = received;
            _idInventory = Math.Max(_idInventory, ReadUniqueAutoId(row, file, line, inventoryLines));
        }
        var hasTargets = storage.Exists(SampleTables.FileSaleTarget);
        LoadOrderItems(storage, locations, productLines, hasTargets);
        if (hasTargets) (coveredFrom, coveredThrough) = ReadTargetWindow(storage, stores, coveredFrom, coveredThrough);
        if (coveredFrom is { } first && coveredThrough is { } latest && _start <= latest && _end >= first)
            throw new SampleDateConflictException(first, latest, _options.Locale);
        // 只按营业闭区间判断. 营业期内随机零订单仍可正常结算和更新目标.
        if (!_stores.Select(OrderWindow).Any(window => window.From <= window.To))
            throw new AppException("SAMPLE_NO_ACTIVE_STORE", _options.Locale == "en-us"
                ? $"No store is open between {D(_start)} and {D(_end)}. Check the opening and closing dates in {SampleTables.FileStore} or generate a new sample."
                : $"{D(_start)} 至 {D(_end)} 没有营业中的门店, 请检查 {SampleTables.FileStore} 的开店和关店日期, 或重新生成示例.", 3);
        var observedThrough = coveredThrough is { } covered && covered > _end ? covered : _end;
        CheckAppendCapacity(storage, verifyReportGeography, number);
        GenerateOrders(storage, true, number);
        if (hasTargets) GenerateSaleTargets(storage, observedThrough);
        Report(100, "stageDone");
        return Result();
    }

    /// <summary>读取历史维度, 校验业务编号、门店自动编号、商品金额及客户生日和注册日. 带报表时核验地区链, 返回事实索引, 无效行按字段报错.</summary>
    private (Dictionary<string, (Store Store, int Line)> Stores, Dictionary<string, (DateOnly Date, int Line)> Registrations, Dictionary<string, int> ProductLines)
        LoadExistingDimensions(ISampleTableStorage storage, bool verifyReportGeography)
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
        if (verifyReportGeography) LoadReportGeography(storage);
        foreach (var (r, line) in ReadRows(storage, SampleTables.FileStore))
        {
            const string file = SampleTables.FileStore;
            var store = new Store
            {
                Id = ReadAutoId(r, file, line),
                Code = r[1],
                Name = r[2],
                Manager = r[3],
                OpenDate = ReadDate(r, 4, file, line),
                CityId = verifyReportGeography ? ReadGeographyId(r, 5, file, line) : ParseInt(r[5]),
                City = r[6],
                Lat = ParseFloat(r[7]),
                Lng = ParseFloat(r[8]),
                CloseDate = string.IsNullOrWhiteSpace(r[9]) ? null : ReadDate(r, 9, file, line)
            };
            if (verifyReportGeography && !_cityToProvince.ContainsKey(store.CityId))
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
            var birth = ReadDate(r, 3, file, line);
            var registration = ReadDate(r, 5, file, line);
            if (birth > registration)
                throw InvalidField(file, line, 5, $"注册日期 {D(registration)} 不能早于客户生日 {D(birth)}",
                    $"Registration date {D(registration)} cannot precede the customer's birth date {D(birth)}");
            if (string.IsNullOrWhiteSpace(r[1])) throw InvalidField(file, line, 1, "客户编号为空", "The customer code is empty");
            if (!registrations.TryAdd(r[1], (registration, line))) throw DuplicateCode(file, line, registrations[r[1]].Line);
            _customers.Add(new(ParseInt(r[0]), r[1], r[2], birth, r[4], registration, r[6], r[7]));
        }
        if (_products.Count == 0) throw new AppException("SAMPLE_NO_BASE_DATA", "现有产品表为空, 请先全量生成.", 3);
        return (stores, registrations, productLines);
    }

    /// <summary>核验 T04 的自动编号、订单号、门店、日期及客户资格, 一次扫描同时获得续号、日期区间和明细关联索引.</summary>
    private (int OrderNumber, DateOnly? Min, DateOnly? Max) ScanExistingOrders(ISampleTableStorage storage, Dictionary<string, (Store Store, int Line)> stores,
        Dictionary<string, (DateOnly Date, int Line)> registrations, Dictionary<string, HistoricalOrder> locations)
    {
        const string file = SampleTables.FileOrder;
        var idLines = new Dictionary<int, int>();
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
            _idOrder = Math.Max(_idOrder, ReadUniqueAutoId(row, file, line, idLines));
            if (min is null || date < min) min = date;
            if (max is null || date > max) max = date;
        }
        return (orderMax, min, max);
    }

    /// <summary>核对历史明细的唯一自动编号、订单、商品、正整数销量及成交金额. 每笔订单须有明细, 有目标时累计有效的店月实绩.</summary>
    /// <param name="storage">用于读取历史明细的暂存表.</param>
    /// <param name="locations">经核验的订单索引, 同时记录各订单是否存在明细.</param>
    /// <param name="productLines">经核验的商品编号索引.</param>
    /// <param name="hasTargets">存在目标表时按门店和订单月份累计销售.</param>
    /// <exception cref="AppException">自动编号重复或明细行无效, 报告 CSV 行列.</exception>
    private void LoadOrderItems(ISampleTableStorage storage, Dictionary<string, HistoricalOrder> locations, Dictionary<string, int> productLines, bool hasTargets)
    {
        const string file = SampleTables.FileOrderItem;
        var idLines = new Dictionary<int, int>();
        foreach (var (row, line) in ReadRows(storage, file))
        {
            var id = ReadUniqueAutoId(row, file, line, idLines);
            if (!locations.TryGetValue(row[1], out var location))
                throw InvalidField(file, line, 1, "找不到对应的订单主表记录", "The referenced order does not exist in the order header table");
            RequireProduct(productLines, row[2], file, line, 2);
            var quantity = ReadQuantity(row, 5, file, line);
            var amount = ValidateHistoricalSale(row, line, quantity);
            _idItem = Math.Max(_idItem, id);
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

    /// <summary>以已核验目标补足无销售的期末覆盖, 无任何订单和入库时也使用目标开始日.</summary>
    /// <param name="storage">当前暂存历史表.</param>
    /// <param name="stores">经核验且编号唯一的门店.</param>
    /// <param name="coveredFrom">历史下单和入库已覆盖的首日, 没有对应记录时为空.</param>
    /// <param name="coveredThrough">历史下单和入库已覆盖的截止日, 没有对应记录时为空.</param>
    /// <returns>含有效历史目标的首日及最后一天. 店月重复或日期越界时报告具体行列.</returns>
    private (DateOnly? From, DateOnly? Through) ReadTargetWindow(ISampleTableStorage storage, Dictionary<string, (Store Store, int Line)> stores,
        DateOnly? coveredFrom, DateOnly? coveredThrough)
    {
        const string file = SampleTables.FileSaleTarget;
        HashSet<(string, DateOnly)> seen = [];
        DateOnly? earliestTarget = null;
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
            if (earliestTarget is null || from < earliestTarget) earliestTarget = from;
            if (coveredThrough is null || through > coveredThrough) coveredThrough = through;
        }
        // 重算会为历史营业月补出零目标, 不应把首笔订单与入库之前从未生成的区间算作已生成事实.
        return (coveredFrom ?? earliestTarget, coveredThrough);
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

    /// <summary>按正整数核对单张事实表的历史自动编号, 同值的前导零写法视为重复.</summary>
    /// <param name="row">含自动编号的历史记录.</param>
    /// <param name="file">当前 CSV 文件名.</param>
    /// <param name="line">含表头的记录序号.</param>
    /// <param name="idLines">仅供本表使用的编号与首次出现行号.</param>
    /// <returns>用于计算下一编号的有效自动编号.</returns>
    /// <exception cref="AppException">编号无效或重复, 重复时同时指出首次出现行.</exception>
    private int ReadUniqueAutoId(string[] row, string file, int line, Dictionary<int, int> idLines)
    {
        var id = ReadAutoId(row, file, line);
        if (idLines.TryAdd(id, line)) return id;
        var first = idLines[id];
        throw InvalidField(file, line, 0, $"自动编号 {I(id)} 重复, 首次出现于第 {first} 行",
            $"Duplicate row identifier {I(id)}, first seen on row {first}");
    }

    /// <summary>读取历史续号或生成系数所需的正整数自动编号, 无效时给出表和字段位置.</summary>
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
