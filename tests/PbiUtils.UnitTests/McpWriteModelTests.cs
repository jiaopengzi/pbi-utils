// FilePath    : pbi-utils\tests\PbiUtils.UnitTests\McpWriteModelTests.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 通过完整 MCP 桥接在独占临时 PBIP 上验证编辑、保存、放弃与配置写入.

using PbiUtils.Infrastructure.Projects;
using PbiUtils.Infrastructure.Models.Pbip;
using PbiUtils.Infrastructure.Diagnostics;
using PbiUtils.Host.Bridge.Session;
using PbiUtils.Host.Bridge.Configuration;
using PbiUtils.Application.Models.Editing;
using PbiUtils.Application.Models;
using PbiUtils.Infrastructure.Scaffolding.Templates;
using PbiUtils.Infrastructure.Models.Configuration;
using PbiUtils.Infrastructure.Execution;
using PbiUtils.Application.Models.Configuration;
using System.Text.Json;
using PbiUtils.Application;
using PbiUtils.Application.Scaffolding;
using PbiUtils.Core;
using PbiUtils.Host.Bridge;
using PbiUtils.Infrastructure.Gui;
using PbiUtils.Infrastructure;
using PbiUtils.Infrastructure.Mcp;
using PbiUtils.Infrastructure.Scaffolding;
using TOM = Microsoft.AnalysisServices.Tabular;
using Xunit;

namespace PbiUtils.UnitTests;

