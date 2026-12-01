// FilePath    : pbi-utils\src\PbiUtils.Application\Models\Editing\MeasureDeletionDependencies.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 提供度量删除拒绝的引用身份及安全回退, 不包含表达式.

using PbiUtils.Core;

namespace PbiUtils.Application.Models.Editing;

/// <summary>一个待删度量与实际存活的引用度量, 保留模型中的名称与所属表.</summary>
public sealed record MeasureDeletionReference(string TargetTable, string TargetName, string ReferencingTable, string ReferencingName);

/// <summary>已查到的度量引用及报告的完整性, 无法核实的依赖仍阻止删除.</summary>
public sealed record MeasureDeletionDependencies(IReadOnlyList<MeasureDeletionReference> References, bool HasOtherBlockers, bool Truncated)
{
    public const string ErrorCode = "MEASURE_REFERENCED";
    public const int MaxReferences = 128;
    public const int MaxNameLength = 512;

    /// <summary>为 CLI 和 MCP 保留可读列表; 桌面由结构化详情直接呈现双语内容.</summary>
    /// <returns>保持原退出码的业务错误, 仅返回模型对象名称及依赖方向.</returns>
    public AppException ToError()
    {
        const string fallback = "待删除的度量值仍被模型引用, 或其依赖无法安全核实; 请先处理引用后重试";
        if (References.Count == 0) return new AppException(ErrorCode, fallback, 3);
        var lines = References.Select(item => $"- {item.TargetTable} · {item.TargetName} ← {item.ReferencingTable} · {item.ReferencingName}");
        var message = "删除预检发现以下度量值引用, 请先处理引用后重试\n" + string.Join('\n', lines);
        if (HasOtherBlockers) message += "\n还存在其他模型引用, 或部分依赖无法安全核实。";
        if (Truncated) message += "\n仍有其他引用未列出。";
        return new AppException(ErrorCode, message, 3) { Details = this };
    }
}
