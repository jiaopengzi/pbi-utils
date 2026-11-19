// FilePath    : pbi-utils\src\PbiUtils.Infrastructure\Commands\ScaffoldCommands.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 严格解析新建脚手架命令, 复用实际预览和跨进程精确批准.

using System.Text.Json;
using Microsoft.Extensions.Logging;
using PbiUtils.Application.Scaffolding;
using PbiUtils.Infrastructure.Scaffolding;

namespace PbiUtils.Infrastructure.Commands;

/// <summary>控制台只持有显式参数, 业务和文件提交共用桌面用例.</summary>
public static class ScaffoldCommands
{
    public const string HelpText = """
        pbi-utils new templates [--json]
        pbi-utils new plan --request <配置.json> --output <新目录> [--git] [--json]
        pbi-utils new create --request <配置.json> --output <新目录> --approve <digest> [--git] [--json]
        pbi-utils udf catalog status|refresh [--source <ID>] [--source-baseline <摘要>] [--json]
        pbi-utils udf catalog search [--query <文本>] [--prerelease] [--json]
        pbi-utils udf catalog show --package <ID> --version <版本> [--json]
        pbi-utils udf local list|show|create|update|delete [--id <ID>] [--request <函数.json>] [--baseline <摘要>] [--confirm] [--json]
        """;

    /// <summary>请求文件与 Git 选项必须和已预览摘要完整一致.</summary>
    internal static async Task<object> RunAsync(string[] args, string userRoot, ILoggerFactory logs, CancellationToken token,
        Action? committing = null, Action<JsonElement>? report = null)
    {
        if (args.Length < 2 || args[1] is not ("templates" or "plan" or "create")) throw CommandInput.Invalid();
        var action = args[1];
        var values = CommandInput.Options(args, 2, action == "templates" ? [] : action == "plan" ? ["--request", "--output"] : ["--request", "--output", "--approve"],
            action == "templates" ? [] : ["--git"]);
        using var runtime = new ScaffoldRuntime(userRoot, logs);
        if (action == "templates") return new { templates = await runtime.Catalog.ListAsync(token), git = await new ScaffoldGit().ProbeAsync(token) };
        var file = CommandInput.Required(values, "--request");
        var output = CommandInput.Required(values, "--output");
        var request = await CommandInput.RequestAsync<ScaffoldRequest>(file, token);
        if (values.ContainsKey("--git")) request = request with { GitInitialize = true };
        ScaffoldValidation.Validate(request);
        var progress = new CliProgress(report);
        if (action == "plan") return await runtime.Service.PreviewAsync(request, output, progress, token);
        return await runtime.Service.CreateAsync(CommandInput.Required(values, "--approve"), request, output, progress, token, committing);
    }
}
