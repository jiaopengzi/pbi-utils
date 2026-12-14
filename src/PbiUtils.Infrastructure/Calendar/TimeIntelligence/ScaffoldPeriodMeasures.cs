// FilePath    : pbi-utils\src\PbiUtils.Infrastructure\Calendar\TimeIntelligence\ScaffoldPeriodMeasures.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 将时间智能最终选择同步到私有模型, 用明确角色与完整归属保护未知对象.

using PbiUtils.Application.Calendar;
using System.Text.Json;
using System.Text.Json.Nodes;
using PbiUtils.Application;
using PbiUtils.Application.Scaffolding;
using PbiUtils.Core;
using TOM = Microsoft.AnalysisServices.Tabular;

using PbiUtils.Infrastructure.Models.Configuration;

using PbiUtils.Application.Calendar.TimeIntelligence;

namespace PbiUtils.Infrastructure.Calendar.TimeIntelligence;

/// <summary>按每个所选基础度量替换已核验的期间输出, 缩减前核验确认及存活引用.</summary>
internal static class ScaffoldPeriodMeasures
{
    private const string OriginSection = "TimeIntelligence";
    private const int CurrentOriginSchemaVersion = 4;
    private sealed record StoredOrigin(int SchemaVersion, string BaseMeasure, string TemplateId, string? UnitMarker = null, bool EnableUnitMarker = false, string? NamingBase = null);
    /// <summary>经完整指纹和命名核验的输出角色, 供模型选项回读使用.</summary>
    internal sealed record OwnedPeriod(TOM.Measure Measure, string BaseMeasure, string TemplateId, string FolderLeaf);