/// <summary>真实文件事务及 MCP 授权/代际/回执验收, 不连接任何用户模型.</summary>
public sealed class McpWriteModelTests
{
    /// <summary>核对 MCP 关系分页上的配套目标、独立关系阻断及精确授权后落盘的变体和关系.</summary>
    [Fact]
    public async Task LocalDateRemovalRequiresExactConfirmedSubsetAndPreservesBusinessColumns()
    {
        await using var fixture = await ModelFixture.CreateAsync(withLocalDates: true);
        var before = await fixture.InspectAsync();
        const string target = "localdatetable_one";
        // 与外部客户端一样将精确名单和观察基线编码为 value 内的 JSON 字符串.
        JsonElement Request(string[] tables, bool confirm, string? baseline = null) => Json(new
        {
            operation = "table.removeLocalDateTables",
            objectName = "tables",
            property = "items",
            value = Json(new TableDeleteBatch(before.ProjectId, baseline ?? before.BaselineId, tables)).GetRawText(),
            table = "",
            confirm
        });
        var denied = await Assert.ThrowsAsync<AppException>(() => fixture.CallAsync("model.edit", Request([target], false)));
        Assert.Equal("CONFIRMATION_REQUIRED", denied.Code);
        var unconfirmed = Request([target], true).EnumerateObject().Where(field => field.Name != "confirm")
            .ToDictionary(field => field.Name, field => field.Value);
        var missing = await Assert.ThrowsAsync<AppException>(() => fixture.CallAsync("model.edit", Json(unconfirmed)));
        Assert.Equal("CONFIRMATION_REQUIRED", missing.Code);
        foreach (var invalid in new[] { "销售", "DateTableTemplate_fixture", "LocalDateTable_" })
        {
            var error = await Assert.ThrowsAsync<AppException>(() => fixture.CallAsync("model.edit", Request([target, invalid], true)));
            Assert.Equal("VALIDATION_ERROR", error.Code);
        }
        var stale = await Assert.ThrowsAsync<AppException>(() => fixture.CallAsync("model.edit", Request([target], true, "obsolete")));
        Assert.Equal("STALE_BASELINE", stale.Code);
        var page = Assert.IsType<JsonElement>(new McpDesktopRead("relationships").Apply(new(before, false, null, false)).Value);
        Assert.Equal(before.BaselineId, page.GetProperty("baselineId").GetString());
        var links = page.GetProperty("items").EnumerateArray().ToDictionary(item => item.GetProperty("name").GetString()!);
        Assert.Equal(target, links["one"].GetProperty("localDateVariationTable").GetString());
        Assert.Equal("LocalDateTable_two", links["two"].GetProperty("localDateVariationTable").GetString());
        Assert.True(!links["business"].TryGetProperty("localDateVariationTable", out var marker) || marker.ValueKind == JsonValueKind.Null);
        var tablePage = Assert.IsType<JsonElement>(new McpDesktopRead("tables").Apply(new(before, false, null, false)).Value);
        var tables = tablePage.GetProperty("items").EnumerateArray().ToDictionary(item => item.GetProperty("name").GetString()!);
        Assert.Equal("clear", tables[target].GetProperty("localDateReport").GetProperty("status").GetString());
        var report = tables["LocalDateTable_spare"].GetProperty("localDateReport");
        Assert.Equal("used", report.GetProperty("status").GetString());
        Assert.Contains("筛选页", Assert.Single(report.GetProperty("references").EnumerateArray()).GetString(), StringComparison.Ordinal);
        var used = await Assert.ThrowsAsync<AppException>(() => fixture.CallAsync("model.edit", Request([target, "LocalDateTable_spare"], true)));
        Assert.Equal("TABLE_REFERENCED", used.Code);
        var retained = Assert.Single(before.Model.Relationships, link => link.Name == "business");
        Assert.Equal("销售", retained.FromTable);
        Assert.Equal("LocalDateTable_two", retained.ToTable);
        Assert.False(retained.IsActive);
        var linked = await Assert.ThrowsAsync<AppException>(() => fixture.CallAsync("model.edit", Request([target, retained.ToTable], true)));
        Assert.Equal("TABLE_REFERENCED", linked.Code);
        Assert.Contains($"{retained.FromTable}[{retained.FromColumn}]", linked.Message, StringComparison.Ordinal);
        Assert.Contains($"{retained.ToTable}[{retained.ToColumn}]", linked.Message, StringComparison.Ordinal);
        Assert.Empty(fixture.Proposals);
        Assert.Equal(before.BaselineId, (await fixture.Reader.ReadAsync(fixture.Entry, default)).BaselineId);

        var request = Request([target], true);
        var saved = Assert.IsType<ProjectSnapshot>(await fixture.CallAsync("model.edit", request));
        var proposal = Assert.Single(fixture.Proposals);
        Assert.Equal("table.removeLocalDateTables", proposal.Request.Operation);
        Assert.Equal(request.GetProperty("value").GetString(), proposal.Request.Value);
        Assert.Equal(before.BaselineId, proposal.BaselineId);
        Assert.NotEqual(before.BaselineId, saved.BaselineId);
        Assert.Equal(saved.BaselineId, (await fixture.Reader.ReadAsync(fixture.Entry, default)).BaselineId);
        var path = Path.Combine(Path.GetDirectoryName(fixture.Entry)!, "model", "model.bim");
        using var actual = TOM.JsonSerializer.DeserializeDatabase(await File.ReadAllTextAsync(path));
        Assert.False(actual.Model.Tables.ContainsName(target));
        Assert.True(actual.Model.Tables.ContainsName("DateTableTemplate_fixture"));
        Assert.True(actual.Model.Tables.ContainsName("LocalDateTable_two"));
        Assert.True(actual.Model.Tables.ContainsName("LocalDateTable_spare"));
        Assert.Empty(actual.Model.Tables["销售"].Columns["one"].Variations);
        Assert.False(actual.Model.Relationships.ContainsName("one"));
        var variation = Assert.Single(actual.Model.Tables["销售"].Columns["two"].Variations);
        Assert.Same(actual.Model.Relationships["two"], variation.Relationship);
        Assert.Same(actual.Model.Tables[retained.ToTable], variation.DefaultHierarchy.Table);
        Assert.True(actual.Model.Relationships.ContainsName("business"));
        Assert.Equal(before.Model.Relationships.Where(link => link.Name != "one").OrderBy(link => link.Name),
            saved.Model.Relationships.OrderBy(link => link.Name));
        var completed = Assert.Single(fixture.Journal.List(), item => item.Record.Method == "model.edit" && item.Record.CommitStarted);
        Assert.Equal("completed", completed.Record.State);
        fixture.Journal.RequireResetSafe();
    }

