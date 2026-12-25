// FilePath    : pbi-utils\src\PbiUtils.Infrastructure\SampleData\Model\ScaffoldSampleModel.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 复用内嵌样例关系和基础度量, 按新建与首次配置各自的范围组合模型.

using PbiUtils.Application.SampleData;
using PbiUtils.Application.Calendar.TimeIntelligence;
using PbiUtils.Application.Udf;
using PbiUtils.Core;
using PbiUtils.Infrastructure.SampleData;
using TOM = Microsoft.AnalysisServices.Tabular;

using PbiUtils.Infrastructure.Calendar;
using PbiUtils.Infrastructure.Models.Configuration;

using PbiUtils.Infrastructure.Models;

namespace PbiUtils.Infrastructure.SampleData.Model;

/// <summary>在新建模板或配置用例持有的候选中组合示例模型, 由调用方核验归属与提交.</summary>
internal static class ScaffoldSampleModel
{
    private static readonly HashSet<string> Tables = SampleTables.AllFiles.Select(Path.GetFileNameWithoutExtension).ToHashSet(StringComparer.OrdinalIgnoreCase)!;

    /// <summary>在同名模板表保留对象和额外成员, 替换标准字段及导入分区; 不兼容计算列明确失败.</summary>
    /// <param name="model">本轮隔离模型.</param>
    /// <param name="roles">由创建者维护的生成角色.</param>
    /// <param name="warnings">接收额外兼容字段的空值说明.</param>
    internal static void ApplyTables(TOM.Model model, Dictionary<string, string> roles, List<string> warnings)
    {
        foreach (var file in SampleTables.AllFiles)
        {
            var name = Path.GetFileNameWithoutExtension(file);
            var table = model.Tables.Find(name);
            if (table is null) { table = new TOM.Table { Name = name }; model.Tables.Add(table); }
            foreach (var prior in roles.Keys.Where(key => key.Equals(table.Name, StringComparison.OrdinalIgnoreCase)).ToArray()) roles.Remove(prior);
            table.Partitions.Clear();
            if (file == SampleTables.FileSaleTarget)
            {
                ScaffoldDailyTargets.Apply(table, warnings);
                roles[table.Name] = "sample-direct";
                continue;
            }
            var header = SampleTables.Header(file);
            for (var index = 0; index < header.Count; index++)
            {
                var existing = table.Columns.Find(header[index]);
                if (existing is not null && existing is not TOM.DataColumn)
                    throw new AppException("SCAFFOLD_COLUMN_MAPPING", "同名模拟字段与模板计算列不兼容, 未发布工程", 2);
                if (existing is not TOM.DataColumn column) { column = new TOM.DataColumn { Name = header[index] }; table.Columns.Add(column); }
                column.SourceColumn = header[index];
                column.DataType = ScaffoldDataWriter.SampleType(file, index);
            }
            var extra = table.Columns.OfType<TOM.DataColumn>().Where(column => !header.Contains(column.SourceColumn, StringComparer.Ordinal)).ToArray();
            if (extra.Any(column => string.IsNullOrEmpty(column.SourceColumn))
                || table.Columns.OfType<TOM.DataColumn>().Select(column => column.SourceColumn).Distinct(StringComparer.OrdinalIgnoreCase).Count() != table.Columns.OfType<TOM.DataColumn>().Count())
                throw new AppException("SCAFFOLD_COLUMN_MAPPING", "模板兼容字段缺少唯一源列映射, 未发布工程", 2);
            var compatible = extra.Length > 0 || table.Name != name
                || !table.Columns.OfType<TOM.DataColumn>().Select(column => column.SourceColumn).SequenceEqual(header);
            var relative = (compatible ? "data/model/" : "data/") + file;
            ModelImportPartition.Set(table, ScaffoldDataWriter.CsvExpression(relative, table.Columns.OfType<TOM.DataColumn>()));
            roles[table.Name] = compatible ? "sample-compatible" : "sample-direct";
            if (extra.Length > 0) warnings.Add($"{table.Name}: 同名表已接入本轮模拟数据, 保留的模板额外数据列没有样例映射, 值为空");
        }
    }

