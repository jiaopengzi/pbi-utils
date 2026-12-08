// FilePath    : pbi-utils\src\PbiUtils.Infrastructure\Mcp\McpModelEdit.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 为外部客户端声明并核验桌面当前可用的模型编辑与删除确认.

using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using PbiUtils.Application.Models.Editing;
using PbiUtils.Core;

namespace PbiUtils.Infrastructure.Mcp;

public static class McpModelEdit
{
    private static readonly string[] Operations = ["table.set", "measure.batch", "measure.format", "table.deleteBatch", TableDeleteBatch.RemoveLocalDateTables, "udf.deleteUnused"];
    private static readonly string[] ConfirmationFields = ["confirm"];
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        AllowDuplicateProperties = false,
        PropertyNameCaseInsensitive = false,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    private sealed record Input(string Operation, string ObjectName, string Property, string Value, string Table, bool Confirm = false);

    /// <summary>沿用桌面字段上限, 在外部工具声明中列出现行操作与删除确认.</summary>
    /// <param name="desktopSchema">编译嵌入的 model.edit 参数契约.</param>
    /// <returns>可供 CLI 与 MCP 发现的参数结构.</returns>
    internal static JsonElement Schema(JsonElement desktopSchema)
    {
        var schema = JsonNode.Parse(desktopSchema.GetRawText())!;
        var fields = schema["properties"]!;
        fields["operation"]!["enum"] = JsonSerializer.SerializeToNode(Operations);
        fields["confirm"] = JsonSerializer.SerializeToNode(new { type = "boolean", description = "Set true to confirm deletion of the exact selected objects." });
        // 桌面使用应用内确认弹窗. 外部调用只接受同一请求中的显式确认, 写权限不能替代删除确认.
        schema["allOf"]!.AsArray().Add(JsonSerializer.SerializeToNode(new
        {
            @if = new { properties = new { operation = new { @enum = Operations.Where(RequiresConfirmation) } } },
            then = new { required = ConfirmationFields, properties = new { confirm = new { @const = true } } }
        }));
        return JsonSerializer.SerializeToElement(schema);
    }

    /// <summary>整项即删除的操作共用发现和强制确认规则. 混合度量批次另按实际内容检查.</summary>
    private static bool RequiresConfirmation(string operation) => TableDeleteBatch.IsDeletion(operation) || operation == "udf.deleteUnused";

    /// <summary>在宿主核对外部业务参数, 删除所选表、未使用函数或批次中的度量值均须明确确认.</summary>
    /// <param name="parameters">已检查外层请求大小与重复字段的业务参数.</param>
    /// <returns>随后由共享服务绑定模型、基线及一次授权的精确请求.</returns>
    /// <exception cref="AppException">操作已停用、参数无效或缺少删除确认.</exception>
    public static ModelEditRequest Parse(JsonElement parameters)
    {
        Input input;
        try { input = parameters.Deserialize<Input>(Options) ?? throw new JsonException(); }
        catch (JsonException) { throw new AppException("VALIDATION_ERROR", "模型修改参数字段或类型不正确"); }
        if (!Operations.Contains(input.Operation, StringComparer.Ordinal))
            throw new AppException("UNSUPPORTED_OPERATION", "此模型编辑操作不可用; 日期、期间或函数安装请使用模型配置", 3);
        if (input.Property.Length > 200 || input.ObjectName.Length > 200 || input.Table.Length > 200 || input.Value.Length > 30000)
            throw new AppException("VALIDATION_ERROR", "模型修改参数超长");
        var deletes = RequiresConfirmation(input.Operation)
            || input.Operation == "measure.batch" && MeasureBatch.Parse(input.Value).Items.Any(item => item.Action == "delete");
        if (deletes && !input.Confirm) throw new AppException("CONFIRMATION_REQUIRED", "删除选中的模型对象需要 confirm=true", 3);
        return new(input.Operation, input.ObjectName, input.Property, input.Value, input.Table);
    }
}
