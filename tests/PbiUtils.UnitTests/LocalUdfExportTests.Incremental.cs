// FilePath    : pbi-utils\tests\PbiUtils.UnitTests\LocalUdfExportTests.Incremental.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 验证已有 DAX Lib 多包仓库的增量建包、函数归属与清单保护.

using PbiUtils.Application.Udf;
using PbiUtils.Core;
using PbiUtils.Infrastructure.Udf;
using Xunit;

namespace PbiUtils.UnitTests;

public sealed partial class LocalUdfExportTests
{
    private static readonly LocalUdfExportManifest Dates = new("JPZ.Date", "1.0.0", "丙", "日期工具");

    /// <summary>显式跳过新增函数只改变锁. 未选过的预发行函数首次有稳定版时入选, 已跳过的依赖可自动补回.</summary>
    [Fact]
    public async Task OnlyConfirmedExclusionsPersistUntilTheFunctionIsSelectedAgain()
    {
        Template(Repository, Draft.Id);
        await Save("JPZ.Color.Sentiment", "1.0.0");
        var initial = await Service.PreviewAsync(Repository, null, default);
        await Service.ExportAsync(Repository, initial.Digest, false, false, null, () => { }, default);
        var helper = await Save("JPZ.Color.Contrast", "1.0.0");
        await Save("JPZ.Color.Scale", "1.0.0-beta");
        var skip = new LocalUdfExportOptions(Choices: [new(Draft.Id, helper.Definition.Name, "")]);
        var preview = await Service.PreviewAsync(Repository, skip, default);
        Assert.Equal(["functions.lock.json"], preview.OverwriteFiles);
        Assert.Empty(preview.RemovedFiles);
        var path = Path.Combine(Repository, "functions.lock.json");
        Assert.DoesNotContain("excludedNameHashes", File.ReadAllText(path));
        var automatic = await Service.PreviewAsync(Repository, null, default);
        Assert.Contains(automatic.Packages[0].Functions, f => f.Name == helper.Definition.Name);
        await Service.ExportAsync(Repository, preview.Digest, true, false, skip, () => { }, default);
        var json = File.ReadAllText(path);
        Assert.DoesNotContain(helper.Definition.Name, json);
        Assert.DoesNotContain(helper.Id, json);
        Assert.Single(LocalUdfExportLock.Read(Draft.Id, File.ReadAllBytes(path))!.ExcludedNameHashes!);

        await Save("JPZ.Color.Contrast", "1.1.0");
        await Save("JPZ.Color.Scale", "1.0.0");
        var next = await Service.PreviewAsync(Repository, null, default);
        Assert.Equal("", Assert.Single(next.Packages[0].Candidates, c => c.Name == helper.Definition.Name).Version);
        Assert.Contains(next.Packages[0].Functions, f => f.Name == "JPZ.Color.Scale" && f.Version == "1.0.0");
        await Save("JPZ.Color.Label", "1.0.0", "JPZ.Color.Contrast ()",
            [new("local", helper.Id, "1.0.0", helper.Definition.Name, helper.Baseline)]);
        var required = await Service.PreviewAsync(Repository, null, default);
        Assert.Empty(required.Issues);
        Assert.Contains(required.Packages[0].Candidates, c => c.Name == helper.Definition.Name && c.AutoIncluded && c.Version == "1.0.0");
        var conflict = await Service.PreviewAsync(Repository, skip, default);
        Assert.Contains(conflict.Issues, i => i.Code == "excluded");
        await Service.ExportAsync(Repository, required.Digest, true, false, null, () => { }, default);
        Assert.DoesNotContain("excludedNameHashes", File.ReadAllText(path));
        var reopened = await Service.PreviewAsync(Repository, null, default);
        Assert.Equal(reopened.Files, reopened.UnchangedFiles);
    }

