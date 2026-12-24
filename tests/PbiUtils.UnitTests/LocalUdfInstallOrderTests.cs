// FilePath    : pbi-utils\tests\PbiUtils.UnitTests\LocalUdfInstallOrderTests.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 验证已解析的本地、远端依赖生成逐包安装顺序及公开锁清单的行为.

using System.Text;
using System.Text.Json.Nodes;
using PbiUtils.Application.Udf;
using PbiUtils.Core;
using PbiUtils.Infrastructure.Udf;
using Xunit;

namespace PbiUtils.UnitTests;

/// <summary>使用独立的内存快照验证包级归并、安装先后、来源隔离和公开边界.</summary>
public sealed class LocalUdfInstallOrderTests
{
    private const string Custom = "source:0123456789abcdef0123456789abcdef";

    /// <summary>安装整包包含同包其他成员的前提. 只导出调用方时, 只列实际需要的包外函数.</summary>
    [Fact]
    public void WholePackageUsesManifestVersionAndIncludesOtherMembersDependencies()
    {
        var helper = Entry("Other.Helper");
        var unquote = Entry("JPZ.Str.Unquote");
        var companion = Entry("JPZ.Str.Filter", Local(helper));
        var sentiment = Entry("JPZ.Color.Sentiment", Local(unquote));
        LocalUdfEntry[] entries = [sentiment, unquote, companion, helper];
        var issues = new List<LocalUdfExportIssue>();
        var orders = LocalUdfInstallOrder.Build(new() { ["JPZ.Color"] = "2.0.0", ["JPZ.Str"] = "3.0.0" },
            new() { ["JPZ.Color"] = [sentiment], ["JPZ.Str"] = [unquote, companion] }, entries, new([], []), issues, default);
        Assert.Empty(issues);
        var color = orders["JPZ.Color"];
        Assert.Equal(["1.0.0", "3.0.0", "2.0.0"], color.Select(s => s.Version));
        Assert.Null(color[0].PackageId);
        Assert.Equal("Other.Helper", Assert.Single(color[0].Functions));
        Assert.Equal("JPZ.Str", color[1].PackageId);
        Assert.Equal("JPZ.Color", color[2].PackageId);
        Assert.Equal(["JPZ.Str.Unquote", "JPZ.Str.Filter"], color[1].Functions);
        Assert.Equal(["1.0.0", "3.0.0"], orders["JPZ.Str"].Select(s => s.Version));

        var single = LocalUdfInstallOrder.Build(new() { ["JPZ.Color"] = "2.0.0" }, new() { ["JPZ.Color"] = [sentiment] },
            entries, new([], []), issues, default)["JPZ.Color"];
        Assert.Empty(issues);
        Assert.Null(single[0].PackageId);
        Assert.Equal("JPZ.Str.Unquote", Assert.Single(single[0].Functions));
        Assert.Equal(["1.0.0", "2.0.0"], single.Select(s => s.Version));
    }

    /// <summary>远端同源包按清单递归, 菱形依赖只出现一次. 各目标仅列自己的实际调用及声明的整包前提.</summary>
    [Fact]
    public void RemoteClosureIncludesDeclaredPackagesAndSeparatesFunctionListsByTarget()
    {
        var one = Entry("A.Print", new LocalUdfDependency("daxlib", "Style", "1.0.0", "Style.One"));
        var two = Entry("B.Print", new LocalUdfDependency("daxlib", "Style", "1.0.0", "Style.Two"));
        var resolution = new UdfResolution(
            [Remote("Style", "Style.One", "Util.Base ()"), Remote("Style", "Style.Two", "1"), Remote("Util", "Util.Base", "1")],
            [Package("Style", ["Style.One", "Style.Two"], [new("Util", "1.0.0"), new("Base", "1.0.0")]),
             Package("Util", ["Util.Base"], [new("Base", "1.0.0")]), Package("Base", [], [])]);
        var issues = new List<LocalUdfExportIssue>();
        var orders = LocalUdfInstallOrder.Build(new() { ["A"] = "1.1.0", ["B"] = "1.2.0" },
            new() { ["A"] = [one], ["B"] = [two] }, [one, two], resolution, issues, default);
        Assert.Empty(issues);
        Assert.Equal(["Base", "Util", "Style", "A"], orders["A"].Select(s => s.PackageId));
        Assert.Empty(orders["A"][0].Functions);
        Assert.Equal("Util.Base", Assert.Single(orders["A"][1].Functions));
        Assert.Equal("Style.One", Assert.Single(orders["A"][2].Functions));
        Assert.Empty(orders["B"][1].Functions);
        Assert.Equal("Style.Two", Assert.Single(orders["B"][2].Functions));
    }

