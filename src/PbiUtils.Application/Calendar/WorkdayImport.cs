// FilePath    : pbi-utils\src\PbiUtils.Application\Calendar\WorkdayImport.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 解析自定义覆盖 CSV/TSV, 统一验证日期、状态、描述与 UTF-8 预算.

using System.Globalization;
using System.Text;
using PbiUtils.Core;

namespace PbiUtils.Application.Calendar;

/// <summary>仅处理已由用户选择的内容, 不访问导入路径或外部日历服务.</summary>
public static class WorkdayImport
{
    public const int MaximumTextBytes = 2 * 1024 * 1024;
    public const int MaximumOverrides = 10000;
    public const int MaximumNormalizedBytes = 512 * 1024;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private static readonly string[][] Headers = [["date", "Date", "日期"], ["status", "Status", "状态"], ["description", "Description", "描述"]];
    internal static IReadOnlyList<string> Statuses { get; } = Array.AsReadOnly(["工作日", "周末", "补班", "调休", "假期"]);

    /// <summary>解析日期、状态、描述三列; 无效行使整批失败并返回原始行号, 有效结果按日期升序.</summary>
    public static WorkdayOverride[] Parse(string text, string delimiter, int startYear, int endYear)
    {
        if (text is null || !ValidUtf8(text, MaximumTextBytes)) throw ImportError(1, "原文必须为有效 UTF-8 且不超过 2 MiB");
        var separator = delimiter switch
        {
            "csv" or "," => ',',
            "tsv" or "\t" => '\t',
            _ => throw ImportError(1, "请选择 CSV 或 TSV 分隔符")
        };
        ValidateRange(startYear, endYear);
        if (text.StartsWith('\uFEFF')) text = text[1..];
        var rows = ReadRows(text, separator);
        if (rows.Count == 0 || rows[0].Cells.Length != 3 || rows[0].Cells.Any(cell => cell.Any(char.IsControl))
            || rows[0].Cells.Where((cell, i) => !Headers[i].Contains(cell.Trim(), StringComparer.Ordinal)).Any())
            throw ImportError(rows.Count == 0 ? 1 : rows[0].Line, "表头必须为 date,status,description 或 日期,状态,描述");
        var result = new List<WorkdayOverride>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in rows.Skip(1))
        {
            if (row.Cells.Length != 3) throw ImportError(row.Line, "必须恰好包含三列");
            if (row.Cells.Any(cell => cell.Any(char.IsControl))) throw ImportError(row.Line, "字段内不允许控制字符或换行");
            var date = row.Cells[0].Trim();
            var status = row.Cells[1].Trim();
            if (!Statuses.Contains(status, StringComparer.Ordinal))
                throw ImportError(row.Line, "状态必须为工作日、周末、补班、调休或假期");
            var item = new WorkdayOverride(date, status, row.Cells[2]);
            if (!ValidItem(item, startYear, endYear) || !seen.Add(date))
                throw ImportError(row.Line, "日期无效、重复、超出范围或描述无效");
            result.Add(item);
        }
        try { return ValidateFinal(result, startYear, endYear); }
        catch (AppException error) when (error.Code == "INVALID_WORKDAY_OVERRIDE") { throw ImportError(rows[^1].Line, error.Message); }
    }

    /// <summary>验证全部覆盖的日期、状态、描述、数量和字节数, 返回修剪描述并按日期排序的副本.</summary>
    public static WorkdayOverride[] ValidateFinal(IReadOnlyList<WorkdayOverride>? overrides, int startYear, int endYear)
    {
        ValidateRange(startYear, endYear);
        if (overrides is null) return [];
        if (overrides.Count > MaximumOverrides) throw InvalidFinal("自定义覆盖合并后最多 10000 条");
        var dates = new HashSet<string>(StringComparer.Ordinal);
        var normalized = new WorkdayOverride[overrides.Count];
        for (var i = 0; i < overrides.Count; i++)
        {
            var item = overrides[i];
            if (!ValidItem(item, startYear, endYear) || !dates.Add(item.Date))
                throw InvalidFinal("自定义覆盖日期无效、重复、超出范围或描述无效");
            if (!Statuses.Contains(item.Status, StringComparer.Ordinal))
                throw InvalidFinal("状态必须为工作日、周末、补班、调休或假期");
            normalized[i] = item with { Description = item.Description.Trim() };
        }
        Array.Sort(normalized, (left, right) => string.CompareOrdinal(left.Date, right.Date));
        if (SerializeNormalized(normalized).Length > MaximumNormalizedBytes)
            throw InvalidFinal("自定义覆盖合并后的规范化 UTF-8 JSON 不得超过 512 KiB");
        return normalized;
    }

    /// <summary>固定camelCase属性顺序和UTF8文本编码, 字节预算包含所有记录与JSON结构.</summary>
    public static byte[] SerializeNormalized(IReadOnlyList<WorkdayOverride> overrides)
    {
        // 默认JSON编码器仍会转义emoji等合法Unicode标量, 此处按JSON.stringify的明确字符串规则计量.
        var output = new StringBuilder("[");
        for (var index = 0; index < overrides.Count; index++)
        {
            var item = overrides[index];
            if (index != 0) output.Append(',');
            output.Append("{\"date\":").Append(JsonText(item.Date)).Append(",\"status\":").Append(JsonText(item.Status))
                .Append(",\"description\":").Append(JsonText(item.Description)).Append('}');
        }
        return StrictUtf8.GetBytes(output.Append(']').ToString());
    }

    /// <summary>只转义JSON必需字符, 合法代理对保持UTF8原文; 无效UTF16仍拒绝.</summary>
    private static string JsonText(string value)
    {
        _ = StrictUtf8.GetByteCount(value);
        var output = new StringBuilder("\"");
        foreach (var character in value)
            output.Append(character switch
            {
                '"' => "\\\"",
                '\\' => "\\\\",
                '\b' => "\\b",
                '\f' => "\\f",
                '\n' => "\\n",
                '\r' => "\\r",
                '\t' => "\\t",
                < ' ' => "\\u" + ((int)character).ToString("x4", CultureInfo.InvariantCulture),
                _ => character.ToString()
            });
        return output.Append('"').ToString();
    }

    /// <summary>检查精确日期和描述, 保留导入与最终校验各自的错误位置.</summary>
    private static bool ValidItem(WorkdayOverride? item, int startYear, int endYear) => item is not null
        && DateOnly.TryParseExact(item.Date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
        && date.Year >= startYear && date.Year <= endYear && item.Description is not null && item.Description.Length <= 200
        && !item.Description.Any(char.IsControl) && !item.Description.Contains('\uFEFF', StringComparison.Ordinal) && ValidUtf8(item.Description, 800);

    private static bool ValidUtf8(string text, int maximum)
    {
        try { return StrictUtf8.GetByteCount(text) <= maximum; }
        catch (EncoderFallbackException) { return false; }
    }

    private static void ValidateRange(int startYear, int endYear)
    {
        if (startYear < 1900 || endYear > 2100 || startYear > endYear)
            throw new AppException("INVALID_DATE_RANGE", "自定义覆盖年份需为 1900–2100 且起始不晚于结束");
    }

    private static AppException InvalidFinal(string message) => new("INVALID_WORKDAY_OVERRIDE", message);
    private static AppException ImportError(int line, string message) => new("INVALID_WORKDAY_IMPORT", $"第 {line.ToString(CultureInfo.InvariantCulture)} 行: {message}");

    private sealed record Row(int Line, string[] Cells);

    /// <summary>有界 RFC 风格引用解析; 引用内换行虽可分词, 最终描述规则仍拒绝控制字符.</summary>
    private static List<Row> ReadRows(string text, char delimiter)
    {
        var rows = new List<Row>();
        var cells = new List<string>();
        var cell = new StringBuilder();
        var quoted = false;
        var closed = false;
        var line = 1;
        var rowLine = 1;
        for (var i = 0; i < text.Length; i++)
        {
            var current = text[i];
            if (char.IsControl(current) && current is not ('\t' or '\r' or '\n') || current == '\uFEFF')
                throw ImportError(line, "不允许控制字符或非开头 BOM");
            if (quoted)
            {
                if (current == '"')
                {
                    if (i + 1 < text.Length && text[i + 1] == '"') { cell.Append('"'); i++; }
                    else { quoted = false; closed = true; }
                }
                else
                {
                    cell.Append(current);
                    if (current == '\n' || current == '\r' && (i + 1 == text.Length || text[i + 1] != '\n')) line++;
                }
                continue;
            }
            if (current == delimiter)
            {
                cells.Add(cell.ToString()); cell.Clear(); closed = false;
                if (cells.Count >= 3) throw ImportError(rowLine, "必须恰好包含三列");
            }
            else if (current is '\r' or '\n')
            {
                cells.Add(cell.ToString()); cell.Clear(); closed = false;
                AddRow();
                if (current == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                rowLine = ++line;
            }
            else if (current == '"')
            {
                if (cell.Length != 0 || closed) throw ImportError(line, "引号只能位于字段开头并成对闭合");
                quoted = true;
            }
            else if (closed)
            {
                if (current != ' ') throw ImportError(line, "闭合引号后只能为分隔符或换行");
            }
            else cell.Append(current);
        }
        if (quoted) throw ImportError(rowLine, "引用字段缺少闭合引号");
        if (cell.Length > 0 || cells.Count > 0 || closed) { cells.Add(cell.ToString()); AddRow(); }
        return rows;

        void AddRow()
        {
            if (cells.Any(value => !string.IsNullOrWhiteSpace(value)))
            {
                rows.Add(new(rowLine, [.. cells]));
                if (rows.Count > MaximumOverrides + 1) throw ImportError(rowLine, "自定义覆盖最多 10000 条");
            }
            cells.Clear();
        }
    }
}
