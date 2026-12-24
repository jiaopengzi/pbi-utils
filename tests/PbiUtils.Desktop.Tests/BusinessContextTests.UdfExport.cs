// FilePath    : pbi-utils\tests\PbiUtils.Desktop.Tests\BusinessContextTests.UdfExport.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 经真实 GUI 管道和后台组合验证本地 UDF 导出选择、预览授权与跨文档撤销.

using System.Text.Json;
using System.Threading.Channels;
using PbiUtils.Infrastructure.Gui;
using PbiUtils.Infrastructure.Hosting;
using PbiUtils.Infrastructure.Udf;
using Xunit;

namespace PbiUtils.Desktop.Tests;

public sealed partial class BusinessContextTests
{
    /// <summary>在同一 GUI 选择一次空目录, 修改函数元数据提供的作者和说明建议, 以单一摘要和提交事件一次发布两个子包.</summary>
    [Fact]
    public async Task UdfExportCreatesSeparateNamespacePackagesInOneCommit()
    {
        var directory = Directory.CreateDirectory(Path.Combine(root, "多包仓库")).FullName;
        var store = new LocalUdfStore(root);
        var color = new { id = "JPZ.Color", version = "1.0.0", authors = "作者甲", description = "配色函数" };
        var str = new { id = "JPZ.Str", version = "2.0.0", authors = "作者乙", description = "字符函数" };
        await store.CreateAsync(new(1, "JPZ.Color.Sentiment", "1.0.0", "function 'JPZ.Color.Sentiment' = () => 1", "示例", [],
            Metadata: new("配色函数作者", "  根据情绪\n返回颜色  ", "")), default);
        await store.CreateAsync(new(1, "JPZ.Str.Unquote", "1.0.0", "function 'JPZ.Str.Unquote' = () => 2", "示例", []), default);
        var gui = await ConnectExportGuiAsync(() => directory);
        var prompt = (await gui.CallAsync("udf.localExportPreview", new { })).GetProperty("result");
        Assert.True(prompt.GetProperty("needsManifest").GetBoolean());
        Assert.Equal([color.id, str.id], prompt.GetProperty("suggestedPackageIds").EnumerateArray().Select(item => item.GetString()));
        var author = Assert.Single(prompt.GetProperty("suggestedPackageAuthors").EnumerateObject());
        Assert.Equal(color.id, author.Name);
        Assert.Equal("配色函数作者", author.Value.GetString());
        var description = Assert.Single(prompt.GetProperty("suggestedPackageDescriptions").EnumerateObject());
        Assert.Equal(color.id, description.Name);
        Assert.Equal("根据情绪 返回颜色", description.Value.GetString());
        var digest = prompt.GetProperty("digest").GetString();
        var manifests = new[] { color, str };
        var mixed = new { digest, options = new { manifest = color, manifests } };
        Assert.Equal("UDF_EXPORT_OPTIONS", ErrorCode(await gui.CallAsync("udf.localExportPreview", mixed)));
        var injected = new { color.id, color.version, color.authors, color.description, directory = root };
        Assert.Equal("VALIDATION_ERROR", ErrorCode(await gui.CallAsync("udf.localExportPreview",
            new { digest, options = new { manifests = new[] { injected } } })));
        var ready = (await gui.CallAsync("udf.localExportPreview", new { digest, options = new { manifests } })).GetProperty("result");
        Assert.False(ready.GetProperty("needsManifest").GetBoolean());
        Assert.Equal(2, ready.GetProperty("packages").GetArrayLength());
        Assert.Empty(ready.GetProperty("issues").EnumerateArray());
        Assert.Single(gui.Selections);
        Assert.Empty(Directory.EnumerateFileSystemEntries(directory));
        var input = new { digest = ready.GetProperty("digest").GetString(), allowOverwrite = false, allowRemoval = false };
        var written = await gui.CallAsync("udf.localExport", input);
        Assert.True(JsonElement.DeepEquals(ready, written.GetProperty("result")));
        Assert.Equal(written.GetProperty("id").GetString(), Assert.Single(gui.Commits));
        Assert.False(Directory.Exists(Path.Combine(directory, "src")));
        foreach (var item in manifests)
        {
            var src = Path.Combine(directory, item.id, "src");
            var metadata = JsonSerializer.Deserialize<JsonElement>(await File.ReadAllTextAsync(Path.Combine(src, "manifest.daxlib")));
            Assert.Equal(item.id, metadata.GetProperty("id").GetString());
            Assert.Equal(item.authors, metadata.GetProperty("authors").GetString());
            Assert.Equal(item.description, metadata.GetProperty("description").GetString());
            Assert.Contains(item.id + ".", await File.ReadAllTextAsync(Path.Combine(src, "lib/functions.tmdl")));
        }
    }

