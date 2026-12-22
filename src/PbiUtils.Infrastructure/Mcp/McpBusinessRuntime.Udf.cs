// FilePath    : pbi-utils\src\PbiUtils.Infrastructure\Mcp\McpBusinessRuntime.Udf.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : MCP 复用完整本地 UDF 目录和精确版本函数存储, 目录刷新和按需图片分别联网.

using System.Text.Json.Nodes;
using PbiUtils.Application.Udf;
using PbiUtils.Core;
using PbiUtils.Infrastructure.Udf;

namespace PbiUtils.Infrastructure.Mcp;

public sealed partial class McpBusinessRuntime
{
    /// <summary>注册目录读取、显式更新与本地函数 CRUD, 每个写工具均由公共启动权限约束.</summary>
    private void RegisterUdfTools()
    {
        Register<EmptyInput>("udf_sources", "List registered UDF sources and their exact baselines. Does not connect to the network.", false,
            async (_, token) => new { sources = await scaffold.Sources.Sources.ListAsync(token) });
        Register<UdfSourceSaveInput>("udf_source_save", "Register or update a UDF Git source configuration. Requires --allow-write; an update requires its existing id and baseline. Saving does not connect to the network or execute repository code.", true,
            async (input, token) => await scaffold.Sources.Sources.SaveAsync(input.Name, input.BaseUrl, input.Id, input.Baseline, token, CommitLocalWrite, gitRef: input.GitRef));
        Register<UdfDeleteInput>("udf_source_delete", "Remove an exact custom UDF source configuration with its current baseline. Requires --allow-write and confirm=true; built-in sources cannot be removed.", true,
            async (input, token) => { RequireConfirmation(input.Confirm); await scaffold.Sources.Sources.DeleteAsync(input.Id, input.Baseline, token, CommitLocalWrite); return new { deleted = true }; });
        Register<UdfSourceInput>("udf_catalog_status", "Read local full-catalog status. An uninitialized catalog is not treated as an empty successful search.", false,
            async (input, token) => await (await CatalogAsync(input.Source, input.SourceBaseline, token)).GetStatusAsync(token));
        Register<UdfSourceInput>("udf_catalog_refresh", "Explicitly download and atomically replace the full UDF catalog. DAXLib uses Gitee by default. With the GitHub preference enabled, it tries GitHub first and falls back to Gitee on eligible network or access failures. usedMirror identifies Gitee content. fellBackToMirror identifies a fallback in this refresh. Requires --allow-write and network access. Failed or cancelled updates retain the previous catalog.", true,
            async (input, token) =>
            {
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
                deadline.CancelAfter(TimeSpan.FromMinutes(10));
                return await (await CatalogAsync(input.Source, input.SourceBaseline, deadline.Token)).RefreshAsync(null, deadline.Token, CommitLocalWrite);
            }, openWorld: true);
        Register<UdfSearchInput>("udf_catalog_search", "Search the local catalog by function name, description, DAX expression and package metadata, in priority order. Each package uses its newest stable version or its newest available version if there is no stable version. Use udf_catalog_refresh for initial setup.", false,
            async (input, token) => new { packages = await (await scaffold.Sources.GetProviderAsync(input.Source, input.SourceBaseline, token)).SearchAsync(input.Query, token) });
        Register<UdfPackageInput>("udf_catalog_versions", "List all exact versions available for one package in the local catalog, including prereleases.", false,
            async (input, token) => new { versions = await (await scaffold.Sources.GetProviderAsync(input.Source, input.SourceBaseline, token)).GetVersionsAsync(input.PackageId, token) });
        Register<UdfVersionInput>("udf_catalog_show", "Read an exact cached package with its Power BI installation TMDL, functions, dependencies and licenses. DAXLib packages include officialDocumentationUrl. Set includeReadmeImages to load PNG images for this package. Missing supported images may be downloaded.", false,
            async (input, token) =>
            {
                var provider = await scaffold.Sources.GetProviderAsync(input.Source, input.SourceBaseline, token);
                var package = await provider.GetAsync(input.PackageId, input.Version, token);
                return await provider.WithDocumentationAsync(package, input.Source, input.IncludeReadmeImages, token);
            });
        Register<EmptyInput>("udf_local_list", "List local custom UDF versions and their storage baselines.", false,
            async (_, token) => new { items = await scaffold.Local.ListAsync(token) });
        Register<LocalUdfShowInput>("udf_local_show", "Read one local function by exact ID with its installation TMDL and a batch of referenced Markdown PNGs. Use readmeImageNextOffset as imageOffset for the next batch and check the returned baseline. Set includeReadmeImagePaths to map verified links to their saved PNG file names.", false,
            async (input, token) => LocalUdfStore.WithInstallTmdl(await scaffold.Local.GetWithReadmeImagesAsync(input.Id, token,
                input.ImageOffset, input.IncludeReadmeImagePaths)));
        var imageUpload = McpDesktopCatalog.LocalUdfImageUpload;
        Register<LocalUdfImageUpload>("udf_local_image_save", imageUpload.Description, true,
            async (input, token) => await scaffold.Local.SaveImageAsync(input, token, CommitLocalWrite),
            inputSchema: imageUpload.InputSchema);
        var imageDiscard = McpDesktopCatalog.LocalUdfImageDiscard;
        Register<LocalUdfImageDraftDiscard>("udf_local_image_discard", imageDiscard.Description, true,
            async (input, token) => new { discarded = await scaffold.Local.DiscardImageDraftAsync(input, token, CommitLocalWrite) },
            inputSchema: imageDiscard.InputSchema);
        Register<UdfCreateInput>("udf_local_create", "Create one local TMDL UDF version in the user's library. " + McpDesktopCatalog.LocalIconHelp + " Requires --allow-write. Does not modify any model.", true,
            async (input, token) => await scaffold.Local.CreateAsync(input.Definition, token, CommitLocalWrite), describeParameters: DescribeLocalUdfMetadata);
        Register<UdfUpdateInput>("udf_local_update", "Save against the source ID and baseline. Editing or renaming keeps the version and ID. Set fork=true with a different exact version to preserve the source and create a new ID. Conflicting versions are rejected. Use the returned ID and baseline. " + McpDesktopCatalog.LocalIconHelp + " Requires --allow-write. Does not modify installed model functions.", true,
            async (input, token) => await scaffold.Local.UpdateAsync(input.Id, input.Baseline, input.Definition, token, CommitLocalWrite, input.Fork),
            describeParameters: DescribeLocalUdfMetadata);
        Register<UdfDeleteInput>("udf_local_delete", "Delete one exact local UDF version with a matching baseline. Requires --allow-write and confirm=true. Other versions and installed functions remain.", true,
            async (input, token) => { RequireConfirmation(input.Confirm); await scaffold.Local.DeleteAsync(input.Id, input.Baseline, token, CommitLocalWrite); return new { deleted = true }; });
    }

