// FilePath    : pbi-utils\src\PbiUtils.Application\Connections\PowerBiService.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 编排本机 Power BI 实例发现和只读模型摘要, 隔离平台与 TOM 依赖.

using PbiUtils.Application.Models;
using PbiUtils.Application.Logging;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using System.Security.Cryptography;
using System.Text;
using PbiUtils.Core;

namespace PbiUtils.Application.Connections;

/// <summary>平台发现的候选实例, 端口只能由系统发现, 不接受网页连接字符串.</summary>
public sealed record PowerBiEndpoint(int ProcessId, string Title, int? EngineProcessId, long? EngineStarted, int? Port, string? ErrorCode = null)
{
    /// <summary>由实际发现的进程、引擎启动时间和端口生成展示身份, 不作为连接授权.</summary>
    /// <value>完整有效身份的不透明稳定摘要; 未就绪、无权限或身份缺失时为 null. 标题变化不改变身份.</value>
    public string? InstanceId => ProcessId > 0 && EngineProcessId > 0 && EngineStarted > 0 && Port is > 0 and <= 65535 && ErrorCode is null
        ? Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(FormattableString.Invariant($"{ProcessId}|{EngineProcessId}|{EngineStarted}|{Port}"))))
        : null;
}
/// <summary>不包含表达式、数据源或行数据的模型摘要.</summary>
public sealed record PowerBiModel(string Name, int CompatibilityLevel, int TableCount, int MeasureCount)
{
    /// <summary>扫描时读取的关系数, 仅通过统一摘要发布.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public int? RelationshipCount { get; init; }
    /// <summary>扫描时读取的模型角色数, 仅通过统一摘要发布.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public int? RoleCount { get; init; }
    /// <summary>当前 Desktop 窗口提供的报表页数, 仅通过统一摘要发布.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public int? ReportPageCount { get; init; }
    /// <summary>合并已读取的模型计数与窗口报表页数.</summary>
    /// <value>与当前连接快照共用的模型展示摘要.</value>
    public ModelSummary Summary => ModelSummaryFactory.FromCounts(CompatibilityLevel, TableCount, RelationshipCount, RoleCount, MeasureCount, ReportPageCount);
}
/// <summary>单个实例的可展示状态, InstanceId 仅供与当前 Desktop 来源比对; 无有效身份时不标记已连接.</summary>
public sealed record PowerBiInstance(int ProcessId, string Title, int? Port, string Status, string? ErrorCode, string? Message, IReadOnlyList<PowerBiModel> Models, string? InstanceId = null,
    string? FilePath = null, string FileIdentityStatus = "unavailable", string? FileIdentityErrorCode = null);
/// <summary>由平台权威文件接口取得的可观察身份, unavailable/unsaved 不伪造路径.</summary>
public sealed record PowerBiFileIdentity(string? Path, string Status, string? ErrorCode = null, bool? HasUnsavedChanges = null);
/// <summary>一次实际扫描的结果, 空列表表示没有打开的实例.</summary>
public sealed record PowerBiSnapshot(string Timestamp, IReadOnlyList<PowerBiInstance> Instances);

/// <summary>本机发现与只读连接适配边界. 不同 Desktop 窗口的详情查询可以并行执行.</summary>
public interface IPowerBiReader
{
    /// <summary>发现当前登录会话的 Desktop 及其本地引擎; 失败抛出安全应用错误.</summary>
    /// <param name="cancellationToken">取消本次发现.</param>
    /// <returns>已发现的候选, 无实例时为空列表.</returns>
    Task<IReadOnlyList<PowerBiEndpoint>> DiscoverAsync(CancellationToken cancellationToken);
    /// <summary>只读获取已发现实例的模型摘要; 取消必须传播并释放连接.</summary>
    /// <param name="endpoint">平台发现的候选, 不能由网页指定.</param>
    /// <param name="cancellationToken">取消本次读取.</param>
    /// <returns>不含数据行或表达式的模型概要.</returns>
    Task<IReadOnlyList<PowerBiModel>> ReadAsync(PowerBiEndpoint endpoint, CancellationToken cancellationToken);
    /// <summary>读取绑定实例的权威文件路径; 平台不支持时明确 unavailable, 不猜测标题.</summary>
    /// <param name="endpoint">已发现并已读取的准确实例.</param>
    /// <param name="cancellationToken">取消文件状态读取.</param>
    /// <returns>已核验路径或明确无法提供的状态.</returns>
    Task<PowerBiFileIdentity> ReadFileIdentityAsync(PowerBiEndpoint endpoint, CancellationToken cancellationToken)
        => Task.FromResult(new PowerBiFileIdentity(null, "unavailable", "DESKTOP_FILE_IDENTITY_UNSUPPORTED"));
}

/// <summary>供入口复用的只读实例用例, 单个实例失败不隐藏其他实例.</summary>
/// <param name="reader">当前平台适配器.</param>
/// <param name="clock">UTC 扫描时间来源.</param>
public sealed class PowerBiService(IPowerBiReader reader, TimeProvider clock, ILogger<PowerBiService>? logger = null)
{
    private readonly ILogger log = logger ?? NullLogger<PowerBiService>.Instance;

    // 防止重复刷新或多个桥接请求无限堆积同步 TOM 工作.
    private readonly SemaphoreSlim gate = new(1, 1);
    // 仅在扫描门闩内维护本客户端最近的完整身份和详情. 每轮仍向系统重新枚举进程及端口.
    private Dictionary<PowerBiEndpoint, (long ReadAt, PowerBiInstance Detail)> recentDetails = [];

