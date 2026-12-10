// FilePath    : pbi-utils\tests\PbiUtils.UnitTests\DocumentationServiceTests.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 核验文档目录的双语视图、分页、离线导出与覆盖边界.

using System.Globalization;
using PbiUtils.Application.Documentation;
using PbiUtils.Core;
using PbiUtils.Core.Documentation;
using PbiUtils.Infrastructure.Documentation;
using Xunit;

namespace PbiUtils.UnitTests;

/// <summary>用重复归类、特殊符号及真实文件验证阅读和静态站点共享数据.</summary>
public sealed class DocumentationServiceTests
{
    private const string Version = "2026-12-01T00:00:00Z";
    private static readonly string Hash = new('A', 64);
    private static readonly DocCatalogAttribution Attribution = new("夹具文档来源", "Fixture catalog source");
    private static readonly DocEntry Table = new("m", "#table", "sharptable", "table-functions", "Tables", "表", "Constructs a table", "构造表", null, Hash, Hash);
    private static readonly DocSnapshot Snapshot = new(Version, [
        Table, Table with { Category = "other-functions", CategoryZh = "其他" },
        new("m", "Table.AddColumn", "table-addcolumn", "table-functions", "Tables", "表", "Adds a column", "添加列", null, Hash, Hash),
        new("dax", "SUM", "sum-function-dax", "aggregation-functions-dax", "Aggregation", "聚合", "Adds values", "汇总数值", "sum", Hash, Hash)],
        DocSnapshot.CurrentSchema, Version, Attribution: Attribution);
    private static readonly string[] ExpectedInitials = ["#", "T"];

    /// <summary>字母分组和分页按唯一函数计数, 选组不改变搜索后的完整目录.</summary>
    [Fact]
    public void GroupsAndPagingUseOneSnapshot()
    {
        var page = DocumentationIndex.Query(Snapshot, new("m", "alpha", "en-us", Limit: 1));
        Assert.Equal(2, page.Total);
        Assert.Equal(ExpectedInitials, page.Groups.Select(g => g.Key));
        Assert.Equal("Constructs a table", Assert.Single(page.Rows).Summary);
        Assert.Equal(Attribution.En, page.Attribution);
        Assert.Contains("/powerquery-m/sharptable?", page.Rows[0].EnglishUrl);
        var category = DocumentationIndex.Query(Snapshot, new("m", Group: "other-functions", Search: "表"));
        Assert.Equal(2, category.Groups.Length);
        Assert.Equal("其他", Assert.Single(category.Rows).Category);
        Assert.Equal(Attribution.Zh, category.Attribution);
        Assert.Throws<AppException>(() => DocumentationIndex.Query(Snapshot, new(Limit: 0)));
    }

    /// <summary>实际随包目录的更新时间与来源说明同时用于双语查询和静态 HTML 导出.</summary>
    [Fact]
    public async Task BundledQueryAndExportShareCatalogMetadata()
    {
        var catalog = DocumentationService.Bundled;
        var attribution = Assert.IsType<DocCatalogAttribution>(catalog.Attribution);
        var service = new DocumentationService();
        var chinese = await service.QueryAsync(new("m", Search: "构造表"), default);
        var english = await service.QueryAsync(new("dax", Locale: "en-us", Search: "SUM"), default);
        Assert.Equal(catalog.Version, chinese.Version);
        Assert.Equal(catalog.Version, english.Version);
        Assert.Equal(attribution.Zh, chinese.Attribution);
        Assert.Equal(attribution.En, english.Attribution);
        Assert.Contains(chinese.Rows, row => row.Name == "#table" && row.Summary.Contains("构造表", StringComparison.Ordinal));
        Assert.Contains(english.Rows, row => row.Name == "SUM");

        var root = Directory.CreateTempSubdirectory("pbi-doc-bundled-").FullName;
        try
        {
            var result = await service.ExportAsync(root, false, default);
            var utc = DateTimeOffset.Parse(catalog.Version, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind)
                .UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
            Assert.Equal(catalog.Version, result.Version);
            Assert.Equal(4, result.Files.Length);
            foreach (var file in result.Files)
            {
                var html = System.Net.WebUtility.HtmlDecode(await File.ReadAllTextAsync(file));
                Assert.Contains($"更新时间 <time datetime=\"{utc}\">", html);
                Assert.Contains(attribution.Zh, html);
            }
        }
        finally { Directory.Delete(root, true); }
    }

    /// <summary>随包目录的来源说明必须同时提供中英文, 缺失或空白时拒绝使用.</summary>
    [Theory]
    [InlineData(null, null)]
    [InlineData("", "Fixture catalog source")]
    [InlineData("夹具文档来源", " ")]
    public void PublishedCatalogRequiresBothAttributions(string? chinese, string? english)
    {
        var invalid = Snapshot with { Attribution = chinese is null || english is null ? null : new(chinese, english) };
        var error = Assert.Throws<AppException>(() => DocumentationService.Validate(invalid));
        Assert.Equal("DOCUMENTATION_INVALID", error.Code);
    }

