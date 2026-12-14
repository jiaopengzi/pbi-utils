// FilePath    : pbi-utils\tests\PbiUtils.UnitTests\CalculationGroupMeasureNameTests.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 验证计算组标记变更、共享分隔符和重复应用.

using PbiUtils.Application.Code.Dax;
using PbiUtils.Core;
using PbiUtils.Infrastructure.Scaffolding.Templates;
using Xunit;

namespace PbiUtils.UnitTests;

/// <summary>用实际标记与本次选择验证后缀变化, null 表示本次不改对应组.</summary>
public sealed class CalculationGroupMeasureNameTests
{
    /// <summary>按评审编号核对两组是否命中. 标记在任意完整段都有效, 业务后缀和原始顺序保留.</summary>
    [Theory]
    [InlineData(1, "产品数量.单位.D", true, true)]
    [InlineData(2, "产品数量.单位.Data", true, false)]
    [InlineData(3, "产品数量.单位.d", true, false)]
    [InlineData(4, "产品数量.单位.D.其他内容", true, true)]
    [InlineData(5, "产品数量.D.单位.其他内容", true, true)]
    [InlineData(6, "产品数量.单位成本.D", false, true)]
    [InlineData(7, "产品数量.D1.单位", true, false)]
    [InlineData(8, "产品数量.Data.D.单位", true, true)]
    [InlineData(9, "产品数量.单位.D.", true, true)]
    [InlineData(10, "产品数量.D_其他.单位", true, false)]
    [InlineData(11, "产品数量.D.其他内容.单位", true, true)]
    [InlineData(12, "产品数量.D其他.单位成本", false, false)]
    [InlineData(13, "产品数量.d.D.单位", true, true)]
    [InlineData(14, "产品数量.单位.其他内容.d", true, false)]
    [InlineData(15, "产品数量.D.单位", true, true)]
    public void ReviewMarkerCases(int number, string name, bool unit, bool period)
    {
        Assert.True(unit == DaxLiterals.HasMeasureMarker(name, ".单位"), $"#{number} Unit");
        Assert.True(period == DaxLiterals.HasMeasureMarker(name, ".D"), $"#{number} DWMQHY");
        Assert.Equal(name, CalculationGroupMeasureName.Update(name, ".单位", ".D", unit ? ".单位" : null, period ? ".D" : null));
    }

    /// <summary>显式尾点与非点开头标记保留字面含义, 已有完整标记时不把业务后缀识别为手改.</summary>
    [Fact]
    public void MatchCompleteSegments()
    {
        Assert.False(DaxLiterals.HasMeasureMarker("产品数量.单位.D", ".D."));
        Assert.True(DaxLiterals.HasMeasureMarker("产品数量.单位.D.", ".D."));
        Assert.True(DaxLiterals.HasMeasureMarker("金额_缩放值", "_缩放"));
        Assert.Empty(CalculationMarkerDifferences.Read(["产品数量.单位.D.", "毛利.单位.D.业务", "销售.单位.D.业务"], ".单位", ".D"));
    }

    /// <summary>读取显式边界公式的原标记和避让后的变量, 拒绝只给一侧补点的表达式.</summary>
    [Fact]
    public void ReadMarkerFromSearch()
    {
        Assert.Equal([".D"], DaxFormatter.MeasureNamePatterns("""SEARCH ( ".D", MeasureName, 1, 0 )"""));
        Assert.Equal([".~*?"], DaxFormatter.MeasureNamePatterns("""FIND ( ".~*?" & ".", MeasureName & ".", 1, 0 )"""));
        Assert.Equal([".D"], DaxFormatter.MeasureNamePatterns("""FIND ( ".D" & ".", MeasureName2 & ".", 1, 0 )"""));
        Assert.Empty(DaxFormatter.MeasureNamePatterns("""FIND ( ".D" & ".", MeasureName2, 1, 0 )"""));
        Assert.Empty(DaxFormatter.MeasureNamePatterns("""FIND ( ".D", MeasureName2 & ".", 1, 0 )"""));
    }

    /// <summary>同一段文字不能同时替换成两个不同的新标记, 防止覆盖相邻业务文字.</summary>
    [Fact]
    public void RejectOverlappingReplacements()
    {
        var error = Assert.Throws<AppException>(() => CalculationGroupMeasureName.Update("原名.单位.D.其他内容", ".单位.D", ".D", ".U", ".d"));
        Assert.Equal("CONFIGURATION_AUXILIARY_CONFLICT", error.Code);
    }

