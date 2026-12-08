// FilePath    : pbi-utils\src\PbiUtils.Application\Models\Editing\TableDeleteBatch.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 绑定当前模型身份和完整基线的严格所选表删除批次.

using PbiUtils.Core;
using PbiUtils.Application.Input;

namespace PbiUtils.Application.Models.Editing;

/// <summary>整批删除准确表集合. 专用日期表清理只可随目标解除核实过的变体配套关系.</summary>
public sealed record TableDeleteBatch(string ProjectId, string BaselineId, IReadOnlyList<string> Tables)
{
    public const int MaxTables = 2000;
    public const string RemoveLocalDateTables = "table.removeLocalDateTables";

    /// <summary>两种删除均须绑定精确批次、确认并在失败后释放本轮候选.</summary>
    public static bool IsDeletion(string operation) => operation is "table.deleteBatch" or RemoveLocalDateTables;

    /// <summary>判断表名是否符合自动日期表命名范围, 不据此推断表没有关联.</summary>
    public static bool IsLocalDateTable(string name)
    {
        const string prefix = "LocalDateTable_";
        return name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && !name.AsSpan(prefix.Length).Trim().IsEmpty;
    }

    /// <summary>专用清理只允许指定前缀且带实际后缀的表, 不按关系扩展名单.</summary>
    /// <exception cref="AppException">混入普通表、模板或空后缀时拒绝整批.</exception>
    public void RequireLocalDateTables()
    {
        if (Tables.Any(name => !IsLocalDateTable(name)))
            throw new AppException("VALIDATION_ERROR", "移除冗余日期表仅允许名称以 LocalDateTable_ 开头且后缀非空的表。", 3);
    }

    /// <summary>只允许宿主已核实当前绑定报表未使用的目标. 缺失结果同样拒绝.</summary>
    /// <param name="model">本次检查读取的权威模型与报表快照.</param>
    /// <exception cref="AppException">任一表已使用、缺失或无法核实时阻止整批写入.</exception>
    public void RequireReportClear(ModelInfo model)
    {
        var checks = model.Tables.ToDictionary(table => table.Name, table => table.LocalDateReport, StringComparer.OrdinalIgnoreCase);
        var blocked = Tables.Where(name => checks.GetValueOrDefault(name) is not { Status: "clear", References.Count: 0 }).Take(129).ToArray();
        if (blocked.Length != 0)
            throw Referenced(blocked.Take(128).Select(name => $"- {name} ({checks.GetValueOrDefault(name)?.Status ?? "unknown"})"), blocked.Length > 128);
    }

    /// <summary>拒绝与任一目标相连的独立关系, 不因方向、启用状态或两端同批入选而放行.</summary>
    /// <param name="links">由快照或事务原对象筛出的目标关联端点, 不接受请求自行声明.</param>
    /// <exception cref="AppException">存在关系时按普通依赖错误返回两端字段, 不静默缩小已确认名单.</exception>
    public static void RequireNoRelationships(IEnumerable<(string FromTable, string FromColumn, string ToTable, string ToColumn)> links)
    {
        var details = links.Take(129).Select(link => $"- {link.FromTable}[{link.FromColumn}] ↔ {link.ToTable}[{link.ToColumn}]").ToArray();
        if (details.Length != 0) throw Referenced(details.Take(128), details.Length > 128);
    }

    /// <summary>快照和模型预检共用依赖错误, 仅列出有限的对象路径, 不附加公式或业务值.</summary>
    public static AppException Referenced(IEnumerable<string> details, bool truncated) =>
        new("TABLE_REFERENCED", "所选表仍有模型依赖或无法安全核实引用，未删除任何表。请先检查以下对象。\n"
            + string.Join('\n', details) + (truncated ? "\n…" : ""), 3);

    /// <summary>解析有界身份和表集合, 拒绝空目标、重复、未知字段及过大输入.</summary>
    /// <param name="value">当前桥接请求的嵌入 JSON, 不接受路径或连接地址.</param>
    /// <returns>只含用户明确选择目标的严格批次.</returns>
    /// <exception cref="AppException">输入无效时在创建模型操作上下文前失败.</exception>
    public static TableDeleteBatch Parse(string value)
    {
        var batch = StructuredInput.Parse<TableDeleteBatch>(value);
        if (string.IsNullOrWhiteSpace(batch.ProjectId) || batch.ProjectId.Length > 200
            || string.IsNullOrWhiteSpace(batch.BaselineId) || batch.BaselineId.Length > 200
            || batch.Tables is not { Count: > 0 and <= MaxTables })
            throw new AppException("VALIDATION_ERROR", "请选择 1–2000 张表并重新读取模型");
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in batch.Tables)
        {
            if (string.IsNullOrWhiteSpace(name) || name.Length > 200)
                throw new AppException("VALIDATION_ERROR", "表名称无效");
            if (!names.Add(name)) throw new AppException("DUPLICATE_TARGET", "同一批次不能重复删除同一张表");
        }
        return batch;
    }
}
