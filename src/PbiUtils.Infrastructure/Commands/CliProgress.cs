// FilePath    : pbi-utils\src\PbiUtils.Infrastructure\Commands\CliProgress.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 将真实业务进度按阶段和整数百分比限流, 保留各 CLI 事件格式.

using System.Text.Json;
using PbiUtils.Application.SampleData;
using PbiUtils.Application.Scaffolding;

namespace PbiUtils.Infrastructure.Commands;

/// <summary>每次命令独立持有进度, 同步向 stderr 的事件通道报告, 保留 stdout 给业务结果.</summary>
/// <param name="report">宿主事件回调, 为空时静默运行. 回调异常由命令负责处理.</param>
internal sealed class CliProgress(Action<JsonElement>? report) : IProgress<ScaffoldProgress>, IProgress<SampleDataProgress>
{
    private double lastPercent = -1;
    private string? lastStage;

    /// <summary>转发脚手架的原始百分比、阶段及取消状态.</summary>
    public void Report(ScaffoldProgress value)
    {
        if (ShouldReport(value.Percent, value.Stage))
            report?.Invoke(JsonSerializer.SerializeToElement(new { type = "scaffoldProgress", value.Percent, value.Stage, value.CanCancel }, JsonSerializerOptions.Web));
    }

    /// <summary>转发示例数据的原始百分比和阶段, 避免大量门店生成时重复输出.</summary>
    public void Report(SampleDataProgress value)
    {
        if (ShouldReport(value.Percent, value.Stage))
            report?.Invoke(JsonSerializer.SerializeToElement(new { type = "sampleProgress", value.Percent, value.Stage }, JsonSerializerOptions.Web));
    }

    /// <summary>阶段改变或进入新的整数百分比时记录该位置并返回 true.</summary>
    private bool ShouldReport(double percent, string stage)
    {
        var wholePercent = Math.Floor(percent);
        if (wholePercent == lastPercent && stage == lastStage) return false;
        lastPercent = wholePercent;
        lastStage = stage;
        return true;
    }
}
