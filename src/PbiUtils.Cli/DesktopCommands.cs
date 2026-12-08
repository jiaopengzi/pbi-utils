// FilePath    : pbi-utils\src\PbiUtils.Cli\DesktopCommands.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 普通 CLI 的桌面业务发现、单次调用及连续会话, 复用宿主业务目录和授权.

using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using PbiUtils.Core;
using PbiUtils.Infrastructure.Commands;
using PbiUtils.Infrastructure.Diagnostics;
using PbiUtils.Infrastructure.Hosting;
using PbiUtils.Infrastructure.Input;

namespace PbiUtils.Cli;

internal static class DesktopCommands
{
    internal const string HelpText = """
        pbi-utils desktop list [业务名] [--json]
        pbi-utils desktop run <业务名> [--request <参数.json>] [--allow-write] [--json]
        pbi-utils desktop session [--allow-write] [--json]
        session 每行读取一个 {"name":"业务名","arguments":{}} 并立即输出该次结果. 首次失败即停止, EOF 退出.
        单次 run 各有独立连接. 连续的连接/读取/应用或预览/提交在同一 session 中执行.
        离线 model inspect 返回关系和角色权限明细. 已连接会话可按下列方式分页读取, 角色筛选表达式需显式请求.
        {"name":"desktop_project_inspect","arguments":{"parameters":{},"read":{"section":"relationships"}}}
        {"name":"desktop_project_inspect","arguments":{"parameters":{},"read":{"section":"roles","includeExpressions":true}}}
        移除冗余日期表需要 desktop session --allow-write. 先连接并用 desktop_project_inspect 读取当前项目、基线和完整表名.
        将示例中的身份和名单换成本次选择. 仅接受前缀 LocalDateTable_（忽略大小写）且后缀非空的表，可选子集.
        先按上面的 relationships 示例读完所有分页. localDateVariationTable 只标识该关系配套的日期表.
        还须分页读取 tables. 仅提交 localDateReport.status 为 clear 且没有独立关系的表. 清理时同步移除对应变体和配套关系，保留业务列.
        used 表示报表已引用，references 提供位置. unknown、缺失或其他状态均无法确认. 请列出并保留这些表.
        缺少标记、值为 null 或标记指向其他表的关系均按独立关系处理（包括非活动关系）. 保留有独立关系的表并列出两端字段供业务核对.
        混入受保护表、存在其他依赖或无法核实引用时整批停止. 仅核验当前可读取的绑定报表，其他报表请另行检查.
        {"name":"desktop_model_edit","arguments":{"parameters":{"operation":"table.removeLocalDateTables","objectName":"tables","property":"items","value":"{\"projectId\":\"PROJECT\",\"baselineId\":\"BASELINE\",\"tables\":[\"LocalDateTable_EXAMPLE\"]}","table":"","confirm":true}}}
        随包文档目录可离线读取; 使用 desktop list desktop_documentation_query 查看筛选与分页选项.
        desktop_documentation_export 需要 --allow-write. 导出参数示例:
        {"name":"desktop_documentation_export","arguments":{"parameters":{"outputPath":"C:\\Docs","allowOverwrite":false}}}
        时间智能验证工程在 desktop session --allow-write 中依次发送如下请求（将路径改为实际目录）:
        {"name":"desktop_sample_chooseDirectory","arguments":{"parameters":{"path":"C:\\Samples","purpose":"timeIntelligence"}}}
        {"name":"desktop_sample_verifyTimeIntelligence","arguments":{"parameters":{}}}
        """;

