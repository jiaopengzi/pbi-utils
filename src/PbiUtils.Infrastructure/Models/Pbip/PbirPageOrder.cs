// FilePath    : pbi-utils\src\PbiUtils.Infrastructure\Models\Pbip\PbirPageOrder.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 按微软 PBIR 页面元数据规则为实际存在的页面定义排序.

using System.Text.Json;
using PbiUtils.Core;

namespace PbiUtils.Infrastructure.Models.Pbip;

internal static class PbirPageOrder
{
    /// <summary>以定义中的唯一身份匹配显式顺序, 未匹配页面按显示名、身份稳定排列.</summary>
    /// <param name="metadata">可缺省的 pages.json 对象.</param>
    /// <param name="pages">从实际页定义读取的页面.</param>
    /// <param name="name">页面内部身份读取器.</param>
    /// <param name="displayName">页面显示名称读取器.</param>
    /// <returns>所有定义各出现一次的页面列表.</returns>
    /// <exception cref="AppException">页面定义身份重复或无效.</exception>
    internal static T[] Apply<T>(JsonElement? metadata, IEnumerable<T> pages, Func<T, string> name, Func<T, string> displayName)
    {
        var remaining = new Dictionary<string, T>(StringComparer.Ordinal);
        foreach (var page in pages)
        {
            var id = name(page);
            if (string.IsNullOrWhiteSpace(id) || !remaining.TryAdd(id, page))
                throw new AppException("INVALID_REPORT_REFERENCE", "报表页面 ID 缺失或重复");
        }
        var ordered = new List<T>(remaining.Count);
        if (metadata is { } index && index.TryGetProperty("pageOrder", out var order))
        {
            foreach (var item in order.EnumerateArray())
            {
                var id = item.GetString() ?? throw new JsonException("页面排序项必须是字符串");
                if (remaining.Remove(id, out var page)) ordered.Add(page);
            }
        }
        ordered.AddRange(remaining.Values.OrderBy(displayName, StringComparer.InvariantCultureIgnoreCase).ThenBy(name, StringComparer.Ordinal));
        return [.. ordered];
    }
}
