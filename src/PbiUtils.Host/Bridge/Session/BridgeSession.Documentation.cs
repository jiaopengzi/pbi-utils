// FilePath    : pbi-utils\src\PbiUtils.Host\Bridge\Session\BridgeSession.Documentation.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 分发随包文档查询与四页导出, 绑定当前客户端的目录和覆盖确认.

using System.Text.Json;
using System.Text.Json.Serialization;
using PbiUtils.Core;
using PbiUtils.Core.Documentation;
using PbiUtils.Infrastructure.Gui;
using PbiUtils.Infrastructure.Mcp;
using static PbiUtils.Host.Bridge.Protocol.BridgeRequestParameters;

namespace PbiUtils.Host.Bridge.Session;

public sealed partial class BridgeSession
{
    private static readonly JsonSerializerOptions DocumentationJson = new(GuiHostJson.Options)
    {
        RespectNullableAnnotations = true,
        NumberHandling = JsonNumberHandling.Strict
    };

    /// <summary>校验文档请求并复用随包目录; 导出在发布之前可取消, 发布后排空回执.</summary>
    /// <param name="method">白名单中的文档业务方法.</param>
    /// <param name="parameters">当前请求的精确参数.</param>
    /// <param name="id">原请求身份, 用于导出提交阶段.</param>
    /// <param name="flight">当前请求的权限来源、取消和回执.</param>
    /// <returns>已核验的查询页或导出文件集合. 取消与文件冲突保留稳定错误码.</returns>
    private async Task<object?> DispatchDocumentationAsync(string method, JsonElement parameters, string id, Flight flight)
    {
        var service = documentation ?? throw new AppException("UNSUPPORTED", "当前宿主未提供文档目录", 3);
        var token = flight.Cancellation.Token;
        switch (method)
        {
            case "documentation.query":
                return await service.QueryAsync(parameters.Deserialize<DocQuery>(DocumentationJson)
                    ?? throw new AppException("VALIDATION_ERROR", "文档查询参数无效"), token);
            case "documentation.export":
                if (flight.IsMcp)
                {
                    var input = parameters.Deserialize<DocumentationExportInput>(DocumentationJson);
                    if (input?.OutputPath is not { Length: >= 3 and <= 2048 } path)
                        throw new AppException("VALIDATION_ERROR", "请指定完整的本地输出目录");
                    return await service.ExportAsync(McpLocalPath.Resolve(path), input.AllowOverwrite, token, () => BeginModelCommit(id, flight));
                }
                RequireEmpty(parameters);
                if (chooseDocumentationDirectory is null) throw new AppException("UNSUPPORTED", "当前宿主无法选择文档目录", 3);
                var chosen = await chooseDocumentationDirectory(uiSettings?.Read().Locale ?? "zh-cn", token)
                    ?? throw new AppException("CANCELLED", "已取消选择目录", 130);
                return await service.ExportAsync(chosen, false, token, () => BeginModelCommit(id, flight),
                    dialogs is null ? null : async ct => (await dialogs.ShowAsync(new("confirm", "documentation.overwriteTitle",
                        "documentation.overwriteMessage", new { directory = chosen }), ct)).Action == "confirm");
            default:
                throw new AppException("UNKNOWN_METHOD", "未注册的方法");
        }
    }

    private sealed record DocumentationExportInput(string OutputPath, bool AllowOverwrite = false);
}
