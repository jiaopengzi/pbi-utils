// FilePath    : pbi-utils\src\PbiUtils.Infrastructure\Models\ModelDaxExpressions.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 为日期字段和度量值改名枚举可原位同步的模型 DAX 槽位.

using System.Text.RegularExpressions;
using PbiUtils.Application.Code.Dax;
using TOM = Microsoft.AnalysisServices.Tabular;

namespace PbiUtils.Infrastructure.Models;

internal static partial class ModelDaxExpressions
{
    /// <summary>向 visit 提供模型表达式及其原位 setter, 不自行应用修改, 预检失败由调用者处理.</summary>
    internal static void Visit(TOM.Model model, Action<string?, Action<string>> visit)
    {
        foreach (var candidate in model.Tables)
        {
            foreach (var column in candidate.Columns.OfType<TOM.CalculatedColumn>()) visit(column.Expression, value => column.Expression = value);
            foreach (var column in candidate.Columns.OfType<TOM.CalculatedTableColumn>()) visit(column.SourceColumn, value => column.SourceColumn = value);
            foreach (var partition in candidate.Partitions)
                if (partition.Source is TOM.CalculatedPartitionSource source) visit(source.Expression, value => source.Expression = value);
            foreach (var set in candidate.Sets) visit(set.Expression, value => set.Expression = value);
            if (candidate.DefaultDetailRowsDefinition is { } rows) visit(rows.Expression, value => rows.Expression = value);
            foreach (var measure in candidate.Measures)
            {
                visit(measure.Expression, value => measure.Expression = value);
                if (measure.DetailRowsDefinition is { } detail) visit(detail.Expression, value => detail.Expression = value);
                if (measure.FormatStringDefinition is { } format) visit(format.Expression, value => format.Expression = value);
                if (measure.KPI is { } kpi)
                {
                    visit(kpi.TargetExpression, value => kpi.TargetExpression = value);
                    visit(kpi.StatusExpression, value => kpi.StatusExpression = value);
                    visit(kpi.TrendExpression, value => kpi.TrendExpression = value);
                }
            }
            if (candidate.CalculationGroup is not { } group) continue;
            foreach (var item in group.CalculationItems)
            {
                visit(item.Expression, value => item.Expression = value);
                if (item.FormatStringDefinition is { } format) visit(format.Expression, value => format.Expression = value);
            }
            foreach (var selection in new[] { group.NoSelectionExpression, group.MultipleOrEmptySelectionExpression }.OfType<TOM.CalculationGroupExpression>())
            {
                visit(selection.Expression, value => selection.Expression = value);
                if (selection.FormatStringDefinition is { } format) visit(format.Expression, value => format.Expression = value);
            }
        }
        foreach (var function in model.Functions) visit(function.Expression, value => function.Expression = value);
        foreach (var permission in model.Roles.SelectMany(role => role.TablePermissions)) visit(permission.FilterExpression, value => permission.FilterExpression = value);
    }

    /// <summary>按共享词法器解码顺序调用名称映射, null 表示保留原词元. 注释与字符串不参与替换.</summary>
    internal static string ReplaceReferences(string expression, IReadOnlyList<(string? Table, string Name)> references,
        Func<string?, string, string?> map, CancellationToken token)
    {
        var index = 0;
        return ReferenceTokens().Replace(expression, match =>
        {
            token.ThrowIfCancellationRequested();
            if (!match.Value.StartsWith('[')) return match.Value;
            var (table, member) = references[index++];
            return map(table, member) is { } name ? DaxIdentifiers.Member(name) : match.Value;
        });
    }

    /// <summary>最长匹配字符串、完整标识符与注释, 方括号引用的顺序与共享词法器一致.</summary>
    [GeneratedRegex("""//[^\r\n]*|--[^\r\n]*|/\*[\s\S]*?\*/|"(?:[^"]|"")*"|'(?:[^']|'')*'|\[(?:[^\]]|\]\])*\]""", RegexOptions.CultureInvariant)]
    private static partial Regex ReferenceTokens();
}