    /// <summary>两张表均有日期变体, 第二张另接非活动业务关系. 保留未选的第三张无关系表以核对精确子集.</summary>
    /// <param name="model">临时销售模型, 构造失败直接交给测试报告.</param>
    internal static void AddLocalDates(TOM.Model model)
    {
        model.Tables.Add(new TOM.Table { Name = "DateTableTemplate_fixture", IsHidden = true });
        model.Tables.Add(new TOM.Table { Name = "LocalDateTable_spare", IsHidden = true });
        foreach (var name in new[] { "one", "two" })
        {
            var source = new TOM.DataColumn { Name = name, DataType = TOM.DataType.DateTime, SourceColumn = name };
            model.Tables["销售"].Columns.Add(source);
            var table = new TOM.Table { Name = name == "one" ? "localdatetable_one" : "LocalDateTable_two", IsHidden = true, ShowAsVariationsOnly = true };
            model.Tables.Add(table);
            var date = new TOM.DataColumn { Name = "Date", DataType = TOM.DataType.DateTime, SourceColumn = "Date" };
            table.Columns.Add(date);
            var hierarchy = new TOM.Hierarchy { Name = "Date Hierarchy" };
            table.Hierarchies.Add(hierarchy);
            hierarchy.Levels.Add(new TOM.Level { Name = "Day", Column = date, Ordinal = 0 });
            var relationship = new TOM.SingleColumnRelationship { Name = name, FromColumn = source, ToColumn = date };
            model.Relationships.Add(relationship);
            source.Variations.Add(new TOM.Variation { Name = "Variation", IsDefault = true, Relationship = relationship, DefaultHierarchy = hierarchy });
        }
        var business = new TOM.DataColumn { Name = "业务日期", DataType = TOM.DataType.DateTime, SourceColumn = "业务日期" };
        model.Tables["销售"].Columns.Add(business);
        model.Relationships.Add(new TOM.SingleColumnRelationship
        {
            Name = "business",
            FromColumn = business,
            ToColumn = model.Tables["LocalDateTable_two"].Columns["Date"],
            IsActive = false
        });
    }

    /// <summary>精确授权基于真实 before/after, 成功响应及回执必须对应已落盘的新基线.</summary>
    [Fact]
    public async Task ModelEditPersistsAuthorizedChangeAndCompletedReceipt()
    {
        await using var fixture = await ModelFixture.CreateAsync();
        var before = await fixture.InspectAsync();
        var parameters = Json(new { operation = "table.set", objectName = "销售", property = "description", value = "MCP 写入", table = "" });
        var result = Assert.IsType<ProjectSnapshot>(await fixture.CallAsync("model.edit", parameters));
        var proposal = Assert.Single(fixture.Proposals);
        Assert.Equal(before.BaselineId, proposal.BaselineId);
        Assert.Equal(before.ProjectId, proposal.WorkspaceId);
        Assert.Equal("pbip", proposal.ConnectionKind);
        var change = Assert.Single(proposal.Changes);
        Assert.Equal(new ToolPropertyChange("销售", "description", "原说明", "MCP 写入"), change);
        var actual = await fixture.Reader.ReadAsync(fixture.Entry, default);
        Assert.Equal("MCP 写入", Assert.Single(actual.Model.Tables).Description);
        Assert.Equal(actual.BaselineId, result.BaselineId);
        Assert.NotEqual(before.BaselineId, result.BaselineId);
        Assert.False(result.HasPendingChanges);
        Assert.Contains("当前 PBIP 文件已保存", result.Warnings);
        Assert.Equal(2, fixture.Revision);
        fixture.AssertReceipt("model.edit", true);
    }