    /// <summary>已有子包的根目录继续绑定一次, 可跳过新包或只填写新包清单再统一提交. 旧清单和原始授权范围受保护.</summary>
    /// <param name="existingCount">仓库内已有的独立子包数.</param>
    /// <param name="includeDate">是否将新增的日期命名空间纳入本批导出.</param>
    [Theory]
    [InlineData(1, false)]
    [InlineData(2, true)]
    public async Task UdfExportOffersOnlyAdditionalNamespaces(int existingCount, bool includeDate)
    {
        var directory = Directory.CreateDirectory(Path.Combine(root, "已有子包")).FullName;
        var store = new LocalUdfStore(root);
        var originals = new Dictionary<string, string>();
        string[] packageIds = ["JPZ.Str", "JPZ.Color"];
        foreach (var id in packageIds.Take(existingCount))
        {
            var src = Directory.CreateDirectory(Path.Combine(directory, id, "src")).FullName;
            var path = Path.Combine(src, "manifest.daxlib");
            var content = JsonSerializer.Serialize(new { id, version = "1.0.0", authors = "已有作者", description = id });
            await File.WriteAllTextAsync(path, content);
            originals.Add(path, content);
            var name = id + ".Example";
            await store.CreateAsync(new(1, name, "1.0.0", $"function '{name}' = () => 1", "示例", []), default);
        }
        // 跳过新增的场景只提供预发行版, 仍应展示最高版本的作者和摘要.
        await store.CreateAsync(new(1, "JPZ.Date.Today", "1.0.0-alpha", "function 'JPZ.Date.Today' = () => 2", "旧版", [],
            Metadata: new("旧作者", "旧摘要", "")), default);
        await store.CreateAsync(new(1, "JPZ.Date.Today", includeDate ? "1.0.0" : "1.0.0-beta", "function 'JPZ.Date.Today' = () => 3", "日期示例", [],
            Metadata: new("日期函数作者", "返回当天日期", "")), default);
        var date = new { id = "JPZ.Date", version = "2.0.0", authors = "新作者", description = "日期" };
        var gui = await ConnectExportGuiAsync(() => directory);
        var preview = (await gui.CallAsync("udf.localExportPreview", new { })).GetProperty("result");
        Assert.False(preview.GetProperty("needsManifest").GetBoolean());
        Assert.Equal(existingCount, preview.GetProperty("packages").GetArrayLength());
        Assert.Equal(date.id, Assert.Single(preview.GetProperty("suggestedPackageIds").EnumerateArray()).GetString());
        var author = Assert.Single(preview.GetProperty("suggestedPackageAuthors").EnumerateObject());
        Assert.Equal(date.id, author.Name);
        Assert.Equal("日期函数作者", author.Value.GetString());
        var description = Assert.Single(preview.GetProperty("suggestedPackageDescriptions").EnumerateObject());
        Assert.Equal(date.id, description.Name);
        Assert.Equal("返回当天日期", description.Value.GetString());
        var digest = preview.GetProperty("digest").GetString();
        var input = new { digest, allowOverwrite = false, allowRemoval = false };
        if (includeDate)
        {
            var options = new { manifests = new[] { date } };
            preview = (await gui.CallAsync("udf.localExportPreview", new { digest, options })).GetProperty("result");
            Assert.Equal(existingCount + 1, preview.GetProperty("packages").GetArrayLength());
            Assert.Equal(date.id, Assert.Single(preview.GetProperty("suggestedPackageIds").EnumerateArray()).GetString());
            Assert.Equal("UDF_EXPORT_CHANGED", ErrorCode(await gui.CallAsync("udf.localExport", input)));
            input = input with { digest = preview.GetProperty("digest").GetString() };
        }
        Assert.Single(gui.Selections);
        Assert.False(Directory.Exists(Path.Combine(directory, date.id)));
        var written = await gui.CallAsync("udf.localExport", input);
        Assert.True(JsonElement.DeepEquals(preview, written.GetProperty("result")));
        Assert.Equal(written.GetProperty("id").GetString(), Assert.Single(gui.Commits));
        Assert.Equal(includeDate, Directory.Exists(Path.Combine(directory, date.id)));
        if (includeDate)
        {
            var manifest = await File.ReadAllTextAsync(Path.Combine(directory, date.id, "src/manifest.daxlib"));
            var saved = JsonSerializer.Deserialize<JsonElement>(manifest);
            Assert.Equal(date.authors, saved.GetProperty("authors").GetString());
            Assert.Equal(date.description, saved.GetProperty("description").GetString());
        }
        foreach (var (path, content) in originals) Assert.Equal(content, await File.ReadAllTextAsync(path));
        foreach (var package in preview.GetProperty("packages").EnumerateArray())
        {
            var id = package.GetProperty("packageId").GetString()!;
            Assert.Contains(id + ".", await File.ReadAllTextAsync(Path.Combine(directory, id, "src/lib/functions.tmdl")));
        }
    }

