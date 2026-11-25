// FilePath    : pbi-utils\src\PbiUtils.Infrastructure\Projects\PbipModelEditing.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : PBIP 内存草稿创建和批量事务保存, 复用原子替换及失败恢复.

using PbiUtils.Infrastructure.Models.Pbip;
using PbiUtils.Infrastructure.Models;
using PbiUtils.Infrastructure.Models.Configuration;
using PbiUtils.Application.Models.Configuration;
using PbiUtils.Application.Models.Editing;
using PbiUtils.Application.Models;
using PbiUtils.Application;
using PbiUtils.Core;
using TOM = Microsoft.AnalysisServices.Tabular;

namespace PbiUtils.Infrastructure.Projects;

public sealed partial class ChangeWorkspace
{
    /// <summary>从已验证的离线定义创建草稿, 草稿接管私有模型并在保存时提交暂存的编辑.</summary>
    /// <param name="baseline">已读取的具体 PBIP 及其完整基线.</param>
    /// <param name="token">读取及复核基线的取消令牌.</param>
    /// <returns>由调用方负责释放的可保存草稿.</returns>
    /// <exception cref="AppException">离线入口无效、只读、基线变化或存在未应用的修改.</exception>
    public Task<IModelDraft> CreateDraftAsync(ProjectSnapshot baseline, CancellationToken token) => Task.Run<IModelDraft>(async () =>
    {
        var db = await ReadBaselineDatabaseAsync(baseline, token);
        return new MemoryModelDraft(baseline, db, (edits, ct, committing) => SaveDraftAsync(baseline, edits, committing, ct));
    }, token);

    /// <summary>在私有 TOM 上应用冻结配置并映射预览, 文件资产持续由准备计划持有.</summary>
    /// <param name="baseline">准备该计划时观察的离线 PBIP 身份与完整基线.</param>
    /// <param name="plan">调用方持有的冻结配置, 仅在本次只读预览期间借用.</param>
    /// <param name="token">模型读取、应用与投影期间的取消令牌.</param>
    /// <returns>实际候选模型的展示信息.</returns>
    /// <exception cref="AppException">源基线、配置或模型绑定无效.</exception>
    internal Task<ModelInfo> PreviewConfigurationAsync(ProjectSnapshot baseline, ModelConfigurationPlan plan, CancellationToken token) => Task.Run(async () =>
    {
        using var db = await ReadBaselineDatabaseAsync(baseline, token);
        ModelConfigurationMutation.Apply(db, plan, token: token);
        var model = ModelSnapshotMapper.Map(db, baseline.Model.Name);
        token.ThrowIfCancellationRequested();
        return model;
    }, token);

    /// <summary>在调用方后台线程读取完整 PBIP 定义并在解析前后复核基线, 失败时释放已打开的模型.</summary>
    /// <param name="baseline">已观察的本地工程入口和基线.</param>
    /// <param name="token">读取和复核期间的取消令牌.</param>
    /// <returns>由调用方独占并负责释放的 TOM 数据库.</returns>
    /// <exception cref="AppException">目标只读、入口无效、基线变化或工程含未应用的修改.</exception>
    private async Task<TOM.Database> ReadBaselineDatabaseAsync(ProjectSnapshot baseline, CancellationToken token)
    {
        if (ModelAccessPolicy.IsReadOnly(baseline) || baseline.ProjectPath.StartsWith("model://", StringComparison.Ordinal)) throw new AppException("READ_ONLY_MODEL", "当前模型只读", 3);
        if (!File.Exists(baseline.ProjectPath) || !Path.GetExtension(baseline.ProjectPath).Equals(".pbip", StringComparison.OrdinalIgnoreCase)) throw new AppException("PBIP_REQUIRED", "编辑需要具体 PBIP 入口", 3);
        await AssertBaselineAsync(baseline, token);
        var definition = baseline.Files.Where(f => Path.GetFileName(f.Path) == "definition.pbism").Single();
        var folder = Path.GetDirectoryName(Path.Combine(Path.GetDirectoryName(baseline.ProjectPath)!, definition.Path))!;
        var db = baseline.ModelFormat == "TMDL" ? TOM.TmdlSerializer.DeserializeDatabaseFromFolder(Path.Combine(folder, "definition"))
            : TOM.JsonSerializer.DeserializeDatabase(File.ReadAllText(Path.Combine(folder, "model.bim")));
        try
        {
            await AssertBaselineAsync(baseline, token);
            return db;
        }
        catch { db.Dispose(); throw; }
    }

    /// <summary>一次保存全部编辑, 保存阶段才创建私有 staging, 原工程通过本轮临时回滚材料逐文件替换.</summary>
    /// <param name="baseline">保留 PBIP 父目录相对文件清单的原始快照.</param>
    /// <param name="edits">已在内存克隆验证的完整编辑批次.</param>
    /// <param name="committing">进入文件替换边界时通知宿主, 此后排空而非取消.</param>
    /// <param name="token">准备及提交前复核阶段的取消令牌.</param>
    /// <returns>完整项目根发布后的 PBIP 快照, 文件清单语义保持不变.</returns>
    /// <exception cref="AppException">完整基线变化或事务发布失败.</exception>
    private Task<ProjectSnapshot> SaveDraftAsync(ProjectSnapshot baseline, IReadOnlyList<ModelEditRequest> edits, Action? committing, CancellationToken token) => Task.Run(async () =>
    {
        var transactionId = await PrepareAsync(baseline, edits, token);
        var saved = await PublishAsync(transactionId, token, committing);
        return saved with { Connection = baseline.Connection, Warnings = [.. saved.Warnings, "当前 PBIP 文件已保存"] };
    }, token);

    /// <summary>外部修改或未应用的 Power Query 更改不能被草稿覆盖.</summary>
    private async Task<ProjectSnapshot> AssertBaselineAsync(ProjectSnapshot baseline, CancellationToken token)
    {
        var fresh = await projects.InspectAsync(baseline.ProjectPath, token);
        if (fresh.BaselineId != baseline.BaselineId) throw new AppException("STALE_BASELINE", "工程在编辑期间发生变化, 未覆盖; 请重新读取", 3);
        if (fresh.Warnings.Any(w => w.Contains("未应用", StringComparison.Ordinal))) throw new AppException("UNAPPLIED_CHANGES", "请先在 Desktop 处理未应用的 Power Query 更改", 3);
        return fresh;
    }
}
