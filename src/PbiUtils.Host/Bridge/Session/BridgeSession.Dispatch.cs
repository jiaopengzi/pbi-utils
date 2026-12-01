// FilePath    : pbi-utils\src\PbiUtils.Host\Bridge\Session\BridgeSession.Dispatch.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 按固定方法将请求路由至业务分发, 取消仍在会话锁内裁决.

using System.Text.Json;
using PbiUtils.Core;
using PbiUtils.Host.Bridge.Protocol;

namespace PbiUtils.Host.Bridge.Session;

public sealed partial class BridgeSession
{
    /// <summary>只将固定白名单交给对应业务分发, 请求身份和资源仍由当前会话拥有.</summary>
    /// <param name="method">已解析的方法名称, 未知名称返回固定错误.</param>
    /// <param name="parameters">请求存活期间有效的参数文档.</param>
    /// <param name="id">当前注册请求的身份.</param>
    /// <param name="flight">拥有取消、时限和提交阶段的当前请求.</param>
    /// <returns>真实业务结果任务; 参数、前置和执行错误交回协议统一处理.</returns>
    private Task<object?> DispatchAsync(string method, JsonElement parameters, string id, Flight flight)
    {
        switch (BridgeMethods.Resolve(method))
        {
            case BridgeDomain.Updates:
                return DispatchUpdatesAsync(method, parameters, flight);
            case BridgeDomain.Documentation:
                return DispatchDocumentationAsync(method, parameters, id, flight);
            case BridgeDomain.Learning:
                return DispatchLearningAsync(method, parameters, flight);
            case BridgeDomain.McpConnections:
                return DispatchMcpConnectionsAsync(method, parameters, flight);
            case BridgeDomain.Scaffolding:
                return DispatchScaffoldingAsync(method, parameters, id, flight);
            case BridgeDomain.Settings:
                return DispatchSettingsAsync(method, parameters, flight);
            case BridgeDomain.Connections:
                return DispatchConnectionsAsync(method, parameters, id, flight);
            case BridgeDomain.Model:
                return DispatchModelAsync(method, parameters, id, flight);
            case BridgeDomain.Sample:
                return DispatchSampleAsync(method, parameters, id, flight);
            case BridgeDomain.Cancellation:
                if (parameters.EnumerateObject().Count() != 1 || !parameters.TryGetProperty("requestId", out var target)
                    || target.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(target.GetString()) || target.GetString()!.Length > 100
                    || target.GetString() == id) throw new AppException("VALIDATION_ERROR", "需要独立的目标 requestId");
                var accepted = Cancel(target.GetString()!, "CANCELLED");
                var result = accepted ? new { accepted = true, reason = (string?)null } : new { accepted = false, reason = (string?)"NOT_IN_FLIGHT" };
                return Task.FromResult<object?>(result);
            default: throw new AppException("UNKNOWN_METHOD", "未注册的方法");
        }
    }
}