    /// <summary>已填写的清单字段保留手工值, 函数提供其余字段. 确认后才补齐并跟踪手工改动.</summary>
    [Fact]
    public async Task UdfExportFillsMissingManifestFieldsAndTracksManualEdits()
    {
        var directory = Path.Combine(root, "补齐清单");
        var src = Directory.CreateDirectory(Path.Combine(directory, "src")).FullName;
        var path = Path.Combine(src, "manifest.daxlib");
        var manifest = new
        {
            id = "Test.Meta",
            version = "1.0.0",
            authors = "包作者",
            description = "手工包说明",
            tags = "Manual",
            projectUrl = "https://example.org/project"
        };
        var original = JsonSerializer.Serialize(manifest);
        await File.WriteAllTextAsync(path, original);
        const string repository = "https://example.org/source";
        const string png = "data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=";
        await new LocalUdfStore(root).CreateAsync(new(1, "Test.Meta.Value", "1.0.0", "function 'Test.Meta.Value' = () => 1", "正文", [],
            Metadata: new("函数作者", "函数摘要", "Function", "版本说明", "https://example.org/function", repository, png)), default);
        var gui = await ConnectExportGuiAsync(() => directory);
        var preview = (await gui.CallAsync("udf.localExportPreview", new { })).GetProperty("result");
        var changes = Assert.Single(preview.GetProperty("packages").EnumerateArray()).GetProperty("manifestChanges");
        Assert.Contains("repositoryUrl", changes.EnumerateArray().Select(item => item.GetString()));
        Assert.Contains("src/manifest.daxlib", preview.GetProperty("overwriteFiles").EnumerateArray().Select(file => file.GetString()));
        Assert.Equal(original, await File.ReadAllTextAsync(path));
        var input = new { digest = preview.GetProperty("digest"), allowOverwrite = false, allowRemoval = false };
        Assert.Equal("UDF_EXPORT_OVERWRITE_REQUIRED", ErrorCode(await gui.CallAsync("udf.localExport", input)));
        Assert.Equal(original, await File.ReadAllTextAsync(path));
        Assert.Empty(gui.Commits);

        preview = (await gui.CallAsync("udf.localExportPreview", new { })).GetProperty("result");
        var written = await gui.CallAsync("udf.localExport", input with { digest = preview.GetProperty("digest"), allowOverwrite = true });
        Assert.True(JsonElement.DeepEquals(preview, written.GetProperty("result")));
        var saved = JsonSerializer.Deserialize<JsonElement>(await File.ReadAllTextAsync(path));
        Assert.Equal(manifest.authors, saved.GetProperty("authors").GetString());
        Assert.Equal(manifest.description, saved.GetProperty("description").GetString());
        Assert.Equal(manifest.tags, saved.GetProperty("tags").GetString());
        Assert.Equal(manifest.projectUrl, saved.GetProperty("projectUrl").GetString());
        Assert.Equal(repository, saved.GetProperty("repositoryUrl").GetString());
        Assert.Contains("版本说明", saved.GetProperty("releaseNotes").GetString());
        Assert.True(File.Exists(Path.Combine(directory, "manifest.lock.json")));

        var edited = saved.EnumerateObject().ToDictionary(field => field.Name, field => field.Value.GetString());
        edited["description"] = "另行修改的包说明";
        await File.WriteAllTextAsync(path, JsonSerializer.Serialize(edited));
        var updated = (await gui.CallAsync("udf.localExportPreview", new { })).GetProperty("result");
        var changed = Assert.Single(updated.GetProperty("packages").EnumerateArray()).GetProperty("manifestChanges");
        Assert.Equal("description", Assert.Single(changed.EnumerateArray()).GetString());
        Assert.Contains("manifest.lock.json", updated.GetProperty("overwriteFiles").EnumerateArray().Select(file => file.GetString()));

        // 还原说明, 仅替换同一路径的 PNG 内容, 此时应单独标记 icon, 并保留手工替换的图片.
        await File.WriteAllTextAsync(path, saved.GetRawText());
        var icon = Path.Combine(src, "icon.png");
        var replacement = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+ip1sAAAAASUVORK5CYII=");
        await File.WriteAllBytesAsync(icon, replacement);
        var image = (await gui.CallAsync("udf.localExportPreview", new { })).GetProperty("result");
        var imageChanges = Assert.Single(image.GetProperty("packages").EnumerateArray()).GetProperty("manifestChanges");
        Assert.Equal("icon", Assert.Single(imageChanges.EnumerateArray()).GetString());
        Assert.Contains("src/icon.png", image.GetProperty("unchangedFiles").EnumerateArray().Select(file => file.GetString()));
        var accepted = await gui.CallAsync("udf.localExport", input with { digest = image.GetProperty("digest"), allowOverwrite = true });
        Assert.True(JsonElement.DeepEquals(image, accepted.GetProperty("result")));
        Assert.Equal(replacement, await File.ReadAllBytesAsync(icon));
    }

