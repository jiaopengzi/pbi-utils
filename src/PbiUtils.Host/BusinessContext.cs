// FilePath    : pbi-utils\src\PbiUtils.Host\BusinessContext.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 为认证连接分发 GUI/MCP/CLI 的固定入口, 独立拥有业务和提交排空生命周期.

using PbiUtils.Infrastructure.Logging;
using PbiUtils.Infrastructure.Input;
using PbiUtils.Host.Bridge.Session;
using PbiUtils.Application.Logging;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Protocol;
using PbiUtils.Application;
using PbiUtils.Core;
using PbiUtils.Host.Bridge;
using PbiUtils.Infrastructure;
using PbiUtils.Infrastructure.Commands;
using PbiUtils.Infrastructure.Gui;
using PbiUtils.Infrastructure.Hosting;
using PbiUtils.Infrastructure.Mcp;

namespace PbiUtils.Host;

internal sealed partial class BusinessContext : IBusinessHostContext, IMcpDesktopContext
{
    private readonly BusinessHostRegistration registration;
    private readonly string userRoot;
    private readonly LoggingRuntime logging;
    private readonly HostGuiInteractions? gui;
    private readonly GuiDocumentContext document = new();
    private readonly Lock lifecycle = new();
    private readonly HashSet<TaskCompletionSource> calls = [];
    private readonly ClientEventDelivery events;
    private Task? disposal;
    private bool resetScheduled;

    /// <summary>只有完成 OS 身份核验的服务端工厂可以构造, 不在握手中发起 GUI 回调.</summary>
    private BusinessContext(BusinessHostRegistration registration, BusinessHostPeer peer, string userRoot, LoggingRuntime logging)
    {
        this.registration = registration;
        this.userRoot = userRoot;
        this.logging = logging;
        gui = registration.Options.Kind == "gui" ? new HostGuiInteractions(peer, logging.Factory.CreateLogger<HostGuiInteractions>()) : null;
        events = new ClientEventDelivery(peer.SendEventAsync, logging.Factory.CreateLogger<BusinessContext>());
    }

    /// <summary>构造失败仍异步排空已转交的业务资源, 不泄漏半成品上下文.</summary>
    public static async Task<IBusinessHostContext> CreateAsync(BusinessHostRegistration registration, BusinessHostPeer peer, string userRoot, LoggingRuntime logging,
        IBusinessHostMcpConnections? mcpConnections = null)
    {
        var context = new BusinessContext(registration, peer, userRoot, logging);
        try { context.Compose(userRoot, logging, registration.Options.Kind == "gui" ? mcpConnections : null); return context; }
        catch (Exception error)
        {
            try { await context.DisposeAsync(); }
            catch (Exception cleanup)
            {
                error.Data["HostContextCleanupFailed"] = true;
                using var operation = BusinessLog.Begin(logging.Factory.CreateLogger<BusinessContext>(), "Host.ContextConstructionCleanup");
                operation.Fail(cleanup);
            }
            throw;
        }
    }

    /// <summary>MCP 只能观察自己的后台上下文身份, 不枚举或采用其他客户端.</summary>
    public string SessionId => registration.ContextId;

