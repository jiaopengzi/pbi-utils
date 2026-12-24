// FilePath    : pbi-utils\src\PbiUtils.Infrastructure\Commands\UdfCommands.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 函数包只读查询及稳定 ID 和基线绑定的本地函数管理命令.

using PbiUtils.Application.Udf;
using System.Globalization;
using PbiUtils.Core;
using Microsoft.Extensions.Logging;
using PbiUtils.Infrastructure;
using PbiUtils.Infrastructure.Udf;

using PbiUtils.Infrastructure.Udf.Sources;

namespace PbiUtils.Infrastructure.Commands;

/// <summary>保持既有 udf list --project 路径, 仅处理 catalog/local 子命令.</summary>
internal static class UdfCommands
{
    /// <summary>执行目录和本地函数命令. 导出只写显式指定的 DAX Lib 仓库, 不写模型.</summary>
    /// <param name="args">命令和严格解析的子命令参数.</param>
    /// <param name="userRoot">宿主固定的用户目录.</param>
    /// <param name="logs">后台日志工厂.</param>
    /// <param name="token">提交前取消令牌.</param>
    /// <param name="committing">写入前持久化提交回执的回调.</param>
    /// <returns>对应业务的读取、预览或实际写入结果.</returns>
    /// <exception cref="AppException">参数、目录、基线或覆盖授权不符合要求.</exception>
    internal static async Task<object> RunAsync(string[] args, string userRoot, ILoggerFactory logs, Action committing, CancellationToken token)
    {
        if (args.Length < 3) throw CommandInput.Invalid();
        var action = args[2];
        if (args[1] == "catalog")
        {
            if (action is not ("search" or "show" or "status" or "refresh")) throw CommandInput.Invalid();
            string[] catalogOptions = action switch
            {
                "search" => ["--query", "--source", "--source-baseline"],
                "show" => ["--package", "--version", "--source", "--source-baseline"],
                _ => ["--source", "--source-baseline"]
            };
            var options = CommandInput.Options(args, 3, catalogOptions, action == "show" ? ["--readme-images"] : []);
            using var sources = new UdfSourceProvider(userRoot, logger: logs.CreateLogger<UdfSourceProvider>());
            var source = options.GetValueOrDefault("--source") ?? "daxlib";
            var provider = await sources.GetProviderAsync(source, options.GetValueOrDefault("--source-baseline"), token);
            if (action is "status" or "refresh")
            {
                var catalog = provider as IUdfCatalogProvider ?? throw new AppException("UNSUPPORTED", "当前来源不支持完整目录", 3);
                if (action == "status") return await catalog.GetStatusAsync(token);
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
                deadline.CancelAfter(TimeSpan.FromMinutes(10));
                return await catalog.RefreshAsync(null, deadline.Token, committing);
            }
            if (action == "search") return new { packages = await provider.SearchAsync(options.GetValueOrDefault("--query") ?? "", token) };
            var package = await provider.GetAsync(CommandInput.Required(options, "--package"), CommandInput.Required(options, "--version"), token);
            return new { package = await provider.WithDocumentationAsync(package, source, options.ContainsKey("--readme-images"), token) };
        }
        if (args[1] != "local") throw CommandInput.Invalid();
        string[] valueNames = action switch
        {
            "list" => [],
            "show" => ["--id", "--image-offset"],
            "export-preview" => ["--directory", "--request"],
            "export" => ["--directory", "--digest", "--request"],
            "create" or "image-save" or "image-discard" => ["--request"],
            "update" => ["--id", "--baseline", "--request"],
            "delete" => ["--id", "--baseline"],
            _ => throw CommandInput.Invalid()
        };
        var values = CommandInput.Options(args, 3, valueNames, action switch
        {
            "delete" => ["--confirm"],
            "update" => ["--fork"],
            "show" => ["--readme-image-paths"],
            "export" => ["--allow-overwrite", "--allow-removal"],
            _ => []
        });
        var store = new LocalUdfStore(userRoot);
        if (action == "list") return new { items = await store.ListAsync(token) };
        if (action is "export-preview" or "export")
        {
            var directory = CommandInput.Required(values, "--directory");
            var options = values.TryGetValue("--request", out var path)
                ? await CommandInput.RequestAsync<LocalUdfExportOptions>(path, token)
                : null;
            using var sources = new UdfSourceProvider(userRoot, logger: logs.CreateLogger<UdfSourceProvider>());
            var exporter = new LocalUdfExportService(store, new(sources.DefaultProvider, store, sources));
            if (action == "export-preview") return await exporter.PreviewAsync(directory, options, token);
            return await exporter.ExportAsync(directory, CommandInput.Required(values, "--digest"),
                values.ContainsKey("--allow-overwrite"), values.ContainsKey("--allow-removal"), options, committing, token);
        }
        if (action == "show")
        {
            var offset = 0;
            if (values.GetValueOrDefault("--image-offset") is { } input &&
                !int.TryParse(input, NumberStyles.None, CultureInfo.InvariantCulture, out offset)) throw CommandInput.Invalid();
            return LocalUdfStore.WithInstallTmdl(await store.GetWithReadmeImagesAsync(CommandInput.Required(values, "--id"), token,
                offset, values.ContainsKey("--readme-image-paths")));
        }
        if (action == "image-save")
        {
            var image = await CommandInput.RequestAsync<LocalUdfImageUpload>(CommandInput.Required(values, "--request"), token);
            return await store.SaveImageAsync(image, token, committing);
        }
        if (action == "image-discard")
        {
            var draft = await CommandInput.RequestAsync<LocalUdfImageDraftDiscard>(CommandInput.Required(values, "--request"), token);
            return new { discarded = await store.DiscardImageDraftAsync(draft, token, committing) };
        }
        if (action == "create") return await store.CreateAsync(await CommandInput.RequestAsync<LocalUdfDefinition>(CommandInput.Required(values, "--request"), token), token, committing);
        if (action == "update") return await store.UpdateAsync(CommandInput.Required(values, "--id"), CommandInput.Required(values, "--baseline"),
            await CommandInput.RequestAsync<LocalUdfDefinition>(CommandInput.Required(values, "--request"), token), token, committing, values.ContainsKey("--fork"));
        if (!values.ContainsKey("--confirm")) throw new AppException("INVALID_ARGUMENT", "删除本地函数需要 --confirm");
        await store.DeleteAsync(CommandInput.Required(values, "--id"), CommandInput.Required(values, "--baseline"), token, committing);
        return new { deleted = true };
    }
}