    /// <summary>核对 Desktop 手改后的单项、混合、多组及单组, 跳过配置一致或证据不足的名称.</summary>
    [Fact]
    public void DetectExternalChangesByGroup()
    {
        var differences = CalculationMarkerDifferences.Read(
            ["毛利.单位.D1D.", "销售额.单位.D1D.", "数量.单位.D3D.", "产品.单位变更.D2D.", "正常.单位.D2D.", "产品.单位", "普通.D2D.", "金额.%", "版本1.2.3"],
            ".单位", ".D2D.");
        Assert.Equal(3, differences.Count);
        Assert.Equal(2, differences.Single(item => item.Group == "DWMQHY" && item.Marker == ".D1D.").Measures.Count);
        Assert.Equal("数量.单位.D3D.", Assert.Single(differences.Single(item => item.Marker == ".D3D.").Measures));
        Assert.Equal(".单位变更", differences.Single(item => item.Group == "Unit").Marker);
        Assert.Empty(CalculationMarkerDifferences.Read(["普通.名称", "销售额.%"], ".单位", null));
        Assert.Equal(".缩放", Assert.Single(CalculationMarkerDifferences.Read(["毛利.缩放", "销售.缩放"], ".单位", null)).Marker);
        Assert.Equal(2, CalculationMarkerDifferences.Read(["毛利.折算.D1D.", "销售.折算.D1D."], ".单位", ".D2D.").Count);
        Assert.Empty(CalculationMarkerDifferences.Read(["毛利.单位.D..单位变更"], ".单位变更", ".D."));
    }

    /// <summary>既有名称及两组旧值作为输入, 验证本次结果和回读后再次应用均一致.</summary>
    [Theory]
    [InlineData("产品数量.单位.D.其他内容", ".单位", ".D", ".单位", ".D", "产品数量.单位.D.其他内容")]
    [InlineData("产品数量.D.单位.其他内容", ".单位", ".D", ".单位", ".D", "产品数量.D.单位.其他内容")]
    [InlineData("产品数量.单位.D.其他内容", ".单位", ".D", ".U.", ".d.", "产品数量.U.d.其他内容")]
    [InlineData("产品数量.D.单位.其他内容", ".单位", ".D", ".U", ".d", "产品数量.d.U.其他内容")]
    [InlineData("产品数量.Data.D.单位.其他内容", ".单位", ".D", null, ".d", "产品数量.Data.d.单位.其他内容")]
    [InlineData("产品数量.单位.D", ".单位", ".D", null, ".d", "产品数量.单位.d")]
    [InlineData("产品数量.单位.D", ".单位", ".D", ".单位", ".D", "产品数量.单位.D")]
    [InlineData("产品数量.单位.Data", ".单位", ".D", ".单位", ".D", "产品数量.单位.Data.D")]
    [InlineData("产品数量.单位成本.D", ".单位", ".D", ".单位", ".D", "产品数量.单位成本.单位.D")]
    [InlineData("产品.Data.d.金额", null, ".D", null, ".D", "产品.Data.d.金额.D")]
    [InlineData("产品.Data.金额", null, ".D", null, ".D", "产品.Data.金额.D")]
    [InlineData("毛利.单位.D.", ".单位", ".D.", ".单位变更", ".D.", "毛利.单位变更.D.")]
    [InlineData("毛利.单位.D..单位变更", ".单位变更", ".D.", ".单位变更", ".D.", "毛利.单位变更.D.")]
    [InlineData("毛利.单位.D..单位变更", ".单位变更", ".D.", ".单位", null, "毛利.单位.D.")]
    [InlineData("毛利.单位变更.D.", ".单位变更", ".D.", ".单位", null, "毛利.单位.D.")]
    [InlineData("毛利.单位.D.", ".单位", ".D.", null, ".Y.", "毛利.单位.Y.")]
    [InlineData("毛利.单位.D.Y.", ".单位", ".Y.", null, ".Y.", "毛利.单位.D.Y.")]
    [InlineData("毛利.单位.D..Y.", ".单位", ".Y.", null, ".Y.", "毛利.单位.Y.")]
    [InlineData("毛利.单位.D.", ".单位", ".D.", ".U.", ".P.", "毛利.U.P.")]
    [InlineData("毛利.U.P.", ".U.", ".P.", ".显示", null, "毛利.显示.P.")]
    [InlineData("毛利.D.", null, ".D.", ".单位", null, "毛利.单位.D.")]
    [InlineData("毛利.D..单位", ".单位", ".D.", ".单位", ".D.", "毛利.单位.D.")]
    [InlineData("毛利.单位", ".单位", null, ".单位变更", null, "毛利.单位变更")]
    [InlineData("版本1.2..含税.金额.USD.P.", ".USD", ".P.", ".元", ".T.", "版本1.2..含税.金额.元.T.")]
    [InlineData("原.单位.业务名称.单位.D.", ".单位", ".D.", null, ".P.", "原.单位.业务名称.单位.P.")]
    [InlineData("原.单位.业务名称", ".单位", ".D.", ".单位", null, "原.单位.业务名称")]
    [InlineData("订单.REVENUE", null, null, ".revenue", ".period", "订单.REVENUE.revenue.period")]
    [InlineData("毛利", null, null, ".单位", ".D.", "毛利.单位.D.")]
    public void ReplaceAndReapply(string original, string? oldUnit, string? oldPeriod, string? unit, string? period, string expected)
    {
        var next = CalculationGroupMeasureName.Update(original, oldUnit, oldPeriod, unit, period);
        Assert.Equal(expected, next);
        Assert.Equal(expected, CalculationGroupMeasureName.Update(next, unit ?? oldUnit, period ?? oldPeriod, unit, period));
    }
}