    /// <summary>标准十一表直接消费原始行; 模板额外数据列按原类型保留为空, 不解析或执行模板查询.</summary>
    /// <param name="table">具有标准模拟字段及可选兼容数据列的目标表.</param>
    /// <param name="storage">已完成本轮生成的固定十一表存储.</param>
    /// <returns>按目标源列顺序排列的流式记录; 未知表或损坏源记录明确失败.</returns>
    internal static IEnumerable<string[]> CompatibleRows(TOM.Table table, SampleCsvStorage storage)
    {
        var file = SampleTables.AllFiles.Single(value => Path.GetFileNameWithoutExtension(value).Equals(table.Name, StringComparison.OrdinalIgnoreCase));
        var header = SampleTables.Header(file);
        var indexes = table.Columns.OfType<TOM.DataColumn>().Select(column =>
            header.Select((name, index) => (name, index)).Where(value => value.name == column.SourceColumn).Select(value => value.index).DefaultIfEmpty(-1).Single()).ToArray();
        foreach (var row in storage.Read(file)) yield return indexes.Select(index => index < 0 ? "" : row[index]).ToArray();
    }

    /// <summary>读取固定资源定义, 关系只绑定真实端点; 基础度量同表覆盖、跨表同名拒绝, 缺少日期字段在摘要说明.</summary>
    /// <param name="model">已完成日期字段规划的隔离模型.</param>
    /// <param name="source">本次读取的内嵌示例模型, 供关系和度量共用.</param>
    /// <param name="roles">记录辅助表与度量值表的生成角色.</param>
    /// <param name="calendar">与关系视图共享的实际日期表, 缺失时省略相关关系.</param>
    /// <param name="warnings">关系缺失及覆盖摘要.</param>
    /// <param name="token">检查样例度量依赖时响应取消.</param>
    /// <param name="onlyAddMissing">已有模型首次配置仅补缺失项, 保留既有度量、关系和父表归属.</param>
    /// <param name="writeTooltips">本次新建计算组由共享写入器生成工具提示, 避免从示例重复复制.</param>
    /// <param name="installation">已有模型同批显式安装的已冻结函数.</param>
    internal static void ApplyDefinitions(TOM.Model model, TOM.Model source, Dictionary<string, string> roles, TOM.Table? calendar,
        List<string> warnings, CancellationToken token, bool onlyAddMissing = false, bool writeTooltips = false, UdfResolution? installation = null)
    {
        var measures = model.Tables.Find("Measure");
        var newMeasureTable = measures is null;
        var definitions = source.Tables["Measure"].Measures
            .Where(measure => !writeTooltips || !DwmqhyCalculationGroup.Tooltips.ContainsKey(measure.Name)).ToArray();
        if (onlyAddMissing)
            definitions = ScaffoldSampleDependencies.AvailableMeasures(model, source, definitions, warnings, token, installation);
        var measureNames = definitions.Select(measure => measure.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (model.Tables.Where(table => table != measures).SelectMany(table => table.Measures).Any(measure => measureNames.Contains(measure.Name)))
            throw new AppException("SCAFFOLD_OBJECT_CONFLICT", "模拟数据基础度量值名称与其他表已有对象冲突, 未发布工程", 2);
        AddAuxiliary(model, source.Tables["MQHY"], roles);
        AddAuxiliary(model, source.Tables["RefreshTime"], roles);
        // 两份日历可独立编号或改名. 先由源模型列还原字段标识, 再定位本次选择的目标列.
        var sourceFields = ScaffoldCalendarWriter.ReadConfiguration(source.Tables["Calendar"]).Fields;
        var targetFields = calendar is not null && ScaffoldCalendarWriter.HasOptions(calendar)
            ? ScaffoldCalendarWriter.ReadConfiguration(calendar).Fields : null;
        TOM.Column? CalendarColumn(string name)
        {
            if (calendar is null || !sourceFields.TryGetValue(name, out var field)) return null;
            if (targetFields is not null)
                return calendar.Columns.OfType<TOM.DataColumn>().FirstOrDefault(column => targetFields.GetValueOrDefault(column.Name) == field);
            return calendar.Columns.FirstOrDefault(column => column.Name.Equals(field, StringComparison.OrdinalIgnoreCase)
                || ScaffoldCalendarWriter.Semantic(column.Name) == field);
        }
        // 样例内部关系及其日期绑定整体采用固定资源, 避免保留旧区县链后再增加城市直连产生重复活动路径.
        if (!onlyAddMissing)
            foreach (var relation in model.Relationships.OfType<TOM.SingleColumnRelationship>().Where(relation =>
                Tables.Contains(relation.FromTable.Name) && (Tables.Contains(relation.ToTable.Name) || relation.ToTable == calendar)
                || Tables.Contains(relation.ToTable.Name) && relation.FromTable == calendar).ToArray()) model.Relationships.Remove(relation);
        var installed = 0;
        var skipped = 0;
        foreach (var original in source.Relationships.OfType<TOM.SingleColumnRelationship>())
        {
            TOM.Column? Resolve(TOM.Column column) => column.Table.Name == "Calendar"
                ? CalendarColumn(column.Name) : model.Tables.Find(column.Table.Name)?.Columns.Find(column.Name);
            var from = Resolve(original.FromColumn);
            var to = Resolve(original.ToColumn);
            if (from is null || to is null) { skipped++; continue; }
            var existingRelations = model.Relationships.OfType<TOM.SingleColumnRelationship>()
                .Where(value => value.FromColumn == from && value.ToColumn == to).ToArray();
            if (onlyAddMissing && existingRelations.Length > 0) continue;
            var relation = (TOM.SingleColumnRelationship)original.Clone();
            relation.FromColumn = from; relation.ToColumn = to;
            foreach (var existing in existingRelations) model.Relationships.Remove(existing);
            if (model.Relationships.ContainsName(relation.Name)) relation.Name = "PbiUtilsSample-" + relation.Name;
            model.Relationships.Add(relation); installed++;
        }
        if (skipped > 0) warnings.Add($"模拟数据已复用 {installed} 条关系; 缺少已选日期字段或日期表的 {skipped} 条关系未生成, 可配置日期字段后再建立");
        if (measures is null)
        {
            measures = new TOM.Table { Name = "Measure", ExcludeFromModelRefresh = true };
            model.Tables.Add(measures);
            ModelImportPartition.Set(measures, "#table({}, {})");
        }
        foreach (var original in definitions)
        {
            if (measures.Measures.Find(original.Name) is { } existing)
            {
                if (onlyAddMissing) continue;
                original.CopyTo(existing);
            }
            else measures.Measures.Add(original.Clone());
            ModelConfigurationOwnership.Mark(measures.Measures[original.Name], measures.Measures[original.Name].Annotations);
        }
        if (newMeasureTable || !onlyAddMissing) roles[measures.Name] = "sample-measures";
    }

    /// <summary>辅助查询启用加载时复用正式表定义, 返回无跨模型分组引用的独立克隆.</summary>
    /// <param name="names">仅由固定目录提供的辅助表名称.</param>
    /// <returns>从同一内嵌样例读取的独立表定义. 未知表名或资源损坏时明确失败.</returns>
    internal static Dictionary<string, TOM.Table> CloneAuxiliaries(string[] names)
    {
        var tables = new Dictionary<string, TOM.Table>(StringComparer.Ordinal);
        if (names.Length == 0) return tables;
        using var source = SampleResources.LoadModel();
        foreach (var name in names)
        {
            var table = source.Model.Tables[name].Clone();
            foreach (var partition in table.Partitions) partition.QueryGroup = null;
            tables.Add(name, table);
        }
        return tables;
    }

    /// <summary>辅助表仅新增固定内嵌定义; 已有同名对象须具备全部准确类型字段, 不替换用户数据源.</summary>
    /// <param name="model">新建过程独占的候选模型.</param>
    /// <param name="source">已核验内嵌资源中的完整辅助表定义.</param>
    /// <param name="roles">仅登记本次新增的辅助表, 不给既有用户对象补生成归属.</param>
    /// <exception cref="AppException">与用户查询冲突或已有同名表字段不兼容时拒绝.</exception>
    private static void AddAuxiliary(TOM.Model model, TOM.Table source, Dictionary<string, string> roles)
    {
        if (model.Expressions.ContainsName(source.Name)
            || model.Tables.Where(table => !table.Name.Equals(source.Name, StringComparison.OrdinalIgnoreCase))
                .SelectMany(table => table.Partitions).Any(partition => partition.Source is TOM.MPartitionSource
                    && partition.Name.Equals(source.Name, StringComparison.OrdinalIgnoreCase)))
            throw new AppException("SCAFFOLD_OBJECT_CONFLICT", "样例辅助表与模板已有查询名称冲突, 未发布工程", 2);
        if (model.Tables.Find(source.Name) is { } existing)
        {
            if (source.Columns.Any(column => existing.Columns.Find(column.Name) is not { } actual || actual.DataType != column.DataType))
                throw new AppException("SCAFFOLD_COLUMN_MAPPING", "样例辅助表与模板同名对象不兼容, 未发布工程", 2);
            return;
        }
        var table = source.Clone();
        foreach (var partition in table.Partitions) partition.QueryGroup = null;
        model.Tables.Add(table); roles[table.Name] = "sample-helper";
    }
}
