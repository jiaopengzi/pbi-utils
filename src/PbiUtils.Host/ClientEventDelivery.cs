// FilePath    : pbi-utils\src\PbiUtils.Host\ClientEventDelivery.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 为单个已认证客户端顺序投递桥接消息或 CLI 进度, 由业务上下文排空后关闭.

using System.Text.Json;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using PbiUtils.Application.Logging;
using PbiUtils.Core;
using PbiUtils.Infrastructure.Gui;
using PbiUtils.Infrastructure.Hosting;

namespace PbiUtils.Host;

/// <summary>拥有一个客户端的有界队列和发送任务. 传输失联只影响投递, 不取消业务提交.</summary>
internal sealed class ClientEventDelivery
{
    private readonly Channel<Outbound> outbound = Channel.CreateBounded<Outbound>(new BoundedChannelOptions(256)
    {
        SingleReader = true,
        FullMode = BoundedChannelFullMode.Wait
    });
    private readonly Task delivery;
    private volatile Exception? deliveryFailure;
    private sealed record Outbound(string? Name, JsonElement Payload = default, TaskCompletionSource? Barrier = null);

    /// <summary>启动唯一的顺序投递任务, 没有事件时异步等待读取.</summary>
    /// <param name="sendEvent">所属已认证连接的定向事件发送器.</param>
    /// <param name="logger">当前业务上下文的日志分类.</param>
    public ClientEventDelivery(BusinessHostEventHandler sendEvent, ILogger logger) => delivery = DeliverAsync(sendEvent, logger);

    /// <summary>排队当前 GUI 文档的结构化消息, 提交回调不等待前台 I/O.</summary>
    /// <param name="documentEpoch">没有原请求作用域时使用的当前文档代际.</param>
    /// <param name="message">宿主生成的完整 JSON 消息.</param>
    /// <param name="request">原业务请求作用域, 用于标记可提供链接授权的成功响应.</param>
    /// <exception cref="AppException">队列已满或已经关闭.</exception>
    public void SendBridgeMessage(long documentEpoch, string message, HostGuiInteractions.RequestScope? request = null)
    {
        if (deliveryFailure is not null) return;
        var envelope = JsonSerializer.Deserialize<JsonElement>(message);
        var documentLinkMethod = request is { Method: "documentation.query" or "udf.catalog" or "udf.localList" or "udf.localGet" or "udf.localSave" }
            && envelope.TryGetProperty("id", out var id) && id.GetString() == request.RequestId && envelope.TryGetProperty("result", out _)
            ? request.Method : null;
        var value = new GuiHostMessage(request?.Epoch ?? documentEpoch, envelope, documentLinkMethod);
        if (!outbound.Writer.TryWrite(new("bridge.message", GuiHostJson.Element(value))))
            throw new AppException("GUI_DELIVERY_BUSY", "前台消息未能及时送达, 请检查连接", 3);
    }

    /// <summary>CLI 阶段进入同一个有界队列, 不同步阻塞业务或丢弃未观察异常.</summary>
    /// <param name="value">阶段消息, 入队前复制以脱离调用方文档生命周期.</param>
    /// <exception cref="AppException">队列已满或已经关闭.</exception>
    public void SendCliProgress(JsonElement value)
    {
        if (deliveryFailure is not null) return;
        if (!outbound.Writer.TryWrite(new("cli.progress", value.Clone())))
            throw new AppException("CLI_DELIVERY_BUSY", "CLI 阶段消息未能及时送达", 3);
    }

    /// <summary>等待此屏障之前的事件全部投递, 失败保留可靠业务状态且不重放.</summary>
    /// <returns>本轮消息排空完成的任务.</returns>
    /// <exception cref="AppException">连接失效, 业务结果需要独立核验.</exception>
    public async Task FlushAsync()
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await outbound.Writer.WriteAsync(new(null, Barrier: completion));
        await completion.Task;
        if (deliveryFailure is not null) throw new AppException("BUSINESS_HOST_CONNECTION_LOST", "前台连接已中断, 请核验操作结果, 不得自动重放", 3);
    }

    /// <summary>在所属上下文的请求全部结束后关闭写入, 等待读取任务处理所有剩余事件与屏障.</summary>
    /// <returns>顺序发送任务的真实终态, 保留其异常.</returns>
    public Task CompleteAsync()
    {
        outbound.Writer.TryComplete();
        return delivery;
    }

    /// <summary>保持进度与终态的入队顺序; 失联后继续完成屏障以唤醒等待方.</summary>
    /// <param name="sendEvent">只投递给所属客户端的事件发送器.</param>
    /// <param name="logger">记录首次发送错误的原业务日志.</param>
    /// <returns>队列关闭并排空后的完成任务.</returns>
    private async Task DeliverAsync(BusinessHostEventHandler sendEvent, ILogger logger)
    {
        await foreach (var item in outbound.Reader.ReadAllAsync())
        {
            if (item.Name is not null && deliveryFailure is null)
            {
                try { await sendEvent(item.Name, item.Payload, CancellationToken.None); }
                catch (Exception error)
                {
                    deliveryFailure = error;
                    using var operation = BusinessLog.Begin(logger, "Host.GuiDelivery");
                    operation.Fail(error);
                }
            }
            item.Barrier?.TrySetResult();
        }
    }
}
