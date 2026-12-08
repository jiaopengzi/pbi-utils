// FilePath    : pbi-utils\src\PbiUtils.Application\Models\Editing\ModelEditService.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 独立客户端模型编辑, 观测基线核对及显式保存和丢弃的共享用例.

using PbiUtils.Application.Udf;
using PbiUtils.Application.Models;
using PbiUtils.Application.Logging;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using PbiUtils.Core;
using System.Text.Json.Serialization;
using PbiUtils.Application.Models.Configuration;

namespace PbiUtils.Application.Models.Editing;

/// <summary>绑定当前模型的编辑参数, 不接受源、输出路径或连接地址.</summary>
public sealed record ModelEditRequest(string Operation, string ObjectName, string Property, string Value, string? Table = null,
    [property: JsonIgnore] ModelConfigurationPlan? Configuration = null)
{
    /// <summary>只由共享编辑服务从权威基线生成, 不作为可序列化的授权输入.</summary>
    [JsonIgnore]
    public MeasureBatch? FormattedMeasures { get; internal init; }
}
/// <summary>后端操作上下文, 保存适配器复核基线后直接写入当前模型或工程, 不创建历史备份.</summary>
public interface IModelDraft : IDisposable, IAsyncDisposable
{
    ProjectSnapshot Snapshot { get; }
    /// <summary>按来源校验暂存; 连接模型失败结束原会话, 离线模型失败保留原草稿.</summary>
    Task ApplyAsync(ModelEditRequest request, CancellationToken token);
    /// <summary>显式提交本轮上下文; 连接模型失败释放原会话, 离线草稿保留既有恢复语义, 提交后不可取消.</summary>
    Task<ProjectSnapshot> SaveAsync(Action? committing, CancellationToken token);
    /// <summary>纯内存草稿默认同步释放; 持有原 TOM 会话的实现必须覆盖并异步排空 SDK 清理.</summary>
    ValueTask IAsyncDisposable.DisposeAsync() { Dispose(); GC.SuppressFinalize(this); return ValueTask.CompletedTask; }
}
/// <summary>文件与 Desktop 共用草稿工厂, 远端模型必须拒绝.</summary>
public interface IModelEditWorkspace
{
    /// <summary>从已授权快照创建原对象操作上下文或离线草稿, 不提交文件或引擎.</summary>
    Task<IModelDraft> CreateDraftAsync(ProjectSnapshot baseline, CancellationToken token);
}
/// <summary>模型已提交后的同步重试, 不得再次应用同一模型操作.</summary>
public interface IModelSaveCompletion
{
    Task<ProjectSnapshot> CompleteSaveAsync(ProjectSnapshot saved, Action? committing, CancellationToken token);
}
/// <summary>集中判断来源读写能力, 不以网页提交的标记授予权限.</summary>
public static class ModelAccessPolicy
{
    /// <summary>只有本地 PBIP 和实际发现的 Desktop 允许编辑.</summary>
    public static bool IsReadOnly(ProjectSnapshot snapshot) => snapshot.Connection?.Kind is { } kind
        ? kind is not ("pbip" or "desktop") : snapshot.ProjectPath.StartsWith("model://", StringComparison.Ordinal);
}
/// <summary>每个客户端独占草稿和已观测基线; 读取草稿不会提交或覆盖源.</summary>
public sealed class ModelEditService(IProjectReader reader, IModelEditWorkspace workspace, ILogger<ModelEditService>? logger = null) : IProjectReader, IDisposable, IAsyncDisposable
{
    private readonly ILogger log = logger ?? NullLogger<ModelEditService>.Instance;
    private readonly SemaphoreSlim gate = new(1, 1);
    private ProjectSnapshot? selected;
    private IModelDraft? draft;
    private bool requiresVerification;
    private Func<CancellationToken, Task>? configurationBeforeSave;
    private Task? disposal;
    private readonly Lock disposalSync = new();
    private bool HasIncompleteDesktopCommit => selected?.Connection?.Kind == "desktop" && selected.SaveResult is { ModelSaved: true, DesktopSynchronized: false };
    public bool HasPendingChanges => requiresVerification || draft?.Snapshot.HasPendingChanges == true || selected?.SaveResult?.ErrorCode is not null || HasIncompleteDesktopCommit;

