// FilePath    : pbi-utils\src\PbiUtils.Host\Bridge\Session\BridgeSession.Model.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 分发模型操作、度量值格式化和无模型的本地代码排版.

using PbiUtils.Application.Code;
using PbiUtils.Application.Models;
using PbiUtils.Application.Models.Editing;
using PbiUtils.Application.Code.Dax;
using System.Text.Json;
using PbiUtils.Application;
using PbiUtils.Core;
using static PbiUtils.Host.Bridge.Protocol.BridgeRequestParameters;

using PbiUtils.Infrastructure.Gui;

using PbiUtils.Application.Input;

namespace PbiUtils.Host.Bridge.Session;

public sealed partial class BridgeSession
{
    /// <summary>分发模型操作与本地格式化; 纯文本入口只向共享格式化器传递源码和取消令牌.</summary>
    /// <param name="method">属于当前业务的固定方法名.</param>
    /// <param name="parameters">来源和重复字段已经核验的参数对象.</param>
    /// <param name="id">当前请求身份, 用于阶段及事件关联.</param>
    /// <param name="flight">同一会话持有的取消、计时和提交状态.</param>
    /// <returns>业务结果; 所有错误保持原码并交回协议完成路径.</returns>
    private async Task<object?> DispatchModelAsync(string method, JsonElement parameters, string id, Flight flight)
    {
        object? result = null;
        switch (method)
        {
            case "model.exportTables":
                return await ExportTableAsync(parameters, id, flight);
            case "model.tableStatistics":
                return await ReadTableStatisticsAsync(parameters, flight);
            case "model.exportLocation":
                return await ReadExportLocationAsync(parameters, flight);
            case "model.openExportDirectory":
                return await OpenExportDirectoryAsync(parameters, id, flight);
            case "format_m":
            case "format_dax":
            case "format_tmdl":
                var text = Strings(parameters, ["text"], CodeFormatting.MaximumTextLength)["text"];
                return CodeFormatting.ForOperation(method).Format(text, flight.Cancellation.Token);
            case "dax.format":
                var daxInput = Strings(parameters, ["value", "style"], 30000);
                var daxStyle = daxInput["style"] switch
                {
                    "short" => DaxFormattingStyle.Short,
                    "long" => DaxFormattingStyle.Long,
                    _ => throw new AppException("VALIDATION_ERROR", "DAX 格式必须为 short 或 long")
                };
                result = new { expressions = DaxFormatter.FormatMeasures(StructuredInput.Parse<string[]>(daxInput["value"]), daxStyle, flight.Cancellation.Token) };
                break;
            case "model.formatMeasures":
                return await PreviewMeasureFormatAsync(parameters, id, flight);
            case "model.udfLint":
                var lintInput = Strings(parameters, ["projectId", "baselineId"], 200);
                if (edits is null) throw new AppException("UNSUPPORTED", "当前宿主未提供模型分析", 3);
                if (!await projectGate.WaitAsync(0, flight.Cancellation.Token)) throw new AppException("BUSY", "模型操作正在执行", 3);
                try { result = await edits.AnalyzeUdfsAsync(lintInput["projectId"], lintInput["baselineId"], flight.Cancellation.Token); }
                finally { projectGate.Release(); }
                break;
            case "model.edit":
            case "model.save":
            case "model.discard":
                if (edits is null) throw new AppException("UNSUPPORTED", "当前宿主未提供模型编辑", 3);
                if (!await projectGate.WaitAsync(0, flight.Cancellation.Token)) throw new AppException("BUSY", "模型操作正在执行", 3);
                try
                {
                    if (method == "model.edit")
                    {
                        var fields = Strings(parameters, ["operation", "objectName", "property", "value", "table"], 30000);
                        result = await edits.EditAndSaveAsync(new(fields["operation"], fields["objectName"], fields["property"], fields["value"], fields["table"]),
                            flight.Cancellation.Token, () => BeginModelCommit(id, flight),
                            TableDeleteBatch.IsDeletion(fields["operation"])
                                ? (baseline, ct) => ConfirmTableDeletionAsync(fields["operation"], fields["value"], baseline, ct)
                                : null);
                    }
                    else
                    {
                        RequireEmpty(parameters);
                        result = method == "model.discard" ? await edits.DiscardAsync(flight.Cancellation.Token)
                            : await edits.SaveAsync(flight.Cancellation.Token, () => BeginModelCommit(id, flight));
                    }
                    if (result is ProjectSnapshot savedConfiguration) configuration?.ObserveSaved(savedConfiguration);
                }
                finally { projectGate.Release(); }
                break;
            default: throw new AppException("UNKNOWN_METHOD", "未注册的方法");
        }
        return result;
    }

