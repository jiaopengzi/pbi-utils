// FilePath    : pbi-utils\tests\PbiUtils.UnitTests\LocalDateTableDeletionTests.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 验证自动日期表专用操作的精确范围、关系保护和整批拒绝.

using System.Text.Json;
using PbiUtils.Application.Models.Editing;
using PbiUtils.Core;
using PbiUtils.Infrastructure.Models;
using TOM = Microsoft.AnalysisServices.Tabular;
using Xunit;

namespace PbiUtils.UnitTests;

public sealed class LocalDateTableDeletionTests
{
    private const string First = "LocalDateTable_一";
    private const string Second = "LocalDateTable_二";

    /// <summary>仅移除精确目标, 保留业务列、关联变体和模板, 并验证 TMDL 回读.</summary>
    [Fact]
    public void ExactSelectionPreservesOtherBindingsAndRoundTrips()
    {
        using var db = Create();
        var model = db.Model;
        var column = model.Tables["Events"].Columns["Start"];
        var other = model.Tables["Events"].Columns["End"].Variations.Single();
        var template = model.Tables["DateTableTemplate_原样"];
        Assert.Equal(First, ModelSnapshotMapper.Map(db).Relationships.Single(link => link.Name == "Start").LocalDateVariationTable);
        Assert.Equal("TABLE_REFERENCED", Assert.Throws<AppException>(() => ModelMutation.Apply(db, Request(First) with { Operation = "table.deleteBatch" })).Code);
        ModelMutation.Apply(db, Request(First.ToUpperInvariant()));
        Assert.Same(column, model.Tables["Events"].Columns["Start"]);
        Assert.Empty(column.Variations);
        Assert.Same(other, model.Tables["Events"].Columns["End"].Variations.Single());
        Assert.Same(template, model.Tables[template.Name]);
        Assert.Equal(Second, Assert.Single(model.Relationships).ToTable.Name);
        var folder = Path.Combine(Path.GetTempPath(), "local-dates-" + Guid.NewGuid().ToString("N"));
        try
        {
            TOM.TmdlSerializer.SerializeDatabaseToFolder(db, folder);
            using var saved = TOM.TmdlSerializer.DeserializeDatabaseFromFolder(folder);
            Assert.Null(saved.Model.Tables.Find(First));
            Assert.Empty(saved.Model.Tables["Events"].Columns["Start"].Variations);
            Assert.Equal(Second, Assert.Single(saved.Model.Tables["Events"].Columns["End"].Variations).DefaultHierarchy.Table.Name);
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
    }

    /// <summary>名单混入普通表、模板或空后缀时先拒绝整批, 不解除任何绑定.</summary>
    [Theory]
    [InlineData("Events")]
    [InlineData("DateTableTemplate_原样")]
    [InlineData("LocalDateTable_")]
    public void InvalidTargetRejectsEntireBatch(string invalid)
    {
        using var db = Create();
        var before = TOM.JsonSerializer.SerializeDatabase(db);
        Assert.Equal("VALIDATION_ERROR", Assert.Throws<AppException>(() => ModelMutation.Apply(db, Request(First, invalid))).Code);
        Assert.Equal(before, TOM.JsonSerializer.SerializeDatabase(db));
    }

    /// <summary>同时清理默认列与默认层级目标, 保留指向业务日期列的语言绑定.</summary>
    [Fact]
    public void WholeBatchPreservesBusinessLanguageMetadata()
    {
        using var db = Create();
        var model = db.Model;
        var variation = model.Tables["Events"].Columns["Start"].Variations.Single();
        variation.DefaultHierarchy = null!;
        variation.DefaultColumn = model.Tables[First].Columns["Day"];
        const string content = """{"Entities":{"events":{"Definition":{"Binding":{"ConceptualEntity":"Events","ConceptualProperty":"Start"}}}}}""";
        model.Cultures.Add(new TOM.Culture
        {
            Name = "zh-CN",
            LinguisticMetadata = new TOM.LinguisticMetadata { ContentType = TOM.ContentType.Json, Content = content }
        });
        ModelMutation.Apply(db, Request(First, Second));
        Assert.Empty(model.Relationships);
        Assert.Equal(2, model.Tables.Count);
        Assert.All(model.Tables["Events"].Columns, column => Assert.Empty(column.Variations));
        Assert.Equal(content, model.Cultures.Single().LinguisticMetadata.Content);
    }

    /// <summary>完全无关系的日期表仍可清理, 另一张日期表及其绑定不变.</summary>
    [Fact]
    public void OrphanCanBeRemovedWithoutTouchingAnotherCompanion()
    {
        using var db = Create();
        var model = db.Model;
        Unlink(model, "Start");
        var retained = model.Tables["Events"].Columns["End"].Variations.Single();
        ModelMutation.Apply(db, Request(First));
        Assert.Null(model.Tables.Find(First));
        Assert.Same(retained.Relationship, Assert.Single(model.Relationships));
        Assert.Same(retained, model.Tables["Events"].Columns["End"].Variations.Single());
    }

    /// <summary>没有配套日期变体的关系, 包括非活动关系, 任一端均须阻止整批删除并给出两端字段.</summary>
    [Theory]
    [InlineData(false, true)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(true, false)]
    public void IndependentRelationshipRejectsEntireBatch(bool reverse, bool active)
    {
        using var db = Create();
        var model = db.Model;
        Unlink(model, "Start");
        Unlink(model, "End");
        var day = model.Tables[Second].Columns["Day"];
        var end = model.Tables["Events"].Columns["End"];
        model.Relationships.Add(new TOM.SingleColumnRelationship
        {
            Name = "Manual",
            FromColumn = reverse ? day : end,
            ToColumn = reverse ? end : day,
            IsActive = active
        });
        var before = TOM.JsonSerializer.SerializeDatabase(db);
        var error = Assert.Throws<AppException>(() => ModelMutation.Apply(db, Request(First, Second.ToUpperInvariant())));
        Assert.Equal("TABLE_REFERENCED", error.Code);
        Assert.Contains("Events[End]", error.Message);
        Assert.Contains($"{Second}[Day]", error.Message);
        Assert.Equal(before, TOM.JsonSerializer.SerializeDatabase(db));
    }

    /// <summary>同一目标另有独立关系时, 连同配套关系、变体和其他入选目标原样保留.</summary>
    [Fact]
    public void IndependentLinkProtectsCompanionAndWholeBatch()
    {
        using var db = Create();
        var model = db.Model;
        model.Relationships.Add(new TOM.SingleColumnRelationship
        {
            Name = "Independent",
            FromColumn = model.Tables["Events"].Columns["End"],
            ToColumn = model.Tables[First].Columns["Day"],
            IsActive = false
        });
        var snapshot = ModelSnapshotMapper.Map(db);
        Assert.Equal(First, snapshot.Relationships.Single(link => link.Name == "Start").LocalDateVariationTable);
        Assert.Null(snapshot.Relationships.Single(link => link.Name == "Independent").LocalDateVariationTable);
        var before = TOM.JsonSerializer.SerializeDatabase(db);
        var error = Assert.Throws<AppException>(() => ModelMutation.Apply(db, Request(First, Second)));
        Assert.Equal("TABLE_REFERENCED", error.Code);
        Assert.Contains("Events[End]", error.Message);
        Assert.DoesNotContain("Events[Start]", error.Message);
        Assert.Equal(before, TOM.JsonSerializer.SerializeDatabase(db));
    }

    /// <summary>没有配套关系但默认层级仍精确指向目标时, 解除变体且保留业务列.</summary>
    [Fact]
    public void DirectVariationWithoutRelationshipIsDetached()
    {
        using var db = Create();
        var model = db.Model;
        var variation = model.Tables["Events"].Columns["Start"].Variations.Single();
        variation.Relationship = null!;
        model.Relationships.Remove(model.Relationships["Start"]);
        ModelMutation.Apply(db, Request(First));
        Assert.Empty(model.Tables["Events"].Columns["Start"].Variations);
        Assert.Equal(Second, Assert.Single(model.Relationships).ToTable.Name);
    }

    /// <summary>同一张业务表的不同列、另一层级或共用关系的无关变体都不能取得解绑权限.</summary>
    [Theory]
    [InlineData("column")]
    [InlineData("hierarchy")]
    [InlineData("shared")]
    public void AmbiguousVariationNeverAuthorizesRemoval(string mismatch)
    {
        using var db = Create();
        var model = db.Model;
        var events = model.Tables["Events"];
        var link = (TOM.SingleColumnRelationship)model.Relationships["Start"];
        if (mismatch == "column") link.FromColumn = events.Columns["End"];
        else if (mismatch == "hierarchy") events.Columns["Start"].Variations.Single().DefaultHierarchy = model.Tables[Second].Hierarchies.Single();
        else events.Columns["End"].Variations.Single().Relationship = link;
        Assert.Null(ModelSnapshotMapper.Map(db).Relationships.Single(item => item.Name == "Start").LocalDateVariationTable);
        var before = TOM.JsonSerializer.SerializeDatabase(db);
        Assert.Equal("TABLE_REFERENCED", Assert.Throws<AppException>(() => ModelMutation.Apply(db, Request(First))).Code);
        Assert.Equal(before, TOM.JsonSerializer.SerializeDatabase(db));
    }

    /// <summary>反向且非活动的配套关系仍按实际端点匹配, 与关系名称或方向无关.</summary>
    [Fact]
    public void ReversedCompanionMatchesExactSourceColumn()
    {
        using var db = Create();
        var model = db.Model;
        var variation = model.Tables["Events"].Columns["Start"].Variations.Single();
        var link = new TOM.SingleColumnRelationship
        {
            Name = "Reversed",
            FromColumn = model.Tables[First].Columns["Day"],
            ToColumn = variation.Column,
            IsActive = false
        };
        model.Relationships.Add(link);
        variation.Relationship = link;
        model.Relationships.Remove(model.Relationships["Start"]);
        Assert.Equal(First, ModelSnapshotMapper.Map(db).Relationships.Single(item => item.Name == "Reversed").LocalDateVariationTable);
        ModelMutation.Apply(db, Request(First));
        Assert.Equal(Second, Assert.Single(model.Relationships).ToTable.Name);
    }

    /// <summary>两端均为日期表时不猜测归属. 自关联也不可随清理移除.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DateToDateRelationshipsAreIndependent(bool self)
    {
        using var db = Create();
        var model = db.Model;
        model.Tables["Events"].Name = "LocalDateTable_source";
        if (self)
        {
            var source = new TOM.DataColumn { Name = "Source", DataType = TOM.DataType.DateTime, SourceColumn = "Source" };
            model.Tables[First].Columns.Add(source);
            var link = (TOM.SingleColumnRelationship)model.Relationships["Start"];
            model.Tables["LocalDateTable_source"].Columns["Start"].Variations.Clear();
            link.FromColumn = source;
            source.Variations.Add(new TOM.Variation { Name = "Self", Relationship = link, DefaultHierarchy = model.Tables[First].Hierarchies.Single() });
        }
        Assert.Null(ModelSnapshotMapper.Map(db).Relationships.Single(item => item.Name == "Start").LocalDateVariationTable);
        var before = TOM.JsonSerializer.SerializeDatabase(db);
        Assert.Equal("TABLE_REFERENCED", Assert.Throws<AppException>(() => ModelMutation.Apply(db, Request(First))).Code);
        Assert.Equal(before, TOM.JsonSerializer.SerializeDatabase(db));
    }

    /// <summary>两个业务表分别拥有精确配套关系时, 保留两张业务表和列, 在同一操作解除两组变体.</summary>
    [Fact]
    public void MultipleBusinessSourcesMayShareAnExactTarget()
    {
        using var db = Create();
        var model = db.Model;
        var target = model.Tables[First];
        target.ShowAsVariationsOnly = false;
        var sales = new TOM.Table { Name = "Sales" };
        model.Tables.Add(sales);
        var date = new TOM.DataColumn { Name = "Date", SourceColumn = "Date", DataType = TOM.DataType.DateTime };
        sales.Columns.Add(date);
        var link = new TOM.SingleColumnRelationship { Name = "SalesDate", FromColumn = date, ToColumn = target.Columns["Day"] };
        model.Relationships.Add(link);
        date.Variations.Add(new TOM.Variation { Name = "SalesDate", Relationship = link, DefaultHierarchy = target.Hierarchies.Single() });
        Assert.Equal(2, ModelSnapshotMapper.Map(db).Relationships.Count(item => item.LocalDateVariationTable == First));
        ModelMutation.Apply(db, Request(First));
        Assert.Empty(model.Tables["Sales"].Columns["Date"].Variations);
        Assert.Empty(model.Tables["Events"].Columns["Start"].Variations);
        Assert.Equal(Second, Assert.Single(model.Relationships).ToTable.Name);
    }

    /// <summary>仅真实日期层级引用阻止解绑. 限定名、未限定名、转义、注释和不同列分别核验.</summary>
    [Theory]
    [InlineData("MAX ( 'O''Brien'[D]]ay].[Year] )", true)]
    [InlineData("MAX ( [D]]ay] /* comment */ . [Year] )", true)]
    [InlineData("MAX ( 'o''brien'[d]]AY] . [年] )", true)]
    [InlineData("MAX ( 'O''Brien'[D]]ay] )", false)]
    [InlineData("MAX ( Another[D]]ay].[Year] )", false)]
    [InlineData("MAX ( 'O''Brien'[End].[Year] )", false)]
    [InlineData("\"[D]]ay].[Year]\" // [D]]ay].[Year]", false)]
    public void DateHierarchyReferenceProtectsOnlyItsSource(string expression, bool blocked)
    {
        using var db = Create();
        var model = db.Model;
        var events = model.Tables["Events"];
        events.Name = "O'Brien";
        events.Columns["Start"].Name = "D]ay";
        model.Tables.Add(new TOM.Table { Name = "Another" });
        events.Measures.Add(new TOM.Measure { Name = "DateUse", Expression = expression });
        if (!blocked)
        {
            ModelMutation.Apply(db, Request(First));
            Assert.Empty(events.Columns["D]ay"].Variations);
            Assert.Equal(expression, events.Measures["DateUse"].Expression);
            return;
        }
        var before = TOM.JsonSerializer.SerializeDatabase(db);
        var error = Assert.Throws<AppException>(() => ModelMutation.Apply(db, Request(First)));
        Assert.Equal("TABLE_REFERENCED", error.Code);
        Assert.Contains(First, error.Message);
        Assert.Contains("DateUse", error.Message);
        Assert.Equal(before, TOM.JsonSerializer.SerializeDatabase(db));
    }

    /// <summary>第二张表仍有业务表达式或语言绑定时, 两张日期表、变体和关系均保持原样.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SurvivingBusinessReferenceBlocksUnrelatedBatch(bool linguistic)
    {
        using var db = Create();
        if (linguistic)
            db.Model.Cultures.Add(new TOM.Culture
            {
                Name = "zh-CN",
                LinguisticMetadata = new TOM.LinguisticMetadata
                {
                    ContentType = TOM.ContentType.Json,
                    Content = """{"Entities":{"date":{"Definition":{"Binding":{"ConceptualEntity":"LocalDateTable_二"}}}}}"""
                }
            });
        else db.Model.Tables["Events"].Measures.Add(new TOM.Measure { Name = "Count", Expression = $"COUNTROWS ( '{Second}' )" });
        var before = TOM.JsonSerializer.SerializeDatabase(db);
        Assert.Equal("TABLE_REFERENCED", Assert.Throws<AppException>(() => ModelMutation.Apply(db, Request(First, Second))).Code);
        Assert.Equal(before, TOM.JsonSerializer.SerializeDatabase(db));
    }

    /// <summary>模拟业务已自行解除指定日期列的变体与关系, 使对应日期表独立.</summary>
    private static void Unlink(TOM.Model model, string field)
    {
        model.Tables["Events"].Columns[field].Variations.Clear();
        model.Relationships.Remove(model.Relationships[field]);
        model.Tables[field == "Start" ? First : Second].ShowAsVariationsOnly = false;
    }

    /// <summary>构造两个业务日期列, 分别通过关系和同名默认变体引用各自隐藏日期层级.</summary>
    private static TOM.Database Create()
    {
        var db = new TOM.Database { Name = "Dates", ID = "Dates", CompatibilityLevel = 1600, Model = new TOM.Model() };
        var events = new TOM.Table { Name = "Events" };
        db.Model.Tables.Add(events);
        db.Model.Tables.Add(new TOM.Table { Name = "DateTableTemplate_原样", IsHidden = true });
        foreach (var (name, field) in new[] { (First, "Start"), (Second, "End") })
        {
            var dates = new TOM.Table { Name = name, IsHidden = true, ShowAsVariationsOnly = true };
            db.Model.Tables.Add(dates);
            var day = new TOM.DataColumn { Name = "Day", DataType = TOM.DataType.DateTime, SourceColumn = "Day" };
            dates.Columns.Add(day);
            var hierarchy = new TOM.Hierarchy { Name = "日期层次结构" };
            dates.Hierarchies.Add(hierarchy);
            hierarchy.Levels.Add(new TOM.Level { Name = "日", Column = day, Ordinal = 0 });
            var column = new TOM.DataColumn { Name = field, DataType = TOM.DataType.DateTime, SourceColumn = field };
            events.Columns.Add(column);
            var link = new TOM.SingleColumnRelationship { Name = field, FromColumn = column, ToColumn = day };
            db.Model.Relationships.Add(link);
            column.Variations.Add(new TOM.Variation { Name = "Variation", IsDefault = true, Relationship = link, DefaultHierarchy = hierarchy });
        }
        return db;
    }

    /// <summary>构造与三端相同的冻结名单, 跳过 UI 直接验证共享修改器的保护.</summary>
    private static ModelEditRequest Request(params string[] tables) => new("table.removeLocalDateTables", "tables", "items",
        JsonSerializer.Serialize(new TableDeleteBatch("p", "b", tables), JsonSerializerOptions.Web));
}