    private sealed record LocalUdfShowInput(string Id, int ImageOffset = 0, bool IncludeReadmeImagePaths = false);

    /// <summary>说明清单的 Markdown 字段, 并公开与桌面保存一致的标签分隔符约束.</summary>
    /// <param name="properties">核心 MCP 保存参数的已生成属性 schema.</param>
    private static void DescribeLocalUdfMetadata(JsonNode properties)
    {
        var metadata = properties["definition"]!["properties"]!["metadata"]!["properties"]!;
        metadata["description"]!["description"] = "Markdown package summary shown on cards and at the top of package details (up to 300 characters).";
        metadata["releaseNotes"]!["description"] = "Markdown release notes for this version (up to 1000 characters).";
        var tags = metadata["tags"]!;
        tags["pattern"] = McpDesktopCatalog.LocalUdfSaveTags.GetProperty("pattern").GetString();
        tags["description"] = "Separate manifest tags with ASCII commas (,).";
    }

    /// <summary>从已登记来源取得完整目录能力; 未支持时明确失败, 不隐式切换来源.</summary>
    private async Task<IUdfCatalogProvider> CatalogAsync(string source, string? baseline, CancellationToken token)
        => await scaffold.Sources.GetProviderAsync(source, baseline, token) as IUdfCatalogProvider
            ?? throw new AppException("UNSUPPORTED", "当前来源不支持完整目录", 3);
}