    /// <summary>在与 工具/手工编辑相同的门闩内执行当前模型的受控只读操作, 不建立草稿或授予写权限.</summary>
    /// <param name="projectId">调用方看到的完整模型身份.</param>
    /// <param name="baselineId">调用方看到的完整结构基线.</param>
    /// <param name="action">持锁执行的只读用例; 如发布外部文件, 须在发布前自行再次权威核验.</param>
    /// <param name="token">取得门闩和操作发布前的取消令牌.</param>
    /// <returns>只读用例的真实结果, 用例发布完成后不再执行可能误报失败的尾部核验.</returns>
    /// <exception cref="AppException">模型忙、未选择、待保存、身份或基线过期时拒绝.</exception>
    public async Task<T> ExecuteReadAsync<T>(string projectId, string baselineId, Func<ProjectSnapshot, CancellationToken, Task<T>> action, CancellationToken token)
    {
        if (!await gate.WaitAsync(0, token)) throw new AppException("BUSY", "模型操作正在执行", 3);
        try
        {
            var baseline = selected ?? throw new AppException("PROJECT_NOT_SELECTED", "请先连接模型", 3);
            if (HasPendingChanges || baseline.HasPendingChanges) throw new AppException("UNSAVED_CHANGES", "请先完成模型保存或核验", 3);
            if (baseline.ProjectId != projectId || baseline.BaselineId != baselineId) throw new AppException("STALE_BASELINE", "模型已变化, 请刷新后重试", 3);
            var fresh = await ReadAuthoritativeAsync(baseline, token);
            return await action(fresh, token);
        }
        finally { gate.Release(); }
    }

    /// <summary>绑定当前目标与完整基线, 在受信目标上下文只读分析; Desktop 读取原连接对象, 与编辑串行.</summary>
    public async Task<UdfLintResult> AnalyzeUdfsAsync(string projectId, string baselineId, CancellationToken token)
    {
        if (!await gate.WaitAsync(0, token)) throw new AppException("BUSY", "模型操作正在执行", 3);
        try
        {
            var baseline = RequireWritable();
            if (HasPendingChanges) throw new AppException("UNSAVED_CHANGES", "请先完成保存或核验后分析函数", 3);
            baseline = await RefreshWritableAsync(token);
            if (baseline.ProjectId != projectId || baseline.BaselineId != baselineId)
                throw new AppException("STALE_BASELINE", "模型已变化, 请刷新后重新分析函数", 3);
            var candidate = await workspace.CreateDraftAsync(baseline, token);
            Exception? primary = null;
            try
            {
                var result = await (candidate as IUdfLintDraft ?? throw new AppException("UNSUPPORTED", "当前目标不支持完整函数分析", 3)).AnalyzeUdfsAsync(token);
                token.ThrowIfCancellationRequested();
                return result;
            }
            catch (Exception error) { primary = error; throw; }
            finally { await ReleaseDraftAsync(candidate, primary); }
        }
        finally { gate.Release(); }
    }

    /// <summary>配置在目标操作上下文验证并复核冻结来源后直接提交; 连接模型在原对象暂存, 无变化不提交.</summary>
    /// <param name="request">已冻结且绑定当前模型的配置请求.</param>
    /// <param name="token">准备和提交开始前的取消令牌.</param>
    /// <param name="committing">宿主进入不可重放提交阶段的回调.</param>
    /// <param name="beforeCommit">提交前再次核验冻结来源的回调, 失败不提交.</param>
    /// <param name="toolWrite">MCP 宿主核验的运行身份和一次授权策略; 普通应用保存无需提供.</param>
    /// <returns>实际保存并回读的模型快照, 无变化时返回当前基线.</returns>
    /// <exception cref="AppException">目标、基线、配置或恢复状态不允许写入.</exception>
    public Task<ProjectSnapshot> EditConfigurationAndSaveAsync(ModelEditRequest request, CancellationToken token,
        Action? committing = null, Func<CancellationToken, Task>? beforeCommit = null,
        (string RunId, ToolWritePolicy Policy)? toolWrite = null) => RunAsync("ModelEdit.Configuration", async () =>
    {
        var baseline = RequireWritable();
        if (HasPendingChanges) throw new AppException("UNSAVED_CHANGES", "上次保存未完成, 请先处理后继续配置", 3);
        baseline = await RefreshWritableAsync(token);
        Validate(request, baseline);
        if (request.Operation != "configuration.apply") throw new AppException("UNSUPPORTED_OPERATION", "此入口只接受冻结的配置", 3);
        IModelDraft? candidate = await workspace.CreateDraftAsync(baseline, token);
        Exception? primary = null;
        try
        {
            await candidate.ApplyAsync(request, token);
            // 同步适配工作完成后仍须观察取消, 无变化也不能跳过取消和本轮操作上下文排空.
            token.ThrowIfCancellationRequested();
            if (!candidate.Snapshot.HasPendingChanges) return baseline;
            if (toolWrite is { } tool)
                await AuthorizeCandidateAsync(tool.RunId, baseline.ProjectId, baseline, candidate.Snapshot, request, tool.Policy, token);
            configurationBeforeSave = beforeCommit;
            draft = candidate; candidate = null;
            return await SaveCoreAsync(committing, token);
        }
        catch (Exception error) { primary = error; throw; }
        finally { if (candidate is not null) await ReleaseDraftAsync(candidate, primary); }
    }, token);

