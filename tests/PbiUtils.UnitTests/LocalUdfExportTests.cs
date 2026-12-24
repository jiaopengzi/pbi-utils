// FilePath    : pbi-utils\tests\PbiUtils.UnitTests\LocalUdfExportTests.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 校验单包和多包 DAX Lib 导出、版本选择、冲突和失败恢复.

using PbiUtils.Application.Udf;
using PbiUtils.Core;
using PbiUtils.Infrastructure.Udf;
using PbiUtils.Infrastructure.Udf.Packages;
using PbiUtils.Infrastructure.Udf.Sources;
using Xunit;

namespace PbiUtils.UnitTests;

/// <summary>只在隔离根目录验证本地 UDF 快速模板、真实 TOM 往返和文件事务.</summary>
public sealed partial class LocalUdfExportTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("pbi-udf-export-").FullName;
    private string Repository => Path.Combine(root, "有空格的 仓库");
    private LocalUdfStore Store => new(Path.Combine(root, "user"));
    private readonly UdfSourceProvider sources;
    private LocalUdfExportService Service => new(Store, new(sources.DefaultProvider, Store, sources));

    /// <summary>只使用隔离目录, 预览和提交均不得发起网络请求.</summary>
    public LocalUdfExportTests() => sources = new(Path.Combine(root, "user"), _ => throw new InvalidOperationException());

    /// <summary>稳定版优先, 预发行按数值比较, 完整包内依赖先于调用方, 精确占位符替换后包可回读.</summary>
    [Fact]
    public async Task SinglePackagePreservesCodeAndOtherAnnotations()
    {
        var src = Template(Repository);
        await Save("Test.Lib.Z", "3.0.0-rc.1");
        await Save("Test.Lib.Z", "1.9.0");
        var dependency = await Save("Test.Lib.Z", "1.10.0");
        await Save("Test.Lib.Alpha", "1.0.0-rc.2");
        await Save("Test.Lib.Alpha", "1.0.0-rc.10", "Test.Lib.Z ()",
            [new("local", dependency.Id, dependency.Definition.Version, dependency.Definition.Name, dependency.Baseline)]);
        await Save("Test.Library.NotIncluded", "1.0.0");
        var original = "/// 示例\nfunction 'Test.Lib.Label' = () => \"保留注释\"\n\tannotation Note = text\n\tannotation DAXLIB_PackageId = Old";
        await Store.CreateAsync(new(1, "Test.Lib.Label", "1.0.0", original, "自定义说明", []), default);
        var options = new LocalUdfExportOptions(Choices: [new("Test.Lib", "Test.Lib.Alpha", "1.0.0-rc.10")]);
        var plan = await Service.PreviewAsync(Repository, options, default);
        var package = Assert.Single(plan.Packages);
        Assert.Equal(["1.10.0", "1.0.0-rc.10", "1.0.0"], package.Functions.Select(f => f.Version));
        Assert.Empty(package.Prerequisites);
        Assert.Empty(plan.OverwriteFiles);
        var commits = 0;
        await Service.ExportAsync(Repository, plan.Digest, false, false, options, () => commits++, default);
        Assert.Equal(1, commits);
        var tmdl = File.ReadAllText(Path.Combine(src, "lib/functions.tmdl"));
        Assert.DoesNotContain("createOrReplace", tmdl, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("annotation DAXLIB_PackageId = __PLACEHOLDER_PACKAGE_ID__", tmdl);
        Assert.Contains("annotation DAXLIB_PackageVersion = __PLACEHOLDER_PACKAGE_VERSION__", tmdl);
        var content = tmdl.Replace("__PLACEHOLDER_PACKAGE_ID__", "Test.Lib").Replace("__PLACEHOLDER_PACKAGE_VERSION__", "2.0.0");
        var parsed = DaxLibPackageReader.ReadFiles(new Dictionary<string, byte[]>
        {
            ["manifest.daxlib"] = File.ReadAllBytes(Path.Combine(src, "manifest.daxlib")),
            ["README.md"] = File.ReadAllBytes(Path.Combine(src, "README.md")),
            ["lib/functions.tmdl"] = System.Text.Encoding.UTF8.GetBytes(content)
        }, "Test.Lib", "2.0.0");
        var label = Assert.Single(parsed.Functions, f => f.Name == "Test.Lib.Label");
        Assert.Equal("text", label.Annotations["Note"]);
        Assert.Equal("示例", label.Description);
        Assert.Contains("../docs/functions/Test.Lib.Label.md", parsed.Readme);
        Assert.DoesNotContain("自定义说明", parsed.Readme);
        Assert.Equal("自定义说明\n", File.ReadAllText(Path.Combine(Repository, "docs/functions/Test.Lib.Label.md")));
        Assert.Equal(original, (await Store.ListAsync(default)).Single(e => e.Definition.Name == label.Name).Definition.Tmdl);
        Assert.Empty(Directory.GetFileSystemEntries(Repository, ".pbi-utils*"));
    }

    /// <summary>用户取消、函数更新、清单修改或换目录均不能借用原摘要提交.</summary>
    [Fact]
    public async Task StalePlansAndCancellationCannotPublish()
    {
        var src = Template(Repository);
        var other = Path.Combine(root, "second");
        Template(other);
        var entry = await Save("Test.Lib.One", "1.0.0");
        var plan = await Service.PreviewAsync(Repository, null, default);
        var commits = 0;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Service.ExportAsync(Repository, plan.Digest, true, false, null, () => commits++, new(true)));
        await Stale(other, plan);
        await Store.UpdateAsync(entry.Id, entry.Baseline, entry.Definition with { Description = "已编辑" }, default);
        await Stale(Repository, plan);
        var updated = await Service.PreviewAsync(Repository, null, default);
        File.AppendAllText(Path.Combine(src, "manifest.daxlib"), " ");
        await Stale(Repository, updated);
        Assert.Equal(0, commits);
        Assert.False(File.Exists(Path.Combine(src, "README.md")));
        Assert.False(File.Exists(Path.Combine(src, "lib/functions.tmdl")));

        async Task Stale(string directory, LocalUdfExportResult preview)
        {
            var error = await Assert.ThrowsAsync<AppException>(() =>
                Service.ExportAsync(directory, preview.Digest, true, false, null, () => commits++, default));
            Assert.Equal("UDF_EXPORT_CHANGED", error.Code);
        }
    }

    /// <summary>提交边界后清单保持只读, 取消只在提交前生效, 完成后释放全部文件句柄.</summary>
    [Fact]
    public async Task ManifestStaysBoundDuringCommitAndLateCancellationDrains()
    {
        var manifest = Path.Combine(Template(Repository), "manifest.daxlib");
        await Save("Test.Lib.One", "1.0.0");
        var plan = await Service.PreviewAsync(Repository, null, default);
        using var stop = new CancellationTokenSource();
        await Service.ExportAsync(Repository, plan.Digest, false, false, null, () =>
        {
            Assert.Throws<IOException>(() => File.AppendAllText(manifest, "changed"));
            stop.Cancel();
        }, stop.Token);
        Assert.All(plan.Files, path => Assert.True(File.Exists(Path.Combine(Repository, path))));
        File.AppendAllText(manifest, " ");
    }

    /// <summary>提交时末个文件被其他编辑器改动, 既有目标完整恢复, 本次新文件撤回, 外部编辑保留.</summary>
    [Fact]
    public async Task LateConflictRollsBackAllPackages()
    {
        var first = Template(Path.Combine(Repository, "Test.Lib"));
        var second = Template(Path.Combine(Repository, "Test.Other"), "Test.Other");
        await Save("Test.Lib.One", "1.0.0");
        await Save("Test.Other.Two", "1.0.0");
        var original = Path.Combine(first, "lib/functions.tmdl");
        var concurrent = Path.Combine(second, "README.md");
        File.WriteAllText(original, "旧版");
        var plan = await Service.PreviewAsync(Repository, null, default);
        var error = await Assert.ThrowsAsync<AppException>(() =>
            Service.ExportAsync(Repository, plan.Digest, true, false, null, () => File.WriteAllText(concurrent, "用户更新"), default));
        Assert.Equal("UDF_EXPORT_FAILED", error.Code);
        Assert.Equal("旧版", File.ReadAllText(original));
        Assert.Equal("用户更新", File.ReadAllText(concurrent));
        Assert.False(File.Exists(Path.Combine(first, "README.md")));
        Assert.False(File.Exists(Path.Combine(second, "lib/functions.tmdl")));
        Assert.Empty(Directory.GetFileSystemEntries(Repository, ".pbi-utils*"));
    }

    /// <summary>清单拒绝非标准字段、路径重定向及重复属性, 不替用户重建或覆盖.</summary>
    [Theory]
    [InlineData("\"dependencies\":[]")]
    [InlineData("\"readme\":\"/../README.md\"")]
    [InlineData("\"Version\":\"2.0.0\"")]
    public async Task InvalidManifestIsPreserved(string additional)
    {
        var src = Template(Repository);
        var path = Path.Combine(src, "manifest.daxlib");
        var text = File.ReadAllText(path).Replace("}", "," + additional + "}");
        File.WriteAllText(path, text);
        await Save("Test.Lib.One", "1.0.0");
        await Assert.ThrowsAsync<AppException>(() => Service.PreviewAsync(Repository, null, default));
        Assert.Equal(text, File.ReadAllText(path));
        Assert.Empty(Directory.GetFiles(Path.Combine(src, "lib")));
    }

    /// <summary>包说明检查真实图片目的地, 保留公开地址和围栏内的示例文本.</summary>
    [Theory]
    [InlineData("<img src=images/local.png>", true)]
    [InlineData("![图](./a(b).png)", true)]
    [InlineData("![图](data:image/png;base64,AAAA)", true)]
    [InlineData("<img src=https://example.org/image.png>", false)]
    [InlineData("![图](https://example.org/a(b).png)", false)]
    [InlineData("```md\n![图](./a(b).png)\n<img src=images/local.png>\n```", false)]
    public void ExportChecksRenderedImagesOnly(string markdown, bool rejected) =>
        Assert.Equal(rejected, LocalUdfReadmeImages.HasUnsupportedExportImage(markdown));

    /// <summary>声明过时、说明引用本地图片和发布会改写公式常量时拒绝生成.</summary>
    [Fact]
    public async Task UnsafeOrStaleSourceNeverProducesFiles()
    {
        var src = Template(Repository);
        var entry = await Save("Test.Lib.One", "1.0.0");
        var old = new LocalUdfDependency("local", entry.Id, "1.0.0", "Test.Lib.One", entry.Baseline);
        var other = await Save("Test.Lib.Two", "1.0.0", "Test.Lib.One ()", [old]);
        var edited = await Store.UpdateAsync(entry.Id, entry.Baseline, entry.Definition with { Description = "新内容" }, default);
        Assert.Empty((await Service.PreviewAsync(Repository, null, default)).Issues);
        await Store.UpdateAsync(edited.Id, edited.Baseline, edited.Definition with { Tmdl = "function 'Test.Lib.One' = () => 2" }, default);
        var stale = await Service.PreviewAsync(Repository, null, default);
        Assert.Contains(stale.Issues, i => i.Code == "dependencyChanged");
        Assert.Equal("UDF_EXPORT_SELECTION", (await Assert.ThrowsAsync<AppException>(() =>
            Service.ExportAsync(Repository, stale.Digest, true, true, null, () => Assert.Fail(), default))).Code);
        var picture = await Store.UpdateAsync(other.Id, other.Baseline,
            other.Definition with { Tmdl = "function 'Test.Lib.Two' = () => 1", Description = "![图片](./local.png)", Dependencies = [] }, default);
        await Reject("UDF_EXPORT_IMAGE");
        await Store.UpdateAsync(picture.Id, picture.Baseline, picture.Definition with
        {
            Tmdl = "function 'Test.Lib.Two' = () => \"__PLACEHOLDER_PACKAGE_ID__\"",
            Description = ""
        }, default);
        await Reject("UDF_EXPORT_TMDL");
        Assert.Empty(Directory.GetFiles(Path.Combine(src, "lib")));

        async Task Reject(string code) =>
            Assert.Equal(code, (await Assert.ThrowsAsync<AppException>(() => Service.PreviewAsync(Repository, null, default))).Code);
    }

    /// <summary>包版本、函数元数据与锁定精确版本独立. 新增函数默认选稳定版, 同名新版本不自动升级.</summary>
    [Fact]
    public async Task LockKeepsVersionsMetadataAndManualReadmeUntilExplicitUpgrade()
    {
        var src = Template(Repository);
        var manifest = Path.Combine(src, "manifest.daxlib");
        using var original = System.Text.Json.JsonDocument.Parse(File.ReadAllBytes(manifest));
        var readme = Path.Combine(src, "README.md");
        const string prefix = "\uFEFF# 手工介绍\r\n\r\n<!-- pbi-utils:functions:start -->\r\n";
        const string suffix = "<!-- pbi-utils:functions:end -->\r\n手工结尾";
        File.WriteAllText(readme, prefix + "旧索引\r\n" + suffix);
        var item = await Store.CreateAsync(new(1, "Test.Lib.One", "1.0.0", "function 'Test.Lib.One' = () => 1",
            "# 长说明\n\n函数示例", [], new("作者", "摘要 | 功能 **加粗** `\"代码\"` <img>", "分类", "首次发布")), default);
        await Save("Test.Lib.Preview", "2.0.0-rc.1");
        var plan = await Service.PreviewAsync(Repository, null, default);
        Assert.Equal("1.0.0", Assert.Single(plan.Packages[0].Functions).Version);
        Assert.Equal("update", plan.Packages[0].IndexMode);
        await Service.ExportAsync(Repository, plan.Digest, true, false, null, () => { }, default);
        var text = System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(readme));
        Assert.StartsWith(prefix, text);
        Assert.EndsWith(suffix, text);
        Assert.Contains("摘要 \\| 功能 **加粗** `\"代码\"` &lt;img&gt;", text);
        Assert.DoesNotContain("长说明", text);
        var versionLock = File.ReadAllText(Path.Combine(Repository, "functions.lock.json"));
        Assert.Contains("分类", versionLock);
        Assert.Contains("首次发布", versionLock);
        Assert.DoesNotContain(item.Id, versionLock);
        Assert.DoesNotContain("excludedNameHashes", versionLock);
        using var merged = System.Text.Json.JsonDocument.Parse(File.ReadAllBytes(manifest));
        foreach (var field in original.RootElement.EnumerateObject())
            Assert.Equal(field.Value.GetString(), merged.RootElement.GetProperty(field.Name).GetString());
        Assert.Equal("分类", merged.RootElement.GetProperty("tags").GetString());
        Assert.Equal("首次发布", merged.RootElement.GetProperty("releaseNotes").GetString());
        await Save("Test.Lib.One", "1.2.0");
        var locked = await Service.PreviewAsync(Repository, null, default);
        Assert.Empty(locked.OverwriteFiles);
        Assert.Equal(locked.Files, locked.UnchangedFiles);
        await Save("Test.Lib.New", "1.0.0");
        await Save("Test.Lib.New", "1.10.0");
        await Save("Test.Lib.New", "1.9.0");
        await Save("Test.Lib.New", "2.0.0-beta");
        var again = await Service.PreviewAsync(Repository, null, default);
        Assert.Contains("functions.lock.json", again.OverwriteFiles);
        Assert.Contains("docs/functions/Test.Lib.One.md", again.UnchangedFiles);
        Assert.Equal("1.0.0", Assert.Single(again.Packages[0].Functions, f => f.Name == "Test.Lib.One").Version);
        var added = Assert.Single(again.Packages[0].Candidates, c => c.Status == "added");
        Assert.Equal("Test.Lib.New", added.Name);
        Assert.Equal("1.10.0", added.Version);
        Assert.Contains(again.Packages[0].Candidates, c => c.Status == "available" && c.Name == "Test.Lib.Preview");
        var upgrade = await Service.PreviewAsync(Repository, new(true), default);
        Assert.Equal(2, upgrade.Packages[0].Functions.Length);
        Assert.Contains(upgrade.Packages[0].Candidates, c => c.Status == "upgraded" && c.Version == "1.2.0");
        await Store.UpdateAsync(item.Id, item.Baseline, item.Definition with { Description = "修改正文" }, default);
        var edit = await Service.PreviewAsync(Repository, null, default);
        Assert.Contains(edit.Packages[0].Candidates, c => c.Status == "changed" && c.Name == "Test.Lib.One");
        Assert.Contains("docs/functions/Test.Lib.One.md", edit.OverwriteFiles);
        Assert.Equal("UDF_EXPORT_OVERWRITE_REQUIRED", (await Assert.ThrowsAsync<AppException>(() =>
            Service.ExportAsync(Repository, edit.Digest, false, false, null, () => Assert.Fail(), default))).Code);
    }

    /// <summary>缺失版本保持可见. 显式排除需单独确认且不得移走人工修改. 后续失败应恢复先前已移出的文档.</summary>
    [Fact]
    public async Task RemovalRequiresCleanDocumentAndRestoresItOnLateFailure()
    {
        var src = Template(Repository);
        var item = await Save("Test.Lib.One", "1.0.0");
        await Save("Test.Lib.Two", "1.0.0");
        var initial = await Service.PreviewAsync(Repository, null, default);
        await Service.ExportAsync(Repository, initial.Digest, false, false, null, () => { }, default);
        await Store.DeleteAsync(item.Id, item.Baseline, default);
        var missing = await Service.PreviewAsync(Repository, null, default);
        Assert.Contains(missing.Issues, i => i.Code == "missing" && i.Name == "Test.Lib.One");
        var options = new LocalUdfExportOptions(Choices: [new("Test.Lib", "Test.Lib.One", "")]);
        var preview = await Service.PreviewAsync(Repository, options, default);
        var path = Path.Combine(Repository, Assert.Single(preview.RemovedFiles));
        var original = File.ReadAllBytes(path);
        Assert.Equal("UDF_EXPORT_REMOVAL_REQUIRED", (await Assert.ThrowsAsync<AppException>(() =>
            Service.ExportAsync(Repository, preview.Digest, true, false, options, () => Assert.Fail(), default))).Code);
        File.AppendAllText(path, "用户内容");
        Assert.Equal("UDF_EXPORT_DOC_CHANGED", (await Assert.ThrowsAsync<AppException>(() =>
            Service.PreviewAsync(Repository, options, default))).Code);
        File.WriteAllBytes(path, original);
        var concurrent = Path.Combine(src, "README.md");
        Assert.Equal("UDF_EXPORT_FAILED", (await Assert.ThrowsAsync<AppException>(() =>
            Service.ExportAsync(Repository, preview.Digest, true, true, options, () => File.AppendAllText(concurrent, "用户内容"), default))).Code);
        Assert.Equal(original, File.ReadAllBytes(path));
        Assert.EndsWith("用户内容", File.ReadAllText(concurrent));
        var retry = await Service.PreviewAsync(Repository, options, default);
        await Service.ExportAsync(Repository, retry.Digest, true, true, options, () => { }, default);
        Assert.False(File.Exists(path));
        Assert.Empty(Directory.GetFileSystemEntries(Repository, ".pbi-utils*"));
    }

    /// <summary>导出单包时外部依赖核验指定版本, 多包同时导出时还需要与另一包的选择相符.</summary>
    [Fact]
    public async Task MultiPackagePrefersExactDependencyUnlessExplicitChoiceConflicts()
    {
        Template(Path.Combine(Repository, "Test.Lib"));
        var other = Path.Combine(Repository, "Test.Other");
        Template(other, "Test.Other");
        var entry = await Save("Test.Lib.One", "1.0.0");
        await Save("Test.Lib.One", "2.0.0");
        await Save("Test.Other.Use", "1.1.0", "Test.Lib.One ()", [new("local", entry.Id, "1.0.0", "Test.Lib.One", entry.Baseline)]);
        var separate = await Service.PreviewAsync(other, null, default);
        Assert.Empty(separate.Issues);
        Assert.Equal("1.0.0", Assert.Single(separate.Packages[0].Prerequisites).Version);
        var auto = await Service.PreviewAsync(Repository, null, default);
        Assert.Empty(auto.Issues);
        var included = Assert.Single(auto.Packages.Single(p => p.PackageId == "Test.Lib").Candidates);
        Assert.True(included.AutoIncluded);
        Assert.Equal("1.0.0", included.Version);
        var conflict = await Service.PreviewAsync(Repository, new(Choices: [new("Test.Lib", "Test.Lib.One", "2.0.0")]), default);
        Assert.Contains(conflict.Issues, i => i.Code == "versionConflict" && i.Detail.Contains("Test.Lib.One 1.0.0", StringComparison.Ordinal));
        var fix = new LocalUdfExportOptions(Choices: [new("Test.Lib", "Test.Lib.One", "1.0.0")]);
        var combined = await Service.PreviewAsync(Repository, fix, default);
        Assert.Empty(combined.Issues);
        Assert.Equal("UDF_EXPORT_CHANGED", (await Assert.ThrowsAsync<AppException>(() =>
            Service.ExportAsync(Repository, combined.Digest, true, true, null, () => Assert.Fail(), default))).Code);
    }

    /// <summary>缺失的来源是可定位并处理的声明问题, 不得中断整个预览或回退到官方同名包.</summary>
    [Fact]
    public async Task DeletedCustomSourceCanBeExcludedWithoutLosingOtherFunctions()
    {
        Template(Repository);
        await Save("Test.Lib.Standalone", "1.0.0");
        var source = "source:" + Guid.NewGuid().ToString("N");
        await Save("Test.Lib.Caller", "1.0.0", "External.One ()",
            [new(source, "External", "1.0.0", "External.One", new string('a', 64), new string('b', 64))]);
        var issue = Assert.Single((await Service.PreviewAsync(Repository, null, default)).Issues);
        Assert.Equal("externalMissing", issue.Code);
        Assert.Equal("Test.Lib.Caller", issue.Name);
        Assert.DoesNotContain(source, issue.Detail);
        var options = new LocalUdfExportOptions(Choices: [new("Test.Lib", "Test.Lib.Caller", "")]);
        var revised = await Service.PreviewAsync(Repository, options, default);
        Assert.Empty(revised.Issues);
        Assert.Equal("Test.Lib.Standalone", Assert.Single(Assert.Single(revised.Packages).Functions).Name);
    }

    /// <summary>损坏的清单、标记与无效或重复选择都不能退回默认选择并覆盖原文.</summary>
    [Fact]
    public async Task RejectsBrokenMetadataAndUnknownOrDuplicateOptions()
    {
        var src = Template(Repository);
        await Save("Test.Lib.One", "1.0.0");
        var choice = new LocalUdfExportChoice("Test.Lib", "Test.Lib.One", "");
        foreach (var options in new LocalUdfExportOptions[]
        {
            new(IndexPosition: "middle"), new(Choices: [null!]), new(Choices: [choice with { Version = null! }]),
            new(Choices: [choice, choice]), new(Choices: [choice with { Version = "2.0.0" }]), new(Choices: [choice with { Name = "Test.Lib.Other" }])
        })
            Assert.Equal("UDF_EXPORT_OPTIONS", (await Assert.ThrowsAsync<AppException>(() => Service.PreviewAsync(Repository, options, default))).Code);
        File.WriteAllText(Path.Combine(src, "README.md"), "<!-- pbi-utils:functions:end -->");
        Assert.Equal("UDF_EXPORT_INDEX", (await Assert.ThrowsAsync<AppException>(() => Service.PreviewAsync(Repository, null, default))).Code);
        File.WriteAllText(Path.Combine(Repository, "functions.lock.json"), """{"schemaVersion":1,"schemaVersion":2}""");
        Assert.Equal("UDF_EXPORT_LOCK", (await Assert.ThrowsAsync<AppException>(() => Service.PreviewAsync(Repository, null, default))).Code);
    }

    /// <summary>创建已有模板的最小可用布局, 返回独立 src 目录.</summary>
    private static string Template(string directory, string id = "Test.Lib")
    {
        var src = Path.Combine(directory, "src");
        Directory.CreateDirectory(Path.Combine(src, "lib"));
        File.WriteAllText(Path.Combine(src, "manifest.daxlib"),
            $$"""{"id":"{{id}}","version":"2.0.0","authors":"author","description":"说明","readme":"/README.md"}""");
        return src;
    }

    /// <summary>将指定名称、版本和调用表达式保存至隔离本地库, 返回精确基线.</summary>
    private Task<LocalUdfEntry> Save(string name, string version, string body = "1", LocalUdfDependency[]? dependencies = null) =>
        Store.CreateAsync(new(1, name, version, $"""function '{name}' = () => {body}""", "", dependencies ?? []), default);

    /// <summary>只清理本用例新建的临时根.</summary>
    public void Dispose()
    {
        sources.Dispose();
        Directory.Delete(root, true);
    }
}
