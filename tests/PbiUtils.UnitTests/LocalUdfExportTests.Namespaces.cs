// FilePath    : pbi-utils\tests\PbiUtils.UnitTests\LocalUdfExportTests.Namespaces.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 验证在同一目录初始化多个命名空间的函数归属、依赖解析、清单保护与整批回滚.

using System.Text.Json;
using PbiUtils.Application.Udf;
using PbiUtils.Core;
using Xunit;

namespace PbiUtils.UnitTests;

public sealed partial class LocalUdfExportTests
{
    private static readonly LocalUdfExportManifest Strings = new("JPZ.Str", "1.2.3", "乙", "字符串工具");

    /// <summary>自动建议按完整命名空间去重. 清单版本独立, 真正提交一次, 重新打开时继续识别同一批包.</summary>
    [Fact]
    public async Task NamespaceBatchCreatesTwoIndependentPackagesAndReopensWithoutChanges()
    {
        Directory.CreateDirectory(Repository);
        var required = await Save("JPZ.Str.Unquote", "1.0.0");
        await Save("JPZ.Str.Unquote", "1.1.0");
        await Save("JPZ.Color.Sentiment", "1.0.0", "JPZ.Str.Unquote ()",
            [new("local", required.Id, "1.0.0", "JPZ.Str.Unquote", required.Baseline)]);
        var prompt = await Service.PreviewAsync(Repository, null, default);
        Assert.True(prompt.NeedsManifest);
        Assert.Equal(["JPZ.Color", "JPZ.Str"], prompt.SuggestedPackageIds);
        var options = new LocalUdfExportOptions(Manifests: [Strings, Draft]);
        var plan = await Service.PreviewAsync(Repository, options, default);
        Assert.False(plan.NeedsManifest);
        Assert.Empty(plan.Issues);
        Assert.Empty(plan.OverwriteFiles);
        Assert.Equal(14, plan.Files.Length);
        var color = Assert.Single(plan.Packages, p => p.PackageId == Draft.Id);
        var str = Assert.Single(plan.Packages, p => p.PackageId == Strings.Id);
        Assert.Equal(["JPZ.Str", "JPZ.Color"], color.InstallationOrder.Select(s => s.PackageId));
        Assert.Equal([Strings.Version, Draft.Version], color.InstallationOrder.Select(s => s.Version));
        Assert.Contains("1. `JPZ.Str.Unquote@1.0.0`", color.IndexMarkdown);
        Assert.Contains("2. `JPZ.Color.Sentiment@1.0.0`", color.IndexMarkdown);
        Assert.DoesNotContain(" @ ", color.IndexMarkdown);
        Assert.True(Assert.Single(str.Candidates).AutoIncluded);
        Assert.Equal("1.0.0", Assert.Single(str.Functions).Version);
        var changed = options with { Manifests = [Strings, Draft with { Description = "另一份说明" }] };
        Assert.Equal("UDF_EXPORT_CHANGED", (await Assert.ThrowsAsync<AppException>(() =>
            Service.ExportAsync(Repository, plan.Digest, true, true, changed, () => Assert.Fail(), default))).Code);
        Assert.Empty(Directory.EnumerateFileSystemEntries(Repository));
        var commits = 0;
        await Service.ExportAsync(Repository, plan.Digest, false, false, options, () => commits++, default);
        Assert.Equal(1, commits);
        Assert.False(Directory.Exists(Path.Combine(Repository, "src")));
        foreach (var draft in new[] { Draft, Strings })
        {
            var path = Path.Combine(Repository, draft.Id);
            using var file = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(path, "src/manifest.daxlib")));
            Assert.Equal(draft.Id, file.RootElement.GetProperty("id").GetString());
            Assert.Equal(draft.Version, file.RootElement.GetProperty("version").GetString());
            Assert.Equal(draft.Authors, file.RootElement.GetProperty("authors").GetString());
            Assert.Equal(draft.Description, file.RootElement.GetProperty("description").GetString());
            var document = Assert.Single(Directory.GetFiles(Path.Combine(path, "docs/functions")));
            Assert.StartsWith(draft.Id + ".", Path.GetFileName(document));
        }
        var again = await Service.PreviewAsync(Repository, null, default);
        Assert.False(again.NeedsManifest);
        Assert.Equal(2, again.Packages.Length);
        Assert.Equal(again.Files, again.UnchangedFiles);
        Assert.Equal("UDF_EXPORT_CHANGED", (await Assert.ThrowsAsync<AppException>(() =>
            Service.PreviewAsync(Repository, options, default))).Code);
    }

    /// <summary>嵌套命名空间只归入自己的包. 只勾一个父包仍创建子目录, 与根目录自定义单包的前缀匹配区分.</summary>
    [Fact]
    public async Task NestedNamespaceSelectionDoesNotCaptureUncheckedDescendants()
    {
        Directory.CreateDirectory(Repository);
        await Save("JPZ.Color.One", "1.0.0");
        await Save("JPZ.Color.Scale.Two", "1.0.0");
        var scale = Draft with { Id = "JPZ.Color.Scale" };
        var prompt = await Service.PreviewAsync(Repository, null, default);
        Assert.Equal([Draft.Id, scale.Id], prompt.SuggestedPackageIds);
        var rootPlan = await Service.PreviewAsync(Repository, new(Manifest: Draft), default);
        Assert.Equal(2, Assert.Single(rootPlan.Packages).Functions.Length);
        var single = await Service.PreviewAsync(Repository, new(Manifests: [Draft]), default);
        Assert.Equal("JPZ.Color.One", Assert.Single(Assert.Single(single.Packages).Functions).Name);
        Assert.All(single.Files, f => Assert.StartsWith("JPZ.Color/", f));
        var both = new LocalUdfExportOptions(Manifests: [Draft, scale]);
        var plan = await Service.PreviewAsync(Repository, both, default);
        await Service.ExportAsync(Repository, plan.Digest, false, false, both, () => { }, default);
        var reopened = await Service.PreviewAsync(Repository, null, default);
        Assert.Empty(reopened.Issues);
        Assert.Equal(2, reopened.Packages.Length);
        Assert.All(reopened.Packages, pkg => Assert.Single(pkg.Candidates));
        Assert.Equal(reopened.Files, reopened.UnchangedFiles);
    }

    /// <summary>命名空间只能来自本地库. 拒绝非法路径、重复项、超限数量和矛盾的目录模式.</summary>
    [Fact]
    public async Task NamespaceInitializationRejectsInvalidOrUnreviewableSelections()
    {
        Directory.CreateDirectory(Repository);
        await Save("JPZ.Color.One", "1.0.0");
        foreach (var options in new LocalUdfExportOptions[]
        {
            new(Manifest: Draft, Manifests: [Draft]), new(Manifests: []), new(Manifests: [null!]),
            new(Manifests: [Draft, Draft]), new(Manifests: [Draft, Draft with { Id = "jpz.color" }]),
            new(Manifests: [Strings]), new(Manifests: [Draft with { Id = "../JPZ" }]),
            new(Manifests: [Draft with { Id = "JPZ" }]), new(Manifests: [Draft with { Id = "NUL" }]),
            new(Manifests: [.. Enumerable.Repeat(Draft, 1025)])
        })
            Assert.Equal("UDF_EXPORT_OPTIONS", (await Assert.ThrowsAsync<AppException>(() =>
                Service.PreviewAsync(Repository, options, default))).Code);
        Assert.Empty(Directory.EnumerateFileSystemEntries(Repository));
        var conflict = Path.Combine(Repository, Draft.Id);
        File.WriteAllText(conflict, "手写文件");
        Assert.Equal("UDF_EXPORT_DIRECTORY", (await Assert.ThrowsAsync<AppException>(() =>
            Service.PreviewAsync(Repository, new(Manifests: [Draft]), default))).Code);
        Assert.Equal("手写文件", File.ReadAllText(conflict));
    }

    /// <summary>第二个包在提交期间出现外部文件时撤回整个批次, 保留外部内容并移走本次创建的空目录.</summary>
    [Fact]
    public async Task LateNamespaceConflictRestoresAllNewPackages()
    {
        Directory.CreateDirectory(Repository);
        await Save("JPZ.Str.Unquote", "1.0.0");
        await Save("JPZ.Color.Sentiment", "1.0.0");
        var options = new LocalUdfExportOptions(Manifests: [Draft, Strings]);
        var plan = await Service.PreviewAsync(Repository, options, default);
        var external = Path.Combine(Repository, Strings.Id, "src", "README.md");
        var error = await Assert.ThrowsAsync<AppException>(() => Service.ExportAsync(Repository, plan.Digest, true, false, options, () =>
        {
            Directory.CreateDirectory(Path.GetDirectoryName(external)!);
            File.WriteAllText(external, "其他编辑");
        }, default));
        Assert.Equal("UDF_EXPORT_FAILED", error.Code);
        Assert.False(Directory.Exists(Path.Combine(Repository, Draft.Id)));
        Assert.Equal(external, Assert.Single(Directory.GetFiles(Repository, "*", SearchOption.AllDirectories)));
        Assert.Equal("其他编辑", File.ReadAllText(external));
        Assert.Empty(Directory.GetFileSystemEntries(Repository, ".pbi-utils*"));
    }
}
