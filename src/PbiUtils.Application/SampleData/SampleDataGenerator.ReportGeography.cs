// FilePath    : pbi-utils\src\PbiUtils.Application\SampleData\SampleDataGenerator.ReportGeography.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 追加前按报表实际读取的地区表核验关系, 让订单生成和目标分配使用同一地区归属.

using System.Globalization;

namespace PbiUtils.Application.SampleData;

public sealed partial class SampleDataGenerator
{
    /// <summary>从本轮暂存 CSV 逐级核对地区键, 替换仅适用于内置数据的映射. 缺失或无效时在生成事实前按行列报错.</summary>
    private void LoadReportGeography(ISampleTableStorage storage)
    {
        var regions = ReadGeographyRows(storage, SampleTables.FileRegion, 1).Select(item => item.Key).ToHashSet();
        _provinceToRegion.Clear();
        foreach (var (province, row, line) in ReadGeographyRows(storage, SampleTables.FileProvince, 2))
        {
            var region = ReadGeographyId(row, 1, SampleTables.FileProvince, line);
            if (!regions.Contains(region))
                throw InvalidField(SampleTables.FileProvince, line, 1,
                    $"在 {SampleTables.FileRegion} 中找不到对应大区", $"The referenced region does not exist in {SampleTables.FileRegion}");
            _provinceToRegion.Add(province, region);
        }

        _cityToProvince.Clear();
        foreach (var (city, row, line) in ReadGeographyRows(storage, SampleTables.FileCity, 2))
        {
            var province = ReadGeographyId(row, 1, SampleTables.FileCity, line);
            if (!_provinceToRegion.ContainsKey(province))
                throw InvalidField(SampleTables.FileCity, line, 1,
                    $"在 {SampleTables.FileProvince} 中找不到对应省份", $"The referenced province does not exist in {SampleTables.FileProvince}");
            _cityToProvince.Add(city, province);
        }
    }

    /// <summary>按指定键列读取地区表, 返回整数键、记录及含表头的行号. 关系一端的键重复时同时指出首次出现行.</summary>
    private IEnumerable<(long Key, string[] Row, int Line)> ReadGeographyRows(ISampleTableStorage storage, string file, int column)
    {
        Dictionary<long, int> lines = [];
        foreach (var (row, line) in ReadRows(storage, file))
        {
            var key = ReadGeographyId(row, column, file, line);
            if (!lines.TryAdd(key, line))
                throw InvalidField(file, line, column, $"地区 ID 重复, 首次出现于第 {lines[key]} 行", $"Duplicate geographic ID, first seen on row {lines[key]}");
            yield return (key, row, line);
        }
    }

    /// <summary>按模型的 Int64 类型解析地区键, 有效的前导零和符号不影响关联, 无效时报告文件、行与字段.</summary>
    private long ReadGeographyId(string[] row, int column, string file, int line) =>
        long.TryParse(row[column], NumberStyles.Integer, CultureInfo.InvariantCulture, out var id) ? id :
            throw InvalidField(file, line, column, "地区 ID 必须为 64 位整数", "The geographic ID must be a 64-bit integer");
}
