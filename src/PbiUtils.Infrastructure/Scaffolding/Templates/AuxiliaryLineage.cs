// FilePath    : pbi-utils\src\PbiUtils.Infrastructure\Scaffolding\Templates\AuxiliaryLineage.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 为本批新增辅助项保留唯一 lineage, 避开已重命名的旧模板对象.

using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using TOM = Microsoft.AnalysisServices.Tabular;

namespace PbiUtils.Infrastructure.Scaffolding.Templates;

/// <summary>仅为新增对象选取稳定身份, 不改变模型已有对象的 lineage.</summary>
internal sealed class AuxiliaryLineage(TOM.Model model)
{
    private readonly HashSet<string> occupied = model.Tables.Select(value => value.LineageTag)
        .Concat(model.Tables.SelectMany(table => table.Columns).Select(value => value.LineageTag))
        .Concat(model.Tables.SelectMany(table => table.Measures).Select(value => value.LineageTag))
        .Concat(model.Expressions.Select(value => value.LineageTag)).ToHashSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>接受可用的原模板标签, 冲突时依模型及本批已占用标签分配确定的新值.</summary>
    internal string? Reserve(string? preferred, string identity)
    {
        if (model.Database.CompatibilityLevel < 1540) return null;
        if (!string.IsNullOrEmpty(preferred) && occupied.Add(preferred)) return preferred;
        for (var index = 0; ; index++)
        {
            var key = index == 0 ? identity : identity + "/" + index.ToString(CultureInfo.InvariantCulture);
            var tag = new Guid(SHA256.HashData(Encoding.UTF8.GetBytes(key)).AsSpan(0, 16)).ToString();
            if (occupied.Add(tag)) return tag;
        }
    }
}
