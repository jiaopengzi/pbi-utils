// FilePath    : pbi-utils\src\PbiUtils.Infrastructure\Calendar\ScaffoldCalendarStoredOptions.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 仅在日期表归属核验后读取旧生成记录, 供清理退役列并保留逐日覆盖语义.

using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using PbiUtils.Application.Calendar;

namespace PbiUtils.Infrastructure.Calendar;

internal static partial class ScaffoldCalendarWriter
{
    private const int PreviousFieldCount = 63;
    private sealed record PreviousWorkdayOverride(string Date, bool IsWorkday, string Name);
    private static readonly JsonSerializerOptions StoredOptionsJson = new()
    {
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    /// <summary>识别注解中旧覆盖的专属属性; 当前和旧结构混合时由严格反序列化拒绝.</summary>
    /// <param name="options">日期表注解中原始选项对象.</param>
    /// <returns>待核验的旧数组, 当前或空覆盖返回 null.</returns>
    private static JsonElement? PreviousOverrides(JsonElement options) =>
        options.TryGetProperty("Overrides", out var values) && values.ValueKind == JsonValueKind.Array
        && values.EnumerateArray().Any(item => item.ValueKind == JsonValueKind.Object && (item.TryGetProperty("IsWorkday", out _) || item.TryGetProperty("Name", out _)))
            ? values : null;

    /// <summary>读取已核验的生成选项; 更新已移除的选项字段, 始终保留原始列映射供独立依赖检查.</summary>
    /// <param name="stored">原始注解的选项对象.</param>
    /// <param name="document">原表及函数的完整记录, 已完成所需的归属和指纹核验.</param>
    /// <param name="previous">原选项或列映射使用上一个已知形状.</param>
    /// <param name="previousOverrides">可能存在的旧布尔标志记录数组, 仅从已核验注解读取.</param>
    /// <returns>可由当前生成器验证的方案, 未知字段或无效记录拒绝.</returns>
    private static ScaffoldCalendarOptions ReadStoredOptions(JsonElement stored, CalendarDocument document, bool previous, JsonElement? previousOverrides)
    {
        if (!previous) return stored.Deserialize<ScaffoldCalendarOptions>(StoredOptionsJson) ?? throw new JsonException();
        var options = document.Options;
        var fields = options.Fields;
        // 旧形状只允许退役前的目录; 当前显示编号可能已因缩写字段插入而变化.
        if ((fields ?? []).Concat(document.Columns!.Select(column => column?.Field ?? "")).Any(field =>
                field != CalendarColumnPlanner.RetiredHoliday && (field == "Description" || ScaffoldCalendarFields.PreviousNumber(field) > PreviousFieldCount)))
            throw new JsonException();
        var adapted = JsonNode.Parse(stored.GetRawText())!.AsObject();
        if (fields?.Contains(CalendarColumnPlanner.RetiredHoliday, StringComparer.Ordinal) == true)
            adapted["Fields"] = JsonSerializer.SerializeToNode(fields.Select(field => field == CalendarColumnPlanner.RetiredHoliday ? "Description" : field).ToArray());
        if (previousOverrides is { } rows)
        {
            if (rows.GetArrayLength() > WorkdayImport.MaximumOverrides) throw new JsonException();
            var legacy = rows.Deserialize<PreviousWorkdayOverride[]>(StoredOptionsJson) ?? throw new JsonException();
            var workdays = ScaffoldCalendar.ValidateWorkdays(options.Workdays);
            adapted["Overrides"] = JsonSerializer.SerializeToNode(legacy.Select(item => ConvertPreviousOverride(item, workdays)).ToArray());
        }
        else if (options.Overrides is { Length: > 0 })
            throw new JsonException();
        return adapted.Deserialize<ScaffoldCalendarOptions>(StoredOptionsJson) ?? throw new JsonException();
    }

    /// <summary>把旧布尔覆盖按当时的工作周转成同等状态, 原描述完整保留.</summary>
    /// <param name="item">已读取的旧工作日覆盖.</param>
    /// <param name="workdays">已核验的原工作周, 周一为 0.</param>
    /// <returns>同一公历日的当前覆盖记录; 无效日期或空记录抛出 JSON 错误.</returns>
    private static WorkdayOverride ConvertPreviousOverride(PreviousWorkdayOverride? item, int[] workdays)
    {
        if (item is null || !DateOnly.TryParseExact(item.Date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            throw new JsonException();
        var weekday = ((int)date.DayOfWeek + 6) % 7;
        var status = !item.IsWorkday ? "假期" : workdays.Contains(weekday) ? "工作日" : "补班";
        return new(item.Date, status, item.Name);
    }
}