    /// <summary>一次操作完成原对象校验与直接提交, 仅在具体破坏性操作需要时确认, 不创建历史备份.</summary>
    /// <param name="request">绑定当前模型的精确手工修改.</param>
    /// <param name="token">准备和提交开始前的取消令牌.</param>
    /// <param name="committing">宿主进入不可重放提交阶段的回调.</param>
    /// <param name="confirmPrepared">预检通过后用本轮权威基线展示独立确认. 拒绝时抛出取消并释放本次候选.</param>
    /// <returns>提交后的权威模型快照及实际保存阶段.</returns>
    /// <exception cref="AppException">请求、目标、基线或恢复状态不允许写入.</exception>
    public Task<ProjectSnapshot> EditAndSaveAsync(ModelEditRequest request, CancellationToken token, Action? committing = null,
        Func<ProjectSnapshot, CancellationToken, Task>? confirmPrepared = null)
        => RunAsync(TableDeleteBatch.IsDeletion(request.Operation) ? "ModelEdit.DeleteTables" : "ModelEdit.EditAndSave", async () =>
        {
            var baseline = RequireWritable();
            if (HasPendingChanges) throw new AppException("UNSAVED_CHANGES", "上次操作未完成, 请先完成保存或重新读取核验", 3);
            baseline = await RefreshWritableAsync(token);
            var prepared = await PrepareImmediateEditAsync(request, baseline, token);
            IModelDraft? operation = await workspace.CreateDraftAsync(baseline, token);
            Exception? primary = null;
            try
            {
                await operation.ApplyAsync(prepared, token);
                if (confirmPrepared is not null) await confirmPrepared(baseline, token);
                token.ThrowIfCancellationRequested();
                draft = operation; operation = null;
                return await SaveCoreAsync(committing, token, immediateDeletion: TableDeleteBatch.IsDeletion(prepared.Operation));
            }
            catch (Exception error) { primary = error; throw; }
            finally { if (operation is not null) await ReleaseDraftAsync(operation, primary); }
        }, token);

    /// <summary>外部工具原对象暂存后确认真实 before/after; 一次授权只作用于当前运行和基线, 回执持久后才提交.</summary>
    /// <param name="request">外部工具提出的精确修改参数, 不包含授权.</param>
    /// <param name="runId">宿主创建的本轮运行身份.</param>
    /// <param name="workspaceId">宿主绑定的当前工作区身份.</param>
    /// <param name="policy">仅负责 外部工具精确提案确认及一次授权的策略.</param>
    /// <param name="token">提交开始前的取消令牌.</param>
    /// <param name="committing">宿主提交阶段回调.</param>
    /// <param name="beforeCommit">实际提交前可靠写入业务回执的回调.</param>
    /// <param name="phase">准备和授权阶段通知.</param>
    /// <returns>权威回读的修改结果, 不将 Desktop 模型提交等同于报表文件保存.</returns>
    /// <exception cref="AppException">提案无变化、授权拒绝/失效或目标状态不允许写入.</exception>
    public Task<ProjectSnapshot> EditAuthorizedAndSaveAsync(ModelEditRequest request, string runId, string workspaceId, ToolWritePolicy policy,
        CancellationToken token, Action? committing = null, Func<CancellationToken, Task>? beforeCommit = null, Action<string>? phase = null)
        => RunAsync(TableDeleteBatch.IsDeletion(request.Operation) ? "ModelEdit.DeleteTables" : "ModelEdit.AuthorizedEditAndSave", async () =>
        {
            var baseline = RequireWritable();
            if (HasPendingChanges) throw new AppException("UNSAVED_CHANGES", "上次保存未完成, 请先完成保存, 不得重复修改", 3);
            baseline = await RefreshWritableAsync(token);
            var prepared = await PrepareImmediateEditAsync(request, baseline, token);
            IModelDraft? candidate = await workspace.CreateDraftAsync(baseline, token);
            Exception? primary = null;
            try
            {
                await candidate.ApplyAsync(prepared, token);
                await AuthorizeCandidateAsync(runId, workspaceId, baseline, candidate.Snapshot, prepared, policy, token, phase);
                if (beforeCommit is not null) await beforeCommit(token);
                token.ThrowIfCancellationRequested();
                draft = candidate; candidate = null;
                return await SaveCoreAsync(committing, token, immediateDeletion: TableDeleteBatch.IsDeletion(prepared.Operation));
            }
            catch (Exception error) { primary = error; throw; }
            finally { if (candidate is not null) await ReleaseDraftAsync(candidate, primary); }
        }, token);