    /// <summary>仅桌面手工删表在整批依赖预检通过后确认一次. 取消或缺少交互通道时不进入提交.</summary>
    /// <param name="operation">专用日期清理分别展示保留的独立关系和随表解除的变体关系.</param>
    /// <param name="value">本轮已校验且绑定目标与基线的不可变批次.</param>
    /// <param name="baseline">与本次预检一致的权威快照, 不从其他会话或客户端读取保留名单.</param>
    /// <param name="token">等待回复期间仍可取消原操作.</param>
    /// <exception cref="AppException">没有交互通道或用户未确认时停止提交.</exception>
    private async Task ConfirmTableDeletionAsync(string operation, string value, ProjectSnapshot baseline, CancellationToken token)
    {
        if (dialogs is null) throw new AppException("UNSUPPORTED", "当前宿主无法确认删除表", 3);
        var localDates = operation == TableDeleteBatch.RemoveLocalDateTables;
        var tables = TableDeleteBatch.Parse(value).Tables;
        object data = new { tables };
        if (localDates)
        {
            var targets = tables.ToHashSet(StringComparer.OrdinalIgnoreCase);
            var links = baseline.Model.Relationships
                .Where(link => TableDeleteBatch.IsLocalDateTable(link.FromTable) || TableDeleteBatch.IsLocalDateTable(link.ToTable))
                .Select(link => new { link.FromTable, link.FromColumn, link.ToTable, link.ToColumn, link.IsActive, link.LocalDateVariationTable })
                .ToArray();
            // 无法读取报表时也给出配套关系的业务端, 便于定位 GUID 表. 仅用于展示, 不改变引用判断.
            var sources = links.Where(link => link.LocalDateVariationTable is not null)
                .ToLookup(link => link.LocalDateVariationTable!,
                    link => link.FromTable.Equals(link.LocalDateVariationTable, StringComparison.OrdinalIgnoreCase)
                        ? $"{link.ToTable}[{link.ToColumn}]"
                        : $"{link.FromTable}[{link.FromColumn}]", StringComparer.OrdinalIgnoreCase);
            data = new
            {
                tables,
                reportSkips = baseline.Model.Tables
                    .Where(table => TableDeleteBatch.IsLocalDateTable(table.Name) && table.LocalDateReport?.Status != "clear")
                    .Select(table => new
                    {
                        table = table.Name,
                        status = table.LocalDateReport?.Status == "used" ? "used" : "unknown",
                        references = (table.LocalDateReport?.References ?? []).Concat(sources[table.Name]).Distinct(StringComparer.OrdinalIgnoreCase).ToArray()
                    }).ToArray(),
                relationships = links.Where(link => link.LocalDateVariationTable is null).ToArray(),
                removedRelationships = links.Where(link => link.LocalDateVariationTable is { } date && targets.Contains(date)).ToArray()
            };
        }
        var reply = await dialogs.ShowAsync(new("confirm",
            localDates ? "hostDialog.removeLocalDateTablesTitle" : "hostDialog.deleteTablesTitle",
            localDates ? "hostDialog.removeLocalDateTablesMessage" : "hostDialog.deleteTablesMessage",
            Data: data), token);
        if (reply.Action != "confirm") throw new AppException("CANCELLED", "操作已取消", 130);
    }

    /// <summary>从当前完整基线读取并批量预览度量值格式, 不向客户端索取原 DAX, 不创建模型草稿.</summary>
    /// <param name="parameters">模型身份、格式样式及选定目标; null 目标列表代表完整模型.</param>
    /// <param name="id">当前预览请求身份, 仅用于关联安全进度计数.</param>
    /// <param name="flight">控制取消与进度终止的当前请求.</param>
    /// <returns>完整格式化结果和空表达式跳过数量.</returns>
    /// <exception cref="AppException">无效或过期基线、单条表达式无法安全格式化、预览超过传输预算时整批失败.</exception>
    private async Task<MeasureFormatResult> PreviewMeasureFormatAsync(JsonElement parameters, string id, Flight flight)
    {
        var request = MeasureFormatRequest.Parse(parameters.GetRawText());
        if (edits is null) throw new AppException("UNSUPPORTED", "当前宿主未提供度量值格式化预览", 3);
        if (!await projectGate.WaitAsync(0, flight.Cancellation.Token)) throw new AppException("BUSY", "模型操作正在执行", 3);
        try
        {
            var sequence = 0;
            var lastPercent = -1L;
            return await edits.ExecuteReadAsync(request.ProjectId, request.BaselineId, (snapshot, token) => Task.Run(() =>
            {
                var result = MeasureFormatting.Preview(snapshot, request, token, flight.IsMcp ? null : ReportProgress);
                token.ThrowIfCancellationRequested();
                // 保留现有业务结果传输余量, 大模型不会因本机管道无法发送而失去终态.
                if (JsonSerializer.SerializeToUtf8Bytes(result, json).Length > 16 * 1024 * 1024)
                    throw new AppException("OUTPUT_TOO_LARGE", "度量值格式化预览超过传输上限, 原内容已保留");
                return result;
            }, token), flight.Cancellation.Token);

            /// <summary>每个百分比最多发送一次真实计数, 且仅发往仍在执行的当前文档请求.</summary>
            void ReportProgress(int completed, int total)
            {
                var percent = total == 0 ? 0 : completed * 100L / total;
                if (percent == lastPercent) return;
                lock (sync)
                {
                    if (disposed || flight.Reason is not null || !flights.TryGetValue(id, out var active) || !ReferenceEquals(active, flight)) return;
                    lastPercent = percent;
                    Send(new { protocolVersion = 1, @event = new OperationEvent(id, ++sequence, "measureFormatProgress", DateTimeOffset.UtcNow.ToString("O"), new { completed, total }) });
                }
            }
        }
        finally { projectGate.Release(); }
    }
}