    /// <summary>没有函数循环也可能出现互为安装前提的包. 不返回误导用户的部分顺序.</summary>
    [Fact]
    public void OppositeEdgesBetweenDifferentMembersStillBlockPackageInstallation()
    {
        var a = Entry("A.Value");
        var b = Entry("B.Value");
        var useA = Entry("B.Read", Local(a));
        var useB = Entry("A.Read", Local(b));
        var issues = new List<LocalUdfExportIssue>();
        var orders = LocalUdfInstallOrder.Build(new() { ["A"] = "1.0.0", ["B"] = "1.0.0" },
            new() { ["A"] = [a, useB], ["B"] = [b, useA] }, [a, b, useA, useB], new([], []), issues, default);
        Assert.Contains(issues, i => i.Code == "packageCycle" && i.PackageId == "A" && i.Detail == "A → B → A");
        Assert.All(orders.Values, order => Assert.Empty(order));
    }

    /// <summary>同名的官方与第三方包能按来源区分, 两个无法公开区分的第三方来源不可混用.</summary>
    [Theory]
    [InlineData("daxlib", true)]
    [InlineData("source:fedcba9876543210fedcba9876543210", false)]
    public void PackageIdentityUsesActualSourceButOnlyPublishesItsKind(string source, bool distinguishable)
    {
        var entry = Entry("A.Read", new(Custom, "Data", "1.0.0", "Data.Read"), new(source, "Data", "1.0.0", "Data.Load"));
        var resolution = new UdfResolution([Remote("Data", "Data.Read", "1", Custom), Remote("Data", "Data.Load", "2", source)],
            [Package("Data", ["Data.Read"], [], Custom), Package("Data", ["Data.Load"], [], source)]);
        var issues = new List<LocalUdfExportIssue>();
        var order = LocalUdfInstallOrder.Build(new() { ["A"] = "1.0.0" }, new() { ["A"] = [entry] },
            [entry], resolution, issues, default)["A"];
        if (distinguishable)
        {
            Assert.Empty(issues);
            Assert.Equal(["custom", "daxlib", "local"], order.Select(s => s.Source));
            Assert.Equal(["Data.Read", "Data.Load", "A.Read"], order.SelectMany(s => s.Functions));
        }
        else
        {
            Assert.Empty(order);
            Assert.Equal("conflict", Assert.Single(issues).Code);
        }
    }