    /// <summary>随包目录要求两个语种均有自己的功能说明, 签名或空文案不能通过分发校验.</summary>
    [Theory]
    [InlineData("Syntax: #table(columns, rows)", "构造表")]
    [InlineData("Construct a table", "语法：#table(columns, rows)")]
    [InlineData("#table(columns, rows) as table", "构造表")]
    [InlineData("Construct a table", "")]
    public void PublishedSummariesRequireProseInBothLanguages(string english, string chinese)
    {
        var invalid = Snapshot with
        {
            Entries = [Table with { SummaryEn = english, SummaryZh = chinese }, Snapshot.Entries[^1]]
        };
        var error = Assert.Throws<AppException>(() => DocumentationService.Validate(invalid));
        Assert.Equal("DOCUMENTATION_INVALID", error.Code);
    }

    /// <summary>在最后一个文件被其他程序占用时, 恢复先前已替换和已新增的目标文件.</summary>
    [Fact]
    public async Task LockedLastPageRollsBackEarlierFiles()
    {
        var root = Directory.CreateTempSubdirectory("pbi-doc-rollback-").FullName;
        try
        {
            var last = Path.Combine(root, "m-sort.html");
            var first = Path.Combine(root, "dax-category.html");
            await File.WriteAllTextAsync(first, "original first");
            await File.WriteAllTextAsync(last, "original last");
            FileStream? held = null;
            try
            {
                var error = await Assert.ThrowsAsync<AppException>(() => DocumentationWebsite.ExportAsync(Snapshot, root, true,
                    () => held = new FileStream(last, FileMode.Open, FileAccess.Read, FileShare.Read)));
                Assert.Equal("DOCUMENTATION_EXPORT_ROLLED_BACK", error.Code);
            }
            finally { held?.Dispose(); }
            Assert.Equal("original first", await File.ReadAllTextAsync(first));
            Assert.Equal("original last", await File.ReadAllTextAsync(last));
            Assert.Equal(2, Directory.GetFileSystemEntries(root).Length);
        }
        finally { Directory.Delete(root, true); }
    }

    /// <summary>无论目录来自选择器或外部参数, 在任何目标 I/O 前均拒绝网络输出.</summary>
    [Fact]
    public async Task NetworkFolderIsRejectedBySharedExporter()
    {
        var error = await Assert.ThrowsAsync<AppException>(() =>
            DocumentationWebsite.ExportAsync(Snapshot, @"\\example.invalid\share\docs", false));
        Assert.Equal("VALIDATION_ERROR", error.Code);
    }

    /// <summary>四个 HTML 正确编码并内嵌搜索和回顶图标, 只替换指定文件, 取消发生在提交前.</summary>
    [Fact]
    public async Task ExportProtectsExistingFilesAndEncodesContent()
    {
        var root = Directory.CreateTempSubdirectory("pbi-doc-export-").FullName;
        try
        {
            var existing = Path.Combine(root, "m-sort.html");
            var sibling = Path.Combine(root, "keep.txt");
            await File.WriteAllTextAsync(existing, "original");
            await File.WriteAllTextAsync(sibling, "keep");
            var refusal = await Assert.ThrowsAsync<AppException>(() => DocumentationWebsite.ExportAsync(Snapshot, root, false));
            Assert.Equal("DOCUMENTATION_OVERWRITE_REQUIRED", refusal.Code);
            Assert.Equal("original", await File.ReadAllTextAsync(existing));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => DocumentationWebsite.ExportAsync(Snapshot, root, true, token: new(true)));
            var result = await DocumentationWebsite.ExportAsync(Snapshot with { Entries = [.. Snapshot.Entries, Table with { Name = "<fake>", Slug = "test" }] }, root, true);
            Assert.Equal(4, result.Files.Length);
            foreach (var file in result.Files)
            {
                var page = System.Net.WebUtility.HtmlDecode(await File.ReadAllTextAsync(file));
                Assert.DoesNotContain(" * FilePath    : ", page);
                Assert.DoesNotContain("Copyright (c) Microsoft Corporation", page);
                Assert.DoesNotContain("Permission is hereby granted", page);
                Assert.Contains("""<link rel="icon" href="https://image.jiaopengzi.com/blog/uploads/2026/04/14/i-2-cf283074.ico" type="image/x-icon">""", page);
                Assert.Matches("""<a\b[^>]*href="#top"[^>]*aria-label="返回顶部"[^>]*>\s*<svg\b[^>]*aria-hidden="true"[^>]*>""", page);
                Assert.Matches("""<label for="search">查找函数</label>\s*<span class="search-field">\s*<svg\b[^>]*aria-hidden="true"[^>]*>[\s\S]*?</svg>\s*<input\b[^>]*type="search"[^>]*id="search"[^>]*placeholder="函数名或简介"[^>]*>""", page);
            }
            Assert.Equal("keep", await File.ReadAllTextAsync(sibling));
            var html = await File.ReadAllTextAsync(existing);
            Assert.Contains("&lt;fake&gt;", html);
            Assert.Contains("#table", html);
            Assert.Contains("构造表", System.Net.WebUtility.HtmlDecode(html));
            Assert.DoesNotContain("<fake>", html);
            var local = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc).ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
            Assert.Contains($"更新时间 <time datetime=\"{Version}\">{local}</time>", html);
            Assert.DoesNotContain("返回目录", html);
            Assert.Contains("https://dax.guide/sum/", await File.ReadAllTextAsync(Path.Combine(root, "dax-category.html")));
            Assert.Equal(5, Directory.GetFileSystemEntries(root).Length);
        }
        finally { Directory.Delete(root, true); }
    }
}
