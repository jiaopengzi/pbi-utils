// FilePath    : pbi-utils\src\PbiUtils.Cli\ProjectReadCommands.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 解析离线工程读取命令, 经共享读取用例返回所选视图.

using Microsoft.Extensions.Logging;
using PbiUtils.Application.Models;
using PbiUtils.Core;
using PbiUtils.Infrastructure.Models.Pbip;

namespace PbiUtils.Cli;

/// <summary>读取命令独享的参数和响应投影, 不打开后台写入会话.</summary>
internal static class ProjectReadCommands
{
    /// <summary>在校验选项前确定响应名称, 无效子命令仍由调用方以原主命令报告.</summary>
    /// <param name="args">已识别为工程读取的参数.</param>
    /// <returns>经过校验的命令名称.</returns>
    /// <exception cref="AppException">读取子命令未知.</exception>
    internal static string ParseName(string[] args)
    {
        if (args[0] == "inspect") return args[0];
        if (args.ElementAtOrDefault(1) != (args[0] is "measure" or "udf" ? "list" : "inspect"))
            throw new AppException("INVALID_ARGUMENT", "未知工程读取命令");
        return args[0] + " " + args[1];
    }

    /// <summary>读取指定工程, 将同一权威快照投影为完整或按领域选择的响应.</summary>
    /// <param name="command">已解析的读取命令名称.</param>
    /// <param name="args">包含路径和可选 JSON 标志的原始参数.</param>
    /// <param name="logs">本次命令使用的日志工厂.</param>
    /// <param name="token">读取操作的取消信号.</param>
    /// <returns>工程快照或含基线、警告的选定领域视图.</returns>
    /// <exception cref="AppException">参数缺失、重复、不可识别或工程读取失败.</exception>
    internal static async Task<object> RunAsync(string command, string[] args, ILoggerFactory logs, CancellationToken token)
    {
        string? path = null;
        var jsonSeen = false;
        for (var i = command == "inspect" ? 1 : 2; i < args.Length; i++)
        {
            if (args[i] == "--json" && !jsonSeen) { jsonSeen = true; continue; }
            if (args[i] != "--project" || path is not null || ++i >= args.Length || args[i].StartsWith("--", StringComparison.Ordinal))
                throw new AppException("INVALID_ARGUMENT", "仅接受唯一的 --project <路径> 和 --json");
            path = args[i];
        }
        if (path is null) throw new AppException("INVALID_ARGUMENT", "需要 --project <路径>");
        var snapshot = await new ProjectService(new ProjectReader(), logs.CreateLogger<ProjectService>()).InspectAsync(path, token);
        return command switch
        {
            "measure list" => new { snapshot.ProjectId, snapshot.BaselineId, snapshot.Model.Measures, snapshot.Warnings },
            "udf list" => new { snapshot.ProjectId, snapshot.BaselineId, snapshot.Model.CompatibilityLevel, snapshot.Model.Functions, snapshot.Warnings },
            "model inspect" => new { snapshot.ProjectId, snapshot.BaselineId, snapshot.Model, snapshot.Warnings },
            "report inspect" => new { snapshot.ProjectId, snapshot.BaselineId, snapshot.ReportFormat, snapshot.Pages, snapshot.Warnings },
            _ => snapshot
        };
    }
}
