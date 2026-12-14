// FilePath    : pbi-utils\src\PbiUtils.Infrastructure\TemplateMeasures\ScaffoldTemplateMeasures.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 将六字段配置写入调用方拥有的 TOM 模型, 保留已有度量对象及父表.

using PbiUtils.Application.TemplateMeasures;
using PbiUtils.Core;
using PbiUtils.Infrastructure.Models.Configuration;
using TOM = Microsoft.AnalysisServices.Tabular;

namespace PbiUtils.Infrastructure.TemplateMeasures;

/// <summary>显式模板配置直接创建或就地覆盖同名度量, 保留原父表与对象身份.</summary>
internal static class ScaffoldTemplateMeasures
{
    /// <summary>显式配置覆盖同名度量的六字段元数据; 不存在时创建, 不以历史生成归属限制本次授权.</summary>
    /// <param name="model">调用方拥有的当前 TOM 对象, 本方法不执行服务器提交.</param>
    /// <param name="definitions">显式配置, null 保留原定义; 禁用条目隐藏既有对象且不生成新对象.</param>
    /// <param name="mode">公式在两种模式直接生成, 文本在 tmdl 中作为常量, 在 config 中从参数表查值.</param>
    /// <param name="configTable">由宿主角色归属决定的参数表名, 不作为文件访问授权.</param>
    /// <param name="reservedTableNames">本轮稍后生成的表名, 与当前表及参数表一起约束 DAX 变量命名.</param>
    /// <exception cref="AppException">同名度量有多个实际对象时拒绝模糊目标.</exception>
    internal static void Apply(TOM.Model model, TemplateMeasureDefinition[]? definitions, string mode = "tmdl", string? configTable = null,
        IEnumerable<string>? reservedTableNames = null)
    {
        if (definitions is null) return;
        var table = EnsureMeasureTable(model);
        var configName = configTable ?? TemplateMeasureConfigurationStorage.DefaultTable;
        var tableNames = mode == "config" ? model.Tables.Select(table => table.Name).Concat(reservedTableNames ?? [])
            .Append(configName).ToHashSet(StringComparer.OrdinalIgnoreCase) : null;
        foreach (var definition in definitions)
        {
            var matches = model.Tables.SelectMany(t => t.Measures).Where(m => m.Name.Equals(definition.Name, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (matches.Length > 1)
                throw new AppException("SCAFFOLD_OBJECT_CONFLICT", "模板度量值名称与已有对象冲突", 2);
            // 同名项保持原对象及父表, 以免移动度量破坏报表绑定; 未选中的用户对象不参与覆盖.
            if (!definition.Enabled)
            {
                // 禁用不删除原有对象, 保留报表引用并隐藏; 新条目不生成.
                if (matches.Length == 1)
                {
                    matches[0].IsHidden = true;
                    ModelConfigurationOwnership.Mark(matches[0], matches[0].Annotations);
                }
                continue;
            }
            var measure = matches.SingleOrDefault() ?? new TOM.Measure { Name = definition.Name };
            measure.Expression = mode == "config" ? TemplateMeasureExpressions.ForConfig(configName, definition, tableNames!)
                : TemplateMeasureExpressions.ForModel(definition);
            measure.DataCategory = TemplateMeasureCategories.ToModelCategory(definition.DataCategory);
            measure.Description = definition.Description;
            measure.DisplayFolder = definition.DisplayFolder;
            measure.IsHidden = false;
            if (matches.Length == 0)
            {
                ModelConfigurationOwnership.AssignNewMeasureLineage(measure, table);
                table.Measures.Add(measure);
            }
            ModelConfigurationOwnership.Mark(measure, measure.Annotations);
        }
    }

    /// <summary>为模板和计算组工具提示复用或创建标准度量值表, 不触发刷新.</summary>
    internal static TOM.Table EnsureMeasureTable(TOM.Model model)
    {
        var table = model.Tables.Find("Measure");
        if (table is null)
        {
            table = new TOM.Table { Name = "Measure" };
            table.Partitions.Add(new TOM.Partition { Name = "Measure", Mode = TOM.ModeType.Import, Source = new TOM.MPartitionSource { Expression = "#table({}, {})" } });
            model.Tables.Add(table);
        }
        return table;
    }
}