    /// <summary>损坏、重复或与已发布函数冲突的排除记录不得改变后续导出选择.</summary>
    [Fact]
    public async Task InvalidSavedExclusionsRejectTheEntirePlan()
    {
        Template(Repository, Draft.Id);
        await Save("JPZ.Color.One", "1.0.0");
        var initial = await Service.PreviewAsync(Repository, null, default);
        await Service.ExportAsync(Repository, initial.Digest, false, false, null, () => { }, default);
        var path = Path.Combine(Repository, "functions.lock.json");
        var json = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllBytes(path))!.AsObject();
        var duplicate = new string('b', 64);
        foreach (var invalid in new string[][] { ["bad"], [duplicate, duplicate], [LocalUdfExportHistory.NameHash("jpz.color.one")] })
        {
            json["excludedNameHashes"] = System.Text.Json.JsonSerializer.SerializeToNode(invalid);
            File.WriteAllText(path, json.ToJsonString());
            var error = await Assert.ThrowsAsync<AppException>(() => Service.PreviewAsync(Repository, null, default));
            Assert.Equal("UDF_EXPORT_LOCK", error.Code);
        }
    }

    /// <summary>只填日期包, 一次提交保留原包与锁定版本. 新函数按命名空间去重, 依赖可指向原包.</summary>
    [Fact]
    public async Task AdditionalNamespaceJoinsExistingPackagesWithoutRecreatingThem()
    {
        Directory.CreateDirectory(Repository);
        var required = await Save("JPZ.Str.Unquote", "1.0.0");
        await Save("JPZ.Color.Sentiment", "1.0.0");
        var first = new LocalUdfExportOptions(Manifests: [Strings, Draft]);
        var initial = await Service.PreviewAsync(Repository, first, default);
        await Service.ExportAsync(Repository, initial.Digest, false, false, first, () => { }, default);
        await Save("JPZ.Color.Sentiment", "2.0.0");
        await Save("JPZ.Date.Year", "1.0.0");
        await Save("JPZ.Date.Year", "1.1.0");
        await Save("JPZ.Date.Label", "1.0.0", "JPZ.Str.Unquote ()",
            [new("local", required.Id, "1.0.0", "JPZ.Str.Unquote", required.Baseline)]);

        var current = await Service.PreviewAsync(Repository, null, default);
        Assert.False(current.NeedsManifest);
        Assert.Equal([Dates.Id], current.SuggestedPackageIds);
        Assert.Equal([Draft.Id, Strings.Id], current.Packages.Select(p => p.PackageId));
        Assert.Equal(current.Files, current.UnchangedFiles);
        var options = new LocalUdfExportOptions(Manifests: [Dates]);
        var combined = await Service.PreviewAsync(Repository, options, default);
        Assert.False(Directory.Exists(Path.Combine(Repository, Dates.Id)));
        Assert.Empty(combined.Issues);
        Assert.Equal([Draft.Id, Dates.Id, Strings.Id], combined.Packages.Select(p => p.PackageId));
        Assert.Equal("1.0.0", Assert.Single(combined.Packages[0].Functions).Version);
        var dates = combined.Packages[1];
        Assert.Equal([Strings.Id, Dates.Id], dates.InstallationOrder.Select(s => s.PackageId));
        Assert.Equal("1.1.0", Assert.Single(dates.Functions, f => f.Name == "JPZ.Date.Year").Version);
        Assert.Equal(current.Files, combined.UnchangedFiles);
        Assert.Equal("JPZ.Date/src/manifest.daxlib", Assert.Single(combined.Files.Except(combined.UnchangedFiles),
            f => f.EndsWith("/manifest.daxlib", StringComparison.Ordinal)));
        var commits = 0;
        await Service.ExportAsync(Repository, combined.Digest, false, false, options, () => commits++, default);
        Assert.Equal(1, commits);
        var reopened = await Service.PreviewAsync(Repository, null, default);
        Assert.Empty(reopened.SuggestedPackageIds);
        Assert.Equal(3, reopened.Packages.Length);
        Assert.Equal(reopened.Files, reopened.UnchangedFiles);
    }

    /// <summary>跳过子命名空间时批量升级和新建其他包均不得把它带入父包. 并发出现的清单受保护.</summary>
    [Fact]
    public async Task OptionalNamespacesStaySeparateAndCannotReplaceConcurrentManifest()
    {
        Template(Path.Combine(Repository, Draft.Id), Draft.Id);
        await Save("JPZ.Color.One", "1.0.0");
        await Save("JPZ.Color.Scale.Two", "1.0.0");
        await Save("JPZ.Date.Year", "1.0.0");
        var skipped = await Service.PreviewAsync(Repository, new(UpgradeStable: true), default);
        Assert.Equal(["JPZ.Color.Scale", Dates.Id], skipped.SuggestedPackageIds);
        Assert.Equal("JPZ.Color.One", Assert.Single(Assert.Single(skipped.Packages).Functions).Name);
        var options = new LocalUdfExportOptions(Manifests: [Dates]);
        var plan = await Service.PreviewAsync(Repository, options, default);
        Assert.Equal([Draft.Id, Dates.Id], plan.Packages.Select(p => p.PackageId));
        Assert.All(plan.Packages, package => Assert.Single(package.Functions));
        var folder = Template(Path.Combine(Repository, Dates.Id), Dates.Id);
        var path = Path.Combine(folder, "manifest.daxlib");
        var original = File.ReadAllBytes(path);
        Assert.Equal("UDF_EXPORT_CHANGED", (await Assert.ThrowsAsync<AppException>(() =>
            Service.ExportAsync(Repository, plan.Digest, true, true, options, () => Assert.Fail(), default))).Code);
        Assert.Equal(original, File.ReadAllBytes(path));
        Assert.False(File.Exists(Path.Combine(Repository, Draft.Id, "functions.lock.json")));
    }

    /// <summary>自定义父包已发布的子命名空间继续沿用原归属, 不因其他包的加入而被拆分.</summary>
    [Fact]
    public async Task LockedNestedNamespaceRemainsInItsOriginalParent()
    {
        var folder = Directory.CreateDirectory(Path.Combine(Repository, Draft.Id)).FullName;
        await Save("JPZ.Color.Scale.One", "1.0.0");
        var first = new LocalUdfExportOptions(Manifest: Draft);
        var plan = await Service.PreviewAsync(folder, first, default);
        await Service.ExportAsync(folder, plan.Digest, false, false, first, () => { }, default);
        await Save("JPZ.Date.Year", "1.0.0");
        Assert.Empty((await Service.PreviewAsync(folder, null, default)).SuggestedPackageIds);
        var result = await Service.PreviewAsync(Repository, new(Manifests: [Dates]), default);
        Assert.Equal([Dates.Id], result.SuggestedPackageIds);
        Assert.Empty(result.Issues);
        Assert.Equal("JPZ.Color.Scale.One", Assert.Single(result.Packages[0].Functions).Name);
        var duplicate = Draft with { Id = "JPZ.Color.Scale" };
        Assert.Equal("UDF_EXPORT_CHANGED", (await Assert.ThrowsAsync<AppException>(() =>
            Service.PreviewAsync(Repository, new(Manifests: [duplicate]), default))).Code);
    }
}
