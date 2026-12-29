// FilePath    : pbi-utils\tests\PbiUtils.UnitTests\UdfReferenceScannerTests.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 验证标准内置调用不会成为伪 UDF 依赖, 未知名称与真实依赖仍失败关闭.

using PbiUtils.Application.Udf;
using PbiUtils.Core;
using PbiUtils.Infrastructure.Documentation;
using PbiUtils.Infrastructure.Udf;
using Xunit;

namespace PbiUtils.UnitTests;

/// <summary>通过真实扫描器与包依赖解析器复现批量选择, 不执行 DAX 或写入模型.</summary>
public sealed class UdfReferenceScannerTests
{
    /// <summary>双向核验随包 DAX 函数页与内置清单, 确保已收录函数既可检索又不会产生伪依赖.</summary>
    [Fact]
    public void BundledDaxFunctionsDoNotBecomeUdfDependencies()
    {
        // 表构造器使用花括号, DISTINCT 的列与表重载共用同一调用名.
        var names = DocumentationService.Bundled.Entries
            .Where(entry => entry.Language == "dax" && entry.Slug != "table-constructor")
            .Select(entry => entry.Slug is "distinct-function-dax" or "distinct-table-function-dax" ? "DISTINCT" : entry.Name)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var name in names)
            Assert.Empty(UdfReferenceScanner.References($"() => {name} ()"));