    /// <summary>扫描并读取模型概要; 并发刷新返回 BUSY, 取消向调用者传播.</summary>
    /// <param name="reuseRecentDetails">自动刷新可短时复用同一引擎和标题的详情; 默认完整读取.</param>
    /// <param name="cancellationToken">调用者取消或桥接超时令牌.</param>
    /// <returns>带扫描时间和各实例状态的只读快照.</returns>
    public async Task<PowerBiSnapshot> ExecuteAsync(bool reuseRecentDetails = false, CancellationToken cancellationToken = default) => await BusinessLog.RunAsync<PowerBiSnapshot>(log, "PowerBi.Execute", async () =>
    {
        if (!await gate.WaitAsync(0, cancellationToken)) throw new AppException("BUSY", "正在读取 Power BI, 请稍后刷新", 4);
        try
        {
            var endpoints = await reader.DiscoverAsync(cancellationToken);
            var orderedDetails = new (long ReadAt, PowerBiInstance? Instance)[endpoints.Count];
            // 不同窗口的 TOM、UIA 与 Bridge 读取互不依赖. 同一窗口的候选仍串行, 整轮至多读取两个窗口.
            var windows = endpoints.Select((endpoint, index) => (Endpoint: endpoint, Index: index)).GroupBy(item => item.Endpoint.ProcessId);
            await Parallel.ForEachAsync(windows, new ParallelOptions { MaxDegreeOfParallelism = 2, CancellationToken = cancellationToken }, async (window, token) =>
            {
                foreach (var (endpoint, index) in window)
                {
                    token.ThrowIfCancellationRequested();
                    if (reuseRecentDetails && recentDetails.TryGetValue(endpoint, out var cached)
                        && clock.GetElapsedTime(cached.ReadAt) < TimeSpan.FromSeconds(15))
                        orderedDetails[index] = cached;
                    else
                    {
                        var detail = await ReadInstanceAsync(endpoint, token);
                        orderedDetails[index] = (clock.GetTimestamp(), detail);
                    }
                }
            });
            cancellationToken.ThrowIfCancellationRequested();
            List<PowerBiInstance> instances = [];
            Dictionary<PowerBiEndpoint, (long ReadAt, PowerBiInstance Detail)> nextDetails = [];
            for (var index = 0; index < orderedDetails.Length; index++)
            {
                var (readAt, instance) = orderedDetails[index];
                if (instance is null) continue;
                instances.Add(instance);
                if (instance.InstanceId is not null) nextDetails[endpoints[index]] = (readAt, instance);
            }
            cancellationToken.ThrowIfCancellationRequested();
            recentDetails = nextDetails;
            return new(clock.GetUtcNow().ToString("O", System.Globalization.CultureInfo.InvariantCulture), instances);
        }
        finally { gate.Release(); }
    });

    /// <summary>读取同一候选的模型概要及权威路径, 关闭的实例不发布, 其他已知失败保留单卡片状态.</summary>
    /// <param name="endpoint">本轮发现的准确候选.</param>
    /// <param name="token">扫描取消或同轮其他候选发生意外故障时停止启动后续工作.</param>
    /// <returns>完整卡片, 已关闭时为 null; 取消及未预期失败传播到本轮扫描.</returns>
    private async Task<PowerBiInstance?> ReadInstanceAsync(PowerBiEndpoint endpoint, CancellationToken token)
    {
        if (endpoint.ErrorCode is { } code)
            return new(endpoint.ProcessId, endpoint.Title, endpoint.Port, "unavailable", code, "无法访问此实例, 请使用相同 Windows 用户和权限运行后刷新", []);
        try
        {
            IReadOnlyList<PowerBiModel> models = [];
            AppException? modelFailure = null;
            if (endpoint.Port is not null)
            {
                try { models = await reader.ReadAsync(endpoint, token); }
                catch (AppException ex) when (ex.Code != "POWER_BI_INSTANCE_CLOSED") { modelFailure = ex; }
                token.ThrowIfCancellationRequested();
            }
            // TOM 返回后再核对文件与实例身份. 仍在运行的报表即使不能读取模型也可显示自己的路径.
            var file = await reader.ReadFileIdentityAsync(endpoint, token);
            token.ThrowIfCancellationRequested();
            if (endpoint.Port is null)
            {
                var verified = file.Status == "verified";
                return new(endpoint.ProcessId, endpoint.Title, null, verified ? "unavailable" : "starting",
                    verified ? DesktopModelAvailability.NoLocalModelCode : null,
                    verified ? DesktopModelAvailability.NoLocalModelMessage : "尚未发现本地模型端口, 请打开报表后刷新", [],
                    FilePath: file.Path, FileIdentityStatus: file.Status, FileIdentityErrorCode: file.ErrorCode);
            }
            if (modelFailure is not null)
                return new(endpoint.ProcessId, endpoint.Title, endpoint.Port, "unavailable", modelFailure.Code, modelFailure.Message, [],
                    FilePath: file.Path, FileIdentityStatus: file.Status, FileIdentityErrorCode: file.ErrorCode);
            return new(endpoint.ProcessId, endpoint.Title, endpoint.Port, models.Count == 0 ? "unavailable" : "connected",
                models.Count == 0 ? DesktopModelAvailability.NoLocalModelCode : null, models.Count == 0 ? DesktopModelAvailability.NoLocalModelMessage : null,
                models, endpoint.InstanceId, file.Path, file.Status, file.ErrorCode);
        }
        catch (AppException ex)
        {
            token.ThrowIfCancellationRequested();
            return ex.Code == "POWER_BI_INSTANCE_CLOSED" ? null : new(endpoint.ProcessId, endpoint.Title, endpoint.Port, "unavailable", ex.Code, ex.Message, []);
        }
    }
}
