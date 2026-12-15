// FilePath    : pbi-utils\src\PbiUtils.Windows\Models\Connected\DesktopMeasureReports.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 在原模型事务前确认报表保存范围, 提交后只更新已核实的增强报表引用.

using PbiUtils.Application.Logging;
using PbiUtils.Application.Models;
using PbiUtils.Application.Models.Editing;
using PbiUtils.Core;
using PbiUtils.Infrastructure.Models;
using PbiUtils.Infrastructure.Projects;
using PbiUtils.Windows.Desktop;
using PbiUtils.Windows.Desktop.Files;
using TOM = Microsoft.AnalysisServices.Tabular;

namespace PbiUtils.Windows.Models.Connected;

public sealed partial class ConnectedModelReader
{
    /// <summary>比较同一操作的初始和最终度量, 只有绑定改变才读取 PBIR. 普通公式、格式和新增由 TOM 提交事件更新画布.</summary>
    /// <param name="baseline">当前会话已观测的模型和文件身份.</param>
    /// <param name="process">已重新发现的 Desktop 进程.</param>
    /// <param name="measures">第一次编辑前的原对象绑定.</param>
    /// <param name="database">已经校验并暂存的同一操作对象.</param>
    /// <param name="edits">本次精确授权的编辑, 网页参数不具备保存授权.</param>
    /// <param name="token">提交之前可取消, 拒绝确认时不写模型或文件.</param>
    /// <returns>需要在提交前保护的报表基线. 不变的字段绑定不创建文件计划.</returns>
    /// <exception cref="AppException">目标不明确、引用无法解析、用户取消或无文件授权.</exception>
    private async Task<DesktopMeasureReport?> PrepareReportAsync(ProjectSnapshot baseline, DesktopProcessTarget process,
        ReportMeasureChanges.Snapshot measures, TOM.Database database, IReadOnlyList<ModelEditRequest> edits, CancellationToken token)
    {
        var changes = await Task.Run(() => measures.Compare(database.Model), token);
        if (!changes.Changed || changes.Renames.Count == 0 && changes.Removed.Count == 0) return null;
        if (baseline.Connection is not { FileIdentityStatus: "verified", FilePath: { } path }
            || Path.GetExtension(path).ToLowerInvariant() is not (".pbip" or ".pbir"))
        {
            // PBIX 没有可核实的引用写入能力. 既有显式删除仍按模型删除确认执行.
            if (changes.Renames.Count == 0) return null;
            throw DesktopMeasureReport.Unsupported();
        }
        var file = await DesktopBridgeClient.InspectAsync(process.ProcessId, token);
        if (process.Started != file.Started || !path.Equals(file.Path, StringComparison.OrdinalIgnoreCase))
            throw DesktopMeasureReport.Changed();
        var disk = await DesktopFileSync.ReadSavedProjectAsync(file, token);
        if (disk.ReportFormat != "PBIR")
        {
            if (changes.Renames.Count == 0) return null;
            throw DesktopMeasureReport.Unsupported();
        }
        var update = await Task.Run(() => PbirMeasureUpdate.Prepare(disk, changes, token), token);
        DesktopMeasureReport.RequireClean(file);
        var report = new DesktopMeasureReport(file, disk, update);
        if (report.NeedsSave)
        {
            await report.RequireSavedModelAsync(baseline.BaselineId, token);
            await DesktopBridgeClient.RequireReportReloadAsync(file, token);
            await DesktopMeasureReport.ConfirmAsync(disk.ProjectPath, update.ChangedFileCount, confirmReportSave,
                edits is [{ Configuration.Request.AllowReportSave: true }], token);
        }
        return report;
    }

    /// <summary>提交及模型权威回读已经完成. 单独排空文件保存和报表重载, 失败保留已完成事实, 不能重放原操作.</summary>
    /// <param name="target">原引擎的后端身份, 不能由磁盘模型代替.</param>
    /// <param name="saved">已在原实例独立回读的完整基线.</param>
    /// <param name="report">仅用于本次已批准保存的报表计划.</param>
    /// <returns>实际保存及报表重载结果, 含失败时的明确核验提示.</returns>
    private async Task<ProjectSnapshot> CompleteReportAsync(Target target, ProjectSnapshot saved, DesktopMeasureReport report)
    {
        using var operation = BusinessLog.Begin(log, "DesktopFile.SyncAndSave");
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var token = deadline.Token;
        var persisted = false;
        var applied = false;
        try
        {
            await DesktopFileSync.SaveForReportAsync(report.File, saved.BaselineId, async ct =>
            {
                await VerifyModelAsync(ct);
                await report.VerifyOriginalAsync(ct);
            }, token);
            persisted = true;
            await VerifyModelAsync(token);
            await report.VerifyUniqueWindowAsync(token);
            report.Update.Apply(token);
            applied = true;
            await report.RequireSavedModelAsync(saved.BaselineId, token);
            await VerifyModelAsync(token);
            report.Update.VerifyApplied(token);
            await DesktopBridgeClient.ReloadReportAsync(report.File, token);
            await report.VerifyTargetAsync(token);
            report.Update.VerifyApplied(token);
            await VerifyModelAsync(token);
            operation.Complete();
            return WithResult(new(true, true, true, "模型和报表已保存，Power BI Desktop 已重新加载报表引用。"));
        }
        catch (Exception error)
        {
            operation.Fail(error);
            return WithResult(new(true, persisted, false, applied
                ? "模型和报表文件已保存，但未确认 Desktop 重新加载报表。请重新打开工程核对，勿重复提交。"
                : "模型已提交，但报表引用未能完整同步。请核对 Desktop 与工程文件，勿重复提交。", "REPORT_SYNC_FAILED"));
        }

        // 保存整个文档前和报表重载前后继续验证原引擎, 绝不把同名文件当成原实例.
        async Task VerifyModelAsync(CancellationToken ct)
        {
            await DesktopTargetAsync(saved.ProjectPath, ct);
            var authority = await ReadDesktopAuthorityAsync(target, ct);
            if (authority.ProjectId != saved.ProjectId || authority.BaselineId != saved.BaselineId)
                throw DesktopMeasureReport.Changed();
        }

        ProjectSnapshot WithResult(ModelSaveResult result) => saved with
        {
            SaveResult = result,
            Connection = saved.Connection! with { DesktopHasUnsavedChanges = result.ErrorCode is null ? false : null },
            Warnings = [.. saved.Warnings.Where(warning => warning != ManualSaveNotice)]
        };
    }
}
