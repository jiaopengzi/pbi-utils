// FilePath    : pbi-utils\tests\PbiUtils.UnitTests\CalendarCurrentFunctionSafetyTests.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 验证固定日期函数的当前绑定安全验证、重复配置和用户名称保护.

using PbiUtils.Infrastructure.Models.Pbip;
using PbiUtils.Application.Models;
using PbiUtils.Infrastructure.Models.Configuration;
using PbiUtils.Infrastructure.Models;
using PbiUtils.Infrastructure.Calendar;
using PbiUtils.Application.Models.Configuration;
using PbiUtils.Application.Calendar;
using System.Text.Json.Nodes;
using PbiUtils.Application;
using PbiUtils.Application.Scaffolding;
using PbiUtils.Core;
using PbiUtils.Infrastructure;
using PbiUtils.Infrastructure.Scaffolding;
using TOM = Microsoft.AnalysisServices.Tabular;
using Xunit;

namespace PbiUtils.UnitTests;

public sealed class CalendarCurrentFunctionSafetyTests
{
    private const string FixedName = "PbiUtilsCalendar";
    private const string LegacyHolidayColumn = "C56_Holiday";

    /// <summary>连接模型允许显式替换归属缺失或损坏的日期表, 保留原列和模型关系, 预览与冻结写入代码一致.</summary>
    [Theory]
    [InlineData(TOM.ModeType.Import, false)]
    [InlineData(TOM.ModeType.Default, false)]
    [InlineData(TOM.ModeType.Import, true)]
    public async Task UnownedImportCalendarCanBeExplicitlyReplacedInPlace(TOM.ModeType mode, bool corruptOwnership)
    {
        using var database = new TOM.Database { Name = "current", CompatibilityLevel = 1606, Model = new TOM.Model { DefaultMode = TOM.ModeType.Import } };
        var table = new TOM.Table { Name = "Dates", DataCategory = "Time", LineageTag = "calendar-lineage" };
        database.Model.Tables.Add(table);
        var key = new TOM.DataColumn { Name = "dAtEs", SourceColumn = "date_key", DataType = TOM.DataType.DateTime, IsKey = true, LineageTag = "column-lineage" };
        table.Columns.Add(key);
        table.Columns.Add(new TOM.DataColumn { Name = "Year", SourceColumn = "year", DataType = TOM.DataType.Int64 });
        table.Columns.Add(new TOM.DataColumn { Name = "自定义标签", SourceColumn = "anything", DataType = TOM.DataType.String });
        table.Columns.Add(new TOM.CalculatedColumn { Name = "旧计算列", Expression = "1", DataType = TOM.DataType.Int64 });
        var monthName = ScaffoldCalendarFields.ColumnName("Month", true);
        var month = new TOM.DataColumn { Name = monthName.ToLowerInvariant(), SourceColumn = "custom_month", DataType = TOM.DataType.Int64 };
        table.Columns.Add(month);
        var partition = new TOM.Partition { Name = "Original query", Mode = mode, Source = new TOM.MPartitionSource { Expression = "#table({}, {})" } };
        table.Partitions.Add(partition);
        if (corruptOwnership)
        {
            table.Annotations.Add(new TOM.Annotation { Name = ModelConfigurationOwnership.Version, Value = "{broken" });
            Assert.True(ScaffoldCalendarWriter.HasOptions(table));
            Assert.Equal("CONFIGURATION_CALENDAR_OPTIONS_REQUIRED", Assert.Throws<AppException>(() => ScaffoldCalendarWriter.ReadOptions(table)).Code);
        }
        var fact = new TOM.Table { Name = "Facts" };
        database.Model.Tables.Add(fact);
        var factDate = new TOM.DataColumn { Name = "Date", SourceColumn = "Date", DataType = TOM.DataType.DateTime };
        fact.Columns.Add(factDate);
        var relationship = new TOM.SingleColumnRelationship { Name = "Calendar relationship", FromColumn = factDate, ToColumn = key };
        database.Model.Relationships.Add(relationship);
        var factMonth = new TOM.DataColumn { Name = "Month", SourceColumn = "Month", DataType = TOM.DataType.Int64 };
        fact.Columns.Add(factMonth);
        var monthLink = new TOM.SingleColumnRelationship { Name = "Month relationship", FromColumn = factMonth, ToColumn = month };
        database.Model.Relationships.Add(monthLink);
        var snapshot = new ProjectSnapshot("model://current", "project", "baseline", "TMDL", "PBIR", "1.0", null,
            ModelSnapshotMapper.Map(database), [], [], [], Connection: new("desktop", "fixture"));
        var options = new ScaffoldCalendarOptions("simple", 2025, 2025, "Dates", Fields: ["Dates", "Month"], NumberedColumns: true);
        var capability = Assert.Single(snapshot.Model.Tables, value => value.Name == "Dates").CalendarCapability;
        Assert.Equal("replace", capability!.Mode);
        Assert.Equal(key.Name, capability.DateColumn);

        using var compiler = new ModelConfigurationCompiler();
        var error = await Assert.ThrowsAsync<AppException>(() => compiler.PrepareAsync(new(Calendar: options), snapshot, default));
        Assert.Equal("CONFIGURATION_CALENDAR_REPLACEMENT_REQUIRED", error.Code);
        using var draft = new MemoryModelDraft(snapshot, database.Clone(), (_, _, _) => throw new InvalidOperationException("不得保存"));
        var preview = await draft.PreviewCalendarAsync(options, "zh-cn", default);
        using var prepared = (await compiler.PrepareAsync(new(Calendar: options, AllowCalendarReplacement: true), snapshot, default)).Configuration!;
        ModelConfigurationMutation.Apply(database, prepared);

        Assert.Same(table, database.Model.Tables[table.Name]);
        Assert.Same(key, table.Columns[key.Name]);
        Assert.Same(key, relationship.ToColumn);
        Assert.Equal("column-lineage", key.LineageTag);
        Assert.Equal(key.Name, key.SourceColumn);
        Assert.True(key.IsKey);
        Assert.Same(partition, table.Partitions[partition.Name]);
        Assert.Equal(mode, partition.Mode);
        Assert.Equal(preview.InvocationExpression, Assert.IsType<TOM.MPartitionSource>(partition.Source).Expression);
        Assert.Equal(preview.FunctionExpression, database.Model.Expressions[FixedName].Expression);
        Assert.Equal("existing", ScaffoldCalendarCapabilities.Describe(table)!.Mode);
        Assert.Equal(2, table.Columns.Count);
        Assert.Same(month, monthLink.ToColumn);
        Assert.Equal((monthName, monthName), (month.Name, month.SourceColumn));
    }