    /// <summary>预览通过同一 MCP 连接读取原模型; 保存仅提交紧凑选择并核验真实文件与精确授权.</summary>
    [Fact]
    public async Task MeasureFormattingPreviewsThenSavesExactSelection()
    {
        await using var fixture = await ModelFixture.CreateAsync();
        var before = await fixture.InspectAsync();
        var request = Json(new { before.ProjectId, before.BaselineId, style = "short", targets = (object?)null, description = "格式预览验收" });
        var preview = Assert.IsType<MeasureFormatResult>(await fixture.CallAsync("model.formatMeasures", request));
        var item = Assert.Single(preview.Items);
        Assert.Equal(0, preview.SkippedCount);
        Assert.StartsWith("\n", item.Expression);
        Assert.Empty(fixture.Proposals);
        Assert.Equal(before.BaselineId, (await fixture.Reader.ReadAsync(fixture.Entry, default)).BaselineId);

        var parameters = Json(new { operation = "measure.format", objectName = "selection", property = "items", value = request.GetRawText(), table = "" });
        var saved = Assert.IsType<ProjectSnapshot>(await fixture.CallAsync("model.edit", parameters));
        var actual = await fixture.Reader.ReadAsync(fixture.Entry, default);
        var measure = Assert.Single(actual.Model.Measures);
        Assert.Equal(item.Expression, measure.Expression.Replace("\r\n", "\n", StringComparison.Ordinal));
        Assert.Equal(item.Description, measure.Description);
        Assert.NotEqual(before.BaselineId, actual.BaselineId);
        Assert.Equal(actual.BaselineId, saved.BaselineId);
        var proposal = Assert.Single(fixture.Proposals);
        Assert.Equal(request.GetRawText(), proposal.Request.Value);
        fixture.AssertReceipt("model.edit", true);
    }

    /// <summary>每类模型删除均须精确确认, 并在同一观察基线消费授权、提交与权威回读.</summary>
    /// <param name="operation">当前桌面支持的模型删除操作.</param>
    [Theory]
    [InlineData("measure.batch")]
    [InlineData("table.deleteBatch")]
    [InlineData("udf.deleteUnused")]
    public async Task DeletionRequiresExplicitConfirmationAndPersistsExactChange(string operation)
    {
        await using var fixture = await ModelFixture.CreateAsync(withFunction: operation == "udf.deleteUnused");
        var before = await fixture.InspectAsync();
        var batch = operation switch
        {
            "measure.batch" => Json(new MeasureBatch(before.BaselineId, [new("delete", "销售", "销售额")])),
            "table.deleteBatch" => Json(new TableDeleteBatch(before.ProjectId, before.BaselineId, ["销售"])),
            _ => Json(new PbiUtils.Application.Udf.UdfDeleteBatch(before.ProjectId, before.BaselineId, ["Lib.Unused"]))
        };
        var value = batch.GetRawText();
        var error = await Assert.ThrowsAsync<AppException>(() => fixture.CallAsync("model.edit", Json(new { operation, objectName = "selection", property = "items", value, table = "" })));
        Assert.Equal("CONFIRMATION_REQUIRED", error.Code);
        Assert.Empty(fixture.Proposals);
        Assert.Equal(before.BaselineId, (await fixture.Reader.ReadAsync(fixture.Entry, default)).BaselineId);

        var saved = Assert.IsType<ProjectSnapshot>(await fixture.CallAsync("model.edit", Json(new { operation, objectName = "selection", property = "items", value, table = "", confirm = true })));
        var proposal = Assert.Single(fixture.Proposals);
        Assert.Equal(before.BaselineId, proposal.BaselineId);
        Assert.Equal(value, proposal.Request.Value);
        Assert.Contains(proposal.Changes, change => change.Before is not null && change.After is null);
        var actual = await fixture.Reader.ReadAsync(fixture.Entry, default);
        Assert.Equal(actual.BaselineId, saved.BaselineId);
        Assert.NotEqual(before.BaselineId, saved.BaselineId);
        if (operation == "measure.batch") Assert.Empty(actual.Model.Measures);
        if (operation == "table.deleteBatch") Assert.Empty(actual.Model.Tables);
        if (operation == "udf.deleteUnused") Assert.Empty(actual.Model.Functions);
    }