    /// <summary>校验本轮日期/基础绑定后同步生成集合, 返回变更父表名供调用者延续原有效父表归属.</summary>
    /// <param name="model">调用者独占的原连接模型或生成事务模型, 本方法不提交引擎.</param>
    /// <param name="options">明确配置, null 不修改任何既有对象.</param>
    /// <param name="configuration">现有模型允许更新归属有效对象; 新建时名称冲突仍拒绝.</param>
    /// <param name="allowRemoval">本次应用已确认移除所选基础度量未勾选的期间输出.</param>
    /// <returns>新增、更新、移动或删除输出涉及的实际表名.</returns>
    /// <exception cref="AppException">绑定、归属、名称或存活引用不安全时拒绝, 权威模型由上层保持原样.</exception>
    internal static IReadOnlySet<string> Apply(TOM.Model model, ScaffoldPeriodOptions? options, bool configuration, bool allowRemoval = false)
    {
        var changed = new HashSet<string>(StringComparer.Ordinal);
        if (options is null) return changed;
        if (configuration) PeriodValidation.ValidateModelSelection(options);
        var date = model.Tables.Find(options.DateTable)?.Columns.Find(options.DateColumn);
        var table = model.Tables.Find(options.MeasureTable);
        if (date?.DataType != TOM.DataType.DateTime || table is null)
            throw new AppException("SCAFFOLD_PERIOD_BINDING", "请选择实际日期字段和输出度量值表", 2);
        var existing = model.Tables.SelectMany(value => value.Measures).ToDictionary(value => value.Name, StringComparer.OrdinalIgnoreCase);
        foreach (var name in options.BaseMeasures)
        {
            if (!existing.TryGetValue(name, out var basis)) throw new AppException("SCAFFOLD_PERIOD_BINDING", "基础度量值不存在", 2);
            if (ReadOrigin(basis) is not null)
                throw new AppException("SCAFFOLD_PERIOD_BINDING", "已生成的时间智能度量值不能用作基础度量值", 2);
        }
        var generated = options.BaseMeasures.SelectMany(name => ScaffoldTimeIntelligence.Generate(name, options, model.Tables.Select(table => table.Name))
            .Select(value => (Value: value, BaseMeasure: name))).ToArray();
        var names = generated.Select(value => value.Value.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (names.Count != generated.Length) throw new AppException("SCAFFOLD_OBJECT_CONFLICT", "时间智能度量值名称与已有对象冲突", 2);
        var selectedBases = options.BaseMeasures.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var selectedTemplates = options.Templates.ToHashSet(StringComparer.Ordinal);
        var origins = configuration ? existing.Values.Select(value => ReadOrigin(value, InScope, ExplicitlySelected))
            .OfType<OwnedPeriod>().ToDictionary(value => value.Measure) : [];
        var priorByBase = origins.Values.ToLookup(value => value.BaseMeasure, StringComparer.OrdinalIgnoreCase);
        var updates = new Dictionary<string, TOM.Measure>(StringComparer.OrdinalIgnoreCase);
        foreach (var (value, baseMeasure) in generated)
        {
            if (existing.TryGetValue(value.Name, out var prior))
            {
                if (!configuration || prior.Table != table && !origins.ContainsKey(prior))
                    throw new AppException("SCAFFOLD_OBJECT_CONFLICT", "时间智能度量值名称与已有对象冲突", 2);
                ModelConfigurationOwnership.Require(prior, prior.Annotations);
                if (!origins.TryGetValue(prior, out var priorOrigin) || priorOrigin.TemplateId != value.TemplateId
                    || !priorOrigin.BaseMeasure.Equals(baseMeasure, StringComparison.OrdinalIgnoreCase))
                    throw new AppException("CONFIGURATION_OBJECT_CONFLICT", "同名对象不属于本次基础度量与期间, 未覆盖", 3);
            }

            // 所选角色重新生成定义, 保留同角色对象的 lineage 与业务元数据.
            var previous = priorByBase[baseMeasure].Where(item => item.TemplateId == value.TemplateId).Take(2).ToArray();
            if (previous.Length > 1) throw new AppException("CONFIGURATION_OBJECT_CONFLICT", "同一期间的生成项存在多个候选, 未修改模型", 3);
            if (previous.Length == 1) updates.Add(value.Name, previous[0].Measure);
        }
        var updated = updates.Values.ToHashSet();
        var removed = origins.Keys.Where(value => !updated.Contains(value)).ToArray();
        if (removed.Length > 0 && !allowRemoval)
            throw new AppException("CONFIGURATION_PERIOD_REMOVAL_REQUIRED", "移除所选基础度量未勾选的时间智能度量值需要确认", 3);
        var renamed = updates.Where(pair => !StringComparer.OrdinalIgnoreCase.Equals(pair.Key, pair.Value.Name)).Select(pair => pair.Value);
        var moving = updates.Where(pair => pair.Value.Table != table).ToArray();
        // SDK 的 Measure.Table 只读, Remove 后不可重新挂载; 只对已核验生成输出按本次配置生成目标对象.
        // 所有迁移先验证可写元数据等价, 未知子元数据必须在任何原对象移除前拒绝.
        var outputsByName = generated.ToDictionary(item => item.Value.Name, item => item.Value, StringComparer.OrdinalIgnoreCase);
        var moved = moving.ToDictionary(pair => pair.Value, pair => CreateMovedOutput(pair.Value, outputsByName[pair.Key]));
        // 本次覆盖的旧正文由已知独立公式替代, 其余存活表达式与业务元数据仍须阻止破坏性变更.
        ScaffoldPeriodProtection.RequireUnreferenced(model, removed.Concat(renamed).Concat(moved.Keys).Distinct().ToArray(), rewrittenExpressions: updated);
        foreach (var measure in removed)
        {
            changed.Add(measure.Table.Name);
            measure.Table.Measures.Remove(measure);
        }
        foreach (var (value, baseMeasure) in generated)
        {
            var measure = updates.GetValueOrDefault(value.Name) ?? new TOM.Measure { Name = value.Name };
            if (measure.Table is { } previous && previous != table)
            {
                changed.Add(previous.Name);
                var replacement = moved[measure];
                previous.Measures.Remove(measure);
                measure = replacement;
            }
            if (measure.Parent is null) table.Measures.Add(measure);
            if (measure.Name != value.Name) measure.Name = value.Name;
            measure.Expression = value.Expression;
            measure.FormatString = value.FormatString;
            measure.DisplayFolder = value.Folder;
            // 已有非空说明作为度量元数据保留; 新建和重应用时统一补齐空白说明, 再核定归属指纹.
            if (string.IsNullOrWhiteSpace(measure.Description)) measure.Description = value.Description;
            var origin = new { SchemaVersion = CurrentOriginSchemaVersion, BaseMeasure = baseMeasure, value.TemplateId };
            ModelConfigurationOwnership.SetSection(measure.Annotations, OriginSection, JsonSerializer.SerializeToNode(origin));
            if (configuration) ModelConfigurationOwnership.Mark(measure, measure.Annotations);
            changed.Add(table.Name);
        }
        ScaffoldPeriodConfiguration.Write(model, options);
        return changed;

        /// <summary>所选基础度量的全部已核验期间均属于本次替换范围.</summary>
        bool InScope(StoredOrigin origin) => selectedBases.Contains(origin.BaseMeasure);

        /// <summary>已失效的旧输出只在明确请求其期间时形成冲突, 省略的旧输出视为普通度量.</summary>
        bool ExplicitlySelected(StoredOrigin origin) => selectedTemplates.Contains(origin.TemplateId);
    }

    /// <summary>从已批准生成参数建立目标输出并保留明确业务标量, SDK 未知子树或属性不能等价迁移时拒绝.</summary>
    /// <param name="source">已通过完整归属核验的原生成输出; 存活引用由调用方在移除前核验, 此处不修改它.</param>
    /// <param name="generated">本轮冻结配置生成的准确表达式、格式与目录.</param>
    /// <returns>尚未挂载的目标生成输出, 不作为完整模型副本或校验模型.</returns>
    /// <exception cref="AppException">原输出含无法按生成契约等价保留的可写元数据.</exception>
    private static TOM.Measure CreateMovedOutput(TOM.Measure source, GeneratedMeasure generated)
    {
        var target = new TOM.Measure
        {
            Name = source.Name,
            Expression = generated.Expression,
            FormatString = generated.FormatString,
            DisplayFolder = generated.Folder,
            Description = source.Description,
            IsHidden = source.IsHidden,
            DataCategory = source.DataCategory,
            LineageTag = source.LineageTag,
            SourceLineageTag = source.SourceLineageTag
        };
        foreach (var annotation in source.Annotations)
            target.Annotations.Add(new TOM.Annotation { Name = annotation.Name, Value = annotation.Value });
        var before = ModelConfigurationOwnership.Definition(source).AsObject();
        var after = ModelConfigurationOwnership.Definition(target).AsObject();
        foreach (var field in new[] { "expression", "formatString", "displayFolder" })
        {
            before.Remove(field);
            after.Remove(field);
        }
        if (!JsonNode.DeepEquals(before, after))
            throw new AppException("CONFIGURATION_PERIOD_MOVE_UNSUPPORTED", "期间输出包含无法等价迁移的业务元数据, 未移动或修改原对象", 3);
        return target;
    }

    /// <summary>已核验的期间输出随基础度量更新绑定, 保留原公开名称和目录所用的命名依据.</summary>
    internal static void RebindBase(OwnedPeriod period, string next)
    {
        var annotations = period.Measure.Annotations;
        var origin = ModelConfigurationOwnership.ReadSection(annotations, OriginSection)!.Deserialize<StoredOrigin>()!;
        ModelConfigurationOwnership.SetSection(annotations, OriginSection, JsonSerializer.SerializeToNode(
            origin with { BaseMeasure = next, NamingBase = origin.NamingBase ?? origin.BaseMeasure }));
    }

    /// <summary>依实际对象独立读取有效期间归属, 失效对象不阻止其他基础度量的回显.</summary>
    /// <param name="model">当前完整只读模型.</param>
    /// <returns>通过名称、角色及完整定义指纹核验的期间角色, 即使原基础度量已删除也保留输出.</returns>
    internal static OwnedPeriod[] ReadOwned(TOM.Model model) => [.. model.Tables.SelectMany(table => table.Measures)
        .Select(measure => ReadOrigin(measure)).OfType<OwnedPeriod>()];

    /// <summary>版本注解中的时间智能角色必须包含在完整归属指纹内; 缺少角色时不推定为工具生成.</summary>
    /// <param name="measure">当前模型具名度量.</param>
    /// <param name="inScope">写入时只要求核验本轮明确涉及的期间角色.</param>
    /// <param name="requireValid">明确请求的生成角色必须有效; 其他已失效的对象保留为普通度量.</param>
    /// <returns>在本轮范围且经核验的归属; 无法识别原角色的对象作为未知度量保留.</returns>
    /// <exception cref="AppException">明确请求的归属指纹、模板、名称或版本失效.</exception>
    private static OwnedPeriod? ReadOrigin(TOM.Measure measure, Func<StoredOrigin, bool>? inScope = null, Func<StoredOrigin, bool>? requireValid = null)
    {
        StoredOrigin? origin;
        try { origin = ModelConfigurationOwnership.ReadSection(measure.Annotations, OriginSection)?.Deserialize<StoredOrigin>(); }
        catch (JsonException) { return null; }
        if (origin is null || string.IsNullOrWhiteSpace(origin.BaseMeasure) || inScope?.Invoke(origin) == false) return null;
        try
        {
            ModelConfigurationOwnership.Require(measure, measure.Annotations);
            var namingBase = origin.NamingBase ?? origin.BaseMeasure;
            var folderLeaf = (string.IsNullOrEmpty(origin.TemplateId) ? null : origin.SchemaVersion switch
            {
                1 => ScaffoldTimeIntelligence.PreviousGeneratedName(origin.TemplateId, namingBase, origin.UnitMarker) == measure.Name ? namingBase : null,
                2 or 3 => ScaffoldTimeIntelligence.VerifiedPreviousFolderLeaf(measure.Name, origin.TemplateId, namingBase,
                    origin.UnitMarker, origin.EnableUnitMarker, unitBeforeOrdinal: origin.SchemaVersion == 2),
                CurrentOriginSchemaVersion when origin.UnitMarker is null && !origin.EnableUnitMarker
                    => ScaffoldTimeIntelligence.VerifiedFolderLeaf(measure.Name, origin.TemplateId, namingBase),
                _ => null
            }) ?? throw new AppException("CONFIGURATION_OWNERSHIP_INVALID", "时间智能生成归属无效或版本未知, 未修改模型", 3);
            return new OwnedPeriod(measure, origin.BaseMeasure, origin.TemplateId, folderLeaf);
        }
        catch (AppException) when (requireValid?.Invoke(origin) != true) { return null; }
    }

}
