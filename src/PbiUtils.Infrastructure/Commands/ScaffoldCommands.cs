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
        pbi-utils udf local export-preview --directory <DAX Lib 目录绝对路径> [--request <选项.json>] [--json]
        pbi-utils udf local export --directory <同一目录绝对路径> --digest <预览摘要> [--request <选项.json>] [--allow-overwrite] [--allow-removal] [--json]
            选择含 src/manifest.daxlib 和 src/lib 的单个源包根目录, 或多个源包的共同父目录.
            多包时一级子目录名须与包 id 一致. 候选函数名以清单 id 加点开头.
            首次默认选最新稳定版. 已有 functions.lock.json 时沿用锁定版本, 默认不选新增函数.
            选项示例 {"upgradeStable":true,"choices":[{"packageId":"JPZ.Str","name":"JPZ.Str.Unquote","version":"1.0.0"}],"indexPosition":"prepend"}
            upgradeStable 默认 false. 设为 true 批量选用最新稳定版, 保留没有稳定版的已锁定预发行版.
            choices 优先, version 可填候选中的精确版本(含预发行版), 填空字符串表示排除.
            首次向已有 src/README.md 插入函数索引时, indexPosition 可选 append(默认, 末尾) 或 prepend(开头).
            核对各包 candidates、前置依赖 prerequisites 和索引 indexMarkdown. 若 issues 非空, 请处理后重新预览.
            导出时使用同一目录、选项和 digest. 用 --allow-overwrite 确认覆盖 overwriteFiles 或同版本内容变更.
            用 --allow-removal 独立确认移除已导出的函数及 removedFiles 中的文件. unchangedFiles 中的文件保持原样.
            写入范围含 src/lib/functions.tmdl、src/README.md、functions.lock.json 及 docs/functions 下的说明.
            导出不修改本地函数库、清单或模型, 不提交 Git.
        pbi-utils udf local image-save --request <图片.json> [--json]
        pbi-utils udf local image-discard --request <图片草稿.json> [--json]
            请求字段 dataUrl 接受静态 PNG 的 Base64 数据地址, draftId 为 32 位小写十六进制草稿标识.
            name 和 version 指定目标函数名与精确版本. 编辑或派生时同时提供来源 id 和 baseline.
            在函数 Markdown 中使用返回的 images/<函数名>-<精确版本>/001.png 形式的 path, 保存函数时填入 imageDraftId.
        pbi-utils udf local update --id <ID> --baseline <摘要> --request <函数.json> [--fork] [--json]
            普通编辑可改名, 版本号和 ID 保持不变. 使用 --fork 派生时必须提供不同版本号, 保留来源并分配新 ID.
            同名同版本冲突时拒绝保存. 后续操作使用返回的 id 和 baseline.
            创建或更新本地函数时, metadata.tags 使用英文逗号 (,) 分隔多个标签.
            metadata.description 为 Markdown 函数摘要 (最多 300 字符), metadata.releaseNotes 为当前函数版本的 Markdown 变更说明 (最多 1000 字符).
            metadata.iconDataUrl 接受 PNG 的 Base64 数据地址, 函数图标在本地保存为 /icon.png, 导出时保留目标包图标.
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
