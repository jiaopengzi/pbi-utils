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
    /// <summary>注册目录读取、显式更新、本地函数管理和 DAX Lib 导出, 写工具均由公共启动权限约束.</summary>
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
        Register<UdfExportPreviewInput>("udf_local_export_preview", "Preview DAX Lib packages without writing. Review suggestedPackageIds even when needsManifest is false. Look up editable suggestedPackageAuthors[id] and suggestedPackageDescriptions[id] by exact id. Suggestions use the latest stable version or highest prerelease and omit missing values. Use options.manifests only for new subpackages, or omit to export existing packages alone. When needsManifest is true, provide options.manifests or options.manifest for one root package. New functions default to the latest stable version if available. Existing names retain locked versions and saved exclusions. Exact dependencies override defaults recursively. External packages are verified from local catalogs and stay separate. Each package lists changed fields in manifestChanges, including icon for PNG content changes. Review candidates (autoIncluded), prerequisites, installationOrder, indexMarkdown, files, unchangedFiles, overwriteFiles and removedFiles. Resolve issues and preview again before exporting.", false,
            async (input, token) => await new LocalUdfExportService(scaffold.Local, scaffold.Resolver).PreviewAsync(input.Directory, input.Options, token),
            describeParameters: DescribeUdfExport);
        Register<UdfExportInput>("udf_local_export", "Write reviewed DAX Lib packages in one batch with src/manifest.daxlib, optional src/icon.png, src/lib/functions.tmdl, functions.lock.json, manifest.lock.json, docs/functions pages and src/README.md. Create CHANGELOG.md only if missing. Preserve existing changelogs. Selected local functions supply tags, releaseNotes, projectUrl, repositoryUrl and icon. Preserve manual values and fill gaps. Use the repository URL for a missing project URL when available. Leave unknown URLs unset. Requires --allow-write, the same directory and options, and the digest from udf_local_export_preview with needsManifest=false and no issues. Confirm overwrites and removals separately. If everything is unchanged, only allowOverwrite=true rewrites all managed files. Preserves the local library, models and Git history.", true,
            async (input, token) => await new LocalUdfExportService(scaffold.Local, scaffold.Resolver).ExportAsync(input.Directory,
                input.Digest, input.AllowOverwrite, input.AllowRemoval, input.Options, CommitLocalWrite, token),
            describeParameters: DescribeUdfExport);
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

    /// <summary>说明预览与写入共用的目录、新包清单、版本覆盖和 README 索引选项, 仅写入工具公开独立的确认参数.</summary>
    /// <param name="properties">从当前工具输入类型生成的参数 schema.</param>
    private static void DescribeUdfExport(JsonNode properties)
    {
        properties["directory"]!["description"] = "Absolute path to an existing local directory for a single package or a common parent of package subdirectories. An empty directory is valid for either layout.";
        properties["directory"]!["maxLength"] = 2048;
        var settings = properties["options"]!;
        // 只在单包和多包都有实际值时互斥, 保留可选对象与数组显式传 null 的原有语义.
        settings["not"] = new JsonObject
        {
            ["type"] = "object",
            ["required"] = new JsonArray("manifest", "manifests"),
            ["properties"] = new JsonObject
            {
                ["manifest"] = new JsonObject { ["type"] = "object" },
                ["manifests"] = new JsonObject { ["type"] = "array" }
            }
        };
        var options = settings["properties"]!;
        var manifest = options["manifest"]!;
        manifest["description"] = "Initialize one package directly in the selected directory. Omit for existing packages or when using manifests.";
        var metadata = manifest["properties"]!;
        metadata["id"]!["description"] = "Package id matching a local function prefix, such as JPZ.Str for JPZ.Str.Unquote.";
        metadata["id"]!["minLength"] = 1;
        metadata["id"]!["maxLength"] = 128;
        metadata["version"]!["description"] = "Exact package version, such as 1.0.0 or 1.0.0-beta. Independent of function versions.";
        metadata["version"]!["minLength"] = 1;
        metadata["version"]!["maxLength"] = 64;
        metadata["authors"]!["description"] = "Required for every new package. You can edit the names in suggestedPackageAuthors[id] from local function metadata before saving.";
        metadata["authors"]!["minLength"] = 1;
        metadata["authors"]!["maxLength"] = 128;
        metadata["description"]!["description"] = "Required for every new package. For namespaces with a single distinct function name, suggestedPackageDescriptions[id] uses its metadata.description summary when present. Your text is saved in the manifest.";
        metadata["description"]!["minLength"] = 1;
        metadata["description"]!["maxLength"] = 300;
        var manifests = options["manifests"]!;
        manifests["description"] = "Supply only new ids from suggestedPackageIds, one per namespace before the last dot in a local function name. Each entry creates a subdirectory. Existing subpackages are included automatically. Omit to skip additions or when using manifest. Unavailable if the selected directory has a root manifest.";
        manifests["minItems"] = 1;
        manifests["maxItems"] = 1024;
        // 数组项沿用单包的所有字段约束, 每项必须是完整对象且无单包选项的空默认值.
        var item = manifest.DeepClone().AsObject();
        item["type"] = "object";
        item.Remove("default");
        item["description"] = "Package metadata for one namespace. Use the exact suggested id as the subdirectory name.";
        manifests["items"] = item;
        options["upgradeStable"]!["description"] = "Defaults to false. Select the latest stable version for every candidate with a stable release, including previously excluded functions. Keep a locked prerelease if no stable version exists. Exact dependencies override this bulk selection.";
        options["indexPosition"]!["description"] = "Where to insert the function index in an existing README without markers. Defaults to append. An existing marked index stays in place.";
        options["indexPosition"]!["enum"] = new JsonArray("append", "prepend", null);
        var choices = options["choices"]!;
        choices["maxItems"] = 1024;
        choices["description"] = "Specify each function at most once. A successful export remembers explicit exclusions and exact versions, including prereleases. Declared dependencies override saved selections. Conflicting choices in the current request block export.";
        var choice = choices["items"]!;
        choice["type"] = "object";
        var fields = choice["properties"]!;
        fields["packageId"]!["minLength"] = 1;
        fields["packageId"]!["maxLength"] = 128;
        fields["packageId"]!["description"] = "Package id from the preview.";
        fields["name"]!["minLength"] = 1;
        fields["name"]!["maxLength"] = 128;
        fields["name"]!["description"] = "Fully qualified local function name from the package candidates.";
        fields["version"]!["maxLength"] = 100;
        fields["version"]!["description"] = "Exact candidate version, including prereleases. Use the empty string to exclude this function from the package.";
        if (properties["digest"] is not { } digest) return;
        digest["pattern"] = "^[0-9a-f]{64}$";
        digest["description"] = "Exact digest returned by udf_local_export_preview for this directory and these options.";
        properties["allowOverwrite"]!["description"] = "Defaults to false. Approves overwriteFiles and same-version content changes. If everything is unchanged, unchangedFiles equals files and overwriteFiles is empty. Set true to rewrite every managed file in that case.";
        properties["allowRemoval"]!["description"] = "Defaults to false. Set true only to approve removing previously exported functions and the files listed in removedFiles from the package.";
    }

    /// <summary>说明清单的 Markdown 字段, 并公开与桌面保存一致的标签分隔符约束.</summary>
    /// <param name="properties">核心 MCP 保存参数的已生成属性 schema.</param>
    private static void DescribeLocalUdfMetadata(JsonNode properties)
    {
        var metadata = properties["definition"]!["properties"]!["metadata"]!["properties"]!;
        metadata["description"]!["description"] = "Markdown function summary shown on cards and in function details (up to 300 characters). Export can suggest it as a description for a single-function namespace.";
        metadata["releaseNotes"]!["description"] = "Markdown release notes for this function version (up to 1000 characters).";
        var tags = metadata["tags"]!;
        tags["pattern"] = McpDesktopCatalog.LocalUdfSaveTags.GetProperty("pattern").GetString();
        tags["description"] = "Separate function tags with ASCII commas (,).";
    }

    /// <summary>从已登记来源取得完整目录能力; 未支持时明确失败, 不隐式切换来源.</summary>
    private async Task<IUdfCatalogProvider> CatalogAsync(string source, string? baseline, CancellationToken token)
        => await scaffold.Sources.GetProviderAsync(source, baseline, token) as IUdfCatalogProvider
            ?? throw new AppException("UNSUPPORTED", "当前来源不支持完整目录", 3);
}
