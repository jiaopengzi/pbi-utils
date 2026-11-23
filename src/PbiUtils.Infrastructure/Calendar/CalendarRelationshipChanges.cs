// FilePath    : pbi-utils\src\PbiUtils.Infrastructure\Calendar\CalendarRelationshipChanges.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 从同一 TOM 基线规划日期关系冲突, 核实显式处理范围并在日历事务中重绑端点.

using PbiUtils.Application.Calendar;
using PbiUtils.Application.Models.Configuration;
using PbiUtils.Core;
using TOM = Microsoft.AnalysisServices.Tabular;

namespace PbiUtils.Infrastructure.Calendar;

/// <summary>仅扫描本次日期覆盖将移除的列和直接关系; 每次写入从权威模型重新规划.</summary>
internal sealed class CalendarRelationshipChanges
{
    private sealed record Conflict(TOM.SingleColumnRelationship Link, CalendarRelationshipEndpoint From, CalendarRelationshipEndpoint To);
    private readonly TOM.Table table;
    private readonly Conflict[] conflicts;
    private CalendarRelationshipChanges(TOM.Table table, Conflict[] conflicts)
        => (this.table, this.conflicts) = (table, conflicts);

    /// <summary>根据最终输出名称与类型找出待移除列, 保留可原位更新的模型列.</summary>
    internal static HashSet<TOM.Column> RemovedColumns(TOM.Table table, IReadOnlyList<ModelConfigurationCalendarColumn> planned)
    {
        var outputs = planned.ToDictionary(item => item.Name, item => ScaffoldCalendarFields.Get(item.Field).DataType, StringComparer.OrdinalIgnoreCase);
        return [.. table.Columns.Where(column => column is not TOM.RowNumberColumn
            && (column is not TOM.DataColumn || !outputs.TryGetValue(column.Name, out var type) || type != column.DataType.ToString()))];
    }

    /// <summary>以原选集识别冲突, 向失去端点的一侧提供完整日期字段目录, 保留实际日期键名称.</summary>
    internal static CalendarRelationshipChanges Inspect(TOM.Table table, IReadOnlyList<ModelConfigurationCalendarColumn> planned, ScaffoldCalendarOptions options)
    {
        var removed = RemovedColumns(table, planned);
        var key = planned.Single(column => column.Field == "Dates").Name;
        string[] candidates = [.. ScaffoldCalendarFields.All.Select(field => field.Id == "Dates" ? key : ScaffoldCalendarFields.ColumnName(field.Id, options.NumberedColumns ?? true))];
        CalendarRelationshipEndpoint Endpoint(TOM.Column column) => new(column.Table.Name, column.Name, removed.Contains(column) ? candidates : null);
        var links = table.Model.Relationships.OfType<TOM.SingleColumnRelationship>();
        var conflicts = links.Where(link => removed.Contains(link.FromColumn) || removed.Contains(link.ToColumn))
            .OrderBy(link => link.Name, StringComparer.Ordinal)
            .Select(link => new Conflict(link, Endpoint(link.FromColumn), Endpoint(link.ToColumn))).ToArray();
        return new(table, conflicts);
    }

    /// <summary>将冲突两端、候选和原始关系定义交给只读预览, 用于展示及手动备份.</summary>
    internal CalendarRelationshipConflict[] Describe() => [.. conflicts.Select(item => new CalendarRelationshipConflict(item.Link.Name, item.From, item.To,
        TOM.TmdlSerializer.SerializeObject(item.Link, qualifyObject: false)))];

    /// <summary>按精确关系名校验全部选择, 在本轮事务解除明确选择的关系, 返回在输出列建好后执行的重绑动作. 选择缺失、过期或产生重复关系时抛错.</summary>
    internal Action? Prepare(CalendarRelationshipResolution[]? resolutions, string locale)
    {
        if (resolutions is null)
        {
            if (conflicts.Length == 0) return null;
            var message = locale == "en-us" ? "Review the following relationships before applying the date table:" : "请先处理以下关系, 再应用日期表:";
            throw new AppException("CONFIGURATION_CALENDAR_RELATIONSHIPS_IN_USE", message + "\n" + string.Join('\n', conflicts.Select(item =>
                $"{item.Link.Name}: {item.From.Table}[{item.From.Column}] → {item.To.Table}[{item.To.Column}]")), 3);
        }
        var choices = resolutions.ToDictionary(item => item.Name, StringComparer.Ordinal);
        if (choices.Count != conflicts.Length) throw Invalid(locale);
        var rebind = new List<Action>();
        var drop = new List<TOM.SingleColumnRelationship>();
        var endpoints = table.Model.Relationships.OfType<TOM.SingleColumnRelationship>().Where(link => !choices.ContainsKey(link.Name))
            .Select(link => (link.FromTable.Name, link.FromColumn.Name, link.ToTable.Name, link.ToColumn.Name)).ToHashSet();
        foreach (var item in conflicts)
        {
            if (!choices.TryGetValue(item.Link.Name, out var choice)) throw Invalid(locale);
            if (choice.Action == "remove")
            {
                drop.Add(item.Link);
                continue;
            }
            if (!Matches(item.From, choice.FromColumn) || !Matches(item.To, choice.ToColumn)) throw Invalid(locale);
            var pair = (FromTable: item.From.Table, FromColumn: choice.FromColumn ?? item.From.Column, ToTable: item.To.Table, ToColumn: choice.ToColumn ?? item.To.Column);
            if (endpoints.Contains((pair.ToTable, pair.ToColumn, pair.FromTable, pair.FromColumn)) || !endpoints.Add(pair)) throw new AppException("CALENDAR_RELATIONSHIP_DUPLICATE", locale == "en-us"
                ? "The selected columns would duplicate a relationship. Choose different endpoints or remove the duplicate."
                : "所选字段会产生相同端点的重复关系, 请更换字段或解除多余的关系.", 3);
            rebind.Add(() =>
            {
                if (choice.FromColumn is not null) item.Link.FromColumn = table.Columns[choice.FromColumn];
                if (choice.ToColumn is not null) item.Link.ToColumn = table.Columns[choice.ToColumn];
            });
        }
        foreach (var link in drop) table.Model.Relationships.Remove(link);
        return () => rebind.ForEach(apply => apply());
    }

    /// <summary>失去端点的一侧必须精确选择当次候选; 另一侧禁止传入替换.</summary>
    private static bool Matches(CalendarRelationshipEndpoint endpoint, string? target) => endpoint.Candidates is null
        ? target is null : target is not null && endpoint.Candidates.Contains(target, StringComparer.Ordinal);

    private static AppException Invalid(string locale) => new("INVALID_CALENDAR_RELATIONSHIPS", locale == "en-us"
        ? "The relationship selection no longer matches the preview. Review the date table again." : "关系处理方案与当前预览不符, 请重新核对日期表.", 3);
}