    /// <summary>客户端类型决定固定入口, 请求参数不能扩大角色或写入权限.</summary>
    public async Task<JsonElement> InvokeAsync(string method, JsonElement parameters, CancellationToken token)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (lifecycle)
        {
            if (disposal is not null) throw new AppException("HOST_CONTEXT_CLOSED", "当前业务会话正在关闭", 3);
            calls.Add(completion);
        }
        try { return await InvokeCoreAsync(method, parameters, token); }
        finally { lock (lifecycle) { calls.Remove(completion); completion.TrySetResult(); } }
    }

    /// <summary>只在已登记的调用生命周期内执行固定客户端分发.</summary>
    private async Task<JsonElement> InvokeCoreAsync(string method, JsonElement parameters, CancellationToken token)
    {
        JsonInputValidation.RejectDuplicates(parameters);
        if (registration.Options.Kind == "gui") return await InvokeGuiAsync(method, parameters, token);
        var kind = registration.Options.Kind;
        if (method == kind + ".tools" || method == kind + ".call")
        {
            // 普通 CLI 仅在显式使用业务目录时创建运行时, cli.run 不承担工具目录的初始化开销.
            McpBusinessRuntime runtime;
            lock (lifecycle)
            {
                if (disposal is not null) throw new AppException("HOST_CONTEXT_CLOSED", "当前业务会话正在关闭", 3);
                runtime = mcp ??= new McpBusinessRuntime(registration.Options.AllowWrite, userRoot, logging.Factory, desktopContext: this);
            }
            if (method == kind + ".tools")
            {
                RequireEmpty(parameters);
                return GuiHostJson.Element(runtime.Tools.Where(tool => kind == "mcp" || IsCliTool(tool.Name)));
            }
            var request = parameters.Deserialize<CallToolRequestParams>(JsonSerializerOptions.Web)
                ?? throw Invalid();
            if (kind == "cli" && (!IsCliTool(request.Name) || !runtime.ContainsTool(request.Name)))
                throw new AppException("INVALID_ARGUMENT", "未知 CLI 业务名, 请使用 desktop list");
            var result = await runtime.CallAsync(request, token);
            return GuiHostJson.Element(new { result.IsError, result.StructuredContent });
        }
        if (registration.Options.Kind == "cli" && method == "cli.run")
        {
            if (!registration.Options.AllowWrite) throw new AppException("HOST_METHOD_NOT_ALLOWED", "当前只读 CLI 会话仅可调用只读业务", 3);
            var input = parameters.Deserialize<CliInput>(GuiHostJson.Options) ?? throw Invalid();
            if (input.Args.Length == 0 || input.Args.Length > 128 || input.Args.Any(value => value is null || value.Length > 32768)
                || !Path.IsPathFullyQualified(input.WorkingDirectory) || input.WorkingDirectory.Length > 2048) throw Invalid();
            var result = await CliBusinessCommands.RunAsync(input.Args, userRoot, logging.Factory, token,
                progress: events.SendCliProgress, workingDirectory: input.WorkingDirectory);
            await events.FlushAsync();
            return GuiHostJson.Element(result);
        }
        throw new AppException("HOST_METHOD_NOT_ALLOWED", "此客户端不能调用该后台入口", 3);
    }

    /// <summary>只在本 MCP 上下文调用白名单模型能力, 凭据和 GUI 回答不在目录内.</summary>
    public async Task<McpDesktopResult> InvokeAsync(string method, JsonElement parameters, long? connectionRevision, CancellationToken token)
    {
        if (registration.Options.Kind is not ("mcp" or "cli") || !McpDesktopCatalog.TryGet(method, out var operation))
            throw new AppException("MCP_METHOD_NOT_ALLOWED", "此方法不是本客户端可用能力", 3);
        if (!operation.ReadOnly && !registration.Options.AllowWrite)
            throw new AppException("MCP_WRITE_DISABLED", "当前 MCP 为只读模式", 3);
        long? observed = null;
        var value = await bridge!.InvokeMcpAsync(method, parameters, token, connectionRevision, revision => observed = revision);
        if (value is McpDesktopResult classified) return classified with { ConnectionRevision = observed };
        var outcome = BridgeSession.ClassifyResult(value);
        return new(value, outcome.IsError, outcome.ErrorCode, outcome.NeedsVerification, observed);
    }

    /// <summary>后台业务只排队结构化消息, 不在提交回调同步等待远端 UI.</summary>
    /// <param name="message">宿主生成的完整 JSON, 入队时绑定当前请求的文档代际.</param>
    private void Send(string message)
    {
        if (gui is not null) events.SendBridgeMessage(gui.CurrentEpoch ?? document.Epoch, message, gui.DocumentationQueryId);
    }

    /// <summary>EOF 只关闭本连接, 提交和回执排空后才释放账号、工作区及消息队列.</summary>
    public ValueTask DisposeAsync()
    {
        lock (lifecycle) return new(disposal ??= DisposeCoreAsync());
    }

    private async Task DisposeCoreAsync()
    {
        Task[] pending;
        lock (lifecycle) pending = [.. calls.Select(call => call.Task)];
        Exception? failure = null;
        try { if (mcp is not null) await mcp.DisposeAsync(); }
        catch (Exception error) { failure = error; }
        try { if (bridge is not null) await bridge.ShutdownAsync(); }
        catch (Exception error) { failure ??= error; }
        finally
        {
            // Bridge Flight 完成后, 原 GUI 调用仍可能正在 flush 最后一条结果, 必须先排空外层请求再关闭发送队列.
            await Task.WhenAll(pending);
            dialogs?.Dispose();
            cloud?.Dispose();
            await events.CompleteAsync();
        }
        if (failure is not null) throw new AppException("SHUTDOWN_FAILED", "当前业务会话资源未能完整释放", 4);
    }

    private sealed record CliInput(string[] Args, string WorkingDirectory);
    /// <summary>连接协议自省仅供 MCP, CLI 业务使用同一显式工具白名单与独立会话.</summary>
    private static bool IsCliTool(string name) => name is not ("server_info" or "desktop_sessions");
    private static AppException Invalid() => new("INVALID_REQUEST", "后台请求字段无效", 2);
    private static void RequireEmpty(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Object || value.EnumerateObject().Any()) throw Invalid();
    }
}