        // IN 是运算符, 没有独立的函数详情页. 其余内置调用应在目录中有对应的双语简介.
        using var resource = typeof(UdfDependencyResolver).Assembly.GetManifestResourceStream("PbiUtils.Dax.Builtins");
        Assert.NotNull(resource);
        using var reader = new StreamReader(resource);
        var builtins = reader.ReadToEnd().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        Assert.Empty(builtins.Except(names.Append("IN"), StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>微软明确列出的 INFO.VIEW 和相邻元数据函数均按完整名称识别, 大小写不影响结果.</summary>
    [Theory]
    [InlineData("INFO.VIEW.MEASURES")]
    [InlineData("info.view.columns")]
    [InlineData("INFO.VIEW.TABLES")]
    [InlineData("INFO.VIEW.RELATIONSHIPS")]
    [InlineData("INFO.ANNOTATIONS")]
    [InlineData("INFO.CALCDEPENDENCY")]
    [InlineData("INFO.CALCULATIONGROUPS")]
    [InlineData("INFO.CALCULATIONITEMS")]
    [InlineData("INFO.FUNCTIONS")]
    [InlineData("INFO.USERDEFINEDFUNCTIONS")]
    public void MetadataBuiltinsDoNotBecomeUdfDependencies(string name) =>
        Assert.Empty(UdfReferenceScanner.References("() => COUNTROWS(" + name + "())"));

    /// <summary>覆盖 DAXLib 的标准调用及微软仅在独立函数页列出的名称, 不依赖随包目录是否收录.</summary>
    /// <param name="name">需要按完整名称忽略大小写识别的内置函数.</param>
    [Theory]
    [InlineData("ALLSELECTEDAPPLY")]
    [InlineData("ALLSELECTEDREMOVE")]
    [InlineData("ALWAYSAPPLY")]
    [InlineData("BITAND")]
    [InlineData("BITLSHIFT")]
    [InlineData("BITOR")]
    [InlineData("BITRSHIFT")]
    [InlineData("COLUMNSTATISTICS")]
    [InlineData("CONTAINSSTRINGEXACT")]
    [InlineData("CONVERT")]
    [InlineData("CURRENTGROUP")]
    [InlineData("DATATABLE")]
    [InlineData("DATEADD")]
    [InlineData("DependOn")]
    [InlineData("DISTINCTCOUNTNOBLANK")]
    [InlineData("FILTERCLUSTER")]
    [InlineData("FIRSTNONBLANKVALUE")]
    [InlineData("GEOMEANX")]
    [InlineData("GROUPBY")]
    [InlineData("GROUPCROSSAPPLY")]
    [InlineData("GROUPCROSSAPPLYTABLE")]
    [InlineData("INDEX")]
    [InlineData("ISCROSSFILTERED")]
    [InlineData("ISDATETIME")]
    [InlineData("ISNUMERIC")]
    [InlineData("ISODD")]
    [InlineData("LASTNONBLANK")]
    [InlineData("LASTNONBLANKVALUE")]
    [InlineData("NAMEOF")]
    [InlineData("NONFILTER")]
    [InlineData("NORM.DIST")]
    [InlineData("NORM.S.DIST")]
    [InlineData("ORDERBY")]
    [InlineData("PERCENTILE.INC")]
    [InlineData("PERCENTILEX.EXC")]
    [InlineData("PERCENTILEX.INC")]
    [InlineData("RANK")]
    [InlineData("ROWNUMBER")]
    [InlineData("SAMPLEAXISWITHLOCALMINMAX")]
    [InlineData("SAMPLECARTESIANPOINTSBYCOVER")]
    [InlineData("SHADOWCLUSTER")]
    [InlineData("STDEV.S")]
    [InlineData("STDEVX.P")]
    [InlineData("STDEVX.S")]
    [InlineData("T.INV.2T")]
    [InlineData("TABLEOF")]
    [InlineData("TOCSV")]
    [InlineData("TOPNSKIP")]
    [InlineData("VAR.S")]
    [InlineData("WINDOW")]
    public void OtherDocumentedBuiltinsDoNotBecomeUdfDependencies(string name) =>
        Assert.Empty(UdfReferenceScanner.References("() => " + name + "(1)"));

    /// <summary>视觉计算的层级调用不产生依赖, 嵌套的自定义函数仍须解析.</summary>
    /// <param name="expression">使用不同层级和大小写的 DAX 表达式.</param>
    [Theory]
    [InlineData("Collapse ( Example.Amount (), ROWS )")]
    [InlineData("COLLAPSEALL ( Example.Amount (), ROWS )")]
    [InlineData("EXPAND ( Example.Amount (), COLUMNS )")]
    [InlineData("EXPANDALL ( Example.Amount (), COLUMNS )")]
    [InlineData("IF ( ISATLEVEL ( [Year] ), Example.Amount () )")]
    public void VisualCalculationsPreserveNestedUdfReferences(string expression) =>
        Assert.Equal(["Example.Amount"], UdfReferenceScanner.References("() => " + expression));

    /// <summary>未知的 INFO 和点分名称继续作为必须证明的依赖, 不按命名空间或内置名称前缀放行.</summary>
    [Theory]
    [InlineData("INFO.VIEW.MEASUREZ")]
    [InlineData("INFO.NOTAREALFUNCTION")]
    [InlineData("COLLAPSEX")]
    [InlineData("COLLAPSE.Custom")]
    [InlineData("TOPNSKIP.Custom")]
    [InlineData("GROUPCROSSAPPLYTABLEX")]
    [InlineData("NORM.Custom")]
    [InlineData("ISUNKNOWN")]
    [InlineData("Example.Library.Helper")]
    public void UnknownNamesRemainDependencies(string name) =>
        Assert.Equal([name], UdfReferenceScanner.References("() => " + name + "()"));

    /// <summary>字符串、转义引用、行注释及块注释均不能制造未知依赖.</summary>
    [Fact]
    public void IgnoresNamesInLiteralsAndComments() =>
        Assert.Equal(["Example.Helper"], UdfReferenceScanner.References(
            "() => Example.Helper() + LEN(\"INFO.Unknown()\") + [Not.A.Function] // Unknown.Line()\n /* Unknown.Block() */"));

    /// <summary>批量选择同一包的多个元数据函数时, 原始定义保留且不生成伪依赖锁.</summary>
    [Fact]
    public async Task BatchSelectionResolvesMetadataFunctions()
    {
        var package = new UdfPackage("Example.Metadata", "1.0.0", new string('a', 64), "", "", new Dictionary<string, string>(), [],
            [new("Example.Metadata.Measures", "() => INFO.VIEW.MEASURES()", "", new Dictionary<string, string>()),
             new("Example.Metadata.Tables", "() => INFO.VIEW.TABLES()", "", new Dictionary<string, string>())], DateTimeOffset.UnixEpoch);
        var root = Path.Combine(Path.GetTempPath(), "pbi-udf-scanner-" + Guid.NewGuid().ToString("N"));
        var result = await new UdfDependencyResolver(new PackageProvider(package), new LocalUdfStore(root)).ResolveAsync(
            [new("daxlib", package.Id, package.Version, [.. package.Functions.Select(item => item.Name)])], default);
        Assert.Equal(package.Functions.Select(item => item.Expression), result.Functions.Select(item => item.Function.Expression));
        Assert.All(result.Functions, item => Assert.False(item.IsDependency));
        Assert.Empty(Assert.Single(result.Packages).DependencyFunctions);
        Assert.False(Directory.Exists(root));
    }

    /// <summary>只返回绑定的精确包, 未声明的读取和目录查询显式失败.</summary>
    private sealed class PackageProvider(UdfPackage package) : IUdfPackageProvider
    {
        public Task<IReadOnlyList<UdfPackageSummary>> SearchAsync(string query, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<IReadOnlyList<string>> GetVersionsAsync(string packageId, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<UdfPackage> GetAsync(string packageId, string version, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (packageId != package.Id || version != package.Version) throw new AppException("UDF_PACKAGE_MISSING", "测试包不存在");
            return Task.FromResult(package);
        }
    }
}