    /// <summary>空目录通过原生选择器绑定一次. 填写和修改清单只更新预览, 仅最新摘要可提交对应信息.</summary>
    [Fact]
    public async Task UdfExportPreviewsNewManifestInTheOriginallySelectedDirectory()
    {
        var directory = Directory.CreateDirectory(Path.Combine(root, "新包")).FullName;
        await new LocalUdfStore(root).CreateAsync(new(1, "Test.Lib.X", "1.0.0", "function 'Test.Lib.X' = () => 1", "Test.Lib.X", []), default);
        var gui = await ConnectExportGuiAsync(() => directory);
        var prompt = (await gui.CallAsync("udf.localExportPreview", new { })).GetProperty("result");
        Assert.True(prompt.GetProperty("needsManifest").GetBoolean());
        Assert.Equal("Test.Lib", Assert.Single(prompt.GetProperty("suggestedPackageIds").EnumerateArray()).GetString());
        Assert.Empty(prompt.GetProperty("files").EnumerateArray());
        var digest = prompt.GetProperty("digest").GetString();
        var manifest = new { id = "Test.Lib", version = "2.0.0", authors = "示例作者", description = "示例函数集" };
        var preview = new { digest, options = new { manifest } };
        Assert.Equal("VALIDATION_ERROR", ErrorCode(await gui.CallAsync("udf.localExportPreview", new { digest, preview.options, directory })));
        Assert.Equal("UDF_EXPORT_MANIFEST", ErrorCode(await gui.CallAsync("udf.localExportPreview",
            new { digest, options = new { manifest = manifest with { authors = " " } } })));
        var draft = (await gui.CallAsync("udf.localExportPreview", preview)).GetProperty("result");
        Assert.False(draft.GetProperty("needsManifest").GetBoolean());
        Assert.Contains("src/manifest.daxlib", draft.GetProperty("files").EnumerateArray().Select(file => file.GetString()));
        var revised = manifest with { description = "最终说明" };
        var input = new { digest = draft.GetProperty("digest").GetString(), allowOverwrite = false, allowRemoval = false };
        var ready = (await gui.CallAsync("udf.localExportPreview", new { input.digest, options = new { manifest = revised } })).GetProperty("result");
        Assert.Equal("UDF_EXPORT_CHANGED", ErrorCode(await gui.CallAsync("udf.localExport", input)));
        Assert.Empty(Directory.EnumerateFileSystemEntries(directory));
        Assert.Empty(gui.Commits);
        Assert.Single(gui.Selections);

        var confirmed = input with { digest = ready.GetProperty("digest").GetString() };
        var written = await gui.CallAsync("udf.localExport", confirmed);
        Assert.True(JsonElement.DeepEquals(ready, written.GetProperty("result")));
        var saved = JsonSerializer.Deserialize<JsonElement>(await File.ReadAllTextAsync(Path.Combine(directory, "src/manifest.daxlib")));
        Assert.Equal(revised.id, saved.GetProperty("id").GetString());
        Assert.Equal(revised.version, saved.GetProperty("version").GetString());
        Assert.Equal(revised.authors, saved.GetProperty("authors").GetString());
        Assert.Equal(revised.description, saved.GetProperty("description").GetString());
        Assert.Contains("Test.Lib.X", await File.ReadAllTextAsync(Path.Combine(directory, "src/lib/functions.tmdl")));
        Assert.Equal(written.GetProperty("id").GetString(), Assert.Single(gui.Commits));
        Assert.Equal("UDF_EXPORT_CHANGED", ErrorCode(await gui.CallAsync("udf.localExport", confirmed)));
    }