    /// <summary>现行桌面页没有对应入口的旧操作须在授权及文件写入前拒绝.</summary>
    /// <param name="operation">不可通过外部模型编辑调用的旧操作.</param>
    [Theory]
    [InlineData("calendar.create")]
    [InlineData("period.generate")]
    [InlineData("measure.set")]
    [InlineData("udf.set")]
    public async Task UnmountedEditOperationsCannotBeInvoked(string operation)
    {
        await using var fixture = await ModelFixture.CreateAsync();
        var before = await fixture.InspectAsync();
        var error = await Assert.ThrowsAsync<AppException>(() => fixture.CallAsync("model.edit", Json(new { operation, objectName = "unused", property = "config", value = "{}", table = "" })));
        Assert.Equal("UNSUPPORTED_OPERATION", error.Code);
        Assert.Empty(fixture.Proposals);
        Assert.Equal(before.BaselineId, (await fixture.Reader.ReadAsync(fixture.Entry, default)).BaselineId);
    }

    /// <summary>保存和放弃都处理真实未提交草稿; 保存写入文件, 放弃重新读取未修改的权威文件.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ModelSaveOrDiscardResolvesRealDraft(bool discard)
    {
        await using var fixture = await ModelFixture.CreateAsync();
        var before = await fixture.InspectAsync();
        await fixture.Edits.StageAsync(new("table.set", "销售", "description", "待保存说明"), default);
        Assert.True(fixture.Edits.HasPendingChanges);
        Assert.Equal(before.BaselineId, (await fixture.Reader.ReadAsync(fixture.Entry, default)).BaselineId);
        var method = discard ? "model.discard" : "model.save";
        var result = Assert.IsType<ProjectSnapshot>(await fixture.CallAsync(method, Json(new { })));
        var actual = await fixture.Reader.ReadAsync(fixture.Entry, default);
        Assert.Equal(discard ? "原说明" : "待保存说明", Assert.Single(actual.Model.Tables).Description);
        Assert.Equal(actual.BaselineId, result.BaselineId);
        Assert.False(fixture.Edits.HasPendingChanges);
        Assert.False(result.HasPendingChanges);
        if (discard) Assert.Equal(before.BaselineId, actual.BaselineId);
        else Assert.NotEqual(before.BaselineId, actual.BaselineId);
        fixture.AssertReceipt(method, !discard);
    }

    /// <summary>当前目标配置通过真实编译器和文件事务保存, 再从磁盘读取新增度量及更新代际.</summary>
    [Fact]
    public async Task ConfigurationApplyPersistsMeasureAndCompletedReceipt()
    {
        await using var fixture = await ModelFixture.CreateAsync(configuration: true);
        var context = Assert.IsType<ModelConfigurationContext>(await fixture.CallAsync("configuration.context", Json(new { target = "current" })));
        var result = Assert.IsType<ModelConfigurationContext>(await fixture.CallAsync("configuration.apply", ConfigurationRequest(context)));
        Assert.False(result.NoChanges);
        Assert.False(result.Project.HasPendingChanges);
        var actual = await fixture.Reader.ReadAsync(fixture.Entry, default);
        Assert.Equal(result.Project.BaselineId, actual.BaselineId);
        Assert.Contains(actual.Model.Measures, measure => measure.Name == "Mcp Fixture Value" && measure.Expression.Contains("value", StringComparison.Ordinal));
        Assert.Equal(2, fixture.Revision);
        fixture.AssertReceipt("configuration.apply", true);
    }

