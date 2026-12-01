// FilePath    : pbi-utils\src\PbiUtils.Infrastructure\Documentation\DocumentationRequestCooldown.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 在一轮文档采集中协调并发请求对 Microsoft Learn 限流的等待.

namespace PbiUtils.Infrastructure.Documentation;

/// <summary>使用单调时钟维护本轮 Learn 请求的最长有效冷却时间.</summary>
internal sealed class DocumentationRequestCooldown(TimeProvider clock, Action<TimeSpan>? rateLimitWait = null)
{
    private readonly Lock gate = new();
    private long started = clock.GetTimestamp();
    private TimeSpan duration;

    /// <summary>等待至少 delay 后再发起请求, 与其他请求的冷却重叠时保留更长的结束时间.</summary>
    internal void Extend(TimeSpan delay)
    {
        bool starting;
        lock (gate)
        {
            var now = clock.GetTimestamp();
            var remaining = duration - clock.GetElapsedTime(started, now);
            if (delay <= TimeSpan.Zero || delay <= remaining) return;
            starting = remaining <= TimeSpan.Zero;
            started = now;
            duration = delay;
        }
        if (starting) rateLimitWait?.Invoke(delay);
    }

    /// <summary>等待当前及等待期间延长的冷却时间, 取消时停止等待并传播取消异常.</summary>
    internal async Task WaitAsync(CancellationToken token)
    {
        while (true)
        {
            TimeSpan remaining;
            lock (gate) remaining = duration - clock.GetElapsedTime(started);
            if (remaining <= TimeSpan.Zero) return;
            await Task.Delay(remaining, clock, token).ConfigureAwait(false);
        }
    }
}
