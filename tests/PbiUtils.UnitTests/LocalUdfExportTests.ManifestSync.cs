// FilePath    : pbi-utils\tests\PbiUtils.UnitTests\LocalUdfExportTests.ManifestSync.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 验证 DAX Lib 清单同步、实际图标内容、手工维护边界和无变化时的覆盖行为.

using System.Text.Json.Nodes;
using PbiUtils.Application.Udf;
using PbiUtils.Core;
using Xunit;

namespace PbiUtils.UnitTests;

public sealed partial class LocalUdfExportTests
{
    private const string BlackIcon = "data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=";
    private const string WhiteIcon = "data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+ip1sAAAAASUVORK5CYII=";
    private string ManifestFile => Path.Combine(Repository, "src/manifest.daxlib");
    private string IconFile => Path.Combine(Repository, "src/icon.png");

    /// <summary>验证对已选版本的自动跟随. 包级手工修改不被之后的函数更新吞掉, 单独换图也能生成变更.</summary>
    [Fact]
    public async Task SelectedMetadataSyncPreservesManualFieldsAndTracksPngBytes()
    {
        Directory.CreateDirectory(Repository);
        var first = new LocalUdfMetadata("甲,乙", "自动说明", "颜色", "初版", null, "https://example.org/repo", BlackIcon);
        var entry = await Store.CreateAsync(new(1, "JPZ.Color.One", "1.0.0", "function 'JPZ.Color.One' = () => 1", "", [], first), default);
        var options = new LocalUdfExportOptions(Manifest: Draft);
        var plan = await Service.PreviewAsync(Repository, options, default);
        Assert.Equal(["$schema", "id", "version", "authors", "description", "tags", "releaseNotes", "projectUrl", "repositoryUrl", "icon", "readme"],
            Assert.Single(plan.Packages).ManifestChanges);
        Assert.Empty(Directory.EnumerateFileSystemEntries(Repository));
        await Service.ExportAsync(Repository, plan.Digest, false, false, options, () => { }, default);
        var initial = JsonNode.Parse(File.ReadAllBytes(ManifestFile))!.AsObject();
        Assert.Equal(first.RepositoryUrl, (string?)initial["projectUrl"]);
        Assert.Equal(Draft.Description, (string?)initial["description"]);
        initial["tags"] = "手工分类";
        initial.Remove("$schema");
        initial["version"] = "2.0.0";
        initial.Remove("readme");
        File.WriteAllText(ManifestFile, initial.ToJsonString());
        var second = first with
        {
            Authors = "丙",
            Description = "新摘要",
            Tags = "新增分类",
            ReleaseNotes = null,
            ProjectUrl = "https://example.org/project",
            RepositoryUrl = "https://example.org/new"
        };
        var updated = await Store.UpdateAsync(entry.Id, entry.Baseline, entry.Definition with { Metadata = second }, default);
        var revised = await Service.PreviewAsync(Repository, null, default);
        Assert.Equal(["$schema", "version", "authors", "tags", "releaseNotes", "projectUrl", "repositoryUrl", "readme"],
            Assert.Single(revised.Packages).ManifestChanges);
        Assert.Contains("src/manifest.daxlib", revised.OverwriteFiles);
        Assert.Contains("src/icon.png", revised.UnchangedFiles);
        await Service.ExportAsync(Repository, revised.Digest, true, false, null, () => { }, default);
        var saved = JsonNode.Parse(File.ReadAllBytes(ManifestFile))!.AsObject();
        Assert.Equal(Draft.Description, (string?)saved["description"]);
        Assert.Equal("手工分类", (string?)saved["tags"]);
        Assert.Equal(second.Authors, (string?)saved["authors"]);
        Assert.Equal(second.ProjectUrl, (string?)saved["projectUrl"]);
        Assert.Equal(second.RepositoryUrl, (string?)saved["repositoryUrl"]);
        Assert.False(saved.ContainsKey("releaseNotes"));
        Assert.False(saved.ContainsKey("readme"));

        await Store.UpdateAsync(updated.Id, updated.Baseline, updated.Definition with { Metadata = second with { IconDataUrl = WhiteIcon } }, default);
        var icon = await Service.PreviewAsync(Repository, null, default);
        Assert.Equal(["icon"], Assert.Single(icon.Packages).ManifestChanges);
        Assert.Contains("src/icon.png", icon.OverwriteFiles);
        Assert.Contains("src/manifest.daxlib", icon.UnchangedFiles);
        await Service.ExportAsync(Repository, icon.Digest, true, false, null, () => { }, default);
        Assert.Equal(WhiteIcon, "data:image/png;base64," + Convert.ToBase64String(File.ReadAllBytes(IconFile)));
        var stable = await Service.PreviewAsync(Repository, null, default);
        Assert.Empty(Assert.Single(stable.Packages).ManifestChanges);
        Assert.Equal(stable.Files, stable.UnchangedFiles);
        File.Delete(IconFile);
        var repair = await Service.PreviewAsync(Repository, null, default);
        Assert.Equal(["icon"], Assert.Single(repair.Packages).ManifestChanges);
        Assert.Equal(["src/icon.png"], repair.Files.Except(repair.UnchangedFiles));
        await Service.ExportAsync(Repository, repair.Digest, false, false, null, () => { }, default);
        Assert.Equal(WhiteIcon, "data:image/png;base64," + Convert.ToBase64String(File.ReadAllBytes(IconFile)));
    }