    /// <summary>用真实本地库和模板文件运行完整预览、拒绝覆盖和提交. 仅系统目录选择由测试回应.</summary>
    [Fact]
    public async Task UdfExportRequiresAnExplicitOverwriteAndConsumesTheBoundPreview()
    {
        var directory = await CreateUdfExportTargetAsync();
        var readme = Path.Combine(directory, "src", "README.md");
        var tmdl = Path.Combine(directory, "src", "lib", "functions.tmdl");
        var gui = await ConnectExportGuiAsync(() => directory);
        Assert.Equal("VALIDATION_ERROR", ErrorCode(await gui.CallAsync("udf.localExportPreview", new { directory })));
        Assert.Empty(gui.Selections);
        var preview = (await gui.CallAsync("udf.localExportPreview", new { })).GetProperty("result");
        Assert.Equal("zh-cn", Assert.Single(gui.Selections).Parameters.GetProperty("locale").GetString());
        Assert.Equal(directory, preview.GetProperty("directory").GetString());
        var package = Assert.Single(preview.GetProperty("packages").EnumerateArray());
        Assert.Equal("Test.Lib", package.GetProperty("packageId").GetString());
        Assert.Equal("Test.Lib", Assert.Single(package.GetProperty("installationOrder").EnumerateArray()).GetProperty("packageId").GetString());
        Assert.False(package.GetProperty("candidates")[0].GetProperty("autoIncluded").GetBoolean());
        Assert.Equal("Test.Lib.X", Assert.Single(package.GetProperty("functions").EnumerateArray()).GetProperty("name").GetString());
        Assert.Empty(package.GetProperty("prerequisites").EnumerateArray());
        Assert.Equal("src/README.md", Assert.Single(preview.GetProperty("overwriteFiles").EnumerateArray()).GetString());
        var digest = preview.GetProperty("digest").GetString();
        Assert.Equal("VALIDATION_ERROR", ErrorCode(await gui.CallAsync("udf.localExport", new { digest })));
        Assert.Equal("VALIDATION_ERROR", ErrorCode(await gui.CallAsync("udf.localExport", new { digest, directory, allowOverwrite = true, allowRemoval = false })));
        Assert.Equal("UDF_EXPORT_OVERWRITE_REQUIRED", ErrorCode(await gui.CallAsync("udf.localExport", new { digest, allowOverwrite = false, allowRemoval = false })));
        Assert.Equal("original", await File.ReadAllTextAsync(readme));
        Assert.False(File.Exists(tmdl));
        Assert.Empty(gui.Commits);

        await gui.CallAsync("ui.saveSettings", new { locale = "en-us" });
        var approved = (await gui.CallAsync("udf.localExportPreview", new { })).GetProperty("result");
        Assert.Equal("en-us", gui.Selections.Last().Parameters.GetProperty("locale").GetString());
        var first = approved.GetProperty("digest").GetString();
        var options = new { indexPosition = "prepend", choices = new[] { new { packageId = "Test.Lib", name = "Test.Lib.X", version = "1.0.0" } } };
        Assert.Equal("UDF_EXPORT_CHANGED", ErrorCode(await gui.CallAsync("udf.localExportPreview", new { digest = new string('0', 64), options })));
        approved = (await gui.CallAsync("udf.localExportPreview", new { digest = first, options })).GetProperty("result");
        Assert.Equal(2, gui.Selections.Count);
        Assert.Equal("prepend", approved.GetProperty("packages")[0].GetProperty("indexMode").GetString());
        Assert.Equal("UDF_EXPORT_CHANGED", ErrorCode(await gui.CallAsync("udf.localExport", new { digest = first, allowOverwrite = true, allowRemoval = false })));
        var input = new { digest = approved.GetProperty("digest").GetString(), allowOverwrite = true, allowRemoval = false };
        var written = await gui.CallAsync("udf.localExport", input);
        Assert.True(written.TryGetProperty("result", out var result), written.GetRawText());
        Assert.True(JsonElement.DeepEquals(approved, result));
        Assert.Contains("Test.Lib.X", await File.ReadAllTextAsync(tmdl));
        Assert.EndsWith("original", await File.ReadAllTextAsync(readme));
        Assert.Contains("Test.Lib.X", await File.ReadAllTextAsync(Path.Combine(directory, "functions.lock.json")));
        Assert.Equal("Test.Lib.X\n", await File.ReadAllTextAsync(Path.Combine(directory, "docs/functions/Test.Lib.X.md")));
        Assert.Equal("UDF_EXPORT_CHANGED", ErrorCode(await gui.CallAsync("udf.localExport", input)));
        Assert.Equal(written.GetProperty("id").GetString(), Assert.Single(gui.Commits));
    }

