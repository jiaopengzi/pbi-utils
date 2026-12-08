// FilePath    : pbi-utils\src\PbiUtils.Windows\Models\Connected\DesktopLocalDateReports.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 将当前已保存 PBIR 的日期引用证据绑定到同一 Desktop 引擎, 提交前重新核验.

using PbiUtils.Application.Models;
using PbiUtils.Application.Models.Editing;
using PbiUtils.Core;
using PbiUtils.Windows.Desktop;
using PbiUtils.Windows.Desktop.Files;

namespace PbiUtils.Windows.Models.Connected;

internal static class DesktopLocalDateReports
{
    /// <summary>只在读取前后均为同一已保存文件且日期绑定一致时采用当前报表的检查结果.</summary>
    /// <param name="live">当前引擎快照. 旧证据不能跨刷新复用.</param>
    /// <param name="processId">已核实的 Desktop 进程.</param>
    /// <param name="token">取消直接传播, 不将取消当成无引用.</param>
    /// <param name="inspect">读取窗口身份和未保存状态.</param>
    /// <param name="read">通过受限工程读取器取得定义和完整指纹.</param>
    /// <returns>无法读取时仍允许查看模型, 仅将报表证据降为未知.</returns>
    internal static async Task<ProjectSnapshot> ObserveAsync(ProjectSnapshot live, int processId, CancellationToken token,
        Func<int, CancellationToken, Task<DesktopFileTarget>>? inspect = null,
        Func<DesktopFileTarget, CancellationToken, Task<ProjectSnapshot>>? read = null)
    {
        token.ThrowIfCancellationRequested();
        var model = live.Model;
        if (!model.Tables.Any(table => TableDeleteBatch.IsLocalDateTable(table.Name))) return live with { LocalDateReportBaseline = null };
        var unknown = live with
        {
            LocalDateReportBaseline = null,
            Model = model with { Tables = [.. model.Tables.Select(table => table with { LocalDateReport = null })] }
        };
        if (live.Connection is not { Kind: "desktop", FileIdentityStatus: "verified", DesktopHasUnsavedChanges: false, FilePath: { } path }
            || string.IsNullOrEmpty(model.LocalDateBindingId)
            || !(path.EndsWith(".pbip", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".pbir", StringComparison.OrdinalIgnoreCase)))
            return unknown;

        inspect ??= DesktopBridgeClient.InspectAsync;
        read ??= DesktopFileSync.ReadSavedProjectAsync;
        try
        {
            var before = await inspect(processId, token);
            token.ThrowIfCancellationRequested();
            if (before.ProcessId != processId || before.HasUnsavedChanges || !path.Equals(before.Path, StringComparison.OrdinalIgnoreCase)) return unknown;
            var disk = await read(before, token);
            token.ThrowIfCancellationRequested();
            if (disk.ReportFormat != "PBIR" || disk.Model.LocalDateBindingId != model.LocalDateBindingId) return unknown;
            var after = await inspect(processId, token);
            token.ThrowIfCancellationRequested();
            if (after != before) return unknown;
            var checks = disk.Model.Tables.ToDictionary(table => table.Name, table => table.LocalDateReport, StringComparer.OrdinalIgnoreCase);
            return live with
            {
                LocalDateReportBaseline = disk.BaselineId,
                Model = model with { Tables = [.. model.Tables.Select(table => table with { LocalDateReport = checks.GetValueOrDefault(table.Name) })] }
            };
        }
        catch (Exception error) when (error is AppException or IOException or UnauthorizedAccessException or ArgumentException
            or InvalidOperationException or KeyNotFoundException or System.ComponentModel.Win32Exception or System.Text.Json.JsonException)
        {
            token.ThrowIfCancellationRequested();
            return unknown;
        }
    }

    /// <summary>在最终提交边界重新读取绑定报表, 逐批核实已确认的目标仍然没有引用.</summary>
    /// <param name="baseline">进入模型事务时的权威快照.</param>
    /// <param name="processId">原 Desktop 进程.</param>
    /// <param name="edits">已暂存操作, 仅复核专用清理名单.</param>
    /// <param name="token">提交前允许取消.</param>
    /// <exception cref="AppException">身份、报表或检查结果变化时终止事务.</exception>
    internal static async Task VerifyAsync(ProjectSnapshot baseline, int processId, IReadOnlyList<ModelEditRequest> edits, CancellationToken token)
    {
        var current = await ObserveAsync(baseline, processId, token);
        RequireUnchanged(baseline, current);
        foreach (var edit in edits.Where(edit => edit.Operation == TableDeleteBatch.RemoveLocalDateTables))
            TableDeleteBatch.Parse(edit.Value).RequireReportClear(current.Model);
    }

    /// <summary>拒绝确认期间另存、未保存、引用变化或证据丢失. 不重放已确认名单.</summary>
    /// <exception cref="AppException">未取得同一工程的完整指纹时拒绝提交.</exception>
    internal static void RequireUnchanged(ProjectSnapshot baseline, ProjectSnapshot current)
    {
        if (string.IsNullOrEmpty(baseline.LocalDateReportBaseline) || baseline.LocalDateReportBaseline != current.LocalDateReportBaseline
            || baseline.Connection?.FilePath is not { } path || !path.Equals(current.Connection?.FilePath, StringComparison.OrdinalIgnoreCase))
            throw new AppException("STALE_BASELINE", "报表引用状态已变化或无法核实，请保存工程并刷新模型后重试。", 3);
    }
}
