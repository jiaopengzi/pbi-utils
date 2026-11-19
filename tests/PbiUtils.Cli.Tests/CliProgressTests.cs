// FilePath    : pbi-utils\tests\PbiUtils.Cli.Tests\CliProgressTests.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 验证命令进度去重后仍保留原始百分比、阶段与各自的事件字段.

using System.Text.Json;
using PbiUtils.Application.SampleData;
using PbiUtils.Application.Scaffolding;
using PbiUtils.Infrastructure.Commands;
using Xunit;

namespace PbiUtils.Cli.Tests;

/// <summary>分别检查脚手架和示例数据命令对 stderr 消费者提供的事件.</summary>
public sealed class CliProgressTests
{
    /// <summary>同整数百分比内抑制重复事件, 阶段改变或进入下一百分比立即发送.</summary>
    [Theory]
    [InlineData(true, "scaffoldProgress")]
    [InlineData(false, "sampleProgress")]
    public void ReportsStageChangesAndOriginalFraction(bool scaffold, string eventType)
    {
        List<JsonElement> events = [];
        var progress = new CliProgress(events.Add);
        foreach (var (percent, stage) in new[] { (1.2, "first"), (1.7, "first"), (1.7, "second"), (2.1, "second") })
        {
            if (scaffold) progress.Report(new ScaffoldProgress(percent, stage, false));
            else progress.Report(new SampleDataProgress(percent, stage));
        }

        Assert.Equal([1.2, 1.7, 2.1], events.Select(item => item.GetProperty("percent").GetDouble()));
        Assert.Equal(["first", "second", "second"], events.Select(item => item.GetProperty("stage").GetString()));
        Assert.All(events, item =>
        {
            Assert.Equal(eventType, item.GetProperty("type").GetString());
            Assert.Equal(scaffold, item.TryGetProperty("canCancel", out var canCancel));
            if (scaffold) Assert.False(canCancel.GetBoolean());
        });
    }
}
