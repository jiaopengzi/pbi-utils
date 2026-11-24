// FilePath    : pbi-utils\src\PbiUtils.Host\Bridge\Session\BridgeSession.ConnectionMonitor.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 监视单客户端已绑定的在线模型, 排空前台操作后发布失联代际.

using PbiUtils.Application.Models;
using PbiUtils.Core;

namespace PbiUtils.Host.Bridge.Session;

public sealed partial class BridgeSession
{
    private CancellationTokenSource? monitorCancellation;
    private Task monitorDrain = Task.CompletedTask;
    private bool connectionRecoveryOnly;

    /// <summary>在选择锁内更换监听目标. 已取消的 SDK 探测先排空, 不叠加后台会话.</summary>
    private void MonitorProject(ProjectSnapshot? snapshot)
    {
        monitorCancellation?.Cancel();
        monitorCancellation = null;
        connectionRecoveryOnly = false;
        if (connections is null || snapshot?.Connection?.Kind is not ("desktop" or "ssas-xmla" or "powerbi-service")
            || !snapshot.ProjectPath.StartsWith("model://", StringComparison.Ordinal)) return;
        var source = monitorCancellation = new CancellationTokenSource();
        // 后台通知绑定当前文档, 不继承发起连接请求的 AsyncLocal 身份和日志作用域.
        using (ExecutionContext.SuppressFlow())
            monitorDrain = MonitorConnectionAsync(monitorDrain, snapshot.ProjectPath, snapshot.ProjectId, snapshot.Connection.Kind == "desktop", source);
    }

    /// <summary>只探测原句柄. 本机约两秒、远端约十五秒检查一次, 连续失败才发布, 不以单次网络抖动断开.</summary>
    /// <param name="previous">前一目标可能仍在退出的同步 SDK 调用.</param>
    /// <param name="path">每次注册唯一的后端句柄.</param>
    /// <param name="projectId">已连接的权威模型身份.</param>
    /// <param name="local">原目标是否为本机 Desktop.</param>
    /// <param name="source">本轮专属取消来源, 由本方法最后释放.</param>
    private async Task MonitorConnectionAsync(Task previous, string path, string projectId, bool local, CancellationTokenSource source)
    {
        var token = source.Token;
        var poll = TimeSpan.FromSeconds(local ? 2 : 15);
        var retry = TimeSpan.FromSeconds(2);
        var failures = 0;
        bool? lastDirty = null;
        try
        {
            await previous.ConfigureAwait(false);
            while (true)
            {
                await Task.Delay(failures == 0 ? poll : retry, requestTimeProvider ?? TimeProvider.System, token).ConfigureAwait(false);
                bool recovery;
                lock (sync)
                {
                    if (disposed || source != monitorCancellation) return;
                    // 监听不占用前台门闩; 连接、回读和提交已经在执行时, 等下一轮再启动 SDK 探测.
                    if (flights.Values.Any(f => f.BindsConnection) || projectGate.CurrentCount == 0) continue;
                    recovery = connectionRecoveryOnly;
                }
                if (!recovery)
                {
                    try
                    {
                        using var budget = CancellationTokenSource.CreateLinkedTokenSource(token);
                        budget.CancelAfter(TimeSpan.FromSeconds(15));
                        var dirty = await connections!.VerifyConnectionAsync(path, projectId, budget.Token).ConfigureAwait(false);
                        budget.Token.ThrowIfCancellationRequested();
                        if (local && dirty.HasValue && dirty != lastDirty && PublishDesktopFileState(path, projectId, source, dirty.Value))
                            lastDirty = dirty;
                        failures = 0;
                        continue;
                    }
                    catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
                    catch (Exception)
                    {
                        // 两次独立探测均失败才撤销连接; 既不泄露 SDK 原文, 也不自动重连.
                        if (++failures < 2) continue;
                    }
                }

                lock (sync)
                {
                    if (disposed || source != monitorCancellation || path != projectPath || projectId != workspaceId) return;
                    // 探测期间可能有前台操作进入. 先交付其终态, 不用旧失败撤销新注册.
                    if (flights.Values.Any(f => f.BindsConnection) || !projectGate.Wait(0)) continue;
                    try { if (ReleaseLostTarget(path, projectId)) return; }
                    finally { projectGate.Release(); }
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally
        {
            lock (sync)
            {
                if (monitorCancellation == source) monitorCancellation = null;
                source.Dispose();
            }
        }
    }

    /// <summary>仅向当前文档发布原目标的文件状态. 队列繁忙时返回 false, 下一次探测会重发.</summary>
    private bool PublishDesktopFileState(string path, string projectId, CancellationTokenSource source, bool dirty)
    {
        lock (sync)
        {
            if (disposed || source != monitorCancellation) return false;
            try { Send(new { protocolVersion = 1, desktopFileState = new { projectPath = path, projectId, hasUnsavedChanges = dirty } }); }
            catch (AppException error) when (error.Code == "GUI_DELIVERY_BUSY") { return false; }
            return true;
        }
    }

    /// <summary>在会话锁和工程门闩内发布准确失联结果. 返回 true 表示目标已释放, false 保留原核验上下文或稍后重试投递.</summary>
    private bool ReleaseLostTarget(string path, string projectId)
    {
        var pending = edits?.HasPendingChanges == true;
        if (pending && connectionRecoveryOnly) return false;
        // 通知排队失败时保留原代际和注册; 前台收到通知后必须经过同一会话锁才能处理下一请求.
        void NotifyLoss()
        {
            Send(new
            {
                protocolVersion = 1,
                workspaceChanged = new
                {
                    revision = connectionRevision + 1,
                    project = (ProjectSnapshot?)null,
                    requestId = "",
                    connectionLost = new { projectPath = path, projectId, recoveryPending = pending }
                }
            });
            connectionRevision++;
        }
        try
        {
            if (!pending && edits is not null) edits.Select(null, NotifyLoss);
            else NotifyLoss();
        }
        catch (AppException error) when (error.Code is "BUSY" or "UNSAVED_CHANGES" or "GUI_DELIVERY_BUSY") { return false; }
        connectionRecoveryOnly = pending;
        if (pending) return false;
        connections!.Disconnect();
        projectPath = null;
        workspaceId = null;
        connectionKind = null;
        return true;
    }
}
