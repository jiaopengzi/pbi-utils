// FilePath    : pbi-utils\src\PbiUtils.Application\Models\Editing\MeasureFormatting.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 按权威模型基线分批格式化所选度量值, 生成可原子提交的候选.

using System.Text.Json.Serialization;
using PbiUtils.Application.Code.Dax;
using PbiUtils.Application.Input;
using PbiUtils.Application.Models;
using PbiUtils.Core;

namespace PbiUtils.Application.Models.Editing;

/// <summary>通过表和度量名称唯一定位原模型对象.</summary>
public sealed record MeasureFormatTarget(string Table, string Name);

/// <summary>冻结模型、格式及选择; Targets 和 TargetMask 均为 null 时显式选择整个模型, null 属性表示不改.</summary>
public sealed record MeasureFormatRequest(string ProjectId, string BaselineId, string Style, [property: JsonRequired] MeasureFormatTarget[]? Targets,
    string? Description = null, string? FormatString = null, string? DisplayFolder = null, bool? IsHidden = null, string? TargetMask = null)
{
    /// <summary>解析来自桥接的有界选择 JSON, 拒绝缺字段、歧义和无效选择.</summary>
    /// <param name="value">与预览使用相同结构的 JSON, 不包含度量值表达式.</param>
    /// <returns>已核验参数结构及对象名的格式化选择.</returns>
    /// <exception cref="AppException">字段、身份、格式或选择无效.</exception>
    public static MeasureFormatRequest Parse(string value)
    {
        var request = StructuredInput.Parse<MeasureFormatRequest>(value);
        request.Validate(out _);
        return request;
    }

    /// <summary>校验严格身份和选择, 返回供共享格式化器使用的样式.</summary>
    /// <param name="mask">验证后解码的选区掩码, 显式名单或整个模型均返回 null.</param>
    /// <exception cref="AppException">格式无效、目标未指定或目标重复时整项拒绝.</exception>
    internal DaxFormattingStyle Validate(out byte[]? mask)
    {
        if (string.IsNullOrWhiteSpace(ProjectId) || ProjectId.Length > 200
            || string.IsNullOrWhiteSpace(BaselineId) || BaselineId.Length > 200 || Targets is { Length: 0 } || Targets is not null && TargetMask is not null)
            throw new AppException("VALIDATION_ERROR", "请选择度量值并重新读取模型");
        mask = TargetMask is null ? null : DecodeMask(TargetMask);
        if (Targets is not null)
        {
            var identities = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var target in Targets)
            {
                if (target is null) throw new AppException("VALIDATION_ERROR", "度量值选择不可为空");
                if (!identities.Add(Identity(ModelNames.Validate(target.Table), ModelNames.Validate(target.Name))))
                    throw new AppException("DUPLICATE_TARGET", "同一批次不能重复选择同一个度量值");
            }
        }
        return Style switch
        {
            "short" => DaxFormattingStyle.Short,
            "long" => DaxFormattingStyle.Long,
            _ => throw new AppException("VALIDATION_ERROR", "DAX 格式必须为 short 或 long")
        };
    }

    /// <summary>以模型名称禁用的控制字符拼接两个精确名称, 保持同名异表区分.</summary>
    internal static string Identity(string table, string name) => table + "\0" + name;

    /// <summary>按规范 Base64 解码一个非空选区, 拒绝空选区、空白、非规范填充与无效编码.</summary>
    /// <param name="value">按标准 Base64 生成的模型位置掩码, 仍需与真实模型大小核验.</param>
    /// <returns>至少含一个选中位的字节序列.</returns>
    /// <exception cref="AppException">编码或选区无效时拒绝请求.</exception>
    private static byte[] DecodeMask(string value)
    {
        byte[] mask;
        try { mask = Convert.FromBase64String(value); }
        catch (FormatException) { throw InvalidMask(); }
        if (Convert.ToBase64String(mask) != value || !mask.Any(part => part != 0)) throw InvalidMask();
        return mask;
    }

    /// <summary>返回不携带用户内容的掩码无效错误.</summary>
    internal static AppException InvalidMask() => new("VALIDATION_ERROR", "度量值选择编码无效, 请刷新模型后重新选择");
}

/// <summary>预览包含全部非空候选, SkippedCount 为没有正文的度量值数量.</summary>
public sealed record MeasureFormatResult(IReadOnlyList<MeasureChange> Items, int SkippedCount);

/// <summary>模型批量格式化和提交使用同一确定性计划, 不接收或写入客户端上传的正文.</summary>
public static class MeasureFormatting
{
    private const int BatchSize = 32;

    /// <summary>从同一已核验的模型快照分批生成预览; 任一候选失败或取消时不返回部分结果.</summary>
    /// <param name="snapshot">当前目标的权威快照, 提供现有度量值正文和元数据.</param>
    /// <param name="request">绑定同一目标和基线的准确选择和格式.</param>
    /// <param name="token">目标查找、分批格式化及报告进度期间检查的取消信号.</param>
    /// <param name="progress">可选的已处理/总选中项报告, 已处理包括无正文跳过项.</param>
    /// <returns>所选顺序的全部非空候选和跳过计数.</returns>
    /// <exception cref="AppException">身份、基线、选择或任意度量值表达式无效.</exception>
    /// <exception cref="OperationCanceledException">取消时保留原快照且不返回预览.</exception>
    public static MeasureFormatResult Preview(ProjectSnapshot snapshot, MeasureFormatRequest request, CancellationToken token,
        Action<int, int>? progress = null) => Format(snapshot, request, progress, includeUnchanged: true, token);

