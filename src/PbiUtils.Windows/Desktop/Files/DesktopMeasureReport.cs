// FilePath    : pbi-utils\src\PbiUtils.Windows\Desktop\Files\DesktopMeasureReport.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 限定度量改名的文件确认、原始报表和已保存模型的独立核验边界.

using PbiUtils.Application.Models;
using PbiUtils.Core;
using PbiUtils.Infrastructure.Models.Configuration;
using PbiUtils.Infrastructure.Projects;

namespace PbiUtils.Windows.Desktop.Files;

/// <summary>一次改名对应的原窗口、磁盘快照和只写报表的精确计划. 常规模型保存不持有此对象.</summary>
internal sealed class DesktopMeasureReport(DesktopFileTarget file, ProjectSnapshot disk, PbirMeasureUpdate update)
{
    private readonly string entryIdentity = ProjectFileIdentity.Read(disk.ProjectPath);
    internal DesktopFileTarget File => file;
    internal PbirMeasureUpdate Update => update;
    internal bool NeedsSave => update.HasChanges;

    /// <summary>仅确认当前报表的独立保存风险. 交互客户端必须收到宿主的明确同意, 无界面客户端必须提供本次配置授权.</summary>
    /// <param name="entry">通过官方绑定取得的实际工程路径.</param>
    /// <param name="count">本轮命中的报表文件数.</param>
    /// <param name="confirm">宿主窗口确认回调, CLI/MCP 不提供.</param>
    /// <param name="approved">精确配置授权是否明确允许本次保存.</param>
    /// <param name="token">等待期间的取消令牌, 晚到的同意不能覆盖取消.</param>
    /// <exception cref="AppException">未获明确保存授权或取消对话框.</exception>
    internal static async Task ConfirmAsync(string entry, int count, Func<string, int, CancellationToken, Task<bool>>? confirm,
        bool approved, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (count == 0) return;
        if (confirm is null)
        {
            if (!approved) throw new AppException("REPORT_SAVE_APPROVAL_REQUIRED",
                "度量值改名涉及报表引用，请确认允许 Desktop 保存当前 PBIP，并在本次请求中设置 allowReportSave=true。", 3);
            return;
        }
        var accepted = await confirm(entry, count, token);
        token.ThrowIfCancellationRequested();
        if (!accepted) throw new AppException("CANCELLED", "操作已取消", 130);
    }

    /// <summary>确认之后、进入提交锁之前复核原文件、模型和挂起查询, 执行期间不能替换实际目标.</summary>
    internal async Task VerifyBeforeCommitAsync(CancellationToken token)
    {
        if (NeedsSave) await VerifyUniqueWindowAsync(token);
        else await VerifyTargetAsync(token);
        await VerifyOriginalAsync(token);
    }

    /// <summary>复用工程级绑定与待应用查询检查. 保存前及替换报表前均须确认同一入口只有原窗口打开.</summary>
    /// <param name="token">发现当前会话 Desktop 窗口时传递取消.</param>
    /// <exception cref="AppException">窗口切换、重复打开工程或有未保存的编辑.</exception>
    internal async Task VerifyUniqueWindowAsync(CancellationToken token)
    {
        var ticket = await DesktopFileSync.PreparePbipAsync(disk, token);
        if (ticket.Target is not { } current || current.ProcessId != file.ProcessId || current.Started != file.Started
            || !file.Path.Equals(current.Path, StringComparison.OrdinalIgnoreCase)) throw Changed();
    }

    /// <summary>核对原窗口未切换且没有未保存编辑, 无法证明时拒绝修改或重载.</summary>
    internal async Task VerifyTargetAsync(CancellationToken token) =>
        RequireClean(await DesktopBridgeClient.VerifyAsync(file, token));

    /// <summary>桌面保存之前再核验模型和报表定义. Desktop 正常保存可替换入口文件, 保存后不再要求旧文件 ID.</summary>
    internal async Task VerifyOriginalAsync(CancellationToken token)
    {
        if ((await DesktopFileSync.ReadSavedProjectAsync(file, token)).BaselineId != disk.BaselineId) throw Changed();
        VerifyFiles(token);
    }

    /// <summary>最后提交边界复核实际入口身份及报表清单, 拒绝确认后新出现的引用或并发修改.</summary>
    internal void VerifyFiles(CancellationToken token)
    {
        if (ProjectFileIdentity.Read(disk.ProjectPath) != entryIdentity) throw Changed();
        update.VerifyOriginal(token);
    }

    /// <summary>只在实际 PBIP 绑定仍唯一且磁盘模型等于目标引擎完整定义时允许保存或重载.</summary>
    /// <param name="expected">提交前或提交后已独立核验的模型指纹.</param>
    /// <param name="token">校验期限, 同步 SDK 仅在调用边界观察取消.</param>
    /// <exception cref="AppException">当前文件有未应用查询或磁盘快照与预期不同.</exception>
    internal async Task RequireSavedModelAsync(string expected, CancellationToken token)
    {
        await DesktopPendingQueries.RequireNoneAsync(file, token);
        var current = await DesktopFileSync.ReadSavedProjectAsync(file, token);
        if (!disk.ProjectPath.Equals(current.ProjectPath, StringComparison.OrdinalIgnoreCase)
            || await ModelConfigurationReadback.FingerprintFileAsync(current, token) != expected) throw Changed();
    }

    /// <summary>不能把已有修改一起保存, 或在有新编辑时从磁盘重载报表.</summary>
    internal static void RequireClean(DesktopFileTarget current)
    {
        if (current.HasUnsavedChanges) throw new AppException("DESKTOP_UNSAVED_CHANGES",
            "Desktop 有未保存的更改，请先保存或撤销，再更新度量值引用。", 3);
    }

    /// <summary>报表与模型必须绑定同一份已确认快照.</summary>
    internal static AppException Changed() => new("STALE_BASELINE", "报表或模型在确认期间发生变化，请重新读取后再试。", 3);

    /// <summary>没有可安全改写的增强报表时, 不能先提交可能造成断引的改名.</summary>
    internal static AppException Unsupported() => new("REPORT_SYNC_UNAVAILABLE", "无法核实当前增强 PBIP 报表，未提交度量值改名。", 3);
}
