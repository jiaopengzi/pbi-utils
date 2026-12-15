// FilePath    : pbi-utils\src\PbiUtils.Infrastructure\Models\ReportMeasureChanges.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 在一次 TOM 编辑前后识别度量定义变化及可准确追溯的报表字段绑定.

using TOM = Microsoft.AnalysisServices.Tabular;

namespace PbiUtils.Infrastructure.Models;

/// <summary>保留模型中的实际表名和度量名, 不能把含点号的名称拼接后再拆分.</summary>
public sealed record MeasureBinding(string Table, string Name)
{
    /// <summary>按模型名称规则定位报表引用. 记录本身的相等比较仍区分拼写变化.</summary>
    public static IEqualityComparer<MeasureBinding> Comparer { get; } = EqualityComparer<MeasureBinding>.Create(
        (left, right) => ReferenceEquals(left, right) || left is not null && right is not null
            && StringComparer.OrdinalIgnoreCase.Equals(left.Table, right.Table)
            && StringComparer.OrdinalIgnoreCase.Equals(left.Name, right.Name),
        value => HashCode.Combine(StringComparer.OrdinalIgnoreCase.GetHashCode(value.Table),
            StringComparer.OrdinalIgnoreCase.GetHashCode(value.Name)));
}

/// <summary>单次保存内的最终度量变化. 不持有 TOM 对象, 不将表达式或元数据传给报表.</summary>
/// <param name="Changed">包含新增、删除、改名、移动及原位定义变化.</param>
/// <param name="Renames">由编辑前绑定直接指向最终绑定, 每个报表引用只查找一次.</param>
/// <param name="Removed">既没有可证明的新身份, 也不再有同表同名绑定的原引用.</param>
public sealed record ReportMeasureChanges(bool Changed, IReadOnlyDictionary<MeasureBinding, MeasureBinding> Renames,
    IReadOnlySet<MeasureBinding> Removed)
{
    /// <summary>在首次修改前读取当前操作独占的 TOM 模型, 返回仅供本轮比较的度量快照.</summary>
    public static Snapshot Capture(TOM.Model model) => new(model);

    /// <summary>仅保留原对象身份和不可变属性值, 不复制模型或对全部度量重新序列化.</summary>
    public sealed class Snapshot
    {
        private readonly Dictionary<TOM.Measure, Entry> original = new(ReferenceEqualityComparer.Instance);

        /// <summary>冻结原始绑定和定义. 后续即使移除对象, 也不再访问其已失效的父表.</summary>
        internal Snapshot(TOM.Model model)
        {
            foreach (var table in model.Tables)
                foreach (var measure in table.Measures)
                    original.Add(measure, new(new(table.Name, measure.Name), ReadValues(measure), [.. ReadMetadata(measure)]));
        }

        /// <summary>按原对象或两端唯一的血缘追踪目标, 不从表达式、集合位置或新名称推断改名.</summary>
        /// <param name="model">原操作对象完成全部本地暂存后的最终模型, 不使用网页摘要.</param>
        /// <returns>最终变化集. 仅修改度量外对象不会触发报表更新.</returns>
        public ReportMeasureChanges Compare(TOM.Model model)
        {
            var renames = new Dictionary<MeasureBinding, MeasureBinding>(MeasureBinding.Comparer);
            var removed = new HashSet<MeasureBinding>(MeasureBinding.Comparer);
            var current = new HashSet<TOM.Measure>(model.Tables.SelectMany(table => table.Measures), ReferenceEqualityComparer.Instance);
            var changed = current.Count != original.Count;
            Dictionary<string, TOM.Measure>? moves = null;
            foreach (var (measure, entry) in original)
            {
                var target = measure;
                if (!current.Contains(measure))
                {
                    changed = true;
                    moves ??= FindMoves(current);
                    if (string.IsNullOrWhiteSpace(entry.Values.Lineage) || !moves.TryGetValue(entry.Values.Lineage, out target))
                    {
                        // 删除后同表同名重建仍有可解析的报表绑定, 不从新对象猜测其他表的去向.
                        if (model.Tables.Find(entry.Binding.Table)?.Measures.Find(entry.Binding.Name) is null)
                            removed.Add(entry.Binding);
                        continue;
                    }
                }
                if (entry.Binding.Name != target.Name || entry.Binding.Table != target.Table.Name)
                {
                    renames.Add(entry.Binding, new(target.Table.Name, target.Name));
                    changed = true;
                }
                // 一旦已知需要更新, 仍须收集所有映射, 无需再比较剩余对象的正文.
                if (!changed && (entry.Values != ReadValues(target) || !entry.Metadata.SequenceEqual(ReadMetadata(target))))
                    changed = true;
            }
            return new(changed, renames, removed);
        }

        /// <summary>仅在有对象消失时建立换表索引. 同一血缘在任一侧重复或目标已有原对象身份时不接管.</summary>
        /// <param name="current">本轮最终存活的度量对象集合.</param>
        /// <returns>以两侧唯一的非空血缘为键的重建目标.</returns>
        private Dictionary<string, TOM.Measure> FindMoves(HashSet<TOM.Measure> current)
        {
            var comparer = StringComparer.OrdinalIgnoreCase;
            var before = original.Values.ToLookup(entry => entry.Values.Lineage, comparer);
            return current.Where(item => !string.IsNullOrWhiteSpace(item.LineageTag))
                .GroupBy(item => item.LineageTag, comparer)
                .Where(group => group.Count() == 1 && before[group.Key].Count() == 1 && !original.ContainsKey(group.First()))
                .ToDictionary(group => group.Key, group => group.First(), comparer);
        }

        private sealed record Entry(MeasureBinding Binding, Values Values, Metadata[] Metadata);
        private readonly record struct Metadata(string Kind, string? Name, string? Value);
        private readonly record struct Values(string? Lineage, string? SourceLineage, string? Expression, string? Description,
            string? Format, string? Folder, string? Category, bool Hidden, bool Simple,
            (bool Defined, string? Expression) Detail, (bool Defined, string? Expression) DynamicFormat);

        /// <summary>读取可写标量与两个表达式子对象. 不比较引擎推导类型、错误状态及修改时间.</summary>
        private static Values ReadValues(TOM.Measure measure) => new(measure.LineageTag, measure.SourceLineageTag,
            measure.Expression, measure.Description, measure.FormatString, measure.DisplayFolder, measure.DataCategory,
            measure.IsHidden, measure.IsSimpleMeasure, (measure.DetailRowsDefinition is not null, measure.DetailRowsDefinition?.Expression),
            (measure.FormatStringDefinition is not null, measure.FormatStringDefinition?.Expression));

        /// <summary>按值保留注解、扩展属性和 KPI 子对象, 避免引用同一可变子对象而漏掉原位编辑.</summary>
        private static IEnumerable<Metadata> ReadMetadata(TOM.Measure measure)
        {
            foreach (var item in measure.Annotations) yield return new("annotation", item.Name, item.Value);
            foreach (var item in measure.ChangedProperties) yield return new("changed", item.Property, null);
            foreach (var item in measure.ExtendedProperties)
            {
                if (item is TOM.StringExtendedProperty text) yield return new("string", text.Name, text.Value);
                else if (item is TOM.JsonExtendedProperty json) yield return new("json", json.Name, json.Value);
            }
            if (measure.KPI is { } kpi)
                yield return new("kpi", null, TOM.JsonSerializer.SerializeObject(kpi,
                    new TOM.SerializeOptions { IgnoreInferredObjects = true, IgnoreInferredProperties = true, IgnoreTimestamps = true }));
        }
    }
}
