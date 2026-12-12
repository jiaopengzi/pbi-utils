// FilePath    : pbi-utils\tests\PbiUtils.UnitTests\AuxiliaryTableOverwriteTests.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 验证辅助项整批预检、显式原位覆盖、计算组优先级及绑定保护.

using PbiUtils.Application.Calendar.TimeIntelligence;
using PbiUtils.Core;
using PbiUtils.Infrastructure.Models;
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
        model.Tables.Add(new TOM.Table { Name = "Result", CalculationGroup = new TOM.CalculationGroup { Precedence = 90 } });
        ScaffoldTemplateQueryWriter.Apply(model, ["Unit"], false, allowOverwrite: false);
        var unit = model.Tables["Unit"];
        Assert.Equal(91, unit.CalculationGroup.Precedence);
        Assert.Contains("Result1", unit.CalculationGroup.CalculationItems["万"].FormatStringDefinition.Expression, StringComparison.Ordinal);
        Assert.True(model.DiscourageImplicitMeasures);
        Assert.Empty(model.QueryGroups);
        Assert.Null(model.Annotations.Find("PBI_QueryOrder"));
        Assert.Equal(1500, database.CompatibilityLevel);
    }

    /// <summary>按同一批次生成两个计算组, 以真实日期列编译计算项, 保留覆写时仍被引用的计算列及优先级.</summary>
    [Fact]
    public void DwmqhyUsesActualDateKeyAndKeepsCalculatedColumnsOnOverwrite()
    {
        using var database = Database(1606);
        var model = database.Model;
        AddDateTable(model, "财务'Calendar", "营业Date", marked: false);
        model.Tables.Add(new TOM.Table { Name = "业务计算组", CalculationGroup = new TOM.CalculationGroup { Precedence = 60 } });
        var fact = new TOM.Table { Name = "事实" };
        model.Tables.Add(fact);
        var binding = new DwmqhyDate("财务'calendar", "营业date");
        ScaffoldTemplateQueryWriter.Apply(model, ["DWMQHY", "Unit"], false, allowOverwrite: false, dwmqhyDate: binding);

        var group = model.Tables["DWMQHY"];
        Assert.Equal(61, group.CalculationGroup.Precedence);
        Assert.Equal(3, model.Tables.Where(table => table.CalculationGroup is not null)
            .Select(table => table.CalculationGroup.Precedence).Distinct().Count());
        Assert.IsType<TOM.CalculationGroupSource>(Assert.Single(group.Partitions).Source);
        Assert.Equal(51, group.CalculationGroup.CalculationItems.Count);
        Assert.Contains("'财务''Calendar'[营业Date]", group.CalculationGroup.CalculationItems["YTD"].Expression, StringComparison.Ordinal);
        Assert.Null(model.Tables.Find("G03_P60_DWMQHY_Dim"));

        var category = Assert.IsType<TOM.CalculatedColumn>(group.Columns["比较类型"]);
        var categorySort = Assert.IsType<TOM.CalculatedColumn>(category.SortByColumn);
        Assert.True(categorySort.IsHidden);
        fact.Measures.Add(new TOM.Measure { Name = "业务度量", Expression = "MAX ( 'DWMQHY'[比较类型] )" });
        var originalExpression = category.Expression;
        category.Expression = "\"自定义\"";
        category.SortByColumn = null;
        group.CalculationGroup.Precedence = 65;
        ScaffoldTemplateQueryWriter.Apply(model, ["DWMQHY", "Unit"], false, allowOverwrite: true, dwmqhyDate: binding);

        Assert.Equal(65, group.CalculationGroup.Precedence);
        Assert.Same(category, group.Columns["比较类型"]);
        Assert.Same(categorySort, category.SortByColumn);
        Assert.Equal(originalExpression, category.Expression);
        Assert.Equal("MAX ( 'DWMQHY'[比较类型] )", fact.Measures["业务度量"].Expression);
    }

    /// <summary>没有固定默认列时不得猜测任何日期来源, 即使模型中只标记了一张日期表.</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void DwmqhyRequiresExplicitBindingWithoutDefault(int marked)
    {
        using var database = Database(1606);
        var model = database.Model;
        AddDateTable(model, "事实", "日期", marked: false);
        for (var index = 0; index < marked; index++)
            AddDateTable(model, $"日期表{index}", "营业日期");
        var before = TOM.JsonSerializer.SerializeDatabase(database);
        var error = Assert.Throws<AppException>(() => ScaffoldTemplateQueryWriter.Apply(model,
            ["TypeDetails", "Unit", "DWMQHY"], false, allowOverwrite: true));
        Assert.Equal("CONFIGURATION_AUXILIARY_CONFLICT", error.Code);
        Assert.Contains("日期表", error.Message, StringComparison.Ordinal);
        Assert.Equal(before, TOM.JsonSerializer.SerializeDatabase(database));
    }

    /// <summary>默认使用固定日期列, 仅在新建没有固定默认列时读取当次生成的真实日期键.</summary>
    [Theory]
    [InlineData(true, "'Calendar'[Dates]")]
    [InlineData(false, "'日期'[C00_Dates]")]
    public void DwmqhyUsesDefaultBeforeGeneratedCalendar(bool hasDefault, string reference)
    {
        using var database = Database(1606);
        var model = database.Model;
        if (hasDefault) AddDateTable(model, "Calendar", "Dates", marked: false);
        AddDateTable(model, "日期", "C00_Dates");
        ScaffoldTemplateQueryWriter.Apply(model, ["DWMQHY"], false, calendarTable: "日期");
        Assert.Contains(reference, model.Tables["DWMQHY"].CalculationGroup.CalculationItems["YTD"].Expression, StringComparison.Ordinal);
    }

    /// <summary>显式绑定不可用时整批拒绝, 不自动改用有效的默认列.</summary>
    [Theory]
    [InlineData("不存在", "Dates")]
    [InlineData("Calendar", "不存在")]
    [InlineData("Calendar", "代码")]
    [InlineData("自动日期", "Dates")]
    [InlineData("Unit", "Dates")]
    public void DwmqhyRejectsExplicitUnavailableDateBeforeWriting(string table, string column)
    {
        using var database = Database(1606);
        var model = database.Model;
        AddDateTable(model, "Calendar", "Dates");
        model.Tables["Calendar"].Columns.Add(new TOM.DataColumn { Name = "代码", SourceColumn = "代码", DataType = TOM.DataType.String });
        AddDateTable(model, "自动日期", "Dates", marked: false);
        model.Tables["自动日期"].ShowAsVariationsOnly = true;
        AddDateTable(model, "Unit", "Dates", marked: false);
        var before = TOM.JsonSerializer.SerializeDatabase(database);
        var error = Assert.Throws<AppException>(() => ScaffoldTemplateQueryWriter.Apply(model, ["DWMQHY", "Unit"], false,
            allowOverwrite: true, dwmqhyDate: new(table, column)));
        Assert.Equal("CONFIGURATION_AUXILIARY_CONFLICT", error.Code);
        Assert.Contains("所选日期表或日期列", error.Message, StringComparison.Ordinal);
        Assert.Equal(before, TOM.JsonSerializer.SerializeDatabase(database));
    }

    /// <summary>展示筛选与写入复核使用相同表类型, 普通隐藏日期表保持可选.</summary>
    [Fact]
    public void DateSelectionMetadataExcludesOnlyVariationsAndCalculationGroups()
    {
        using var database = Database(1606);
        var model = database.Model;
        AddDateTable(model, "隐藏日期", "Dates");
        model.Tables["隐藏日期"].IsHidden = true;
        AddDateTable(model, "自动日期", "Dates", marked: false);
        model.Tables["自动日期"].ShowAsVariationsOnly = true;
        model.Tables.Add(new TOM.Table { Name = "计算组", CalculationGroup = new TOM.CalculationGroup() });
        var flags = ModelSnapshotMapper.Map(database).Tables.ToDictionary(table => table.Name, table => table.ExcludeFromDateSelection);
        Assert.False(flags["隐藏日期"]);
        Assert.True(flags["自动日期"]);
        Assert.True(flags["计算组"]);
        Assert.Equal(0, ModelSnapshotMapper.Map(database).Tables.Single(table => table.Name == "计算组").CalculationGroupPrecedence);
    }

    /// <summary>先保留整批显式优先级和未选计算组, 随后为没有显式或原值的计算组分配空闲默认值.</summary>
    [Fact]
    public void NewDefaultPrecedenceSkipsExplicitAndUnselectedGroups()
    {
        using var database = Database(1606);
        var model = database.Model;
        AddDateTable(model, "Calendar", "Dates");
        model.Tables.Add(new TOM.Table { Name = "业务组", CalculationGroup = new TOM.CalculationGroup { Precedence = 61 } });
        ScaffoldTemplateQueryWriter.Apply(model, ["DWMQHY", "Unit"], false,
            calculationGroupPrecedences: new Dictionary<string, int> { ["Unit"] = 60 });

        Assert.Equal(60, model.Tables["Unit"].CalculationGroup.Precedence);
        Assert.Equal(61, model.Tables["业务组"].CalculationGroup.Precedence);
        Assert.Equal(62, model.Tables["DWMQHY"].CalculationGroup.Precedence);
    }

    /// <summary>碰撞时整批拒绝, 冲突对象包括未选计算组、无显式值的已选旧组和同批显式值.</summary>
    [Theory]
    [InlineData("outside")]
    [InlineData("retained")]
    [InlineData("explicit")]
    public void PrecedenceConflictLeavesEntireBatchUnchanged(string conflict)
    {
        using var database = Database(1606);
        var model = database.Model;
        AddDateTable(model, "Calendar", "Dates");
        model.Tables.Add(new TOM.Table { Name = "业务组", CalculationGroup = new TOM.CalculationGroup { Precedence = 17 } });
        ScaffoldTemplateQueryWriter.Apply(model, ["Unit"], false);
        Dictionary<string, int> input = conflict switch
        {
            "outside" => new() { ["Unit"] = 17 },
            "retained" => new() { ["DWMQHY"] = 90 },
            _ => new() { ["Unit"] = 3, ["DWMQHY"] = 3 }
        };
        var before = TOM.JsonSerializer.SerializeDatabase(database);
        var error = Assert.Throws<AppException>(() => ScaffoldTemplateQueryWriter.Apply(model, ["TypeDetails", "DWMQHY", "Unit"], false,
            allowOverwrite: true, calculationGroupPrecedences: input));
        Assert.Equal("CONFIGURATION_AUXILIARY_CONFLICT", error.Code);
        Assert.Contains("计算组优先级", error.Message, StringComparison.Ordinal);
        Assert.Equal(before, TOM.JsonSerializer.SerializeDatabase(database));
    }

    /// <summary>两个计算组可在同一次候选模型提交中交换最终优先级, 复用原对象和计算项.</summary>
    [Fact]
    public void PrecedenceSupportsNonnegativeInt32AndSwapsExistingGroups()
    {
        using var database = Database(1606);
        var model = database.Model;
        AddDateTable(model, "Calendar", "Dates");
        ScaffoldTemplateQueryWriter.Apply(model, ["Unit", "DWMQHY"], false,
            calculationGroupPrecedences: new Dictionary<string, int> { ["Unit"] = 0, ["DWMQHY"] = int.MaxValue });
        var unit = model.Tables["Unit"].CalculationGroup;
        var dwmqhy = model.Tables["DWMQHY"].CalculationGroup;
        Assert.Equal(0, unit.Precedence);
        Assert.Equal(int.MaxValue, dwmqhy.Precedence);
        var ac = dwmqhy.CalculationItems["AC"];

        ScaffoldTemplateQueryWriter.Apply(model, ["Unit", "DWMQHY"], false, allowOverwrite: true,
            calculationGroupPrecedences: new Dictionary<string, int> { ["Unit"] = int.MaxValue, ["DWMQHY"] = 0 });
        Assert.Same(unit, model.Tables["Unit"].CalculationGroup);
        Assert.Same(ac, dwmqhy.CalculationItems["AC"]);
        Assert.Equal(int.MaxValue, unit.Precedence);
        Assert.Equal(0, dwmqhy.Precedence);
    }

    /// <summary>明确提交的负数和离线无效的原值都不能进入整批候选. 可明确设置 0 修复原值.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NegativePrecedenceIsRejectedBeforeMutation(bool fromExisting)
    {
        using var database = Database(1606);
        var model = database.Model;
        ScaffoldTemplateQueryWriter.Apply(model, ["Unit"], false);
        if (fromExisting) model.Tables["Unit"].CalculationGroup.Precedence = -1;
        var requested = fromExisting ? null : new Dictionary<string, int> { ["Unit"] = -1 };
        var before = TOM.JsonSerializer.SerializeDatabase(database);
        var error = Assert.Throws<AppException>(() => ScaffoldTemplateQueryWriter.Apply(model, ["TypeDetails", "Unit"], false,
            allowOverwrite: true, calculationGroupPrecedences: requested));
        Assert.Equal("INVALID_SCAFFOLD_REQUEST", error.Code);
        Assert.Equal("计算组优先级必须大于或等于 0", error.Message);
        Assert.Equal(before, TOM.JsonSerializer.SerializeDatabase(database));

        ScaffoldTemplateQueryWriter.Apply(model, ["Unit"], false, allowOverwrite: true,
            calculationGroupPrecedences: new Dictionary<string, int> { ["Unit"] = 0 });
        Assert.Equal(0, model.Tables["Unit"].CalculationGroup.Precedence);
    }

    /// <summary>构造测试使用的已标记日期键或普通事实日期列.</summary>
    private static void AddDateTable(TOM.Model model, string name, string date, bool marked = true)
    {
        var table = new TOM.Table { Name = name, DataCategory = marked ? "Time" : null };
        table.Columns.Add(new TOM.DataColumn { Name = date, SourceColumn = date, DataType = TOM.DataType.DateTime, IsKey = marked });
        model.Tables.Add(table);
    }

    /// <summary>创建唯一的断开 TOM 模型, 调用方结束时释放.</summary>
    private static TOM.Database Database(int level) =>
        new() { Name = "test", CompatibilityLevel = level, Model = new TOM.Model { Name = "test" } };
}
