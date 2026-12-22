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
        pbi-utils udf catalog search [--query <文本>] [--json]
        pbi-utils desktop run desktop_udf_catalog --request <参数.json> --json
            请求文件示例 {"parameters":{"action":"dependencyOptions","source":"daxlib","query":"Assert"}}
            按函数名搜索已缓存的精确版本. 续页将 dependencyPage.nextOffset 和 dependencyPage.status.baseline 分别填入 offset 和 catalogBaseline.
            选中项加上 source 及自定义来源的 sourceBaseline 即可声明依赖. 本地作者与函数可从 udf local list 读取.
        pbi-utils udf catalog show --package <ID> --version <版本> [--readme-images] [--json]
            DAXLib 包详情包含官方文档链接 officialDocumentationUrl.
            --readme-images 读取该包的 README 静态 PNG, 按需下载支持的缺失图片.
        pbi-utils udf local list|create|update|delete [--id <ID>] [--request <函数.json>] [--baseline <摘要>] [--confirm] [--fork] [--json]
        pbi-utils udf local show --id <ID> [--image-offset <偏移量>] [--readme-image-paths] [--json]
        pbi-utils udf local image-save --request <图片.json> [--json]
        pbi-utils udf local image-discard --request <图片草稿.json> [--json]
            请求字段 dataUrl 接受静态 PNG 的 Base64 数据地址, draftId 为 32 位小写十六进制草稿标识.
            name 和 version 指定目标函数名与精确版本. 编辑或派生时同时提供来源 id 和 baseline.
            在函数 Markdown 中使用返回的 images/<函数名>-<精确版本>/001.png 形式的 path, 保存函数时填入 imageDraftId.
        pbi-utils udf local update --id <ID> --baseline <摘要> --request <函数.json> [--fork] [--json]
            普通编辑可改名, 版本号和 ID 保持不变. 使用 --fork 派生时必须提供不同版本号, 保留来源并分配新 ID.
            同名同版本冲突时拒绝保存. 后续操作使用返回的 id 和 baseline.
            创建或更新本地函数时, metadata.tags 使用英文逗号 (,) 分隔多个标签.
            metadata.description 为 Markdown 包摘要 (最多 300 字符), metadata.releaseNotes 为当前版本的 Markdown 变更说明 (最多 1000 字符).
            metadata.iconDataUrl 接受 PNG 的 Base64 数据地址, 保存时生成包内路径 /icon.png.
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