    /// <summary>首次配置保存前故障留下真实草稿, complete 保存该草稿, discard 回读原文件并释放草稿.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConfigurationRecoveryResolvesUncommittedConfiguration(bool discard)
    {
        await using var fixture = await ModelFixture.CreateAsync(configuration: true, failFirstSave: true);
        var before = await fixture.InspectAsync();
        var context = Assert.IsType<ModelConfigurationContext>(await fixture.CallAsync("configuration.context", Json(new { target = "current" })));
        var initialReceipts = fixture.Journal.List();
        var connectionReceipt = fixture.AssertReceipt("project.open", true);
        Assert.Equal(connectionReceipt, Assert.Single(initialReceipts));
        var failure = await Assert.ThrowsAsync<AppException>(() => fixture.CallAsync("configuration.apply", ConfigurationRequest(context)));
        Assert.Equal("EXECUTION_FAILED", failure.Code);
        Assert.Equal(1, fixture.FailureWorkspace!.SaveAttempts);
        Assert.Equal(1, fixture.FailureWorkspace.CreatedDrafts);
        Assert.True(fixture.Edits.HasPendingChanges);
        var draft = await fixture.Edits.ReadAsync(before.ProjectPath, default);
        Assert.True(draft.HasPendingChanges);
        Assert.Contains(draft.Model.Measures, measure => measure.Name == "Mcp Fixture Value");
        Assert.DoesNotContain((await fixture.Reader.ReadAsync(fixture.Entry, default)).Model.Measures, measure => measure.Name == "Mcp Fixture Value");
        var failedReceipts = fixture.Journal.List();
        Assert.Equal(initialReceipts.Count + 1, failedReceipts.Count);
        Assert.Equal(connectionReceipt, Assert.Single(failedReceipts, item => item.Record.ExecutionId == connectionReceipt.Record.ExecutionId));
        var failed = Assert.Single(failedReceipts, item => item.Record.ExecutionId != connectionReceipt.Record.ExecutionId);
        Assert.Equal("configuration.apply", failed.Record.Method);
        Assert.Equal("not_committed", failed.Record.State);
        Assert.False(failed.Record.CommitStarted);
        Assert.Equal("EXECUTION_FAILED", failed.Record.ErrorCode);
        var method = discard ? "configuration.discard" : "configuration.complete";
        var result = Assert.IsType<ModelConfigurationContext>(await fixture.CallAsync(method, Json(new { context.TargetId, draft.BaselineId })));
        var actual = await fixture.Reader.ReadAsync(fixture.Entry, default);
        Assert.Equal(result.Project.BaselineId, actual.BaselineId);
        Assert.Equal(!discard, actual.Model.Measures.Any(measure => measure.Name == "Mcp Fixture Value"));
        Assert.False(fixture.Edits.HasPendingChanges);
        Assert.False(result.Project.HasPendingChanges);
        if (discard) Assert.Equal(before.BaselineId, actual.BaselineId);
        else Assert.NotEqual(before.BaselineId, actual.BaselineId);
        var recoveryReceipt = fixture.AssertReceipt(method, !discard);
        var finalReceipts = fixture.Journal.List();
        Assert.Equal(failedReceipts.Count + 1, finalReceipts.Count);
        foreach (var previous in failedReceipts)
            Assert.Equal(previous, Assert.Single(finalReceipts, item => item.Record.ExecutionId == previous.Record.ExecutionId));
        Assert.Equal(recoveryReceipt, Assert.Single(finalReceipts, item => failedReceipts.All(previous => previous.Record.ExecutionId != item.Record.ExecutionId)));
        Assert.Equal(1, fixture.FailureWorkspace!.CreatedDrafts);
        Assert.Equal(discard ? 1 : 2, fixture.FailureWorkspace.SaveAttempts);
    }

    /// <summary>生成严格 Web 字段, 保留实际配置修订而不伪造批准或目标路径.</summary>
    private static JsonElement ConfigurationRequest(ModelConfigurationContext context) => Json(new
    {
        context.TargetId,
        context.Project.BaselineId,
        Section = "measures",
        Request = new ModelConfigurationRequest(Measures: [new("Mcp Fixture Value", "value", "Uncategorized", true, "", "")], MeasureConfigurationRevision: context.MeasureConfigurationRevision)
    });

    /// <summary>使用产品 Web 命名规则序列化工具参数.</summary>
    private static JsonElement Json(object value) => JsonSerializer.SerializeToElement(value, JsonSerializerOptions.Web);