    /// <summary>原生成表的业务元数据变更后仍可显式替换, 复用独立核验的原函数和列对象.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EditedCalendarCanBeExplicitlyReplacedWithoutOverwritingMetadata(bool wrapInvocation)
    {
        using var database = CurrentCalendar();
        var table = database.Model.Tables["Dates"];
        var function = database.Model.Expressions[FixedName];
        table.Description = "用户说明";
        if (wrapInvocation)
        {
            var source = Assert.IsType<TOM.MPartitionSource>(table.Partitions[0].Source);
            source.Expression = $"""
                // 用户在 Power Query 中调整过步骤
                let Source = {source.Expression} in Source
                """;
        }
        var snapshot = new ProjectSnapshot("model://current", "project", "baseline", "TMDL", "PBIR", "1.0", null,
            ModelSnapshotMapper.Map(database), [], [], [], Connection: new("desktop", "fixture"));
        var options = new ScaffoldCalendarOptions("simple", 2025, 2025, table.Name);
        Assert.Equal("replace", snapshot.Model.Tables[0].CalendarCapability!.Mode);
        using var compiler = new ModelConfigurationCompiler();
        using var prepared = (await compiler.PrepareAsync(new(Calendar: options, AllowCalendarReplacement: true), snapshot, default)).Configuration!;
        ModelConfigurationMutation.Apply(database, prepared);
        Assert.Equal("用户说明", table.Description);
        Assert.Same(function, database.Model.Expressions[FixedName]);
        Assert.True(ScaffoldCalendarWriter.IsSelfContained(table));
        Assert.Equal(2025, ScaffoldCalendarWriter.ReadOptions(table).StartYear);
    }
    private const string LegacyStatusColumn = "C63_Status";
    private const string LegacyLunarYearColumn = "C62_LunarYear";