    /// <summary>GUI 成功导出后重新选择同一目录, 保留旧版和明确排除的函数, 只为新函数自动选择最新稳定版.</summary>
    [Fact]
    public async Task UdfExportSelectsStableAdditionsAndRemembersSavedExclusions()
    {
        var directory = await CreateUdfExportTargetAsync();
        var store = new LocalUdfStore(root);
        await AddAsync("Test.Lib.Skipped", "1.0.0");
        var gui = await ConnectExportGuiAsync(() => directory);
        var initial = (await gui.CallAsync("udf.localExportPreview", new { })).GetProperty("result");
        var options = new { choices = new[] { new { packageId = "Test.Lib", name = "Test.Lib.Skipped", version = "" } } };
        var plan = (await gui.CallAsync("udf.localExportPreview", new { digest = initial.GetProperty("digest"), options })).GetProperty("result");
        var confirmed = new { digest = plan.GetProperty("digest"), allowOverwrite = true, allowRemoval = false };
        var written = await gui.CallAsync("udf.localExport", confirmed);
        Assert.Equal(written.GetProperty("id").GetString(), Assert.Single(gui.Commits));

        await AddAsync("Test.Lib.X", "2.0.0");
        await AddAsync("Test.Lib.Skipped", "2.0.0");
        await AddAsync("Test.Lib.Added", "1.0.0");
        await AddAsync("Test.Lib.Added", "1.1.0");
        await AddAsync("Test.Lib.Added", "2.0.0-beta");
        await AddAsync("Test.Lib.PreviewOnly", "1.0.0-beta");
        var preview = (await gui.CallAsync("udf.localExportPreview", new { })).GetProperty("result");
        var candidates = preview.GetProperty("packages")[0].GetProperty("candidates").EnumerateArray()
            .ToDictionary(item => item.GetProperty("name").GetString()!, item => item.GetProperty("version").GetString());
        Assert.Equal("1.0.0", candidates["Test.Lib.X"]);
        Assert.Equal("1.1.0", candidates["Test.Lib.Added"]);
        Assert.Equal("", candidates["Test.Lib.Skipped"]);
        Assert.Equal("", candidates["Test.Lib.PreviewOnly"]);
        Assert.False(File.Exists(Path.Combine(directory, "docs/functions/Test.Lib.Added.md")));

        // 每个新版本都写入本测试的隔离函数库, 不修改已锁定条目.
        Task AddAsync(string name, string version) =>
            store.CreateAsync(new(1, name, version, $"function '{name}' = () => 2", "示例", []), default);
    }