    /// <summary>拥有本轮全部文件与会话, 外部连接只用既有文件连接替身, 编辑和回读均为真实 PBIP.</summary>
    private sealed class ModelFixture : IAsyncDisposable
    {
        private readonly string root = Path.Combine(Path.GetTempPath(), "pbi-mcp-write-model-" + Guid.NewGuid().ToString("N"));
        private readonly ChangeWorkspace workspace;
        private readonly ModelConfigurationCompiler compiler = new();
        private ModelConfigurationBridge Configuration { get; }
        internal ProjectReader Reader { get; } = new();
        internal string Entry { get; private set; } = "";
        internal ModelEditService Edits { get; }
        internal BridgeSession Session { get; private set; } = null!;
        internal ExecutionJournal Journal { get; }
        internal List<ToolWriteProposal> Proposals { get; } = [];
        internal long Revision { get; private set; }
        internal FirstSaveFailureWorkspace? FailureWorkspace { get; }

        /// <summary>构造独占存储与真实服务; 故障包装只拦截第一次提交前保存, 不替代实际草稿.</summary>
        private ModelFixture(bool failFirstSave)
        {
            workspace = new(Path.Combine(root, "user"));
            Journal = new(Path.Combine(root, "receipts"));
            IModelEditWorkspace source = workspace;
            if (failFirstSave) source = FailureWorkspace = new(workspace);
            Edits = new(Reader, source);
            Configuration = new(Reader, source, compiler);
        }

        /// <summary>建立真实临时工程, 经桥接文件连接选择并由 MCP inspect 观察当前代际.</summary>
        internal static async Task<ModelFixture> CreateAsync(bool configuration = false, bool failFirstSave = false, bool withFunction = false, bool withLocalDates = false)
        {
            var fixture = new ModelFixture(failFirstSave);
            try
            {
                var project = Path.Combine(fixture.root, "project");
                Directory.CreateDirectory(project);
                if (configuration)
                {
                    var template = await new ScaffoldTemplateCatalog(fixture.root).GetAsync("builtin:blank", default);
                    var composition = await new ScaffoldModelWriter().ComposeAsync(template,
                        new(1, template.Info.Id, template.Info.Baseline, "Project", "zh-cn", null, null, null, null, null), project, project, null, default);
                    fixture.Entry = Path.GetFullPath(Path.Combine(project, composition.EntryFile));
                }
                else
                {
                    fixture.Entry = PbipFixture.Create(project);
                    if (withFunction || withLocalDates)
                    {
                        var file = Path.Combine(project, "model", "model.bim");
                        using var model = Microsoft.AnalysisServices.Tabular.JsonSerializer.DeserializeDatabase(File.ReadAllText(file));
                        model.CompatibilityLevel = 1702;
                        if (withFunction) model.Model.Functions.Add(new TOM.Function { Name = "Lib.Unused", Expression = "() => 1" });
                        if (withLocalDates)
                        {
                            AddLocalDates(model.Model);
                            var report = Path.Combine(project, "report", "definition");
                            Directory.CreateDirectory(Path.Combine(report, "pages", "p"));
                            File.WriteAllText(Path.Combine(report, "version.json"), """{"version":"2.0.0"}""");
                            File.WriteAllText(Path.Combine(report, "pages", "pages.json"), """{"pageOrder":["p"]}""");
                            File.WriteAllText(Path.Combine(report, "pages", "p", "page.json"), """
                                {"name":"p","displayName":"筛选页","filterConfig":{"filters":[
                                  {"field":{"Column":{"Expression":{"SourceRef":{"Entity":"LocalDateTable_spare"}},"Property":"Date"}}}
                                ]}}
                                """);
                        }
                        File.WriteAllText(file, Microsoft.AnalysisServices.Tabular.JsonSerializer.SerializeDatabase(model));
                    }
                }
                fixture.Session = new(new(false, null), new(new RuntimeEnvironment()), _ => { }, "test", projects: new(fixture.Edits), edits: fixture.Edits,
                    selectProject: _ => Task.FromResult<string?>(fixture.Entry), connections: new TestLocalFileConnection(fixture.Reader).Service(),
                    configuration: fixture.Configuration, mcpJournal: fixture.Journal, toolWrites: new((proposal, token) =>
                    {
                        token.ThrowIfCancellationRequested(); fixture.Proposals.Add(proposal); return Task.FromResult(true);
                    }));
                await fixture.Session.ReceiveAsync(OriginPolicy.Production, JsonSerializer.Serialize(new { protocolVersion = 1, id = "connect", method = "project.open", @params = new { } }));
                await fixture.InspectAsync();
                Assert.Equal(1, fixture.Revision);
                return fixture;
            }
            catch { await fixture.DisposeAsync(); throw; }
        }

