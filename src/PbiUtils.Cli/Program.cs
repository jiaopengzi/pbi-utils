// FilePath    : pbi-utils\src\PbiUtils.Cli\Program.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 组合共享服务并处理产品命令, JSON 输出, 取消与退出码.

using PbiUtils.Infrastructure.Logging;
using PbiUtils.Infrastructure.Diagnostics;
using PbiUtils.Infrastructure.Storage;
using PbiUtils.Application.Logging;
using PbiUtils.Application.Diagnostics;
using PbiUtils.Application.Code;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using PbiUtils.Core;
using PbiUtils.Infrastructure.Udf;
using PbiUtils.Cli.Mcp;
using PbiUtils.Infrastructure.Commands;

namespace PbiUtils.Cli;

/// <summary>控制台组合根与协议边界.</summary>
public static class Program
{
    /// <summary>统一 JSON 使用 camelCase 与 UTF-8.</summary>
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>解析产品命令, 传播取消并映射稳定退出码.</summary>
    /// <param name="args">独立参数数组.</param>
    /// <returns>产品退出码.</returns>
    public static async Task<int> Main(string[] args)
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        using var cancellation = new CancellationTokenSource();
        /// <summary>取消本次命令并阻止进程立即终止.</summary>
        /// <param name="sender">事件源.</param>
        /// <param name="e">控制台事件.</param>
        void Cancel(object? sender, ConsoleCancelEventArgs e) { e.Cancel = true; cancellation.Cancel(); }
        Console.CancelKeyPress += Cancel;
        // stdio 服务参数无效时也只能向 stderr 诊断, 不能将普通 CLI JSON 写入协议流.
        var json = args.Contains("--json", StringComparer.Ordinal) && !(args.FirstOrDefault() == "mcp" && args.ElementAtOrDefault(1) == "serve");
        var command = args.FirstOrDefault() ?? "unknown";
        LoggingRuntime? logging = null;
        BusinessOperation? operation = null;
        try
        {
            if (!OperatingSystem.IsWindows()) throw new AppException("PLATFORM_UNSUPPORTED", "pbi-utils 仅支持 Windows", 3);
            if (args.Contains("--help"))
            {
                Console.WriteLine("pbi-utils --help | --version\npbi-utils doctor [--json]\npbi-utils inspect --project <路径> [--json]\npbi-utils measure list|model inspect|udf list|report inspect --project <路径> [--json]\npbi-utils mcp serve [--allow-write]\npbi-utils format dax|m|tmdl --text <代码> [--json]\npbi-utils sample generate --output <示例目录> --request <参数.json> [--overwrite] [--json]\npbi-utils sample generate --verify-time-intelligence --output <目录> [--json]\npbi-utils sample append --output <示例目录> --request <参数.json> [--json]\n  追加区间须与至少一家门店的营业期相交, 且不与已有覆盖区间重叠。\npbi-utils sample inspect --output <示例目录> [--json]\npbi-utils sample clear --output <示例目录> --confirm [--json]\n--help > --version > --json; 元命令不执行业务.");
                Console.WriteLine(ScaffoldCommands.HelpText);
                foreach (var formatter in CodeFormatting.All) Console.WriteLine($"pbi-utils {formatter.Name} --text <{formatter.DisplayName}> [--json]");
                Console.WriteLine(DesktopCommands.HelpText);
                Console.WriteLine(McpJournalCommands.HelpText);
                Console.WriteLine("pbi-utils updates check [--source github|gitee] [--json]");
                return 0;
            }
            // 函数包查询的版本是业务输入, 其余命令仍保留既有产品版本元命令优先级.
            var packageVersion = args.Length >= 3 && args[0] == "udf" && args[1] == "catalog" && args[2] == "show";
            if (args.Contains("--version") && !packageVersion) { Console.WriteLine(Product.ReleaseTag); return 0; }
            if (command == "--uninstall-remove-user-data")
            {
                if (args.Length != 1) throw new AppException("INVALID_ARGUMENT", "卸载数据清理入口不接受额外参数");
                // 卸载从已备份的入口运行, 不启动日志或后台, 防止占用或重建待删除的数据根.
                try
                {
                    await new UserDataReset().RemoveForUninstallAsync(cancellation.Token);
                }
                catch (AppException ex) when (ex.Code == "EXECUTION_NEEDS_VERIFICATION")
                {
                    // 仅卸载维护协议使用 11. 此检查在首次删除前完成, 向导可保留整个数据根并单独卸载程序.
                    Console.Error.WriteLine(ex.Code);
                    return 11;
                }
                return 0;
            }
            using var maintenanceClose = new MaintenanceCloseSignal(cancellation);
            logging = new LoggingRuntime(RuntimeEnvironment.UserDataDirectory(), "cli");
            logging.EnableDiagnostics();
            var logs = logging.Factory;
            operation = BusinessLog.Begin(logs.CreateLogger("Cli.Commands"), "Cli.Execute", root: true);
            if (command == "desktop")
            {
                var exitCode = await DesktopCommands.RunAsync(args, cancellation.Token);
                if (exitCode == 0) operation.Complete();
                else operation.Reject("BUSINESS_OPERATION_FAILED");
                return exitCode;
            }
            // stdio 直接拥有协议流; 其余一次性命令共用下方的 CLI 成功响应.
            if (command == "mcp" && args.ElementAtOrDefault(1) is not ("executions" or "resolve"))
            {
                var exitCode = await McpServerCommand.RunAsync(args, cancellation.Token);
                operation.Complete();
                return exitCode;
            }

            object data;
            if (CliHostCommand.CommandName(args) is { } hostedCommand)
            {
                command = hostedCommand;
                data = await CliHostCommand.RunAsync(args, cancellation.Token);
            }
            else if (command == "format" || CodeFormatting.All.Any(formatter => formatter.Name == command))
            {
                if (command == "format") command += " " + (args.ElementAtOrDefault(1) ?? "unknown");
                data = FormatCommands.Run(args, cancellation.Token);
            }
            else if (command is "inspect" or "measure" or "model" or "udf" or "report")
            {
                command = ProjectReadCommands.ParseName(args);
                data = await ProjectReadCommands.RunAsync(command, args, logs, cancellation.Token);
            }
            else if (command == "doctor")
            {
                data = Diagnose(args, logs, cancellation.Token);
            }
            else throw new AppException("INVALID_ARGUMENT", "未知命令, 请使用 --help");

            Console.WriteLine(json ? JsonSerializer.Serialize(new { schemaVersion = 1, ok = true, command, data }, Json) : JsonSerializer.Serialize(data, Json));
            operation.Complete();
            return 0;
        }
        catch (Exception ex)
        {
            operation?.Fail(ex);
            var (code, message, exitCode) = ex switch
            {
                AppException app => (app.Code, app.Message, app.ExitCode),
                OperationCanceledException => ("CANCELLED", "操作已取消", 130),
                _ => ("EXECUTION_FAILED", "执行失败, 请重试或检查运行环境", 4)
            };
            message = UdfCleanupNotice.Decorate(ex, message);
            if (json) Console.WriteLine(JsonSerializer.Serialize(new { schemaVersion = 1, ok = false, command, error = new { code, message } }, Json));
            else Console.Error.WriteLine($"{code}: {message}");
            return exitCode;
        }
        finally { Console.CancelKeyPress -= Cancel; operation?.Dispose(); logging?.Dispose(); }
    }

    /// <summary>校验诊断命令的可选 JSON 标志, 并读取本机运行环境.</summary>
    /// <param name="args">含命令名的原始参数.</param>
    /// <param name="logs">当前 CLI 的日志工厂.</param>
    /// <param name="token">诊断取消信号.</param>
    /// <returns>共享诊断服务的结果.</returns>
    /// <exception cref="AppException">遇到未知或重复选项.</exception>
    private static DoctorResult Diagnose(string[] args, ILoggerFactory logs, CancellationToken token)
    {
        HashSet<string> seen = [];
        for (var i = 1; i < args.Length; i++)
        {
            var option = args[i];
            if (!seen.Add(option)) throw new AppException("INVALID_ARGUMENT", "选项不能重复");
            if (option != "--json") throw new AppException("INVALID_ARGUMENT", "未知或不适用的选项");
        }
        return new DoctorService(new RuntimeEnvironment(), logs.CreateLogger<DoctorService>()).Execute(token);
    }
}
