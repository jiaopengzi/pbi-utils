// FilePath    : pbi-utils\tests\PbiUtils.UnitTests\ReportMeasureChangesTests.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 验证原模型度量定义变化、辅助表打标、期间换表和无法推断目标的删除边界.

using PbiUtils.Application.Calendar.TimeIntelligence;
using PbiUtils.Infrastructure.Calendar.TimeIntelligence;
using PbiUtils.Infrastructure.Models;
using PbiUtils.Infrastructure.Scaffolding.Templates;
using TOM = Microsoft.AnalysisServices.Tabular;
using Xunit;

namespace PbiUtils.UnitTests;

/// <summary>使用独立 TOM 夹具核对一次保存的最终变化, 不连接实际报表或引擎.</summary>
public sealed class ReportMeasureChangesTests
{
    /// <summary>非度量修改和提交前已撤销的度量编辑不产生更新.</summary>
    [Fact]
    public void UnrelatedChangesAndRevertedEditsDoNotTriggerUpdates()
    {
        using var db = Database();
        var before = ReportMeasureChanges.Capture(db.Model);
        ModelMutation.Apply(db, new("table.set", "Facts", "description", "table"));
        ModelMutation.Apply(db, new("measure.set", "Sales", "expression", "2", "Facts"));
        Assert.True(before.Compare(db.Model).Changed);
        ModelMutation.Apply(db, new("measure.set", "Sales", "expression", "1", "Facts"));
        var changes = before.Compare(db.Model);
        Assert.False(changes.Changed);
        Assert.Empty(changes.Renames);
        Assert.Empty(changes.Removed);
    }

    /// <summary>单独更改任一标量或已有子对象时都需要更新, 保留原报表绑定.</summary>
    [Theory]
    [InlineData("description")]
    [InlineData("folder")]
    [InlineData("format")]
    [InlineData("hidden")]
    [InlineData("category")]
    [InlineData("dynamic")]
    [InlineData("detail")]
    [InlineData("kpi")]
    [InlineData("annotation")]
    [InlineData("extended")]
    public void InPlaceChangesKeepTheBinding(string field)
    {
        using var db = Database();
        var sales = db.Model.Tables["Facts"].Measures["Sales"];
        sales.KPI = new TOM.KPI { TargetExpression = "1" };
        sales.DetailRowsDefinition = new TOM.DetailRowsDefinition { Expression = "{ 1 }" };
        if (field == "dynamic") sales.FormatStringDefinition = new TOM.FormatStringDefinition { Expression = "\"0\"" };
        sales.Annotations.Add(new TOM.Annotation { Name = "Owner", Value = "a" });
        var extra = new TOM.StringExtendedProperty { Name = "Extra", Value = "a" };
        sales.ExtendedProperties.Add(extra);
        var before = ReportMeasureChanges.Capture(db.Model);
        Assert.False(before.Compare(db.Model).Changed);
        switch (field)
        {
            case "description": sales.Description = "description"; break;
            case "folder": sales.DisplayFolder = "Financial"; break;
            case "format": sales.FormatString = "#,0"; break;
            case "hidden": sales.IsHidden = true; break;
            case "category": sales.DataCategory = "ImageUrl"; break;
            case "dynamic": sales.FormatStringDefinition.Expression = "\"0.0\""; break;
            case "detail": sales.DetailRowsDefinition.Expression = "{ 2 }"; break;
            case "kpi": sales.KPI.TargetExpression = "2"; break;
            case "annotation": sales.Annotations["Owner"].Value = "b"; break;
            case "extended": extra.Value = "b"; break;
            default: throw new ArgumentOutOfRangeException(nameof(field));
        }
        var changes = before.Compare(db.Model);
        Assert.True(changes.Changed);
        Assert.Empty(changes.Renames);
        Assert.Empty(changes.Removed);
    }

    /// <summary>调用实际辅助表打标入口, 没有血缘的原对象也能按旧名绑定最终名称.</summary>
    [Fact]
    public void GroupMarkersMapTheOriginalMeasureDirectlyToItsFinalName()
    {
        using var db = Database();
        var before = ReportMeasureChanges.Capture(db.Model);
        CalculationGroupMeasures.Tag(db.Model, new(TemplateQueries: ["Unit", "DWMQHY"],
            CalculationGroupBaseMeasures: new() { ["Unit"] = ["Sales"], ["DWMQHY"] = ["Sales"] }), default);
        var changes = before.Compare(db.Model);
        Assert.True(changes.Changed);
        Assert.Single(changes.Renames);
        Assert.Equal(new MeasureBinding("Facts", "Sales.单位.D"), changes.Renames[new("FACTS", "sales")]);
        Assert.Empty(changes.Removed);
    }