        /// <summary>由同一 MCP 会话观察目标及代际, 失败不改变观察值.</summary>
        internal async Task<ProjectSnapshot> InspectAsync() => Assert.IsType<ProjectSnapshot>(await CallAsync("project.inspect", Json(new { })));

        /// <summary>所有被测操作均经过真正的 MCP 白名单、代际与回执分发.</summary>
        internal Task<object?> CallAsync(string method, JsonElement parameters) => Session.InvokeMcpAsync(method, parameters, default, Revision, revision => Revision = revision);

        /// <summary>从新日志读取器核对指定方法的持久终态, 返回执行身份及原文摘要供后续核验原记录未被修改.</summary>
        internal ExecutionView AssertReceipt(string method, bool commitStarted)
        {
            var receipt = Assert.Single(new ExecutionJournal(Path.Combine(root, "receipts")).List(), entry => entry.Record.Method == method);
            Assert.Equal("completed", receipt.Record.State);
            Assert.Equal(commitStarted, receipt.Record.CommitStarted);
            Assert.Null(receipt.Record.ErrorCode);
            Assert.False(string.IsNullOrWhiteSpace(receipt.Record.RequestDigest));
            return receipt;
        }

        /// <summary>排空本轮会话与文件资源后只删除本轮 GUID 临时根, 不终止任何外部程序.</summary>
        public async ValueTask DisposeAsync()
        {
            if (Session is not null) { Session.Dispose(); await Session.ShutdownAsync(); }
            await Configuration.DisposeAsync();
            await Edits.DisposeAsync();
            compiler.Dispose(); workspace.Dispose();
            Assert.StartsWith(Path.GetFullPath(Path.GetTempPath()), Path.GetFullPath(root), StringComparison.OrdinalIgnoreCase);
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    /// <summary>仅模拟一次磁盘提交前故障, 实际配置修改和恢复继续使用同一真实草稿.</summary>
    private sealed class FirstSaveFailureWorkspace(IModelEditWorkspace inner) : IModelEditWorkspace
    {
        internal int CreatedDrafts { get; private set; }
        internal int SaveAttempts { get; private set; }
        /// <summary>委托真实草稿创建并统计次数, 用于证明 complete 没有重新生成配置.</summary>
        public async Task<IModelDraft> CreateDraftAsync(ProjectSnapshot baseline, CancellationToken token)
        { CreatedDrafts++; return new Draft(this, await inner.CreateDraftAsync(baseline, token)); }

        /// <summary>真实 PBIP 草稿包装, 只有第一次 Save 的进入边界被故障替代.</summary>
        private sealed class Draft(FirstSaveFailureWorkspace owner, IModelDraft draft) : IModelDraft
        {
            public ProjectSnapshot Snapshot => draft.Snapshot;
            /// <summary>实际执行模型编辑, 参数与取消原样传播.</summary>
            public Task ApplyAsync(ModelEditRequest request, CancellationToken token) => draft.ApplyAsync(request, token);
            /// <summary>第一次提交前抛出可恢复 I/O 错误, 后续保存使用原始文件事务.</summary>
            public Task<ProjectSnapshot> SaveAsync(Action? committing, CancellationToken token)
            {
                if (++owner.SaveAttempts == 1) throw new IOException("isolated precommit failure");
                return draft.SaveAsync(committing, token);
            }
            /// <summary>释放真实草稿资源, 不保留测试外的文件.</summary>
            public void Dispose() => draft.Dispose();
        }
    }
}