    /// <summary>直接保存前验证操作; 由权威源重算度量格式化, 保留原始选区作为授权指纹.</summary>
    /// <param name="request">直接提交的原始请求, 不信任客户端提供的计算结果.</param>
    /// <param name="baseline">编辑上下文的权威基线, 已连接 Desktop 的快照已重新读取.</param>
    /// <param name="token">读取和格式化期间的取消信号.</param>
    /// <returns>原请求或附加进程内部强类型格式化候选的请求.</returns>
    /// <exception cref="AppException">请求、基线、格式化或目标校验失败时不进入暂存.</exception>
    private async Task<ModelEditRequest> PrepareImmediateEditAsync(ModelEditRequest request, ProjectSnapshot baseline, CancellationToken token)
    {
        Validate(request, baseline, allowMeasureFormat: true);
        if (request.Operation != "measure.format") return request;
        if (baseline.HasPendingChanges) throw new AppException("UNSAVED_CHANGES", "请先完成模型保存或核验", 3);
        var selection = MeasureFormatRequest.Parse(request.Value);
        var source = baseline.Connection?.Kind == "desktop" ? baseline : await ReadAuthoritativeAsync(baseline, token);
        var batch = await Task.Run(() => MeasureFormatting.Prepare(source, selection, token), token);
        return request with { FormattedMeasures = batch };
    }

    /// <summary>重新读取并核对完整目标、基线及待保存状态, 不接收变化后的定义作为旧请求的来源.</summary>
    /// <param name="baseline">调用方持锁期间上次观察的目标和完整基线.</param>
    /// <param name="token">权威读取的取消信号.</param>
    /// <returns>与已观察定义一致的权威快照.</returns>
    /// <exception cref="AppException">目标或基线变化, 或当前有待处理保存状态.</exception>
    private async Task<ProjectSnapshot> ReadAuthoritativeAsync(ProjectSnapshot baseline, CancellationToken token)
    {
        var fresh = await reader.ReadAsync(baseline.ProjectPath, token);
        token.ThrowIfCancellationRequested();
        if (fresh.ProjectPath != baseline.ProjectPath || fresh.ProjectId != baseline.ProjectId || fresh.BaselineId != baseline.BaselineId
            || !ModelConnectionInfo.SameTarget(fresh.Connection, baseline.Connection))
            throw new AppException("STALE_BASELINE", "模型已变化, 请刷新后重试", 3);
        if (fresh.HasPendingChanges || fresh.SaveResult?.ErrorCode is not null || fresh.SaveResult is { ModelSaved: true, DesktopSynchronized: false })
            throw new AppException("UNSAVED_CHANGES", "请先完成模型保存或核验", 3);
        return fresh;
    }

    /// <summary>使用实际暂存前后状态签发一次工具写授权, 独立读取原目标成功后才消费.</summary>
    /// <param name="runId">宿主签发的当前运行身份.</param>
    /// <param name="workspaceId">已绑定的目标工作区身份.</param>
    /// <param name="baseline">暂存前权威快照.</param>
    /// <param name="candidate">独占操作上下文产生的实际候选快照.</param>
    /// <param name="request">本轮冻结的修改, 配置操作包含其完整参数指纹.</param>
    /// <param name="policy">宿主提供的一次授权签发策略.</param>
    /// <param name="token">确认及再次读取期间的取消令牌.</param>
    /// <param name="phase">可选的原有模型编辑进度回调.</param>
    /// <exception cref="AppException">提案无变化、授权被拒或目标基线改变.</exception>
    private async Task AuthorizeCandidateAsync(string runId, string workspaceId, ProjectSnapshot baseline, ProjectSnapshot candidate,
        ModelEditRequest request, ToolWritePolicy policy, CancellationToken token, Action<string>? phase = null)
    {
        var proposal = ToolWriteProposal.Create(runId, workspaceId, baseline, candidate, request);
        if (proposal.Changes.Count == 0) throw new AppException("MODEL_NO_CHANGES", "提案没有实际属性变化, 未提交模型", 3);
        phase?.Invoke("confirming");
        var grant = await policy.AuthorizeAsync(proposal, token);
        phase?.Invoke("preparing");
        var fresh = await reader.ReadAsync(baseline.ProjectPath, token);
        token.ThrowIfCancellationRequested();
        grant.Consume(runId, workspaceId, fresh, request);
    }

