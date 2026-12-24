// FilePath    : pbi-utils\src\PbiUtils.Infrastructure\Udf\LocalUdfBindings.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 在更新说明等非执行信息时证明现有本地依赖仍指向同一实现.

using System.Security.Cryptography;
using System.Text.Json;
using PbiUtils.Application.Input;
using PbiUtils.Application.Udf;
using PbiUtils.Core;

namespace PbiUtils.Infrastructure.Udf;

/// <summary>只保存仍有调用者的等价指纹, 不保存历史正文, 不回写调用方或改变其编辑基线.</summary>
internal sealed record LocalUdfBindings(string Implementation, string[] Baselines)
{
    /// <summary>在库锁内对比同一版本的实现和依赖身份. 改名、改实现或换依赖时不延续旧绑定.</summary>
    /// <param name="previous">保存前经过完整基线复核的条目.</param>
    /// <param name="next">规范化后的待保存定义.</param>
    /// <param name="function">从当前 TMDL 解析的函数.</param>
    /// <param name="entries">同一次读取的调用方, 已失效的声明不能通过编辑说明重新生效.</param>
    /// <returns>仍需保留的精确绑定, 无引用或实现不同返回 null.</returns>
    internal static LocalUdfBindings? Preserve(LocalUdfEntry previous, LocalUdfDefinition next, UdfFunction function,
        LocalUdfEntry[] entries)
    {
        var current = Fingerprint(next, function);
        if (current != Fingerprint(previous.Definition, previous.Function!)) return null;
        var known = previous.EquivalentDependencyBaselines.Append(previous.Baseline).ToHashSet(StringComparer.Ordinal);
        var retained = entries.SelectMany(entry => entry.Definition.Dependencies)
            .Where(d => d.Source == "local" && d.PackageId == previous.Id && d.Function == next.Name && d.Version == next.Version &&
                d.Baseline is not null && known.Contains(d.Baseline))
            .Select(d => d.Baseline!).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        return retained.Length == 0 ? null : new(current, retained);
    }

    /// <summary>回读时复核实现, 避免外部修改正文后沿用原等价关系. 损坏的指纹集合拒绝读取.</summary>
    internal string[] Read(LocalUdfDefinition definition, UdfFunction function)
    {
        if (!InputValidation.IsDigest(Implementation) || Baselines is not { Length: > 0 and <= 2048 } ||
            Baselines.Any(b => !InputValidation.IsDigest(b)))
            throw new AppException("UDF_STORE_INVALID", "本地函数文件损坏");
        return Implementation == Fingerprint(definition, function) ? Baselines : [];
    }

    /// <summary>绑定可执行表达式及直接依赖身份. 文档、图标、说明、声明顺序及下游的存储指纹不参与, 下游独立递归验证.</summary>
    private static string Fingerprint(LocalUdfDefinition definition, UdfFunction function) =>
        Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            definition.Name,
            definition.Version,
            function.Expression,
            Dependencies = definition.Dependencies.OrderBy(d => d.Function, StringComparer.Ordinal)
                .Select(d => new { d.Source, d.SourceBaseline, d.PackageId, d.Version, d.Function })
        })));
}