    /// <summary>README 与锁使用同一份安装顺序. 可读取未含顺序的函数锁, 拒绝私有来源或伪造的末项.</summary>
    [Fact]
    public void PublicOrderRoundTripsWithoutPrivateIdentifiers()
    {
        var helper = Entry("Other.Helper", new LocalUdfDependency(Custom, "Utils", "1.0.0", "Utils.One"));
        var entry = Entry("A.Read", Local(helper));
        var resolution = new UdfResolution([Remote("Utils", "Utils.One", "1", Custom)], [Package("Utils", ["Utils.One"], [], Custom)]);
        var issues = new List<LocalUdfExportIssue>();
        var order = LocalUdfInstallOrder.Build(new() { ["A"] = "2.0.0" }, new() { ["A"] = [entry] },
            [entry, helper], resolution, issues, default)["A"];
        Assert.Empty(issues);
        var selection = new LocalUdfExportSelection([], [entry], entry.Definition.Dependencies) { InstallationOrder = order };
        var readme = LocalUdfExportIndex.Build(new("A", "2.0.0", "简介", []), selection, null, null,
            new Dictionary<string, string> { ["A.Read"] = entry.Definition.Version }).Markdown;
        Assert.Contains("1. `Utils.One@1.0.0`", readme);
        Assert.Contains("2. `Other.Helper@1.0.0`", readme);
        Assert.Contains("3. `A.Read@1.0.0`", readme);
        Assert.DoesNotContain(" @ ", readme);
        Assert.DoesNotContain(Custom, readme);
        var bytes = new LocalUdfExportLock(1, "A", [LocalUdfExportLock.Member(entry)], order).Serialize();
        Assert.DoesNotContain(Custom, Encoding.UTF8.GetString(bytes));
        Assert.DoesNotContain(helper.Id, Encoding.UTF8.GetString(bytes));
        var saved = LocalUdfExportLock.Read("A", bytes)!;
        Assert.Equal(["custom", "local", "local"], saved.InstallationOrder!.Select(s => s.Source));

        var json = JsonNode.Parse(bytes)!.AsObject();
        json["installationOrder"]![0]!["source"] = Custom;
        Assert.Equal("UDF_EXPORT_LOCK", Assert.Throws<AppException>(() =>
            LocalUdfExportLock.Read("A", Encoding.UTF8.GetBytes(json.ToJsonString()))).Code);
        json["installationOrder"]![0]!["source"] = "custom";
        json["installationOrder"]![2]!["packageId"] = "Fake";
        Assert.Equal("UDF_EXPORT_LOCK", Assert.Throws<AppException>(() =>
            LocalUdfExportLock.Read("A", Encoding.UTF8.GetBytes(json.ToJsonString()))).Code);
        json.Remove("installationOrder");
        Assert.Null(LocalUdfExportLock.Read("A", Encoding.UTF8.GetBytes(json.ToJsonString()))!.InstallationOrder);
    }

    /// <summary>即使尚未枚举目标也要传播用户取消, 不生成空成功.</summary>
    [Fact]
    public void CancellationPreventsEmptySuccess() =>
        Assert.ThrowsAny<OperationCanceledException>(() => LocalUdfInstallOrder.Build([], [], [], new([], []), [], new(true)));

    /// <summary>按名称和声明构造只在当前测试存在的已解析本地条目.</summary>
    private static LocalUdfEntry Entry(string name, params LocalUdfDependency[] dependencies) =>
        new(Guid.NewGuid().ToString("N"), new string('a', 64), new(1, name, "1.0.0", $"function '{name}' = () => 1", "", dependencies))
        { Function = new(name, "1", "", new Dictionary<string, string>()) };

    /// <summary>使用原条目的身份和精确版本建立本地引用.</summary>
    private static LocalUdfDependency Local(LocalUdfEntry entry) =>
        new("local", entry.Id, entry.Definition.Version, entry.Definition.Name, entry.Baseline);

    /// <summary>按给定的包和函数调用构造已解析的远端节点.</summary>
    private static ResolvedUdfFunction Remote(string id, string name, string expression, string source = "daxlib") =>
        new(new(name, expression, "", new Dictionary<string, string>()), source, id, "1.0.0", new string('b', 64), true);

    /// <summary>创建包含实际函数子集和清单级依赖的内存包锁.</summary>
    private static UdfPackageLock Package(string id, string[] functions, UdfPackageDependency[] dependencies, string source = "daxlib") =>
        new(id, "1.0.0", new string('b', 64), true, [], functions, new Dictionary<string, string>(), dependencies, source);
}
