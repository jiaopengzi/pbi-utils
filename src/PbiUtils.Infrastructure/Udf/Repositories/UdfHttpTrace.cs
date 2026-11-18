// FilePath    : pbi-utils\src\PbiUtils.Infrastructure\Udf\Repositories\UdfHttpTrace.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 记录 UDF HTTP 请求的安全诊断, 每次请求最多记录一次开始、响应头和结束.

using System.Diagnostics;
using Microsoft.Extensions.Logging;
using PbiUtils.Application.Logging;

namespace PbiUtils.Infrastructure.Udf.Repositories;

/// <summary>仅在 Debug 开启时跟踪请求阶段、状态和已读字节, 不持有地址、响应或异常.</summary>
internal sealed class UdfHttpTrace : IDisposable
{
    private readonly ILogger logger;
    private readonly string stage;
    private readonly long started = Stopwatch.GetTimestamp();
    private long receivedBytes;
    private bool completed;

    private UdfHttpTrace(ILogger logger, string stage)
    {
        this.logger = logger;
        this.stage = stage;
        BusinessLog.UdfHttpStarted(logger, stage);
    }

    /// <summary>仅在等级启用时创建诊断, stage 必须是调用方提供的固定传输阶段.</summary>
    internal static UdfHttpTrace? Start(ILogger logger, string stage) => logger.IsEnabled(LogLevel.Debug) ? new(logger, stage) : null;

    /// <summary>只记录收到响应头时的数字状态和可选内容长度.</summary>
    internal void Headers(int statusCode, long? declaredBytes) => BusinessLog.UdfHttpHeaders(logger, stage, statusCode, declaredBytes, started);

    /// <summary>累计本次读取的字节, 不为每次读取生成事件.</summary>
    internal void AddBytes(int count) => receivedBytes += count;

    /// <summary>完整读取且校验传输长度后标记请求完成.</summary>
    internal void Complete() => completed = true;

    /// <summary>成功、取消或异常退出都记录一次请求终态和退出前收到的字节数.</summary>
    public void Dispose() => BusinessLog.UdfHttpFinished(logger, stage, receivedBytes, completed, started);
}