    /// <summary>预览只属于选择目录的 GUI 文档. 新选择取消、导航或其他客户端都不能复用原目录.</summary>
    [Fact]
    public async Task UdfExportRejectsAnotherClientCancelledSelectionAndPreviousDocument()
    {
        var directory = await CreateUdfExportTargetAsync();
        string? selection = directory;
        var gui = await ConnectExportGuiAsync(() => selection);
        var other = await ConnectExportGuiAsync(() => directory);
        var preview = (await gui.CallAsync("udf.localExportPreview", new { })).GetProperty("result");
        var input = new { digest = preview.GetProperty("digest").GetString(), allowOverwrite = true, allowRemoval = false };
        Assert.Equal("UDF_EXPORT_CHANGED", ErrorCode(await other.CallAsync("udf.localExport", input)));
        Assert.Empty(other.Selections);
        selection = null;
        Assert.Equal("CANCELLED", ErrorCode(await gui.CallAsync("udf.localExportPreview", new { })));
        Assert.Equal("UDF_EXPORT_CHANGED", ErrorCode(await gui.CallAsync("udf.localExport", input)));

        selection = directory;
        var current = (await gui.CallAsync("udf.localExportPreview", new { })).GetProperty("result");
        var fresh = new { digest = current.GetProperty("digest").GetString(), allowOverwrite = true, allowRemoval = false };
        await gui.Client.Peer.InvokeAsync("gui.invalidate", Json(new { documentEpoch = 1 }));
        Assert.Equal("UDF_EXPORT_CHANGED", ErrorCode(await gui.CallAsync("udf.localExport", fresh, 1)));
        Assert.Equal("original", await File.ReadAllTextAsync(Path.Combine(directory, "src", "README.md")));
        Assert.Empty(gui.Commits);
    }

    /// <summary>在隔离用户根创建单函数和已存在说明文件的 DAX Lib 包, 返回选取目录.</summary>
    private async Task<string> CreateUdfExportTargetAsync()
    {
        var directory = Path.Combine(root, "repository");
        Directory.CreateDirectory(Path.Combine(directory, "src", "lib"));
        await File.WriteAllTextAsync(Path.Combine(directory, "src", "manifest.daxlib"),
            """{"id":"Test.Lib","version":"1.0.0","authors":"test","description":"test"}""");
        await File.WriteAllTextAsync(Path.Combine(directory, "src", "README.md"), "original");
        await new LocalUdfStore(root).CreateAsync(new(1, "Test.Lib.X", "1.0.0", "function 'Test.Lib.X' = () => 1", "Test.Lib.X", []), default);
        return directory;
    }

    /// <summary>建立独立 GUI 上下文, 仅向预览的受限目录回调提供本测试的路径或取消.</summary>
    private async Task<ExportGui> ConnectExportGuiAsync(Func<string?> choose)
    {
        var messages = Channel.CreateUnbounded<GuiHostMessage>();
        var selections = new List<GuiHostCallback>();
        var gui = await BusinessHostClient.ConnectAsync(settings, new("gui", true, "test"), (method, value, _) =>
        {
            Assert.Equal("gui.callback", method);
            var callback = value.Deserialize<GuiHostCallback>(GuiHostJson.Options)!;
            Assert.Equal("selectUdfDirectory", callback.Kind);
            selections.Add(callback);
            return Task.FromResult(Json(new GuiPathSelection(choose())));
        }, (method, value, token) => method == "bridge.message"
            ? messages.Writer.WriteAsync(value.Deserialize<GuiHostMessage>(GuiHostJson.Options)!, token).AsTask()
            : Task.CompletedTask, default);
        clients.Add(gui);
        return new(gui, messages.Reader, selections);
    }

    /// <summary>从业务错误信封中读取稳定错误码. 成功信封不应进入此分支.</summary>
    private static string? ErrorCode(JsonElement response) => response.GetProperty("error").GetProperty("code").GetString();

    /// <summary>只在单个 GUI 内顺序发起请求, 核验真实回复的文档、提交阶段和请求归属.</summary>
    private sealed record ExportGui(BusinessHostClient Client, ChannelReader<GuiHostMessage> Messages, List<GuiHostCallback> Selections)
    {
        public List<string> Commits { get; } = [];

        /// <summary>等待指定请求的终态, 提交事件单独记录. 错发、超时或协议形状无效时失败.</summary>
        public async Task<JsonElement> CallAsync(string method, object input, long epoch = 0)
        {
            var id = Guid.NewGuid().ToString("N");
            var request = new GuiHostRequest(epoch, Json(new { protocolVersion = 1, id, method, @params = input }));
            await Client.Peer.InvokeAsync("gui.invoke", Json(request));
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            while (true)
            {
                var response = await Messages.ReadAsync(timeout.Token);
                Assert.Equal(epoch, response.DocumentEpoch);
                if (response.Message.TryGetProperty("requestPhase", out var phase))
                {
                    Assert.Equal(id, phase.GetProperty("requestId").GetString());
                    if (phase.GetProperty("phase").GetString() == "committing") Commits.Add(id);
                    continue;
                }
                Assert.Equal(id, response.Message.GetProperty("id").GetString());
                return response.Message;
            }
        }
    }
}