    /// <summary>只解析显式 CLI 参数; 写能力在建立连接时固定, 失败保留实际业务终态.</summary>
    /// <param name="args">命令参数, 单次调用的请求文件只包含业务参数对象.</param>
    /// <param name="token">取消等待并排空已开始的业务提交.</param>
    /// <returns>首个失败的退出码, 全部完成返回零.</returns>
    internal static async Task<int> RunAsync(string[] args, CancellationToken token)
    {
        var action = args.ElementAtOrDefault(1);
        if (action is not ("list" or "run" or "session")) throw CommandInput.Invalid();
        var name = args.ElementAtOrDefault(2);
        if (action == "session" || name?.StartsWith("--", StringComparison.Ordinal) == true) name = null;
        if (action == "run" && string.IsNullOrWhiteSpace(name)) throw CommandInput.Invalid();
        var options = CommandInput.Options(args, name is null ? 2 : 3, action == "run" ? ["--request"] : [],
            action == "list" ? [] : ["--allow-write"]);
        var json = options.ContainsKey("--json");
        await using var client = await BusinessHostClient.ConnectAsync(RuntimeEnvironment.UserDataDirectory(),
            new BusinessHostClientOptions("cli", options.ContainsKey("--allow-write")), cancellationToken: token);
        if (action == "list")
        {
            var catalog = await client.Peer.InvokeAsync("cli.tools", JsonSerializer.SerializeToElement(new { }), token);
            if (name is not null)
            {
                var item = catalog.EnumerateArray().FirstOrDefault(tool => tool.GetProperty("name").GetString() == name);
                if (item.ValueKind == JsonValueKind.Undefined) throw CommandInput.Invalid();
                WriteSuccess(item, "desktop list", json);
            }
            else WriteSuccess(catalog.EnumerateArray().Select(tool => tool.GetProperty("name").GetString()), "desktop list", json);
            return 0;
        }
        if (action == "run")
        {
            var arguments = options.TryGetValue("--request", out var path)
                ? await CommandInput.RequestAsync<JsonElement>(path, token) : JsonSerializer.SerializeToElement(new { });
            return await CallAsync(client, name!, arguments, json, token);
        }
        var encoding = Console.IsInputRedirected ? new UTF8Encoding(false, true) : Console.InputEncoding;
        using var input = new StreamReader(Console.OpenStandardInput(), encoding);
        try
        {
            await foreach (var line in ReadRequestsAsync(input, token))
            {
                using var document = JsonDocument.Parse(line);
                var request = document.RootElement;
                JsonInputValidation.RejectDuplicates(request);
                if (request.ValueKind != JsonValueKind.Object || request.EnumerateObject().Count() != 2
                    || !request.TryGetProperty("name", out var tool) || tool.ValueKind != JsonValueKind.String
                    || !request.TryGetProperty("arguments", out var arguments)) throw CommandInput.Invalid();
                var exitCode = await CallAsync(client, tool.GetString()!, arguments, json, token);
                if (exitCode != 0) return exitCode;
            }
        }
        catch (Exception error) when (error is JsonException or DecoderFallbackException) { throw CommandInput.Invalid(); }
        return 0;
    }

    /// <summary>逐条有界读取 UTF-8 JSON 行, 不预读完整会话或无界分配单行.</summary>
    private static async IAsyncEnumerable<string> ReadRequestsAsync(StreamReader input, [EnumeratorCancellation] CancellationToken token)
    {
        var buffer = new char[4096];
        var line = new StringBuilder();
        int count;
        // Windows 控制台和重定向管道可能仍在等待下一次输入, 维护取消时及时退出会话并释放 Host 连接.
        while ((count = await input.ReadAsync(buffer.AsMemory(), token).AsTask().WaitAsync(token)) != 0)
        {
            for (var i = 0; i < count; i++)
            {
                if (buffer[i] == '\n')
                {
                    yield return line.ToString();
                    line.Clear();
                }
                else
                {
                    if (line.Length >= 4 * 1024 * 1024 + 1024) throw CommandInput.Invalid();
                    line.Append(buffer[i]);
                }
            }
        }
        if (line.Length > 0) yield return line.ToString();
    }

    /// <summary>按名称调用固定业务, 完整保留部分结果和待核验事实; 错误停止后续步骤.</summary>
    private static async Task<int> CallAsync(BusinessHostClient client, string name, JsonElement arguments, bool json, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 128 || arguments.ValueKind != JsonValueKind.Object) throw CommandInput.Invalid();
        var response = await client.Peer.InvokeAsync("cli.call", JsonSerializer.SerializeToElement(new { name, arguments }), token);
        var result = response.GetProperty("structuredContent");
        if (!response.GetProperty("isError").GetBoolean())
        {
            WriteSuccess(result, name, json);
            return 0;
        }
        var error = result.GetProperty("error");
        if (json) Console.WriteLine(JsonSerializer.Serialize(new { schemaVersion = 1, ok = false, command = name, error, data = result }));
        else Console.Error.WriteLine(result.GetRawText());
        return error.TryGetProperty("exitCode", out var code) ? code.GetInt32() : 4;
    }

    /// <summary>单次命令输出一个文档, 会话每次完成即输出一行供客户端读取下一步需要的身份和摘要.</summary>
    private static void WriteSuccess<T>(T data, string command, bool json) =>
        Console.WriteLine(json ? JsonSerializer.Serialize(new { schemaVersion = 1, ok = true, command, data }) : JsonSerializer.Serialize(data));
}