    /// <summary>按与预览相同的规则重算提交项, 只返回实际属性有变化的度量值.</summary>
    /// <param name="snapshot">编辑门闩内重新核验的权威快照.</param>
    /// <param name="request">已冻结的格式化请求, 必须仍匹配目标和基线.</param>
    /// <param name="token">进入写入前可取消.</param>
    /// <returns>交给已验证的模型修改通道一次暂存及提交的度量批次.</returns>
    /// <exception cref="AppException">无实际变化、基线变化、目标不存在或任意表达式无法安全格式化.</exception>
    internal static MeasureBatch Prepare(ProjectSnapshot snapshot, MeasureFormatRequest request, CancellationToken token)
    {
        var result = Format(snapshot, request, null, includeUnchanged: false, token);
        if (result.Items.Count == 0) throw new AppException("MODEL_NO_CHANGES", "所选度量值没有需要保存的格式变化", 3);
        return new(snapshot.BaselineId, result.Items);
    }

    /// <summary>逐项复用有界单个正文格式化, 不把整批正文放入交互式输入预算.</summary>
    private static MeasureFormatResult Format(ProjectSnapshot snapshot, MeasureFormatRequest request, Action<int, int>? progress,
        bool includeUnchanged, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var style = request.Validate(out var mask);
        if (request.ProjectId != snapshot.ProjectId || request.BaselineId != snapshot.BaselineId)
            throw new AppException("STALE_BASELINE", "模型已变化, 请刷新后重新格式化所选度量值", 3);
        var measures = mask is null
            ? SelectMeasures(snapshot.Model.Measures, request.Targets, token)
            : SelectByMask(snapshot.Model.Measures, mask, token);
        var updated = new List<MeasureChange>(measures.Count);
        var skipped = 0;
        var processed = 0;
        progress?.Invoke(processed, measures.Count);
        foreach (var batch in measures.Chunk(BatchSize))
        {
            foreach (var measure in batch)
            {
                token.ThrowIfCancellationRequested();
                if (string.IsNullOrWhiteSpace(measure.Expression)) { skipped++; continue; }
                var expression = DaxFormatter.FormatMeasure(measure.Expression, style, token);
                if (includeUnchanged || HasChanges(measure, expression, request))
                    updated.Add(new("update", measure.Table, measure.Name, expression,
                        request.Description, request.FormatString, request.DisplayFolder, request.IsHidden));
            }
            processed += batch.Length;
            progress?.Invoke(processed, measures.Count);
        }
        token.ThrowIfCancellationRequested();
        return new(updated.AsReadOnly(), skipped);
    }

    /// <summary>显式选全使用权威模型顺序; 部分选择按请求顺序取精确身份, 缺失目标整项拒绝.</summary>
    private static IReadOnlyList<MeasureInfo> SelectMeasures(IReadOnlyList<MeasureInfo> measures, MeasureFormatTarget[]? targets, CancellationToken token)
    {
        if (targets is null) return measures;
        var lookup = new Dictionary<string, MeasureInfo>(measures.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var measure in measures)
        {
            token.ThrowIfCancellationRequested();
            lookup.Add(MeasureFormatRequest.Identity(measure.Table, measure.Name), measure);
        }
        var chosen = new List<MeasureInfo>(targets.Length);
        foreach (var target in targets)
        {
            token.ThrowIfCancellationRequested();
            if (!lookup.TryGetValue(MeasureFormatRequest.Identity(target.Table, target.Name), out var measure))
                throw new AppException("OBJECT_NOT_FOUND", "所选度量值不存在, 请刷新模型后重新选择", 3);
            chosen.Add(measure);
        }
        return chosen;
    }

    /// <summary>按表名和度量值名的序号排序, 通过低位在前的掩码从完整基线获取选区.</summary>
    /// <param name="measures">当前权威基线下全部度量值.</param>
    /// <param name="mask">已解码的字节序列, 必须完整覆盖当前模型且越界位为零.</param>
    /// <param name="token">迭代模型中可取消.</param>
    /// <returns>按身份排序的所选度量值.</returns>
    /// <exception cref="AppException">掩码字节长度或末字节不匹配模型时拒绝请求.</exception>
    private static List<MeasureInfo> SelectByMask(IReadOnlyList<MeasureInfo> measures, byte[] mask, CancellationToken token)
    {
        var trailingBits = measures.Count % 8;
        if (mask.Length != (measures.Count + 7L) / 8 || trailingBits != 0 && mask[^1] >> trailingBits != 0)
            throw MeasureFormatRequest.InvalidMask();
        var chosen = new List<MeasureInfo>();
        var index = 0;
        foreach (var measure in measures.OrderBy(measure => measure.Table, StringComparer.Ordinal).ThenBy(measure => measure.Name, StringComparer.Ordinal))
        {
            token.ThrowIfCancellationRequested();
            if ((mask[index / 8] & (1 << (index % 8))) != 0) chosen.Add(measure);
            index++;
        }
        return chosen;
    }

    /// <summary>仅比较正文和显式修改的属性, 保留空字符串清空语义.</summary>
    private static bool HasChanges(MeasureInfo measure, string expression, MeasureFormatRequest request) =>
        measure.Expression != expression || request.Description is not null && request.Description != measure.Description
        || request.FormatString is not null && request.FormatString != measure.FormatString
        || request.DisplayFolder is not null && request.DisplayFolder != measure.DisplayFolder
        || request.IsHidden is not null && request.IsHidden != measure.IsHidden;
}
