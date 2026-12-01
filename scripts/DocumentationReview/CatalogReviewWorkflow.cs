// FilePath    : pbi-utils\scripts\DocumentationReview\CatalogReviewWorkflow.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 计算函数目录差异并核验人工审阅结果, 保留未改动的已审阅内容.

using PbiUtils.Core.Documentation;
using PbiUtils.Infrastructure.Documentation;

namespace PbiUtils.Tools.DocumentationReview;

/// <summary>一次完整官方采集产生的变更, 绑定随包目录的实际文件指纹.</summary>
internal sealed record CatalogDiff(int SchemaVersion, string BaselineSha256, string Version, bool GuideVerified, CatalogChange[] Changes);

/// <summary>新增和更新记录保存最新分类成员, 删除记录保存原分类成员供审阅.</summary>
internal sealed record CatalogChange(string Kind, DocEntry Entry);

/// <summary>由原差异及可编辑的双语简介组成, 绑定原差异文件的实际指纹.</summary>
internal sealed record CatalogReview(int SchemaVersion, string DiffSha256, CatalogChange[] Changes, CatalogSummary[] Summaries);

/// <summary>同一语言及详情路径的简介只审阅一次, 可应用到该函数的多个分类.</summary>
internal sealed record CatalogSummary(string Language, string Slug, string Name, string SummaryEn, string SummaryZh);

/// <summary>负责目录比较、生成审阅模型及合并校验, 由调用方处理读取和发布.</summary>
internal static class CatalogReviewWorkflow
{
    internal const int CurrentSchema = 1;
    private const string Added = "added";
    private const string Updated = "updated";
    private const string Removed = "removed";

    /// <summary>以正式目录和完整官方快照为输入, 返回全部新增、更新和删除成员, 来源不变时沿用已审阅简介.</summary>
    internal static CatalogDiff Compare(DocSnapshot baseline, string baselineSha256, DocSnapshot live)
    {
        var previous = baseline.Entries.ToDictionary(Membership);
        var summaries = ApprovedSummaries(baseline);
        var changes = new List<CatalogChange>();
        foreach (var row in live.Entries)
        {
            var current = WithApprovedSummary(row, summaries);
            if (!previous.Remove(Membership(current), out var old))
                changes.Add(new(Added, current));
            else if (old != current)
                changes.Add(new(Updated, current));
        }
        changes.AddRange(previous.Values.Select(old => new CatalogChange(Removed, old)));

        var ordered = changes.OrderBy(change => change.Entry.Language, StringComparer.Ordinal)
            .ThenBy(change => change.Entry.Category, StringComparer.Ordinal)
            .ThenBy(change => change.Entry.Slug, StringComparer.Ordinal);
        var diff = new CatalogDiff(CurrentSchema, baselineSha256, live.Version, live.GuideVerified, [.. ordered]);
        // 先验证完整采集确实能重建同一份目录, 避免把重叠或畸形分类输出成可审阅的差异.
        _ = Apply(baseline, baselineSha256, diff);
        return diff;
    }

    /// <summary>以正式目录和所选差异为输入, 返回需要人工补写的简介及供查看的全部变更, 过期或无效差异会被拒绝.</summary>
    internal static CatalogReview Prepare(DocSnapshot baseline, string baselineSha256, CatalogDiff diff, string diffSha256)
    {
        var candidate = Apply(baseline, baselineSha256, diff);
        return new(CurrentSchema, diffSha256, diff.Changes, RequiredSummaries(candidate));
    }

    /// <summary>核验正式目录、差异及完整审阅结果后返回新版目录, 任一约束不满足时抛出错误.</summary>
    internal static DocSnapshot Merge(DocSnapshot baseline, string baselineSha256, CatalogDiff diff, string diffSha256, CatalogReview review)
    {
        var candidate = Apply(baseline, baselineSha256, diff);
        if (review.SchemaVersion != CurrentSchema || review.DiffSha256 != diffSha256
            || review.Changes is null || !review.Changes.SequenceEqual(diff.Changes))
            throw new IOException("审阅文件与当前差异不匹配，请重新生成审阅文件。");

        var expected = RequiredSummaries(candidate);
        if (review.Summaries is null || review.Summaries.Length != expected.Length)
            throw new IOException("审阅文件中的待补写函数清单已变化，请重新生成审阅文件。");

        var required = expected.ToDictionary(summary => (summary.Language, summary.Slug));
        var reviewed = new Dictionary<(string Language, string Slug), CatalogSummary>();
        foreach (var summary in review.Summaries)
        {
            if (summary is null || !required.Remove((summary.Language, summary.Slug), out var original) || summary.Name != original.Name)
                throw new IOException("审阅文件中的待补写函数清单已变化，请重新生成审阅文件。");
            if (string.IsNullOrWhiteSpace(summary.SummaryEn) || string.IsNullOrWhiteSpace(summary.SummaryZh))
                throw new IOException($"函数 {summary.Language}/{summary.Slug} 的中英文用途简介均需补齐。");
            reviewed.Add((summary.Language, summary.Slug), summary);
        }

        if (diff.Changes.Length == 0) return baseline;
        var merged = candidate with
        {
            Entries = [.. candidate.Entries.Select(entry =>
                reviewed.TryGetValue(Function(entry), out var summary)
                    ? entry with { SummaryEn = summary.SummaryEn, SummaryZh = summary.SummaryZh }
                    : entry)]
        };
        DocumentationService.Validate(merged);
        return merged;
    }

