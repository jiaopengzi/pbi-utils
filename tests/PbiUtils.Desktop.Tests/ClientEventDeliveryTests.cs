// FilePath    : pbi-utils\tests\PbiUtils.Desktop.Tests\ClientEventDeliveryTests.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 验证客户端事件的顺序、文档代际、关闭排空及传输失联处理.

using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using PbiUtils.Core;
using PbiUtils.Host;
using PbiUtils.Infrastructure.Gui;
using Xunit;

namespace PbiUtils.Desktop.Tests;

public sealed class ClientEventDeliveryTests
{
    /// <summary>前一条发送未结束时, 后续消息和关闭均等待, 进度原文档释放后仍可投递.</summary>
    [Fact]
    public async Task FlushAndCloseWaitForOrderedDelivery()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var received = new List<(string Name, JsonElement Payload)>();
        var events = new ClientEventDelivery(async (name, payload, _) =>
        {
            started.TrySetResult();
            await release.Task;
            received.Add((name, payload));
        }, NullLogger.Instance);

        events.SendBridgeMessage(7, """{"id":"response"}""");
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        using (var document = JsonDocument.Parse("""{"stage":"done"}"""))
            events.SendCliProgress(document.RootElement);
        var flushed = events.FlushAsync();
        var closed = events.CompleteAsync();
        try
        {
            Assert.False(flushed.IsCompleted);
            Assert.False(closed.IsCompleted);
        }
        finally { release.SetResult(); }
        await Task.WhenAll(flushed, closed).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Collection(received, first =>
        {
            Assert.Equal("bridge.message", first.Name);
            var message = first.Payload.Deserialize<GuiHostMessage>(GuiHostJson.Options)!;
            Assert.Equal(7, message.DocumentEpoch);
            Assert.Equal("response", message.Message.GetProperty("id").GetString());
        }, second =>
        {
            Assert.Equal("cli.progress", second.Name);
            Assert.Equal("done", second.Payload.GetProperty("stage").GetString());
        });
    }

    /// <summary>第一次发送失败后, 已排队的屏障和后续屏障均报告连接丢失, 关闭不重放已受理事件.</summary>
    [Fact]
    public async Task FailedDeliveryReleasesWaitersWithoutRetry()
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var sends = 0;
        var events = new ClientEventDelivery(async (_, _, _) =>
        {
            sends++;
            await release.Task;
            throw new IOException("test disconnect");
        }, NullLogger.Instance);

        events.SendBridgeMessage(0, "{}");
        events.SendBridgeMessage(0, "{}");
        var flushed = events.FlushAsync();
        release.SetResult();
        var error = await Assert.ThrowsAsync<AppException>(() => flushed.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal("BUSINESS_HOST_CONNECTION_LOST", error.Code);
        events.SendCliProgress(JsonSerializer.SerializeToElement(new { stage = "late" }));
        error = await Assert.ThrowsAsync<AppException>(() => events.FlushAsync().WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal("BUSINESS_HOST_CONNECTION_LOST", error.Code);
        await events.CompleteAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(1, sends);
    }
}
