// FilePath    : pbi-utils\src\PbiUtils.Windows\Models\Connected\ConnectedModelReader.Health.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 在原授权身份下探测绑定的模型, 不加载模型定义或业务数据.

using Microsoft.AnalysisServices.AdomdClient;
using Microsoft.AnalysisServices.Tabular;
using PbiUtils.Core;
using PbiUtils.Windows.Desktop;
using System.Text.Json;
using PbiUtils.Windows.Connections.PowerBiService;
using PbiUtils.Windows.Connections.Ssas;

namespace PbiUtils.Windows.Models.Connected;

public sealed partial class ConnectedModelReader
{
    /// <summary>本机复核原进程和引擎, 远端重新建立短时认证会话并定位原数据库, 不执行模型查询.</summary>
    /// <param name="path">当前客户端已注册的在线句柄.</param>
    /// <param name="projectId">连接时发布的完整目标身份, 不含定义基线.</param>
    /// <param name="token">在同步 SDK 调用边界响应切换和关闭.</param>
    /// <returns>Desktop 实际报告的未保存状态; 状态接口不可用或远端连接返回 null.</returns>
    /// <exception cref="AppException">句柄已释放或身份不匹配; 连接及认证故障返回监听器复核.</exception>
    public async Task<bool?> VerifyConnectionAsync(string path, string projectId, CancellationToken token)
    {
        if (!targets.TryGetValue(path, out var target)) throw new AppException("MODEL_DISCONNECTED", "模型连接已断开", 3);
        if (target.Endpoint is not null)
        {
            await VerifyLocalAsync(path, token);
            // 报表状态接口可独立于引擎不可用. 给它单独的短预算, 绝不据此判定模型失联.
            using var budget = CancellationTokenSource.CreateLinkedTokenSource(token);
            budget.CancelAfter(TimeSpan.FromSeconds(1));
            try
            {
                var (started, state) = await DesktopBridgeClient.ReadApplicationStateAsync(target.Endpoint.ProcessId, budget.Token);
                return started.Ticks <= target.Endpoint.EngineStarted && state.TryGetProperty("hasUnsavedChanges", out var dirty)
                    && dirty.ValueKind is JsonValueKind.True or JsonValueKind.False ? dirty.GetBoolean() : null;
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested) { return null; }
            catch (Exception error) when (error is AppException or ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception or KeyNotFoundException)
            {
                token.ThrowIfCancellationRequested();
                return null;
            }
        }

        // 独立副本允许用户切换目标时立即释放原注册, 不等待旧网络会话.
        using var credential = target.Credential?.Copy();
        var service = target.ServiceModelId is null ? null : await cloud!.ResolveAsync(target.ServiceModelId, token);
        var ssas = service is null && !target.Server.Contains("://", StringComparison.Ordinal);
        var identity = await Task.Run(() => WindowsNetworkIdentity.Run(ssas ? credential : null, log, () =>
        {
            token.ThrowIfCancellationRequested();
            if (service?.Server.StartsWith("pbiazure://", StringComparison.Ordinal) == true)
            {
                using var connection = new AdomdConnection(PowerBiSchemaReader.ConnectionString(service, includeCredential: true));
                connection.Open();
                token.ThrowIfCancellationRequested();
                return PowerBiSchemaReader.ModelIdentity(service);
            }

            using var server = new Server();
            if (service is not null) server.AccessToken = new(service.AccessToken, service.ExpiresOn, null);
            server.Connect(ExportConnection(target, service, ssas).ConnectionString);
            token.ThrowIfCancellationRequested();
            var catalog = service?.Database ?? target.Database;
            var database = server.Databases.Cast<Database>().SingleOrDefault(item => service?.DatabaseId is { Length: > 0 } id
                ? item.ID == id : item.ID == catalog || item.Name == catalog) ?? throw new AppException("MODEL_DISCONNECTED", "无法访问已连接的模型", 3);
            return ModelIdentity(target with { Credential = credential }, service, database.ID);
        }), token);
        token.ThrowIfCancellationRequested();
        if (identity != projectId) throw new AppException("MODEL_DISCONNECTED", "模型身份已改变, 请重新连接", 3);
        return null;
    }
}