    /// <summary>校验变更身份和已批准内容, 在完整目录上复演分类成员变化并校验结构.</summary>
    private static DocSnapshot Apply(DocSnapshot baseline, string baselineSha256, CatalogDiff diff)
    {
        if (diff.SchemaVersion != CurrentSchema || diff.Changes is not { Length: <= 40000 })
            throw new IOException("目录差异格式或条目数无效，请重新检查官方目录。");
        if (diff.BaselineSha256 != baselineSha256)
            throw new IOException("随包目录与生成差异时的版本不同，请重新检查官方目录。");

        var entries = baseline.Entries.ToDictionary(Membership);
        var summaries = ApprovedSummaries(baseline);
        var seen = new HashSet<(string Language, string Category, string Slug)>();
        foreach (var change in diff.Changes)
        {
            if (change?.Entry is not { } entry || !seen.Add(Membership(entry))) throw InvalidChange();
            var key = Membership(entry);
            var exists = entries.TryGetValue(key, out var old);
            switch (change.Kind)
            {
                case Removed when exists && old == entry:
                    entries.Remove(key);
                    break;
                case Added when !exists:
                case Updated when exists && old != entry:
                    if (WithApprovedSummary(entry, summaries) != entry) throw InvalidChange();
                    entries[key] = entry;
                    break;
                default:
                    throw InvalidChange();
            }
        }

        var ordered = entries.Values.OrderBy(entry => entry.Language, StringComparer.Ordinal)
            .ThenBy(entry => entry.Category, StringComparer.Ordinal)
            .ThenBy(entry => entry.Name, StringComparer.Ordinal);
        var candidate = new DocSnapshot(diff.Version, [.. ordered], DocSnapshot.CurrentSchema, diff.Version, diff.GuideVerified, baseline.Attribution);
        // 用临时文字通过正式目录的结构校验, 合并前再次校验实际填入的简介.
        var validated = candidate with
        {
            Entries = [.. candidate.Entries.Select(entry => entry.SummaryEn.Length == 0
                ? entry with { SummaryEn = "Pending review", SummaryZh = "待审阅" }
                : entry)]
        };
        DocumentationService.Validate(validated);
        return candidate;
    }

    /// <summary>确定待补写的双语简介, 覆盖新增函数及任一来源指纹变化的函数.</summary>
    private static CatalogSummary[] RequiredSummaries(DocSnapshot candidate) =>
        [.. candidate.Entries.Where(entry => entry.SummaryEn.Length == 0).DistinctBy(Function)
            .Select(entry => new CatalogSummary(entry.Language, entry.Slug, entry.Name, entry.SummaryEn, entry.SummaryZh))];

    /// <summary>汇总正式目录中每个函数当前已批准的简介及两种来源指纹.</summary>
    private static Dictionary<(string Language, string Slug), DocEntry> ApprovedSummaries(DocSnapshot baseline) =>
        baseline.Entries.DistinctBy(Function).ToDictionary(Function);

    /// <summary>双语指纹均相同后复用正式简介, 其余条目的简介留空供人工审阅.</summary>
    private static DocEntry WithApprovedSummary(DocEntry entry, Dictionary<(string Language, string Slug), DocEntry> summaries) =>
        summaries.TryGetValue(Function(entry), out var old) && old.SourceHashEn == entry.SourceHashEn && old.SourceHashZh == entry.SourceHashZh
            ? entry with { SummaryEn = old.SummaryEn, SummaryZh = old.SummaryZh }
            : entry with { SummaryEn = "", SummaryZh = "" };

    /// <summary>返回能够标识跨分类函数的官方详情键.</summary>
    private static (string Language, string Slug) Function(DocEntry entry) => (entry.Language, entry.Slug);

    /// <summary>返回同一分类下的成员键, 用于独立处理新增、改名和删除.</summary>
    private static (string Language, string Category, string Slug) Membership(DocEntry entry) => (entry.Language, entry.Category, entry.Slug);

    /// <summary>报告重复或不符合当前基线的变更.</summary>
    private static IOException InvalidChange() => new("目录差异包含重复或无效的变更，请重新检查官方目录。");
}