    /// <summary>当前来源由后端绑定, 远端即使伪造网页请求也不能编辑.</summary>
    private ProjectSnapshot RequireWritable()
    {
        var baseline = selected ?? throw new AppException("PROJECT_NOT_SELECTED", "请先连接模型", 3);
        if (ModelAccessPolicy.IsReadOnly(baseline)) throw new AppException("READ_ONLY_MODEL", "当前远端模型只读", 3);
        return baseline;
    }

    /// <summary>准备阶段核对当前 Desktop 定义与此客户端已观测基线, 不自动接纳其他客户端或外部更改.</summary>
    /// <param name="token">读取及接收结果前的取消令牌.</param>
    /// <returns>完整结构仍一致的权威快照, 允许更新不影响结构的文件观察信息.</returns>
    /// <exception cref="AppException">读取失败、身份/基线变化或待处理状态时拒绝准备, 必须显式重读后重新提出修改.</exception>
    private async Task<ProjectSnapshot> RefreshWritableAsync(CancellationToken token)
    {
        var baseline = RequireWritable();
        if (baseline.Connection?.Kind != "desktop" || HasPendingChanges || draft is not null || baseline.HasPendingChanges) return baseline;
        var fresh = await reader.ReadAsync(baseline.ProjectPath, token);
        token.ThrowIfCancellationRequested();
        if (fresh.BaselineId != baseline.BaselineId)
            throw new AppException("STALE_BASELINE", "模型已被其他客户端或外部程序修改, 请重新读取并检查修改后再操作", 3);
        return ObserveDesktopSnapshot(baseline, fresh);
    }

    /// <summary>仅接收同一 Desktop 目标的完整只读结果, 不把刷新当成切换目标或解除恢复状态.</summary>
    /// <param name="baseline">门闩内原目标, 其来源和完整实例身份已经由宿主绑定.</param>
    /// <param name="fresh">实际读取结果; 来源、路径、身份或待处理事实异常时不接收.</param>
    /// <returns>更新后的共享编辑基线, 同基线保留已有准确保存事实.</returns>
    /// <exception cref="AppException">目标变化或读取结果不适合新操作时拒绝, 保留原选择.</exception>
    private ProjectSnapshot ObserveDesktopSnapshot(ProjectSnapshot baseline, ProjectSnapshot fresh)
    {
        if (fresh.ProjectId != baseline.ProjectId || fresh.ProjectPath != baseline.ProjectPath || !ModelConnectionInfo.SameTarget(fresh.Connection, baseline.Connection)
            || fresh.HasPendingChanges || fresh.SaveResult?.ErrorCode is not null || fresh.SaveResult is { ModelSaved: true, DesktopSynchronized: false })
            throw new AppException("STALE_BASELINE", "配置目标已失效, 请重新读取", 3);
        selected = baseline.SaveResult is not null && baseline.BaselineId == fresh.BaselineId ? fresh with { SaveResult = baseline.SaveResult } : fresh;
        return selected;
    }

