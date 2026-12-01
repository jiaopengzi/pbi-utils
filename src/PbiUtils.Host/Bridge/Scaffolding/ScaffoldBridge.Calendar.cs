// FilePath    : pbi-utils\src\PbiUtils.Host\Bridge\Scaffolding\ScaffoldBridge.Calendar.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 以独立串行队列处理日期预览和覆盖文本解析, 关闭时统一排空.

using System.Text.Json;

namespace PbiUtils.Host.Bridge.Scaffolding;

public sealed partial class ScaffoldBridge
{
    /// <summary>在模型草稿之外排队执行日期请求, 过期时拒绝返回, 关闭时等待已接受请求结束.</summary>
    /// <param name="method">固定日期方法名.</param>
    /// <param name="parameters">已核验的请求参数.</param>
    /// <param name="token">请求的取消令牌.</param>
    /// <returns>当期预览或解析结果; 取消、过期及业务错误向上传播.</returns>
    private async Task<object> HandleCalendarAsync(string method, JsonElement parameters, CancellationToken token)
    {
        int epoch;
        lock (sync)
        {
            ObjectDisposedException.ThrowIf(closed || stopping, this);
            epoch = generation;
            if (calendarPending++ == 0) calendarDrained = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }
        try
        {
            await calendarGate.WaitAsync(token);
            try
            {
                EnsureCurrent(epoch);
                return await calendarBridge.HandleAsync(method, parameters, () => EnsureCurrent(epoch), token);
            }
            finally { calendarGate.Release(); }
        }
        finally
        {
            lock (sync) if (--calendarPending == 0) calendarDrained.TrySetResult();
        }
    }
}