    /// <summary>同一批次内交换名称及仅改变大小写均按原身份解析, 不能级联替换.</summary>
    [Fact]
    public void SwapsAndCaseChangesRetainTheOriginalSpellings()
    {
        using var db = Database();
        var measures = db.Model.Tables["Facts"].Measures;
        var sales = measures["Sales"];
        var cost = new TOM.Measure { Name = "Cost", Expression = "1" };
        var qty = new TOM.Measure { Name = "Qty.D", Expression = "1" };
        measures.Add(cost);
        measures.Add(qty);
        var before = ReportMeasureChanges.Capture(db.Model);
        sales.Name = "Temporary";
        cost.Name = "Sales";
        sales.Name = "Cost";
        qty.Name = "Qty.d";
        var changes = before.Compare(db.Model);
        Assert.Equal(3, changes.Renames.Count);
        Assert.Equal(new MeasureBinding("Facts", "Cost"), changes.Renames[new("Facts", "Sales")]);
        Assert.Equal(new MeasureBinding("Facts", "Sales"), changes.Renames[new("Facts", "Cost")]);
        Assert.Equal(new MeasureBinding("Facts", "Qty.d"), changes.Renames[new("Facts", "Qty.D")]);
        Assert.Empty(changes.Removed);
    }

    /// <summary>实际时间智能输出换表后原对象已移除, 仅通过本轮两端唯一的血缘还原新表.</summary>
    [Fact]
    public void GeneratedPeriodMoveAndRemovalAreDistinct()
    {
        using var db = Database();
        var model = db.Model;
        model.Tables.Add(new TOM.Table { Name = "Dates" });
        model.Tables["Dates"].Columns.Add(new TOM.DataColumn { Name = "Dates", SourceColumn = "Dates", DataType = TOM.DataType.DateTime });
        var options = new ScaffoldPeriodOptions("Dates", "Dates", "Facts", ["Sales"], ["AC", "PD"]);
        ScaffoldPeriodMeasures.Apply(model, options, configuration: true);
        var outputs = ScaffoldPeriodMeasures.ReadOwned(model).ToDictionary(item => item.TemplateId, item => item.Measure.Name);
        var before = ReportMeasureChanges.Capture(model);
        ScaffoldPeriodMeasures.Apply(model, options with { MeasureTable = "Output", Templates = ["AC"] }, configuration: true, allowRemoval: true);
        var changes = before.Compare(model);
        Assert.True(changes.Changed);
        Assert.Single(changes.Renames);
        Assert.Equal(new MeasureBinding("Output", outputs["AC"]), changes.Renames[new("Facts", outputs["AC"])]);
        Assert.Equal(new MeasureBinding("Facts", outputs["PD"]), Assert.Single(changes.Removed));
    }

    /// <summary>旧侧或新侧存在相同血缘时, 不按相同表达式或名称相似程度猜测重建对象.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void DuplicateLineageOnEitherSideCannotAuthorizeAMove(bool duplicateBefore)
    {
        using var db = Database();
        var source = db.Model.Tables["Facts"].Measures;
        var output = db.Model.Tables["Output"].Measures;
        var other = new TOM.Measure { Name = "Other", Expression = "1", LineageTag = "shared" };
        source["Sales"].LineageTag = "shared";
        if (duplicateBefore) output.Add(other);
        var before = ReportMeasureChanges.Capture(db.Model);
        source.Remove(source["Sales"]);
        if (duplicateBefore) output.Remove(other);
        else source.Add(other);
        output.Add(new TOM.Measure { Name = "New sales", Expression = "1", LineageTag = "shared" });
        var changes = before.Compare(db.Model);
        Assert.True(changes.Changed);
        Assert.Empty(changes.Renames);
        Assert.Contains(new MeasureBinding("Facts", "Sales"), changes.Removed);
    }

    /// <summary>同表同名重建仍能解析, 新增只触发更新. 整表删除时单列出该表原绑定.</summary>
    [Fact]
    public void RecreatedBindingIsNotOrphanedAndTableDeletionIsDetected()
    {
        using var db = Database();
        var model = db.Model;
        var measures = model.Tables["Facts"].Measures;
        var before = ReportMeasureChanges.Capture(model);
        measures.Remove(measures["Sales"]);
        measures.Add(new TOM.Measure { Name = "Sales", Expression = "2" });
        var rebuilt = before.Compare(model);
        Assert.True(rebuilt.Changed);
        Assert.Empty(rebuilt.Renames);
        Assert.Empty(rebuilt.Removed);
        var next = ReportMeasureChanges.Capture(model);
        model.Tables["Output"].Measures.Add(new TOM.Measure { Name = "New", Expression = "2" });
        Assert.True(next.Compare(model).Changed);
        model.Tables.Remove(model.Tables["Facts"]);
        var removed = next.Compare(model);
        Assert.Equal(new MeasureBinding("Facts", "Sales"), Assert.Single(removed.Removed));
        Assert.Empty(removed.Renames);
    }

    /// <summary>返回不带预设血缘的测试模型, 供调用方独占并释放.</summary>
    private static TOM.Database Database()
    {
        var db = new TOM.Database { Name = "Report", CompatibilityLevel = 1702, Model = new TOM.Model() };
        db.Model.Tables.Add(new TOM.Table { Name = "Facts" });
        db.Model.Tables.Add(new TOM.Table { Name = "Output" });
        db.Model.Tables["Facts"].Measures.Add(new TOM.Measure { Name = "Sales", Expression = "1" });
        return db;
    }
}