    /// <summary>成功连接才选中快照; 门闩与未保存状态通过后才提交宿主关联状态, 失败保留原模型.</summary>
    /// <param name="snapshot">新的权威快照, null 表示断开.</param>
    /// <param name="beforeSelect">选择成功前提交宿主绑定状态, 不在模型忙或有待保存内容时调用.</param>
    public void Select(ProjectSnapshot? snapshot, Action? beforeSelect = null)
    {
        if (!gate.Wait(0)) throw new AppException("BUSY", "模型操作正在执行, 请稍后切换", 3);
        try
        {
            if (HasPendingChanges) throw new AppException("UNSAVED_CHANGES", "当前模型有未保存的修改, 请先保存或放弃修改", 3);
            beforeSelect?.Invoke();
            draft?.Dispose(); draft = null; selected = snapshot;
        }
        finally { gate.Release(); }
    }
    /// <summary>工具 和刷新读取当前内存版本; 无草稿的同目标 Desktop 读取同步共享基线, 其他目标保持真实只读.</summary>
    public async Task<ProjectSnapshot> ReadAsync(string projectPath, CancellationToken cancellationToken)
    {
        if (!await gate.WaitAsync(0, cancellationToken)) throw new AppException("BUSY", "模型操作正在执行, 请稍后刷新", 3);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (draft is { } current && current.Snapshot.ProjectPath == projectPath)
            {
                if (requiresVerification)
                {
                    var observed = await reader.ReadAsync(projectPath, cancellationToken);
                    return observed with { HasPendingChanges = true, SaveResult = new(false, false, false, "模型会话或提交结果待核验, 不得重复保存模型修改", "EXECUTION_NEEDS_VERIFICATION") };
                }
                return current.Snapshot;
            }
            if (selected is { SaveResult.ErrorCode: not null } pending && pending.ProjectPath == projectPath) return pending;
            var fresh = await reader.ReadAsync(projectPath, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (selected is { Connection.Kind: "desktop", HasPendingChanges: false } baseline && baseline.ProjectPath == projectPath
                && !HasPendingChanges && draft is null) return ObserveDesktopSnapshot(baseline, fresh);
            return selected is { SaveResult: not null } saved && saved.ProjectPath == projectPath && saved.BaselineId == fresh.BaselineId
                ? fresh with { SaveResult = saved.SaveResult } : fresh;
        }
        finally { gate.Release(); }
    }
    /// <summary>校验来源和白名单后累积暂存; 已提交但待保存或核验时拒绝新草稿, 不重放模型提交.</summary>
    public Task<ProjectSnapshot> StageAsync(ModelEditRequest request, CancellationToken token) => RunAsync("ModelEdit.Stage", async () =>
    {
        if (requiresVerification) throw new AppException("EXECUTION_NEEDS_VERIFICATION", "模型会话或提交结果待核验, 暂不接受新的修改", 3);
        if (selected?.SaveResult?.ErrorCode is not null || HasIncompleteDesktopCommit) throw new AppException("UNSAVED_CHANGES", "上次保存未完成, 请先完成保存或核验", 3);
        var baseline = RequireWritable();
        baseline = await RefreshWritableAsync(token);
        Validate(request, baseline);
        draft ??= await workspace.CreateDraftAsync(baseline, token);
        try { await draft.ApplyAsync(request, token); }
        catch (Exception error)
        {
            // Desktop 原会话失败后已经丢弃本地状态, 不能再次复用它; 离线草稿仍保留原有原子失败语义.
            if (baseline.Connection?.Kind == "desktop" && await ReleaseDraftAsync(draft, error)) draft = null;
            throw;
        }
        return draft.Snapshot;
    }, token);
    /// <summary>直接保存本轮修改; 连接模型提交前失败结束会话, 未知提交拒绝重放, 离线保留原恢复语义.</summary>
    /// <param name="token">提交开始前的取消令牌.</param>
    /// <param name="committing">宿主进入提交阶段的回调.</param>
    /// <returns>保存或完成既有文件事务尾部后的权威快照.</returns>
    /// <exception cref="AppException">无待保存状态或原提交结果未知时拒绝.</exception>
    public Task<ProjectSnapshot> SaveAsync(CancellationToken token, Action? committing = null) => RunAsync("ModelEdit.Save", async () =>
    {
        if (requiresVerification) throw new AppException("EXECUTION_NEEDS_VERIFICATION", "上次模型会话或提交结果待核验, 不得重试模型修改; 请先回读核验", 3);
        if (draft is null && selected?.SaveResult?.ErrorCode is not null && workspace is IModelSaveCompletion completion)
        {
            selected = await completion.CompleteSaveAsync(selected, committing, token);
            return selected;
        }
        if (draft is null || !HasPendingChanges) throw new AppException("NO_PENDING_CHANGES", "没有待保存的修改", 3);
        return await SaveCoreAsync(committing, token, staged: true);
    }, token);
    /// <summary>由编辑锁持有者提交并更新基线. 离线显式暂存失败保留用户草稿, 即时删除失败不遗留可重放候选, 未知提交保持只读核验.</summary>
    private async Task<ProjectSnapshot> SaveCoreAsync(Action? committing, CancellationToken token, bool immediateDeletion = false, bool staged = false)
    {
        if (draft is null) throw new AppException("NO_PENDING_CHANGES", "没有待保存的修改", 3);
        var commitStarted = false;
        try
        {
            if (configurationBeforeSave is not null) await configurationBeforeSave(token);
            var saved = await draft.SaveAsync(() => { committing?.Invoke(); commitStarted = true; }, token);
            await draft.DisposeAsync(); draft = null; selected = saved; configurationBeforeSave = null;
            return saved;
        }
        catch (Exception error)
        {
            // 仅接受对应事务明确报告的完整回滚. 恢复失败、外部改动无法还原及最终提交未知仍须核验.
            var desktop = selected?.Connection?.Kind == "desktop";
            var rolledBack = desktop ? error is AppException { Code: "DESKTOP_SAVE_ROLLED_BACK" }
                : selected is not null && selected.Connection?.Kind is null or "pbip" && error is AppException { Code: "CHANGE_ROLLED_BACK" };
            if (commitStarted && !rolledBack) requiresVerification = true;
            else if (desktop || rolledBack && !staged || immediateDeletion)
            {
                // 释放未提交的原会话或已完整回滚的文件候选, 防止下次保存重放已失败的删除.
                if (draft is not null && await ReleaseDraftAsync(draft, error)) draft = null;
                configurationBeforeSave = null;
            }
            throw;
        }
    }
    /// <summary>未核销期间仅从原目标回读, 不接纳新基线、不释放本地待核验状态、不推断原提交结果.</summary>
    /// <param name="workspaceId">持有回执租约的宿主核对过的目标身份.</param>
    /// <param name="token">等待编辑门闩和权威读取的取消信号.</param>
    /// <returns>带有待核验标记和人工核销指引的当前权威模型.</returns>
    /// <exception cref="AppException">未持有原待处理目标、身份变化或权威读取失败.</exception>
    public Task<ProjectSnapshot> VerifyPendingAsync(string workspaceId, CancellationToken token) => RunAsync("ModelEdit.VerifyPending", async () =>
    {
        // 重连原实例后没有旧会话草稿. 宿主持匹配回执租约, 仍可只读核验同一目标.
        if (selected?.ProjectId != workspaceId)
            throw new AppException("EXECUTION_NEEDS_VERIFICATION", "请用 pbi-utils mcp executions 查看原回执, 核实结果后用 pbi-utils mcp resolve 登记", 3);
        var fresh = await ReadOriginalTargetAsync(token);
        // 已确认的部分保存阶段必须保留. 提交抛异常时 selected 仍可能带有上一次保存结果, 不能移作本次证据.
        var facts = requiresVerification || !HasPendingChanges ? null : selected.SaveResult;
        return fresh with
        {
            HasPendingChanges = true,
            SaveResult = new(facts?.ModelSaved == true, facts?.FileSaved == true, facts?.DesktopSynchronized == true,
                "已重新读取当前模型，上次提交结果仍待核验。请用 pbi-utils mcp executions 查看回执，核实模型并保存证据后用 pbi-utils mcp resolve 登记，再重新读取。核验前请勿重复提交。",
                "EXECUTION_NEEDS_VERIFICATION")
        };
    }, token);

