// FilePath    : pbi-utils\tests\PbiUtils.UnitTests\LocalUdfResolutionTests.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 验证模型与导出共享的多级本地、远端依赖解析和预览复核.

using PbiUtils.Application.Udf;
using PbiUtils.Core;
using PbiUtils.Infrastructure.Udf;
using Xunit;

namespace PbiUtils.UnitTests;

/// <summary>隔离的真实本地存储与包模板, 远端通过精确目录替身控制缺失、变化和取消.</summary>
public sealed class LocalUdfResolutionTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("pbi-udf-resolution-").FullName;
    private readonly LocalUdfStore store;
    private readonly Packages packages = new();
    private readonly UdfDependencyResolver resolver;
    private readonly LocalUdfExportService exporter;
    private string Repository => Path.Combine(root, "repo");

    /// <summary>初始化单包, 让包外函数只能经声明递归访问.</summary>
    public LocalUdfResolutionTests()
    {
        store = new(root);
        resolver = new(packages, store);
        exporter = new(store, resolver);
        Directory.CreateDirectory(Path.Combine(Repository, "src/lib"));
        File.WriteAllText(Path.Combine(Repository, "src/manifest.daxlib"),
            """{"id":"Test.Main","version":"4.0.0","authors":"test","description":"test","readme":"/README.md"}""");
    }

    /// <summary>只改说明不打断依赖链, 显式选择、冻结模型和包外叶子的新观察仍不能复用旧摘要.</summary>
    [Fact]
    public async Task MetadataEditsPreserveOnlyDeclarationsAndNeverFrozenObservations()
    {
        var leaf = await Save("Other.Leaf");
        var mid = await Save("Other.Mid", Local(leaf));
        var caller = await Save("Test.Main.Outer", Local(mid));
        var old = await resolver.ResolveAsync([Select(caller)], default);
        var before = await exporter.PreviewAsync(Repository, null, default);
        var edited = await store.UpdateAsync(leaf.Id, leaf.Baseline, leaf.Definition with { Description = "说明" }, default);
        var updated = await store.UpdateAsync(edited.Id, edited.Baseline,
            edited.Definition with { Metadata = new("author", "摘要", "tag") }, default);
        var current = await resolver.ResolveAsync([Select(caller), Select(updated)], default);
        Assert.Equal(["Other.Leaf", "Other.Mid", "Test.Main.Outer"], current.Functions.Select(f => f.Function.Name));
        Assert.Equal(updated.Baseline, current.Functions[0].Baseline);
        Assert.Equal("UDF_BASELINE_CHANGED", (await Assert.ThrowsAsync<AppException>(() => resolver.VerifyFrozenAsync(old, default))).Code);
        Assert.Equal("UDF_BASELINE_CHANGED", (await Assert.ThrowsAsync<AppException>(() =>
            resolver.ResolveAsync([Select(caller), Select(leaf)], default))).Code);
        var after = await exporter.PreviewAsync(Repository, null, default);
        Assert.Empty(after.Issues);
        Assert.NotEqual(before.Digest, after.Digest);
        Assert.Equal("UDF_EXPORT_CHANGED", (await Assert.ThrowsAsync<AppException>(() =>
            exporter.ExportAsync(Repository, before.Digest, true, true, null, () => Assert.Fail(), default))).Code);
        await store.DeleteAsync(updated.Id, updated.Baseline, default);
        var missing = Assert.Single((await exporter.PreviewAsync(Repository, null, default)).Issues);
        Assert.Equal("missingDependency", missing.Code);
        Assert.Equal("Other.Mid", missing.Name);
    }

    /// <summary>从本地声明进入远端精确包及其依赖, 缺包、内容变化、目录取消均不得产生成功的部分导出.</summary>
    [Fact]
    public async Task TransitivePackagesAreVerifiedAndBoundToPreview()
    {
        var dependency = new LocalUdfDependency("daxlib", "Lib", "2.0.0", "Lib.Use", new string('b', 64));
        var caller = await Save("Test.Main.Outer", dependency);
        var missing = Assert.Single((await exporter.PreviewAsync(Repository, null, default)).Issues);
        Assert.Equal("externalMissing", missing.Code);
        Assert.Contains("Base 1.0.0", missing.Detail);
        packages.LeafHash = new string('a', 64);
        var preview = await exporter.PreviewAsync(Repository, null, default);
        Assert.Empty(preview.Issues);
        var package = Assert.Single(preview.Packages);
        Assert.Equal(["Base", "Lib", "Test.Main"], package.InstallationOrder.Select(s => s.PackageId));
        Assert.Equal(["Base.One", "Lib.Use", "Test.Main.Outer"],
            (await resolver.ResolveAsync([Select(caller)], default)).Functions.Select(f => f.Function.Name));
        Assert.Contains("Base.One", package.IndexMarkdown);
        packages.LeafHash = new string('e', 64);
        Assert.Equal("UDF_EXPORT_CHANGED", (await Assert.ThrowsAsync<AppException>(() =>
            exporter.ExportAsync(Repository, preview.Digest, false, false, null, () => Assert.Fail(), default))).Code);
        Assert.False(File.Exists(Path.Combine(Repository, "functions.lock.json")));
        packages.Cancel = true;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => exporter.PreviewAsync(Repository, null, default));
        packages.Cancel = false;
        packages.ParentHash = new string('d', 64);
        Assert.Equal("externalChanged", Assert.Single((await exporter.PreviewAsync(Repository, null, default)).Issues).Code);
    }

    /// <summary>稳定版默认值不能左右已声明的多层精确预发行依赖. 显式排除时返回直接调用方.</summary>
    [Fact]
    public async Task RecursiveDeclarationsSupersedeDefaultsAndPreserveExplicitExclusions()
    {
        var leaf = await Save("Test.Main.Leaf", version: "1.0.0-beta");
        var mid = await Save("Test.Main.Mid", Local(leaf), "1.0.0-beta");
        await Save("Test.Main.Mid", version: "2.0.0");
        await Save("Test.Main.Outer", Local(mid));
        var plan = await exporter.PreviewAsync(Repository, new(UpgradeStable: true), default);
        Assert.Empty(plan.Issues);
        var package = Assert.Single(plan.Packages);
        Assert.Equal(["Test.Main.Leaf", "Test.Main.Mid", "Test.Main.Outer"], package.Functions.Select(f => f.Name));
        Assert.Equal(2, package.Candidates.Count(row => row.AutoIncluded && row.Version == "1.0.0-beta"));
        var excluded = new LocalUdfExportOptions(Choices: [new("Test.Main", "Test.Main.Leaf", "")]);
        var issue = Assert.Single((await exporter.PreviewAsync(Repository, excluded, default)).Issues);
        Assert.Equal("excluded", issue.Code);
        Assert.Equal("Test.Main.Mid", issue.Name);
    }

    /// <summary>不同版本的默认选择可以形成表面循环. 真正参与解析的是根所要求的版本, 不保留另一版本的依赖.</summary>
    [Fact]
    public async Task ReplacedDefaultsCannotIntroducePhantomCycles()
    {
        var a = await Save("Test.Main.A");
        var b = await Save("Test.Main.B");
        var current = await Save("Test.Main.A", Local(b), "2.0.0");
        await Save("Test.Main.B", Local(a), "2.0.0");
        await Save("Test.Main.C", Local(current));
        var plan = await exporter.PreviewAsync(Repository, null, default);
        Assert.Empty(plan.Issues);
        var members = Assert.Single(plan.Packages).Functions;
        Assert.Equal(["Test.Main.B", "Test.Main.A", "Test.Main.C"], members.Select(f => f.Name));
        Assert.Equal(["1.0.0", "2.0.0", "1.0.0"], members.Select(f => f.Version));
    }

    /// <summary>生成真实 TOM 可解析的函数并写入临时库, 绑定指定精确依赖.</summary>
    private Task<LocalUdfEntry> Save(string name, LocalUdfDependency? dependency = null, string version = "1.0.0")
    {
        var body = dependency is null ? "1" : dependency.Function + " ()";
        return store.CreateAsync(new(1, name, version, $"""function '{name}' = () => {body}""", "",
            dependency is null ? [] : [dependency]), default);
    }

    /// <summary>按存储观察建立显式选择.</summary>
    private static UdfSelection Select(LocalUdfEntry entry) =>
        new("local", entry.Id, entry.Definition.Version, [entry.Definition.Name], entry.Baseline);

    /// <summary>为指定版本建立真实本地依赖.</summary>
    private static LocalUdfDependency Local(LocalUdfEntry entry) =>
        new("local", entry.Id, entry.Definition.Version, entry.Definition.Name, entry.Baseline);

    /// <summary>只允许按精确身份读取, 搜索、升级或其他来源访问直接失败.</summary>
    private sealed class Packages : IUdfPackageProvider
    {
        internal string? LeafHash { get; set; }
        internal string ParentHash { get; set; } = new('b', 64);
        internal bool Cancel { get; set; }
        public Task<IReadOnlyList<UdfPackageSummary>> SearchAsync(string query, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<IReadOnlyList<string>> GetVersionsAsync(string packageId, CancellationToken cancellationToken) => throw new NotSupportedException();

        /// <summary>返回指定的有向依赖, 叶子可模拟缺失、更新或读取取消.</summary>
        public Task<UdfPackage> GetAsync(string packageId, string version, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (Cancel) throw new OperationCanceledException();
            var parent = packageId == "Lib" && version == "2.0.0";
            if (!parent && (packageId != "Base" || version != "1.0.0" || LeafHash is null))
                throw new AppException("UDF_PACKAGE_MISSING", "测试目录缺少指定版本");
            return Task.FromResult(new UdfPackage(packageId, version, parent ? ParentHash : LeafHash!, "", "",
                new Dictionary<string, string> { ["LICENSE"] = "test license" }, parent ? [new("Base", "1.0.0")] : [],
                [new(parent ? "Lib.Use" : "Base.One", parent ? "() => Base.One ()" : "() => 1", "", new Dictionary<string, string>())],
                DateTimeOffset.UnixEpoch));
        }
    }

    /// <summary>只回收本组测试创建的临时文件.</summary>
    public void Dispose() => Directory.Delete(root, true);
}
