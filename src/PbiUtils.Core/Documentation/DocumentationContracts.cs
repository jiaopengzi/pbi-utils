// FilePath    : pbi-utils\src\PbiUtils.Core\Documentation\DocumentationContracts.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 定义离线函数快照、分页阅读请求和本地发布回执.

namespace PbiUtils.Core.Documentation;

/// <summary>固定一次采集的 UTC 版本与函数分类成员, 同一函数可属于多个分类.</summary>
public sealed record DocSnapshot(string Version, DocEntry[] Entries, int SchemaVersion = 0, string? ReviewedVersion = null,
    bool GuideVerified = true, DocCatalogAttribution? Attribution = null)
{
    /// <summary>双语简介均经审阅且绑定官方两种语言用途指纹的快照格式.</summary>
    public const int CurrentSchema = 2;
}

/// <summary>随包目录的中英文来源及简介署名, 由查询和导出共同使用.</summary>
public sealed record DocCatalogAttribution(string Zh, string En);

/// <summary>文档条目的受限链接路径、双语分类和简介; SQLBI 路径仅在已核实时提供.</summary>
public sealed record DocEntry(string Language, string Name, string Slug, string Category, string CategoryEn,
    string CategoryZh, string SummaryEn, string SummaryZh, string? GuideSlug, string? SourceHashEn = null, string? SourceHashZh = null);

/// <summary>请求一个语言目录和视图的稳定分页, Group 为空时阅读匹配的全部函数.</summary>
public sealed record DocQuery(string Language = "dax", string View = "category", string Locale = "zh-cn",
    string? Group = null, string? Search = null, int Offset = 0, int Limit = 50);

/// <summary>同一版本上的目录、筛选后总数和当前页.</summary>
public sealed record DocPage(string Version, int Total, DocGroup[] Groups, DocRow[] Rows, string Attribution);

/// <summary>目录项的稳定键、界面语言标签与匹配数.</summary>
public sealed record DocGroup(string Key, string Label, int Count);

/// <summary>展示的函数名、分类、摘要及已规范化的外部链接.</summary>
public sealed record DocRow(string Name, string Category, string Summary, string ChineseUrl, string EnglishUrl, string? GuideUrl);

/// <summary>同一快照生成并成功发布的四个本地文件.</summary>
public sealed record DocExportResult(string Version, string[] Files);