    /// <summary>明确放弃后回读当前源; 回读失败保留草稿.</summary>
    public Task<ProjectSnapshot> DiscardAsync(CancellationToken token) => RunAsync("ModelEdit.Discard", async () =>
    {
        var fresh = await ReadOriginalTargetAsync(token);
        if (draft is not null) await ReleaseDraftAsync(draft, null);
        draft = null; selected = fresh; requiresVerification = false; configurationBeforeSave = null;
        return fresh;
    }, token);
    /// <summary>在编辑门闩内重新读取同一目标, 允许提交或外部修改改变完整定义基线.</summary>
    /// <param name="token">读取及接收结果前的取消信号.</param>
    /// <returns>原目标独立读取的快照, 不使用本地草稿.</returns>
    /// <exception cref="AppException">未选择、目标已变化或未取得完整基线时不接收结果.</exception>
    private async Task<ProjectSnapshot> ReadOriginalTargetAsync(CancellationToken token)
    {
        var baseline = selected ?? throw new AppException("PROJECT_NOT_SELECTED", "请先连接模型", 3);
        var fresh = await reader.ReadAsync(baseline.ProjectPath, token);
        token.ThrowIfCancellationRequested();
        if (fresh.ProjectPath != baseline.ProjectPath || fresh.ProjectId != baseline.ProjectId
            || !ModelConnectionInfo.SameTarget(fresh.Connection, baseline.Connection) || string.IsNullOrWhiteSpace(fresh.BaselineId))
            throw new AppException("STALE_BASELINE", "原模型身份或完整基线无法核实, 已保留待处理状态", 3);
        return fresh;
    }
    /// <summary>结束当前候选且保留业务首错; 未确认释放仍由本服务拥有, 只允许回读或关闭重试清理.</summary>
    /// <param name="owned">门闩内唯一拥有的候选或操作会话, 失败后不可复用为新草稿.</param>
    /// <param name="primary">正在传播的业务或取消异常; 清理失败只附加安全事实, 不替换首错.</param>
    /// <returns>本次是否已确认资源释放; 没有业务首错时清理失败如实抛出.</returns>
    private async Task<bool> ReleaseDraftAsync(IModelDraft owned, Exception? primary)
    {
        try { await owned.DisposeAsync(); return true; }
        catch
        {
            draft = owned; requiresVerification = true;
            if (primary is null) throw;
            primary.Data["ModelDraftCleanupFailed"] = true;
            return false;
        }
    }
    /// <summary>单窗口串行编辑, 所有入口复用唯一日志与取消边界.</summary>
    private Task<ProjectSnapshot> RunAsync(string operation, Func<Task<ProjectSnapshot>> action, CancellationToken token) => BusinessLog.RunAsync<ProjectSnapshot>(log, operation, async () =>
    {
        if (!await gate.WaitAsync(0, token)) throw new AppException("BUSY", "模型编辑正在执行", 3);
        try { token.ThrowIfCancellationRequested(); return await action(); }
        finally { gate.Release(); }
    });
    /// <summary>验证模型操作白名单、输入预算和批次基线, 拒绝报表写入; SDK 再验证对象与兼容级别.</summary>
    private static void Validate(ModelEditRequest request, ProjectSnapshot snapshot, bool allowMeasureFormat = false)
    {
        if (string.IsNullOrWhiteSpace(request.ObjectName) || request.ObjectName.Length > 200 || request.Value is null || request.Value.Length > 30000
            || request.Table?.Length > 200) throw new AppException("VALIDATION_ERROR", "对象名或变更内容不合法");
        string[] allowed = request.Operation switch
        {
            "measure.batch" => ["items"],
            "measure.format" when allowMeasureFormat => ["items"],
            var operation when TableDeleteBatch.IsDeletion(operation) => ["items"],
            "udf.deleteUnused" => ["items"],
            "configuration.apply" when request.Configuration is not null => ["config"],
            "measure.set" => ["description", "displayFolder", "formatString", "expression"],
            "table.set" => ["description"],
            "udf.set" => ["expression"],
            "calendar.create" or "period.generate" => ["config"],
            _ => throw new AppException("UNSUPPORTED_OPERATION", "当前来源不支持此修改", 3)
        };
        if (!allowed.Contains(request.Property)) throw new AppException("UNSUPPORTED_PROPERTY", "此属性不可修改", 3);
        ModelEditValueLimits.Validate(request.Operation, request.Property, request.Value);
        if (request.Operation == "measure.batch" && MeasureBatch.Parse(request.Value).BaselineId != snapshot.BaselineId)
            throw new AppException("STALE_BASELINE", "模型已变化, 请刷新后重新选择度量值", 3);
        if (TableDeleteBatch.IsDeletion(request.Operation))
        {
            var batch = TableDeleteBatch.Parse(request.Value);
            if (batch.ProjectId != snapshot.ProjectId || batch.BaselineId != snapshot.BaselineId)
                throw new AppException("STALE_BASELINE", "模型已变化, 请刷新后重新选择要删除的表", 3);
            if (request.Operation == TableDeleteBatch.RemoveLocalDateTables)
            {
                batch.RequireLocalDateTables();
                if (snapshot.Model.RelationshipCount != snapshot.Model.Relationships.Count)
                    throw new AppException("TABLE_RELATIONSHIP_UNSUPPORTED", "模型包含无法安全核验端点的关系, 未删除表", 3);
                var names = batch.Tables.ToHashSet(StringComparer.OrdinalIgnoreCase);
                TableDeleteBatch.RequireNoRelationships(snapshot.Model.Relationships
                    .Where(link => (names.Contains(link.FromTable) || names.Contains(link.ToTable))
                        && (link.LocalDateVariationTable is null || !names.Contains(link.LocalDateVariationTable)))
                    .Select(link => (link.FromTable, link.FromColumn, link.ToTable, link.ToColumn)));
                batch.RequireReportClear(snapshot.Model);
            }
        }
        if (request.Operation == "udf.deleteUnused")
        {
            var batch = UdfDeleteBatch.Parse(request.Value);
            if (batch.ProjectId != snapshot.ProjectId || batch.BaselineId != snapshot.BaselineId)
                throw new AppException("STALE_BASELINE", "模型已变化, 请重新分析函数", 3);
        }
        if (request.Operation == "configuration.apply" && (request.Configuration!.BaselineId != snapshot.BaselineId || request.Value != request.Configuration.Digest))
            throw new AppException("STALE_BASELINE", "配置准备后模型已变化, 请重新核验", 3);
    }
    /// <summary>关闭开始释放而不提交; 原 TOM 会话的异步 SDK 清理由 DisposeAsync 排空, 不阻塞 UI.</summary>
    public void Dispose() => StartDisposal();
    /// <summary>异步等待本窗口操作上下文结束, 不以后台未完成清理宣告关闭完成.</summary>
    public ValueTask DisposeAsync() => new(StartDisposal());
    /// <summary>同次关闭共享任务; 仅后续明确释放可重试失败清理, 不重新执行编辑或提交.</summary>
    private Task StartDisposal()
    {
        lock (disposalSync)
        {
            if (disposal is null || disposal.IsCompleted && !disposal.IsCompletedSuccessfully)
                disposal = Task.Run(DisposeOwnedAsync, CancellationToken.None);
            return disposal;
        }
    }
    /// <summary>只释放本服务拥有的上下文, 调用方已经停止请求并排空模型操作.</summary>
    private async Task DisposeOwnedAsync()
    {
        var owned = draft;
        if (owned is not null) { await owned.DisposeAsync(); draft = null; }
    }
}
