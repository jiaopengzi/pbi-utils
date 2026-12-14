// FilePath    : pbi-utils\src\PbiUtils.Infrastructure\Models\ModelSnapshotMapper.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 从只读 TOM 数据库映射模型摘要, 不依赖模型修改入口或执行保存.

using PbiUtils.Application.Models;
using PbiUtils.Application.Calendar.TimeIntelligence;
using PbiUtils.Application.Scaffolding;
using PbiUtils.Application;
using PbiUtils.Infrastructure.Calendar;
using PbiUtils.Infrastructure.Scaffolding.Templates;
using PbiUtils.Infrastructure.Calendar.TimeIntelligence;
using PbiUtils.Infrastructure.TemplateMeasures;
using TOM = Microsoft.AnalysisServices.Tabular;

namespace PbiUtils.Infrastructure.Models;

/// <summary>读模型、导出及编辑预览共享的摘要映射, 不输出连接字符串或凭据.</summary>
public static class ModelSnapshotMapper
{
    /// <summary>映射当前内存模型, 不输出连接字符串或凭据.</summary>
    /// <param name="db">调用方拥有的完整只读 TOM 数据库, 不建立编辑会话.</param>
    /// <param name="displayName">可选宿主核实显示名, 未提供时使用数据库名称.</param>
    /// <returns>展示及读取用的结构摘要, 不替代完整定义指纹或保存证明.</returns>
    public static ModelInfo Map(TOM.Database db, string? displayName = null)
    {
        var m = db.Model;
        var templates = TemplateMeasureConfigurationStorage.Display(m);
        var ownedPeriods = ScaffoldPeriodMeasures.ReadOwned(m);
        var eligible = CalculationGroupMeasures.NumericBases(m, [.. ownedPeriods.Select(item => item.Measure)]);
        var measures = m.Tables.SelectMany(t => t.Measures.Select(v => new MeasureInfo(t.Name, v.Name, v.Expression, v.Description,
            v.FormatString, v.DisplayFolder, v.IsHidden, v.DataCategory, eligible.Contains(v)))).ToArray();
        var measureNames = measures.ToLookup(item => item.Name, item => item.Name, StringComparer.OrdinalIgnoreCase);
        return new ModelInfo(displayName ?? db.Name, db.CompatibilityLevel, m.Culture,
            m.Tables.Select(MapTable).ToArray(),
            measures,
            m.Functions.Select(f => new FunctionInfo(f.Name, f.Expression, f.Description)).ToArray(), m.Relationships.Count, m.Roles.Count,
            ScaffoldPeriodConfiguration.Read(m, ownedPeriods), templates,
            ScaffoldTemplateQueries.All.Where(item => m.Tables.ContainsName(item.Id) || m.Expressions.ContainsName(item.Id))
                .Select(item => item.Id).ToArray())
        {
            AuxiliarySettings = AuxiliarySettingsReader.Read(m, eligible),
            Relationships = [.. m.Relationships.Cast<TOM.SingleColumnRelationship>().Select(link => new RelationshipInfo(
                link.Name, link.FromTable.Name, link.FromColumn.Name, link.ToTable.Name, link.ToColumn.Name,
                link.IsActive, link.FromCardinality.ToString(), link.ToCardinality.ToString(),
                link.CrossFilteringBehavior.ToString(), link.SecurityFilteringBehavior.ToString()))],
            Roles = [.. m.Roles.Select(MapRole)],
            TemplateConfigTable = templates?.Mode == "config" ? TemplateMeasureConfigurationStorage.ConfigTableName(m) : null,
            PeriodMeasures = [.. ownedPeriods.Select(item =>
                {
                    var matches = measureNames[item.BaseMeasure];
                    var baseName = matches.Count() == 1 ? matches.Single() : item.BaseMeasure;
                    return new ScaffoldPeriodMeasureInfo(baseName, item.TemplateId, item.Measure.Name);
                })
                .OrderBy(item => item.BaseMeasure, StringComparer.Ordinal).ThenBy(item => item.Name, StringComparer.Ordinal)]
        };
    }

    /// <summary>映射显式权限, 不读取成员集合, 不计算或改写行筛选.</summary>
    /// <param name="role">当前只读 TOM 角色.</param>
    /// <returns>实际表列权限及原始 DAX. SDK 读取失败交给调用方处理.</returns>
    private static RoleInfo MapRole(TOM.ModelRole role)
        => new(role.Name, role.Description, role.ModelPermission.ToString(),
            [.. role.TablePermissions.Select(table => new TablePermissionInfo(table.Name, table.FilterExpression,
                table.MetadataPermission.ToString(), [.. table.ColumnPermissions.Select(column =>
                    new ColumnPermissionInfo(column.Name, column.MetadataPermission.ToString()))]))]);

    /// <summary>已核验的生成日期表按持久显示顺序展示, 其他表沿用原列顺序.</summary>
    /// <param name="table">当前只读模型中的表.</param>
    /// <returns>表及实际列元数据, 日期能力由完整归属核验得出.</returns>
    private static TableInfo MapTable(TOM.Table table)
    {
        var calendar = ScaffoldCalendarCapabilities.Describe(table);
        var columns = calendar?.FunctionName is null ? table.Columns.AsEnumerable() : table.Columns.OrderBy(column => column.DisplayOrdinal);
        return new(table.Name, table.Description, table.IsHidden,
            columns.Select(column => new ColumnInfo(column.Name, column.Type.ToString(), column.DataType.ToString(), column.IsHidden, column.Description)).ToArray(),
            table.Partitions.Select(partition => partition.Source?.GetType().Name ?? "unknown").ToArray(), calendar,
            TomModelMetadata.ExcludeFromDateSelection(table), table.CalculationGroup?.Precedence);
    }
}
