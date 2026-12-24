// FilePath    : pbi-utils\src\PbiUtils.Host\Bridge\Scaffolding\ScaffoldBridge.UdfExport.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 在当前文档内绑定 DAX Lib 原生目录选择与一次导出预览, 独立于 PBIP 输出目录.

using System.Text.Json;
using PbiUtils.Application.Input;
using PbiUtils.Application.Udf;
using PbiUtils.Core;
using PbiUtils.Infrastructure.Udf;
using static PbiUtils.Host.Bridge.Protocol.BridgeBusinessInput;

namespace PbiUtils.Host.Bridge.Scaffolding;

public sealed partial class ScaffoldBridge
{
    private sealed record UdfExportInput(string Digest, bool AllowOverwrite, bool AllowRemoval);
    private sealed record UdfExportPreviewInput(string Digest, LocalUdfExportOptions Options);
    private (string Directory, string Digest, LocalUdfExportOptions? Options)? udfExportSelection;

    /// <summary>重新选择前撤销上次预览. 只绑定原生选择器返回且共享服务已核验的目录与摘要.</summary>
    /// <param name="parameters">空对象重新选目录, 否则使用上一轮摘要绑定目录并提交单包或新增命名空间的清单, 或调整函数选项.</param>
    /// <param name="epoch">已进入脚手架门闩的文档代次.</param>
    /// <param name="token">选择目录和只读检查共用的请求取消令牌.</param>
    /// <returns>可新增的命名空间、作者与说明建议、各包的函数和清单变更字段、受管文件及覆盖范围. 取消、无效目录或迟到结果不建立授权.</returns>
    private async Task<LocalUdfExportResult> PreviewUdfExportAsync(JsonElement parameters, int epoch, CancellationToken token)
    {
        if (udfExport is null || chooseUdfDirectory is null) throw Unsupported();
        LocalUdfExportOptions? options = null;
        string directory;
        if (parameters.ValueKind == JsonValueKind.Object && !parameters.EnumerateObject().Any())
        {
            lock (sync) udfExportSelection = null;
            directory = await chooseUdfDirectory(token) ?? throw new AppException("CANCELLED", "已取消选择目录", 130);
        }
        else
        {
            var input = Read<UdfExportPreviewInput>(parameters);
            if (!InputValidation.IsDigest(input.Digest) || input.Options is null) throw Invalid();
            lock (sync)
            {
                EnsureCurrent(epoch);
                if (udfExportSelection is not { } previous || previous.Digest != input.Digest)
                    throw new AppException("UDF_EXPORT_CHANGED", "请重新选择目录并预览本地函数导出内容", 3);
                directory = previous.Directory;
                options = input.Options;
            }
        }
        token.ThrowIfCancellationRequested();
        EnsureCurrent(epoch);
        var preview = await udfExport.PreviewAsync(directory, options, token);
        lock (sync)
        {
            token.ThrowIfCancellationRequested();
            EnsureCurrent(epoch);
            ObjectDisposedException.ThrowIf(stopping, this);
            udfExportSelection = (preview.Directory, preview.Digest, options);
        }
        return preview;
    }

    /// <summary>消费当前文档的一次预览. 文件与本地函数基线由共享服务在写入前重新核验.</summary>
    /// <param name="input">仅接受预览摘要与覆盖、移除确认, 网页不能提交路径. 全部无变化时确认覆盖会重写所有受管文件.</param>
    /// <param name="epoch">当前请求进入门闩时的文档代次.</param>
    /// <param name="token">提交前可取消, 开始替换后由原请求排空.</param>
    /// <param name="committing">由会话记录提交开始并通知当前页面.</param>
    /// <returns>实际导出结果. 拒绝摘要失效、未确认覆盖或并发变化, 不自动重试.</returns>
    private async Task<LocalUdfExportResult> ExportUdfAsync(UdfExportInput input, int epoch, Action? committing, CancellationToken token)
    {
        if (udfExport is null) throw Unsupported();
        if (!InputValidation.IsDigest(input.Digest)) throw Invalid();
        string directory;
        LocalUdfExportOptions? options;
        lock (sync)
        {
            EnsureCurrent(epoch);
            if (udfExportSelection is not { } selection || selection.Digest != input.Digest)
                throw new AppException("UDF_EXPORT_CHANGED", "请重新选择目录并预览本地函数导出内容", 3);
            directory = selection.Directory;
            options = selection.Options;
            udfExportSelection = null;
        }
        return await udfExport.ExportAsync(directory, input.Digest, input.AllowOverwrite, input.AllowRemoval, options,
            () => { EnsureCurrent(epoch); committing?.Invoke(); }, token);
    }
}
