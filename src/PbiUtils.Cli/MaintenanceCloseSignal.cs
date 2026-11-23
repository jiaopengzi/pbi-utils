// FilePath    : pbi-utils\src\PbiUtils.Cli\MaintenanceCloseSignal.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 将当前用户安装维护的关闭请求交给 CLI 和 MCP 的命令取消流程.

namespace PbiUtils.Cli;

/// <summary>每个 CLI 进程单独接收一次维护请求, 进程退出前排空取消回调.</summary>
internal sealed class MaintenanceCloseSignal : IDisposable
{
    private readonly EventWaitHandle signal;
    private readonly RegisteredWaitHandle registration;

    /// <summary>创建跨 Windows 会话、仅当前用户可访问的事件, 注册命令取消回调.</summary>
    /// <param name="cancellation">当前命令的取消源, 生命周期覆盖本实例.</param>
    /// <exception cref="UnauthorizedAccessException">当前身份无法创建或打开该事件.</exception>
    internal MaintenanceCloseSignal(CancellationTokenSource cancellation)
    {
        signal = new EventWaitHandle(false, EventResetMode.AutoReset, $"pbi-utils-close-{Environment.ProcessId}",
            new NamedWaitHandleOptions { CurrentUserOnly = true, CurrentSessionOnly = false });
        try
        {
            registration = ThreadPool.RegisterWaitForSingleObject(signal, (_, _) => cancellation.Cancel(),
                null, Timeout.Infinite, executeOnlyOnce: false);
        }
        catch { signal.Dispose(); throw; }
    }

    /// <summary>等待正在运行的回调结束后释放事件, 允许调用方安全释放命令取消源.</summary>
    public void Dispose()
    {
        using var drained = new ManualResetEvent(false);
        if (registration.Unregister(drained)) drained.WaitOne();
        signal.Dispose();
    }
}
