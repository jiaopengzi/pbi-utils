// FilePath    : pbi-utils\src\PbiUtils.Application\Udf\LocalUdfExportVersions.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 在同一导出快照上选择默认函数版本, 为新建命名空间提取可编辑的作者和包说明.

namespace PbiUtils.Application.Udf;

/// <summary>一次预览内只对每个函数的版本排序一次, 供清单预填和实际导出候选共用.</summary>
/// <param name="entries">持锁快照内所有已核验的本地版本, 包括预发行版本.</param>
public sealed class LocalUdfExportVersions(LocalUdfEntry[] entries)
{
    internal LocalUdfEntry[] Entries { get; } = entries;

    internal Dictionary<string, LocalUdfEntry[]> Groups { get; } = entries
        .GroupBy(e => e.Definition.Name, StringComparer.OrdinalIgnoreCase)
        .ToDictionary(g => g.Key, g => g.OrderByDescending(e => e.Definition.Version,
            Comparer<string>.Create(CompareVersion)).ToArray(), StringComparer.OrdinalIgnoreCase);

    /// <summary>从已按版本降序排列的同名函数中找出最新稳定版. 仅有预发行版时返回 null.</summary>
    internal static LocalUdfEntry? LatestStable(LocalUdfEntry[] versions) =>
        versions.FirstOrDefault(e => !UdfValidation.IsPrerelease(e.Definition.Version));

    /// <summary>按精确命名空间合并作者, 只有一个函数时取其首选版本的摘要作为包说明.</summary>
    /// <param name="ids">由宿主确认可以新建的命名空间, 保留包 ID 原有大小写.</param>
    /// <param name="token">逐包收集时响应取消.</param>
    /// <returns>作者和说明分别按包 ID 返回, 无建议时省略对应键. 保留完整姓名供用户调整.</returns>
    public (Dictionary<string, string> Authors, Dictionary<string, string> Descriptions) SuggestPackageMetadata(
        string[] ids, CancellationToken token)
    {
        var authors = new Dictionary<string, string>(StringComparer.Ordinal);
        var descriptions = new Dictionary<string, string>(StringComparer.Ordinal);
        if (ids.Length == 0) return (authors, descriptions);
        var byNamespace = Groups.ToLookup(pair => LocalUdfExportSelection.NamespaceOf(pair.Key), StringComparer.OrdinalIgnoreCase);
        foreach (var id in ids)
        {
            token.ThrowIfCancellationRequested();
            // 每个完整函数名只取一个版本, 缺少元数据的函数也要计数. 预填不改变预发行版的选择规则.
            var functions = byNamespace[id].OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase)
                .Select(pair => (LatestStable(pair.Value) ?? pair.Value[0]).Definition.Metadata).ToArray();
            var combined = JoinValues(functions.Select(metadata => metadata?.Authors));
            if (combined.Length > 0) authors.Add(id, combined);
            if (Summary(functions) is { Length: > 0 } summary) descriptions.Add(id, summary);
        }
        return (authors, descriptions);
    }

    /// <summary>按传入顺序合并作者或标签, 忽略空项和大小写重复, 不截断单个词.</summary>
    public static string JoinValues(IEnumerable<string?> values) => string.Join(',', values
        .SelectMany(value => (value ?? "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        .Distinct(StringComparer.OrdinalIgnoreCase));

    /// <summary>只有单函数可以建议包说明. 合并换行并保留行内 Markdown 和空格, 不从长文档补缺.</summary>
    public static string? Summary(LocalUdfMetadata?[] functions) =>
        functions is [{ Description: { } summary }]
            ? string.Join(' ', summary.ReplaceLineEndings("\n").Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            : null;

    /// <summary>比较已验证的精确版本. 数字段按长度再按字面比较避免整数溢出, 同优先级按完整标签稳定裁决.</summary>
    /// <param name="left">左侧精确版本.</param>
    /// <param name="right">右侧同为稳定版或同为预发行版的精确版本.</param>
    /// <returns>SemVer 升序比较值.</returns>
    internal static int CompareVersion(string left, string right)
    {
        var a = left.Split('+')[0].Split('-', 2).SelectMany(part => part.Split('.')).ToArray();
        var b = right.Split('+')[0].Split('-', 2).SelectMany(part => part.Split('.')).ToArray();
        for (var i = 0; i < Math.Min(a.Length, b.Length); i++)
        {
            if (a[i] == b[i]) continue;
            var x = a[i].All(char.IsAsciiDigit);
            var y = b[i].All(char.IsAsciiDigit);
            if (x != y) return x ? -1 : 1;
            if (x && a[i].Length != b[i].Length) return a[i].Length.CompareTo(b[i].Length);
            return string.CompareOrdinal(a[i], b[i]);
        }
        if (a.Length == 3 && b.Length != 3) return 1;
        if (b.Length == 3 && a.Length != 3) return -1;
        return a.Length == b.Length ? string.CompareOrdinal(left, right) : a.Length.CompareTo(b.Length);
    }
}