    /// <summary>已核验旧 v5 表可以显式选择当前字段, 只读预览、两种冻结入口和候选写入使用同一映射.</summary>
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task VerifiedV5HolidayCanBeRetiredByAnExplicitCalendarRequest(bool fileBased, bool legacyOverride)
    {
        var root = Path.Combine(Path.GetTempPath(), "pbi-calendar-v5-" + Guid.NewGuid().ToString("N"));
        try
        {
            var entry = PbipFixture.Create(root);
            var modelFile = Path.Combine(root, "model", "model.bim");
            using var database = V5CalendarWithHoliday(legacyOverride);
            var table = database.Model.Tables["Dates"];
            var dateKey = table.Columns["C01_Dates"];
            var source = TOM.JsonSerializer.SerializeDatabase(database);
            await File.WriteAllTextAsync(modelFile, source);
            var baseline = await new ProjectReader().ReadAsync(entry, default);
            if (!fileBased) baseline = baseline with { ProjectPath = "model://calendar-v5", Connection = new("desktop", "fixture") };
            var capability = baseline.Model.Tables.Single(modelTable => modelTable.Name == "Dates").CalendarCapability!;
            Assert.Equal(FixedName, capability.FunctionName);
            Assert.Contains("Description", capability.Fields);
            Assert.DoesNotContain("Holiday", capability.Fields);
            Assert.DoesNotContain(capability.Columns, column => column.Field == "Holiday");
            var options = CurrentReplacementOptions();

            var preview = CalendarProgramPlanner.Preview(database, options, "zh-cn", default);
            using var compiler = new ModelConfigurationCompiler();
            var prepared = await compiler.PrepareAsync(new(Calendar: options), baseline, default);
            var output = Assert.Single(prepared.Configuration!.CalendarOutputs);
            Assert.Equal(FixedName, output.Function!.FunctionName);
            Assert.Equal(CalendarProgramPlanner.CodeHash(preview.FunctionExpression), output.Function.DefinitionHash);
            Assert.Equal(CalendarProgramPlanner.CodeHash(preview.InvocationExpression), output.Function.InvocationHash);
            Assert.Equal(source, TOM.JsonSerializer.SerializeDatabase(database));
            Assert.Equal(source, await File.ReadAllTextAsync(modelFile));

            ModelMutation.Apply(database, prepared);
            Assert.Same(dateKey, table.Columns["Dates"]);
            Assert.False(table.Columns.ContainsName(LegacyHolidayColumn));
            Assert.Equal(["Dates", "Description", "Status", "YearShort"], table.Columns.Select(column => column.Name).Order(StringComparer.Ordinal));
            Assert.Equal("00", table.Columns["YearShort"].FormatString);
            Assert.Equal(preview.FunctionExpression, database.Model.Expressions[FixedName].Expression);
            Assert.Equal(preview.InvocationExpression, Assert.IsType<TOM.MPartitionSource>(table.Partitions[0].Source).Expression);
            Assert.True(ScaffoldCalendarWriter.IsSelfContained(table));
            Assert.Equal(source, await File.ReadAllTextAsync(modelFile));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    /// <summary>退役列仍按真实旧字段识别依赖, 不能偷换成新描述列或留下部分候选变更.</summary>
    [Fact]
    public async Task ReferencedV5HolidayBlocksRetirement()
    {
        using var database = V5CalendarWithHoliday();
        var table = database.Model.Tables["Dates"];
        var consumer = new TOM.Table { Name = "CalendarFacts" }; database.Model.Tables.Add(consumer);
        consumer.Measures.Add(new TOM.Measure { Name = "HolidayText", Expression = "SELECTEDVALUE('Dates'[C56_Holiday])" });
        var source = TOM.JsonSerializer.SerializeDatabase(database);
        var options = CurrentReplacementOptions();
        var failure = Assert.Throws<AppException>(() => CalendarProgramPlanner.Preview(database, options, "zh-cn", default));
        Assert.Equal("CONFIGURATION_CALENDAR_RETIRED_FIELD_IN_USE", failure.Code);
        var baseline = new ProjectSnapshot("model://calendar-v5", "project", "baseline", "TMDL", "PBIR", "1.0", null,
            ModelSnapshotMapper.Map(database), [], [], []) with
        { Connection = new("desktop", "fixture") };
        using var compiler = new ModelConfigurationCompiler();
        var freezeFailure = await Assert.ThrowsAsync<AppException>(() => compiler.PrepareAsync(new(Calendar: options), baseline, default));
        Assert.Equal(failure.Code, freezeFailure.Code);
        var writeFailure = Assert.Throws<AppException>(() => ScaffoldCalendarWriter.Write(table, options, true, null, [], [], default));
        Assert.Equal(failure.Code, writeFailure.Code);
        Assert.Equal(source, TOM.JsonSerializer.SerializeDatabase(database));
    }

    /// <summary>非显式日期配置不能在生成期间移除旧 Holiday 字段.</summary>
    [Fact]
    public void ImplicitV5CalendarWriteDoesNotRetireHoliday()
    {
        using var database = V5CalendarWithHoliday();
        var table = database.Model.Tables["Dates"];
        var source = TOM.JsonSerializer.SerializeDatabase(database);
        var failure = Assert.Throws<AppException>(() => ScaffoldCalendarWriter.Write(table, CurrentReplacementOptions(), false, null, [], [], default));
        Assert.Equal("CONFIGURATION_CALENDAR_RETIRED_FIELD_IN_USE", failure.Code);
        Assert.Equal(source, TOM.JsonSerializer.SerializeDatabase(database));
    }

    /// <summary>旧 Holiday 的显示名或源列名和当前描述冲突时拒绝; 选择不冲突的编号后创建独立列.</summary>
    [Theory]
    [InlineData("Description", LegacyHolidayColumn)]
    [InlineData(LegacyHolidayColumn, "Description")]
    public void V5HolidayAliasCollisionNeverReusesTheRetiredColumn(string holidayName, string holidaySource)
    {
        using var database = V5CalendarWithHoliday(holidayName: holidayName, holidaySource: holidaySource);
        var table = database.Model.Tables["Dates"];
        var retired = table.Columns[holidayName];
        var source = TOM.JsonSerializer.SerializeDatabase(database);
        var options = CurrentReplacementOptions();
        var previewFailure = Assert.Throws<AppException>(() => CalendarProgramPlanner.Preview(database, options, "zh-cn", default));
        Assert.Equal("SCAFFOLD_CALENDAR_MAPPING", previewFailure.Code);
        var writeFailure = Assert.Throws<AppException>(() => ScaffoldCalendarWriter.Write(table, options, true, null, [], [], default));
        Assert.Equal(previewFailure.Code, writeFailure.Code);
        Assert.Equal(source, TOM.JsonSerializer.SerializeDatabase(database));
        Assert.Same(retired, table.Columns[holidayName]);

        var numbered = options with { NumberedColumns = true };
        var preview = CalendarProgramPlanner.Preview(database, numbered, "zh-cn", default);
        ScaffoldCalendarWriter.Write(table, numbered, true, null, [], [], default);
        ModelConfigurationOwnership.Mark(table, table.Annotations);
        var description = Assert.IsType<TOM.DataColumn>(table.Columns["C64_Description"]);
        Assert.NotSame(retired, description);
        Assert.False(table.Columns.ContainsName(holidayName));
        Assert.Equal("C64_Description", description.SourceColumn);
        Assert.Equal(preview.FunctionExpression, database.Model.Expressions[FixedName].Expression);
        Assert.True(ScaffoldCalendarWriter.IsSelfContained(table));
    }

    /// <summary>旧绑定仍核实实际函数表达式指纹, 不能因显式退役而覆盖外部修改.</summary>
    [Fact]
    public void ChangedV5FunctionStillBlocksAnExplicitCalendarRequest()
    {
        using var database = V5CalendarWithHoliday(true);
        database.Model.Expressions[FixedName].Expression += "\n// 用户修改";
        var source = TOM.JsonSerializer.SerializeDatabase(database);
        var failure = Assert.Throws<AppException>(() => CalendarProgramPlanner.Preview(database, CurrentReplacementOptions(), "zh-cn", default));
        Assert.Equal("CONFIGURATION_CALENDAR_FUNCTION_CONFLICT", failure.Code);
        Assert.Equal(source, TOM.JsonSerializer.SerializeDatabase(database));
    }

    /// <summary>只更新已核验绑定函数, 切换语言、编号、字段和年份不产生第二个函数或删除未知查询.</summary>
    [Fact]
    public void CurrentFunctionUpdatesKeepUnknownQueries()
    {
        using var database = CurrentCalendar();
        var table = database.Model.Tables["Dates"];
        database.Model.Expressions.Add(new TOM.NamedExpression { Name = "PbiUtilsCalendar_user", Kind = TOM.ExpressionKind.M, Expression = "() => 42" });
        var before = TOM.JsonSerializer.SerializeDatabase(database);
        var options = ScaffoldCalendarWriter.ReadOptions(table) with { Fields = ["Dates", "Year"], NumberedColumns = false };
        var preview = CalendarProgramPlanner.Preview(database, options, "en-us", default);
        Assert.Equal(FixedName, preview.FunctionName);
        Assert.StartsWith(FixedName + "(", preview.InvocationExpression);
        Assert.Equal(before, TOM.JsonSerializer.SerializeDatabase(database));
        foreach (var locale in new[] { "en-us", "zh-cn", "en-us" })
        {
            ScaffoldCalendarWriter.Write(table, options, true, null, [], [], default, locale);
            ModelConfigurationOwnership.Mark(table, table.Annotations);
            Assert.True(ScaffoldCalendarWriter.IsSelfContained(table));
            Assert.Equal(FixedName, ScaffoldCalendarWriter.FunctionBinding(table)!.FunctionName);
            Assert.Equal(2, database.Model.Expressions.Count);
            Assert.Equal("() => 42", database.Model.Expressions["PbiUtilsCalendar_user"].Expression);
            Assert.StartsWith(FixedName + "(", ((TOM.MPartitionSource)table.Partitions[0].Source).Expression);
            options = options with { StartYear = 2023, Fields = [.. ScaffoldCalendarFields.Simple], NumberedColumns = true };
        }
    }

    /// <summary>当前绑定存在时仍不得覆盖固定名的用户表、命名查询或其他表的 M 分区, 预览失败保留原模型.</summary>
    [Theory]
    [InlineData("query")]
    [InlineData("table")]
    [InlineData("partition")]
    public void PreviewRejectsEveryFixedNameNamespaceCollision(string kind)
    {
        using var database = CurrentCalendar();
        if (kind == "query") { database.Model.Expressions.Remove(database.Model.Expressions[FixedName]); database.Model.Expressions.Add(new TOM.NamedExpression { Name = FixedName.ToLowerInvariant(), Kind = TOM.ExpressionKind.M, Expression = "() => 42" }); }
        else
        {
            var other = new TOM.Table { Name = kind == "table" ? FixedName.ToLowerInvariant() : "UserTable" };
            database.Model.Tables.Add(other);
            if (kind == "partition") other.Partitions.Add(new TOM.Partition { Name = FixedName.ToLowerInvariant(), Mode = TOM.ModeType.Import, Source = new TOM.MPartitionSource { Expression = "#table({}, {})" } });
        }
        var before = TOM.JsonSerializer.SerializeDatabase(database);
        var options = new ScaffoldCalendarOptions("simple", 2024, 2024, "Dates");
        var error = Assert.Throws<AppException>(() => CalendarProgramPlanner.Preview(database, options, "zh-cn", default));
        Assert.Equal("CONFIGURATION_CALENDAR_FUNCTION_CONFLICT", error.Code);
        Assert.Equal(before, TOM.JsonSerializer.SerializeDatabase(database));
    }

    /// <summary>函数、表与绑定每一项事实都保持原完整校验, 不能因更新固定名而为改动内容背书.</summary>
    [Theory]
    [InlineData("function")]
    [InlineData("table")]
    [InlineData("binding")]
    [InlineData("owner-missing")]
    [InlineData("owner-unknown-field")]
    public void PreviewRejectsTamperedOwnership(string kind)
    {
        using var database = CurrentCalendar();
        var table = database.Model.Tables["Dates"];
        if (kind == "function") database.Model.Expressions[FixedName].Expression += "\n// user";
        else if (kind == "table") table.Description = "user";
        else if (kind is "owner-missing" or "owner-unknown-field")
        {
            var function = database.Model.Expressions[FixedName];
            var owner = ModelConfigurationOwnership.ReadSection(function.Annotations, ScaffoldCalendarWriter.FunctionSection)!;
            owner["extra"] = "unexpected";
            ModelConfigurationOwnership.SetSection(function.Annotations, ScaffoldCalendarWriter.FunctionSection, kind == "owner-missing" ? null : owner);
            ModelConfigurationOwnership.Mark(function, function.Annotations);
            Assert.Null(ScaffoldCalendarWriter.ReadReplacementBinding(table));
        }
        else
        {
            var document = ModelConfigurationOwnership.ReadSection(table.Annotations, ScaffoldCalendarWriter.OptionsSection)!;
            document["Function"]!["DefinitionHash"] = new string('0', 64);
            ModelConfigurationOwnership.SetSection(table.Annotations, ScaffoldCalendarWriter.OptionsSection, document);
            ModelConfigurationOwnership.Mark(table, table.Annotations);
        }
        var before = TOM.JsonSerializer.SerializeDatabase(database);
        Assert.Throws<AppException>(() => CalendarProgramPlanner.Preview(database, new("simple", 2024, 2024, "Dates"), "zh-cn", default));
        Assert.Equal(before, TOM.JsonSerializer.SerializeDatabase(database));
    }

    /// <summary>有文件和无文件准备入口冻结相同固定代码; 取消和冻结失败不改变草稿, 成功也只替换私有候选.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PreparedCurrentFunctionPreservesDraftBoundaries(bool fileBased)
    {
        var root = Path.Combine(Path.GetTempPath(), "pbi-calendar-fixed-" + Guid.NewGuid().ToString("N"));
        try
        {
            var entry = PbipFixture.Create(root);
            var file = Path.Combine(root, "model", "model.bim");
            using var database = CurrentCalendar();
            await File.WriteAllTextAsync(file, TOM.JsonSerializer.SerializeDatabase(database));
            var baseline = await new ProjectReader().ReadAsync(entry, default);
            if (!fileBased) baseline = baseline with { ProjectPath = "model://fixed-calendar", Connection = new("desktop", "fixture") };
            var options = ScaffoldCalendarWriter.ReadOptions(database.Model.Tables["Dates"]) with { Fields = ["Dates", "Year"] };
            var source = TOM.JsonSerializer.SerializeDatabase(database);
            using var compiler = new ModelConfigurationCompiler();
            var prepared = await compiler.PrepareAsync(new(Calendar: options, Locale: "en-us"), baseline, default);
            Assert.Equal(FixedName, Assert.Single(prepared.Configuration!.CalendarOutputs).Function!.FunctionName);
            using var draft = new MemoryModelDraft(baseline, database.Clone(), (_, _, _) => throw new InvalidOperationException("不得保存"));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => draft.ApplyAsync(prepared, new(true)));
            Assert.Same(baseline, draft.Snapshot);
            Assert.Equal(FixedName, draft.Snapshot.Model.Tables.Single(table => table.Name == "Dates").CalendarCapability!.FunctionName);
            var expected = prepared.Configuration.CalendarOutputs[0];
            using var mismatch = new ModelConfigurationPlan(baseline.BaselineId, "digest", new(Calendar: options, Locale: "en-us"), new([], []), [], fileBased ? root : null,
                calendarOutputs: [expected with { Function = expected.Function! with { DefinitionHash = new string('0', 64) } }]);
            var failure = await Assert.ThrowsAsync<AppException>(() => draft.ApplyAsync(new("configuration.apply", "configuration", "config", "digest", Configuration: mismatch), default));
            Assert.Equal("CONFIGURATION_CALENDAR_MAPPING_CHANGED", failure.Code);
            Assert.Same(baseline, draft.Snapshot);
            await draft.ApplyAsync(prepared, default);
            Assert.Equal(FixedName, draft.Snapshot.Model.Tables.Single(table => table.Name == "Dates").CalendarCapability!.FunctionName);
            Assert.True(draft.Snapshot.HasPendingChanges);
            Assert.Equal(source, TOM.JsonSerializer.SerializeDatabase(database));
            Assert.Equal(source, await File.ReadAllTextAsync(file));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    /// <summary>第二张日期表不能覆盖已绑定的固定函数, 只读预览和私有草稿都保留原对象.</summary>
    [Fact]
    public async Task SecondCalendarRejectsWithoutChangingPrivateDraft()
    {
        using var database = CurrentCalendar();
        var before = TOM.JsonSerializer.SerializeDatabase(database);
        var options = new ScaffoldCalendarOptions("simple", 2024, 2024, "OtherDates");
        Assert.Throws<AppException>(() => CalendarProgramPlanner.Preview(database, options, "zh-cn", default));
        var baseline = new ProjectSnapshot("model://current", "project", "baseline", "TMDL", "PBIR", "1.0", null,
            ModelSnapshotMapper.Map(database), [], [], []);
        using var draft = new MemoryModelDraft(baseline, database.Clone(), (_, _, _) => throw new InvalidOperationException("不得保存"));
        using var plan = new ModelConfigurationPlan("baseline", "digest", new(Calendar: options), new([], []), [], null);
        var error = await Assert.ThrowsAsync<AppException>(() => draft.ApplyAsync(new("configuration.apply", "configuration", "config", "digest", Configuration: plan), default));
        Assert.Equal("CONFIGURATION_CALENDAR_FUNCTION_CONFLICT", error.Code);
        Assert.Same(baseline, draft.Snapshot);
        Assert.Equal(before, TOM.JsonSerializer.SerializeDatabase(database));
    }

    /// <summary>非当前 schema 或生成器只作为不支持的输入拒绝, 不重建或升级内容.</summary>
    [Theory]
    [InlineData(1, "calendar-m-v5")]
    [InlineData(2, "calendar-m-v5")]
    [InlineData(3, "calendar-m-v3")]
    [InlineData(3, "calendar-m-v4")]
    public void UnsupportedCalendarDefinitionDoesNotAuthorizeOverwrite(int schema, string generator)
    {
        using var database = CurrentCalendar();
        var table = database.Model.Tables["Dates"];
        var document = ModelConfigurationOwnership.ReadSection(table.Annotations, ScaffoldCalendarWriter.OptionsSection)!;
        document["SchemaVersion"] = schema;
        document["GeneratorVersion"] = generator;
        ModelConfigurationOwnership.SetSection(table.Annotations, ScaffoldCalendarWriter.OptionsSection, document);
        ModelConfigurationOwnership.Mark(table, table.Annotations);
        var before = TOM.JsonSerializer.SerializeDatabase(database);
        var error = Assert.Throws<AppException>(() => CalendarProgramPlanner.Preview(database, new("simple", 2024, 2024, "Dates"), "zh-cn", default));
        Assert.Equal("CONFIGURATION_CALENDAR_OPTIONS_REQUIRED", error.Code);
        Assert.Equal(before, TOM.JsonSerializer.SerializeDatabase(database));
    }

    /// <summary>构造当前 v5 schema3 日期表及函数, 不读取或写入用户模型.</summary>
    private static TOM.Database CurrentCalendar(string tableName = "Dates")
    {
        var database = new TOM.Database { Name = "current", CompatibilityLevel = 1606, Model = new TOM.Model() };
        var table = new TOM.Table { Name = tableName }; database.Model.Tables.Add(table);
        ScaffoldCalendarWriter.Write(table, new("simple", 2024, 2024, tableName), true, null, [], [], default);
        ModelConfigurationOwnership.Mark(table, table.Annotations);
        return database;
    }

    /// <summary>使用当前列和覆盖契约显式替换旧输出, 保留原日期键和函数名.</summary>
    private static ScaffoldCalendarOptions CurrentReplacementOptions() => new("full", 2024, 2024, "Dates",
        Overrides: [new("2024-02-10", "假期", "春假")], Fields: ["Dates", "Description", "Status", "YearShort"], NumberedColumns: false);

    /// <summary>构造旧 schema3/v5 的隔离模型, 记录真实旧列语义、布尔覆盖及匹配的函数和调用指纹.</summary>
    private static TOM.Database V5CalendarWithHoliday(bool legacyOverride = false, string holidayName = LegacyHolidayColumn, string holidaySource = LegacyHolidayColumn)
    {
        var database = CurrentCalendar();
        var table = database.Model.Tables["Dates"];
        ScaffoldCalendarWriter.Write(table, new("full", 2024, 2024, table.Name, Fields: ["Dates", "Description", "Status", "LunarYear"], NumberedColumns: true), true, null, [], [], default);
        var holiday = Assert.IsType<TOM.DataColumn>(table.Columns[ScaffoldCalendarFields.ColumnName("Description", true)]);
        holiday.Name = holidayName;
        holiday.SourceColumn = holidaySource;
        var status = Assert.IsType<TOM.DataColumn>(table.Columns[ScaffoldCalendarFields.ColumnName("Status", true)]);
        status.Name = LegacyStatusColumn;
        status.SourceColumn = LegacyStatusColumn;
        var lunarYear = Assert.IsType<TOM.DataColumn>(table.Columns[ScaffoldCalendarFields.ColumnName("LunarYear", true)]);
        lunarYear.Name = LegacyLunarYearColumn;
        lunarYear.SourceColumn = LegacyLunarYearColumn;
        var definition = $$"""
            let
                PbiUtilsCalendar = (StartYear as number, EndYear as number, Workdays as list, Overrides as list) as table =>
                    let
                        First = #date(StartYear, 1, 1),
                        Days = Duration.Days(#date(EndYear, 12, 31) - First) + 1,
                        Row = (d as date) as list =>
                            let
                                wd = Date.DayOfWeek(d, Day.Monday),
                                o = List.First(List.Select(Overrides, each [Date] = d), null),
                                work = List.Contains(Workdays, wd),
                                holiday = if o <> null then o[Name] else "",
                                status = if o <> null then (if o[IsWorkday] then (if work then "工作日" else "补班") else "假期")
                                    else if work then "工作日" else if Workdays = {0, 1, 2, 3, 4} then "周末" else "休息日"
                            in
                                {d, holiday, Date.Year(d), status}
                    in
                        #table(type table [C01_Dates = date, {{holidaySource}} = text, {{LegacyLunarYearColumn}} = Int64.Type, {{LegacyStatusColumn}} = text], List.Transform(List.Dates(First, Days, #duration(1, 0, 0, 0)), Row))
            in
                PbiUtilsCalendar
            """;
        var invocation = legacyOverride
            ? """PbiUtilsCalendar(2024, 2024, {0, 1, 2, 3, 4}, {[Date = #date(2024, 2, 10), IsWorkday = false, Name = "春假"]})"""
            : "PbiUtilsCalendar(2024, 2024, {0, 1, 2, 3, 4}, {})";
        var function = database.Model.Expressions[FixedName];
        function.Expression = definition;
        Assert.IsType<TOM.MPartitionSource>(table.Partitions[0].Source).Expression = invocation;
        var document = ModelConfigurationOwnership.ReadSection(table.Annotations, ScaffoldCalendarWriter.OptionsSection)!;
        document["Options"]!["Fields"] = JsonNode.Parse("""["Dates","Holiday","LunarYear","Status"]""");
        document["Options"]!["Overrides"] = JsonNode.Parse(legacyOverride ? """[{"Date":"2024-02-10","IsWorkday":false,"Name":"春假"}]""" : "[]");
        var savedColumn = document["Columns"]!.AsArray().Single(column => column!["Field"]!.GetValue<string>() == "Description")!;
        savedColumn["Field"] = "Holiday";
        savedColumn["Name"] = holidayName;
        savedColumn["SourceColumn"] = holidaySource;
        var savedStatus = document["Columns"]!.AsArray().Single(column => column!["Field"]!.GetValue<string>() == "Status")!;
        savedStatus["Name"] = LegacyStatusColumn;
        savedStatus["SourceColumn"] = LegacyStatusColumn;
        var savedLunarYear = document["Columns"]!.AsArray().Single(column => column!["Field"]!.GetValue<string>() == "LunarYear")!;
        savedLunarYear["Name"] = LegacyLunarYearColumn;
        savedLunarYear["SourceColumn"] = LegacyLunarYearColumn;
        document["Function"]!["DefinitionHash"] = CalendarProgramPlanner.CodeHash(definition);
        document["Function"]!["InvocationHash"] = CalendarProgramPlanner.CodeHash(invocation);
        ModelConfigurationOwnership.SetSection(table.Annotations, ScaffoldCalendarWriter.OptionsSection, document);
        ModelConfigurationOwnership.Mark(function, function.Annotations);
        ModelConfigurationOwnership.Mark(table, table.Annotations);
        return database;
    }
}
