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
        在 desktop session --allow-write 中连接并读取模型后，可用 desktop_model_edit 修改表说明.
        {"name":"desktop_model_edit","arguments":{"parameters":{"operation":"table.set","objectName":"Sales","property":"description","value":"销售明细","table":""}}}
        删除所选表需要本次观察的项目、基线和完整表名，并显式确认. 关联关系随表删除，保留对象仍有依赖时整批停止. 请另行核查报表引用.
        {"name":"desktop_model_edit","arguments":{"parameters":{"operation":"table.deleteBatch","objectName":"tables","property":"items","value":"{\"projectId\":\"PROJECT\",\"baselineId\":\"BASELINE\",\"tables\":[\"Sales\"]}","table":"","confirm":true}}}
        desktop_scaffold_preview 的 projectOnlyMeasureIndexes 按当前完整草稿从 0 编号, 仅排除跨项目偏好, 不改变本次创建.
        固定主题名称自动排除. 改名后请传对应行号. 独立 scaffold_plan 仅使用显式请求, 不保存桌面偏好.
        新建项目启用模拟数据时按内嵌 demo 补齐日期表、Unit、DWMQHY 及度量依赖的函数。显式日期和计算组选项优先，新增函数使输出兼容级别至少为 1702。
        DWMQHY 的 dwmqhyMarkers 中 period、startDate、endDate 默认分别为 .D、.开始日期、.结束日期，区分大小写，不能相同或互相包含。
        以点开头且无尾点的标记须匹配到下一点或名称末尾。例如 .D 匹配 销售额.单位.D，不匹配 销售额.单位.Data。
        模型辅助表可用 calculationGroupBaseMeasures 指定数值度量，例如 {"Unit":["销售额"],"DWMQHY":["销售额"]}，原位替换已识别的标记段，按 Unit、DWMQHY 顺序补齐缺失标记，相邻标记共用分隔点。
        若手动改名后 model.auxiliarySettings.markerDifferences 提示差异，核对后可指定 reconcileMarkerGroups（如 ["Unit"]），仅将已选度量的候选后缀统一为请求标记。
        DWMQHY 同时写入四个工具提示度量，dwmqhyFolder 默认为 DWMQHY。同名覆盖须设置 allowAuxiliaryReplacement。
        度量值改名或换表影响已连接 PBIP 的报表引用时，desktop_configuration_apply 须显式传 request.allowReportSave=true，允许 Desktop 保存整个工程并同步增强报表。请先处理已有未保存修改。
        辅助计算组优先级使用 calculationGroupPrecedences，例如 {"Unit":20,"DWMQHY":70}.
        新建草稿在 desktop_scaffold_updateDraft 的 base 段 value 中传入, 当前模型在 desktop_configuration_apply 的 auxiliary 段 request 中传入所选计算组的优先级.
        随包文档目录可离线读取; 使用 desktop list desktop_documentation_query 查看筛选与分页选项.
        desktop_documentation_export 需要 --allow-write. 导出参数示例:
        {"name":"desktop_documentation_export","arguments":{"parameters":{"outputPath":"C:\\Docs","allowOverwrite":false}}}
        只读预览主题颜色度量值. kind=json 接收导出的主题文本. kind=model 使用同一会话 desktop_configuration_context 返回的 targetId 和 project.baselineId.
        PBIP 或导入主题指定基础版本时, 缺色按需从本机 Desktop 的同版本主题补齐. 无需传安装路径. defaulted 列出使用产品默认色的项.
        三种来源都可传 namingLanguage. 默认 zh 生成 主题/颜色.1 等, en 生成 Theme/Color.1 等, 说明同步切换. alternateMeasures 按相同顺序返回另一种命名.
        {"name":"desktop_configuration_themeColors","arguments":{"parameters":{"kind":"defaults","namingLanguage":"en"}}}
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