    /// <summary>README 已丢失时按本次合并后的说明重建. 已有的手工正文仍由索引更新规则保护.</summary>
    [Fact]
    public async Task MissingReadmeUsesTheNewlySynchronizedSummary()
    {
        Directory.CreateDirectory(Repository);
        var entry = await Store.CreateAsync(new(1, "JPZ.Color.One", "1.0.0", "function 'JPZ.Color.One' = () => 1",
            "", [], new(Draft.Authors, Draft.Description, "")), default);
        var options = new LocalUdfExportOptions(Manifest: Draft);
        var initial = await Service.PreviewAsync(Repository, options, default);
        await Service.ExportAsync(Repository, initial.Digest, false, false, options, () => { }, default);
        var path = Path.Combine(Repository, "src/README.md");
        File.Delete(path);
        await Store.UpdateAsync(entry.Id, entry.Baseline,
            entry.Definition with { Metadata = entry.Definition.Metadata! with { Description = "新摘要" } }, default);
        var changed = await Service.PreviewAsync(Repository, null, default);
        Assert.Equal(["description"], Assert.Single(changed.Packages).ManifestChanges);
        await Service.ExportAsync(Repository, changed.Digest, true, false, null, () => { }, default);
        Assert.StartsWith("# JPZ.Color\n\n新摘要\n", File.ReadAllText(path));
    }

    /// <summary>多成员标签按函数名称合并. 有分歧的 URL 和图标不取第一条, 在导出时切换版本将重新计算.</summary>
    [Fact]
    public async Task ConflictingPackageMetadataUsesOnlySelectedVersions()
    {
        Directory.CreateDirectory(Repository);
        var a = new LocalUdfMetadata("甲", "甲", "甲,Shared", "说明", null, "https://example.org/a", BlackIcon);
        var b = a with { Tags = "shared,乙", RepositoryUrl = "https://example.org/b", IconDataUrl = WhiteIcon };
        await Store.CreateAsync(new(1, "JPZ.Color.B", "1.0.0", "function 'JPZ.Color.B' = () => 2", "", [], a), default);
        await Store.CreateAsync(new(1, "JPZ.Color.B", "2.0.0", "function 'JPZ.Color.B' = () => 3", "", [], b), default);
        await Store.CreateAsync(new(1, "JPZ.Color.A", "1.0.0", "function 'JPZ.Color.A' = () => 1", "", [], a), default);
        var options = new LocalUdfExportOptions(Manifest: Draft);
        var agreed = await Service.PreviewAsync(Repository, options with { Choices = [new(Draft.Id, "JPZ.Color.B", "1.0.0")] }, default);
        Assert.Contains("src/icon.png", agreed.Files);
        var conflict = await Service.PreviewAsync(Repository, options, default);
        Assert.DoesNotContain("src/icon.png", conflict.Files);
        await Service.ExportAsync(Repository, conflict.Digest, false, false, options, () => { }, default);
        var saved = JsonNode.Parse(File.ReadAllBytes(ManifestFile))!.AsObject();
        Assert.Equal("甲,Shared,乙", (string?)saved["tags"]);
        Assert.Equal("说明", (string?)saved["releaseNotes"]);
        Assert.False(saved.ContainsKey("projectUrl"));
        Assert.False(saved.ContainsKey("repositoryUrl"));
        Assert.False(saved.ContainsKey("icon"));
    }

    /// <summary>无变化的显式覆盖和普通导出使用相同的并发保护. 冲突时整批回滚, 不修改手工日志或接管损坏的指纹文件.</summary>
    [Fact]
    public async Task ForcedRewriteRechecksEachTargetAndSkipsManualChangelog()
    {
        Template(Repository, Draft.Id);
        await Save("JPZ.Color.Sentiment", "1.0.0");
        var initial = await Service.PreviewAsync(Repository, null, default);
        await Service.ExportAsync(Repository, initial.Digest, false, false, null, () => { }, default);
        var changelog = Path.Combine(Repository, "CHANGELOG.md");
        File.WriteAllText(changelog, "手工记录");
        var plan = await Service.PreviewAsync(Repository, null, default);
        Assert.Equal(plan.Files, plan.UnchangedFiles);
        Assert.DoesNotContain("CHANGELOG.md", plan.Files);
        var readme = Path.Combine(Repository, "src/README.md");
        var original = File.ReadAllBytes(ManifestFile);
        var error = await Assert.ThrowsAsync<AppException>(() => Service.ExportAsync(Repository, plan.Digest, true, false, null,
            () => File.WriteAllText(readme, "并发写入"), default));
        Assert.Equal("UDF_EXPORT_FAILED", error.Code);
        Assert.Equal(original, File.ReadAllBytes(ManifestFile));
        Assert.Equal("并发写入", File.ReadAllText(readme));
        Assert.Equal("手工记录", File.ReadAllText(changelog));
        Assert.Empty(Directory.EnumerateFileSystemEntries(Repository, ".pbi-utils*"));
        File.WriteAllText(Path.Combine(Repository, "manifest.lock.json"), "{}");
        Assert.Equal("UDF_EXPORT_MANIFEST", (await Assert.ThrowsAsync<AppException>(() => Service.PreviewAsync(Repository, null, default))).Code);
    }
}
