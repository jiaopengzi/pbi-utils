// FilePath    : pbi-utils\tests\PbiUtils.UnitTests\McpWriteDocumentationTests.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 在隔离目录核验随包文档查询、导出、取消与可靠写入回执.

using System.Text.Json;
using PbiUtils.Core;
using PbiUtils.Core.Documentation;
using PbiUtils.Host.Bridge.Session;
using PbiUtils.Infrastructure.Diagnostics;
using PbiUtils.Infrastructure.Documentation;
using PbiUtils.Infrastructure.Execution;
using PbiUtils.Infrastructure.Gui;
using Xunit;

namespace PbiUtils.UnitTests;

/// <summary>使用正式桥接、随包目录及文件发布, 以受控输入代替原生目录选择.</summary>
public sealed class McpWriteDocumentationTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("pbi-documentation-bridge-").FullName;
    private static readonly string[] InvalidRequestCodes = ["VALIDATION_ERROR", "INVALID_REQUEST"];

    /// <summary>向两个正式宿主入口发送已下线的刷新请求时, 拒绝该方法并且不产生写入回执.</summary>
    [Fact]
    public async Task RetiredRefreshIsRejectedAcrossGuiAndMcp()
    {
        const string retired = "documentation.refresh";
        var journal = new ExecutionJournal(root);
        var messages = new List<JsonElement>();
        using var session = new BridgeSession(new(false, null), new(new RuntimeEnvironment()),
            raw => messages.Add(JsonSerializer.Deserialize<JsonElement>(raw)), "test", documentation: new(), mcpJournal: journal);
        var refusal = await Assert.ThrowsAsync<AppException>(() => session.InvokeMcpAsync(retired, Json(new { }), default));
        Assert.Equal("MCP_METHOD_NOT_ALLOWED", refusal.Code);
        await session.ReceiveAsync(OriginPolicy.Production,
            Json(new { id = "retired", protocolVersion = 1, method = retired, @params = new { } }).GetRawText());
        var response = Assert.Single(messages);
        Assert.Equal("retired", response.GetProperty("id").GetString());
        Assert.Equal("UNKNOWN_METHOD", response.GetProperty("error").GetProperty("code").GetString());
        Assert.Empty(journal.List());
    }

    /// <summary>查询可省略全部参数. 错别字、数字字符串、非法语言或窗口均不能变成默认值.</summary>
    [Fact]
    public async Task QueryUsesDocumentedDefaultsAndRejectsInvalidInputs()
    {
        var journal = new ExecutionJournal(root);
        using var session = Session(new DocumentationService(), journal);
        var page = Assert.IsType<DocPage>(await session.InvokeMcpAsync("documentation.query", Json(new { }), default));
        Assert.NotEmpty(page.Rows);
        Assert.All(page.Rows, row => Assert.Contains("/zh-cn/dax/", row.ChineseUrl, StringComparison.Ordinal));
        var english = Assert.IsType<DocPage>(await session.InvokeMcpAsync("documentation.query", Json(new { locale = "en-us" }), default));
        Assert.Equal(page.Version, english.Version);
        Assert.NotEmpty(page.Attribution);
        Assert.NotEmpty(english.Attribution);
        Assert.NotEqual(page.Attribution, english.Attribution);
        Assert.Empty(journal.List());
        foreach (var input in new object[] { new { limit = "1" }, new { language = "fr" }, new { limit = 101 }, new { offset = -1 }, new { url = "other" } })
        {
            var refusal = await Assert.ThrowsAsync<AppException>(() => session.InvokeMcpAsync("documentation.query", Json(input), default));
            Assert.Contains(refusal.Code, InvalidRequestCodes);
        }
    }

    /// <summary>显式目录发布四页. 覆盖冲突保留使用者的文件, 精确确认后才能发布新内容.</summary>
    [Fact]
    public async Task ExportBindsDirectoryAndExplicitOverwrite()
    {
        var output = Directory.CreateDirectory(Path.Combine(root, "output")).FullName;
        var journal = new ExecutionJournal(root);
        using var session = Session(new DocumentationService(), journal);
        Assert.Empty(Directory.GetFileSystemEntries(output));
        var export = Assert.IsType<DocExportResult>(await session.InvokeMcpAsync("documentation.export", Json(new { outputPath = output }), default));
        var pages = Directory.GetFiles(output, "*.html");
        Assert.Equal(4, pages.Length);
        Assert.Equal(4, export.Files.Length);
        var first = pages[0];
        await File.WriteAllTextAsync(first, "existing user file");
        var refused = await Assert.ThrowsAsync<AppException>(() => session.InvokeMcpAsync("documentation.export", Json(new { outputPath = output }), default));
        Assert.Equal("DOCUMENTATION_OVERWRITE_REQUIRED", refused.Code);
        Assert.Equal("existing user file", await File.ReadAllTextAsync(first));
        var replaced = Assert.IsType<DocExportResult>(await session.InvokeMcpAsync("documentation.export", Json(new { outputPath = output, allowOverwrite = true }), default));
        Assert.Equal(export.Version, replaced.Version);
        Assert.NotEqual("existing user file", await File.ReadAllTextAsync(first));
        var receipts = journal.List().Select(item => item.Record).ToArray();
        Assert.Equal(2, receipts.Count(item => item.State == "completed" && item.CommitStarted));
        Assert.Single(receipts, item => item.State == "not_committed" && item.ErrorCode == refused.Code);
    }

    /// <summary>已有页在发布阶段拒绝替换时, 前面已替换的页面确实恢复, 回执允许用户重新发起导出.</summary>
    [Fact]
    public async Task RolledBackPublicationRetainsOriginalPagesAndAllowsRetry()
    {
        var output = Directory.CreateDirectory(Path.Combine(root, "output")).FullName;
        var pages = new[] { "dax-category.html", "dax-sort.html", "m-category.html", "m-sort.html" };
        foreach (var page in pages) await File.WriteAllTextAsync(Path.Combine(output, page), page);
        var journal = new ExecutionJournal(root);
        using var session = Session(new DocumentationService(), journal);
        var input = Json(new { outputPath = output, allowOverwrite = true });
        using (File.Open(Path.Combine(output, "m-sort.html"), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var error = await Assert.ThrowsAsync<AppException>(() => session.InvokeMcpAsync("documentation.export", input, default));
            Assert.Equal("DOCUMENTATION_EXPORT_ROLLED_BACK", error.Code);
        }
        foreach (var page in pages) Assert.Equal(page, await File.ReadAllTextAsync(Path.Combine(output, page)));
        var receipt = Assert.Single(journal.List()).Record;
        Assert.True(receipt.CommitStarted);
        Assert.Equal("failed", receipt.State);
        Assert.IsType<DocExportResult>(await session.InvokeMcpAsync("documentation.export", input, default));
    }

    /// <summary>网页不能提供路径或冒充覆盖确认. 目录选择取消正常终结, 不发文件或留下待核验回执.</summary>
    [Fact]
    public async Task GuiRequiresOwnedFolderSelection()
    {
        var journal = new ExecutionJournal(root);
        var chosen = 0;
        var messages = new List<JsonElement>();
        using var session = new BridgeSession(new(false, null), new(new RuntimeEnvironment()), raw => messages.Add(JsonSerializer.Deserialize<JsonElement>(raw)), "test",
            documentation: new(), mcpJournal: journal, chooseDocumentationDirectory: (_, _) => { chosen++; return Task.FromResult<string?>(null); });
        await session.ReceiveAsync(OriginPolicy.Production, Json(new
        {
            id = "injected",
            protocolVersion = 1,
            method = "documentation.export",
            @params = new { outputPath = root, allowOverwrite = true }
        }).GetRawText());
        Assert.Equal("VALIDATION_ERROR", messages.Single().GetProperty("error").GetProperty("code").GetString());
        Assert.Equal(0, chosen);
        messages.Clear();
        await session.ReceiveAsync(OriginPolicy.Production, Json(new { id = "cancel", protocolVersion = 1, method = "documentation.export", @params = new { } }).GetRawText());
        Assert.Equal("CANCELLED", messages.Single().GetProperty("error").GetProperty("code").GetString());
        Assert.Equal(1, chosen);
        Assert.All(journal.List(), item => Assert.False(item.Record.CommitStarted));
    }

    /// <summary>已有同名页时只选择一次目录, 在同一请求询问该目录的覆盖范围. 取消保留原件.</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task GuiOverwriteDecisionStaysBoundToChosenDirectory(bool confirm, bool concurrentChange)
    {
        var directory = Directory.CreateDirectory(Path.Combine(root, "chosen")).FullName;
        var existing = Path.Combine(directory, "dax-sort.html");
        await File.WriteAllTextAsync(existing, "my page");
        var prompt = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        var responses = new List<JsonElement>();
        using var broker = new UiDialogBroker(raw =>
        {
            var message = JsonSerializer.Deserialize<JsonElement>(raw);
            if (message.TryGetProperty("uiDialog", out var dialog)) prompt.TrySetResult(dialog);
        });
        var selections = 0;
        using var session = new BridgeSession(new(false, null), new(new RuntimeEnvironment()), raw => responses.Add(JsonSerializer.Deserialize<JsonElement>(raw)), "test",
            documentation: new(), mcpJournal: new(root), dialogs: broker, chooseDocumentationDirectory: (_, _) =>
            {
                selections++;
                return Task.FromResult<string?>(directory);
            });
        var pending = session.ReceiveAsync(OriginPolicy.Production,
            Json(new { id = "export", protocolVersion = 1, method = "documentation.export", @params = new { } }).GetRawText());
        var dialog = await prompt.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal("documentation.overwriteMessage", dialog.GetProperty("messageKey").GetString());
        Assert.Equal(directory, dialog.GetProperty("messageArgs").GetProperty("directory").GetString());
        if (concurrentChange) await File.WriteAllTextAsync(existing, "new user edit");
        Assert.True(broker.TryRespond(dialog.GetProperty("id").GetString()!, confirm ? "confirm" : "cancel", Json(new { })));
        await pending;
        var response = Assert.Single(responses, message => message.TryGetProperty("id", out _));
        Assert.Equal(1, selections);
        if (concurrentChange)
        {
            Assert.Equal("STALE_BASELINE", response.GetProperty("error").GetProperty("code").GetString());
            Assert.Equal("new user edit", await File.ReadAllTextAsync(existing));
        }
        else if (confirm)
        {
            Assert.Equal(4, response.GetProperty("result").GetProperty("files").GetArrayLength());
            Assert.NotEqual("my page", await File.ReadAllTextAsync(existing));
        }
        else
        {
            Assert.Equal("CANCELLED", response.GetProperty("error").GetProperty("code").GetString());
            Assert.Equal("my page", await File.ReadAllTextAsync(existing));
        }
    }

    /// <summary>命令上下文没有原生选择器, 副作用仍持有完整回执.</summary>
    private static BridgeSession Session(DocumentationService service, ExecutionJournal journal) =>
        new(new(false, null), new(new RuntimeEnvironment()), _ => { }, "test", documentation: service, mcpJournal: journal);

    private static JsonElement Json(object value) => JsonSerializer.SerializeToElement(value, JsonSerializerOptions.Web);

    /// <summary>只清理本测试独占的临时目录.</summary>
    public void Dispose() => Directory.Delete(root, true);
}
