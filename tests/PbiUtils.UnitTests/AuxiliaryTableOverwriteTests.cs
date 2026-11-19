// FilePath    : pbi-utils\tests\PbiUtils.UnitTests\AuxiliaryTableOverwriteTests.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 验证辅助项整批预检、显式原位覆盖、计算组优先级及绑定保护.

using PbiUtils.Core;
using PbiUtils.Infrastructure.Scaffolding.Templates;
using TOM = Microsoft.AnalysisServices.Tabular;
using Xunit;

namespace PbiUtils.UnitTests;

public sealed class AuxiliaryTableOverwriteTests
{
    /// <summary>旧兼容级别在创建任何对象前失败, 包括此前可新增的查询与组.</summary>
    [Fact]
    public void IncompatibleUnitLeavesEntireBatchUntouched()
    {
        using var database = Database(1490);
        var before = TOM.JsonSerializer.SerializeDatabase(database);
        var error = Assert.Throws<AppException>(() => ScaffoldTemplateQueryWriter.Apply(database.Model,
            ["Hour24", "TypeDetails", "Unit"], false, allowOverwrite: true));
        Assert.Equal("CONFIGURATION_AUXILIARY_CONFLICT", error.Code);
        Assert.Equal(before, TOM.JsonSerializer.SerializeDatabase(database));
    }

    /// <summary>仅经确认才替换同名查询、表分区及计算项. 保留关系、列 lineage 和可复用成员, 删除旧列与计算项.</summary>
    [Fact]
    public void OverwritePreservesBindingsAndRemovesRetiredColumnsAndItems()
    {
        using var database = Database(1606);
        var model = database.Model;
        string[] selected = ["Hour24", "TypeDetails", "Unit"];
        ScaffoldTemplateQueryWriter.Apply(model, selected, false);
        var hour = model.Tables["Hour24"];
        var id = hour.Columns["ID"];
        var partition = hour.Partitions[0];
        var unit = model.Tables["Unit"];
        var item = unit.CalculationGroup.CalculationItems["万"];
        var expression = model.Expressions["TypeDetails"];
        id.LineageTag = Guid.NewGuid().ToString();
        var lineage = id.LineageTag;
        var calc = new TOM.CalculatedColumn { Name = "用户列", Expression = "1", DataType = TOM.DataType.Int64 };
        hour.Columns.Add(calc);
        var measure = new TOM.Measure { Name = "用户度量", Expression = "1" };
        hour.Measures.Add(measure);
        var fact = new TOM.Table { Name = "事实" };
        fact.Columns.Add(new TOM.DataColumn { Name = "ID", SourceColumn = "ID", DataType = TOM.DataType.Int64 });
        model.Tables.Add(fact);
        var relationship = new TOM.SingleColumnRelationship { Name = "绑定", FromColumn = fact.Columns["ID"], ToColumn = id };
        model.Relationships.Add(relationship);
        item.Expression = "123";
        var userItem = new TOM.CalculationItem { Name = "用户项", Ordinal = 4, Expression = "456" };
        unit.CalculationGroup.CalculationItems.Add(userItem);
        unit.CalculationGroup.Precedence = 17;
        expression.Expression = "123";
        ((TOM.MPartitionSource)partition.Source).Expression = "123";
        var error = Assert.Throws<AppException>(() => ScaffoldTemplateQueryWriter.Apply(model, selected, false, allowOverwrite: false));
        Assert.Equal("CONFIGURATION_AUXILIARY_REPLACEMENT_APPROVAL_REQUIRED", error.Code);
        Assert.Equal("123", item.Expression);
        ScaffoldTemplateQueryWriter.Apply(model, selected, false, new Dictionary<string, string> { ["Hour24"] = "业务" }, true);
        Assert.Same(id, relationship.ToColumn);
        Assert.Equal(lineage, id.LineageTag);
        Assert.Same(partition, hour.Partitions[0]);
        Assert.Equal("业务", partition.QueryGroup.Folder);
        Assert.NotEqual("123", ((TOM.MPartitionSource)partition.Source).Expression);
        Assert.Null(hour.Columns.Find("用户列"));
        Assert.Same(measure, hour.Measures["用户度量"]);
        Assert.Same(item, unit.CalculationGroup.CalculationItems["万"]);
        Assert.NotEqual("123", item.Expression);
        Assert.Null(unit.CalculationGroup.CalculationItems.Find("用户项"));
        Assert.Equal(17, unit.CalculationGroup.Precedence);
        Assert.Same(expression, model.Expressions["TypeDetails"]);
        Assert.NotEqual("123", expression.Expression);
    }

    /// <summary>同一批次可把旧表替换为命名查询、把旧查询加载为表. 仍被其他 M 查询引用时整批拒绝.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void OverwriteConvertsQueriesAndTablesTogether(bool hasDependent)
    {
        using var database = Database(1606);
        var model = database.Model;
        model.Tables.Add(new TOM.Table { Name = "TypeDetails" });
        model.Expressions.Add(new TOM.NamedExpression { Name = "Hour24", Kind = TOM.ExpressionKind.M, Expression = "42" });
        if (hasDependent) model.Expressions.Add(new TOM.NamedExpression { Name = "Business", Kind = TOM.ExpressionKind.M, Expression = "Hour24 + 1" });
        string[] selected = ["Hour24", "TypeDetails"];
        if (hasDependent)
        {
            var before = TOM.JsonSerializer.SerializeDatabase(database);
            var conflict = Assert.Throws<AppException>(() => ScaffoldTemplateQueryWriter.Apply(model, selected, false, allowOverwrite: true));
            Assert.Equal("CONFIGURATION_AUXILIARY_CONFLICT", conflict.Code);
            Assert.Equal(before, TOM.JsonSerializer.SerializeDatabase(database));
            return;
        }
        ScaffoldTemplateQueryWriter.Apply(model, selected, false, allowOverwrite: true);
        Assert.Null(model.Expressions.Find("Hour24"));
        Assert.Null(model.Tables.Find("TypeDetails"));
        Assert.IsType<TOM.MPartitionSource>(Assert.Single(model.Tables["Hour24"].Partitions).Source);
        Assert.Equal(TOM.ExpressionKind.M, model.Expressions["TypeDetails"].Kind);
    }

    /// <summary>最低支持级别可用, 与已有计算组或 DAX 变量同名表共存, 只启用计算组需要的模型属性.</summary>
    [Fact]
    public void UnitAvoidsExistingPrecedenceAndVariableNames()
    {
        using var database = Database(1500);
        var model = database.Model;
        model.Tables.Add(new TOM.Table { Name = "Result", CalculationGroup = new TOM.CalculationGroup { Precedence = 0 } });
        ScaffoldTemplateQueryWriter.Apply(model, ["Unit"], false, allowOverwrite: false);
        var unit = model.Tables["Unit"];
        Assert.Equal(1, unit.CalculationGroup.Precedence);
        Assert.Contains("Result1", unit.CalculationGroup.CalculationItems["万"].Expression, StringComparison.Ordinal);
        Assert.True(model.DiscourageImplicitMeasures);
        Assert.Empty(model.QueryGroups);
        Assert.Null(model.Annotations.Find("PBI_QueryOrder"));
        Assert.Equal(1500, database.CompatibilityLevel);
    }

    /// <summary>创建唯一的断开 TOM 模型, 调用方结束时释放.</summary>
    private static TOM.Database Database(int level) =>
        new() { Name = "test", CompatibilityLevel = level, Model = new TOM.Model { Name = "test" } };
}
