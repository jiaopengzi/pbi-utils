// FilePath    : pbi-utils\src\PbiUtils.Infrastructure\Calendar\ScaffoldCalendarFunction.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 日期表与独立M函数的归属、绑定及代码指纹联合核验.

using System.Text.Json;
using System.Text.Json.Nodes;
using PbiUtils.Application.Code.PowerQuery;
using PbiUtils.Application.Scaffolding;
using PbiUtils.Core;
using TOM = Microsoft.AnalysisServices.Tabular;

using PbiUtils.Infrastructure.Models.Configuration;

using PbiUtils.Application.Calendar;
using PbiUtils.Application.Models.Configuration;

namespace PbiUtils.Infrastructure.Calendar;

internal static partial class ScaffoldCalendarWriter
{
    internal const string FunctionSection = "CalendarFunction";
    private sealed record FunctionOwner(int SchemaVersion, string TableName, string GeneratorVersion, string Locale);

    /// <summary>只有表和函数全部事实仍有效才返回已记录绑定.</summary>
    internal static ModelConfigurationCalendarFunction? FunctionBinding(TOM.Table table) =>
        HasOptions(table) ? ReadDocument(table).Function : null;

    /// <summary>在显式替换前单独核实固定函数完整归属及实际调用, 旧表选项不授予覆盖任何查询的权限.</summary>
    internal static ModelConfigurationCalendarFunction? ReadReplacementBinding(TOM.Table table)
    {
        if (table.Model?.Expressions.Find(ScaffoldCalendarM.FunctionName) is not { Kind: TOM.ExpressionKind.M } function
            || function.Name != ScaffoldCalendarM.FunctionName || function.QueryGroup?.Name != "functions"
            || function.Annotations.Find("PBI_ResultType")?.Value != "Function"
            || !ModelConfigurationOwnership.IsOwned(function, function.Annotations)
            || table.Partitions[0].Source is not TOM.MPartitionSource partition
            || !PowerQueryFormatter.HasNamedInvocation(partition.Expression, function.Name)) return null;
        var owner = ReadFunctionOwner(function);
        if (owner is null || owner.TableName != table.Name) return null;
        return new(function.Name, CalendarProgramPlanner.CodeHash(function.Expression), CalendarProgramPlanner.CodeHash(partition.Expression),
            owner.GeneratorVersion, ScaffoldCalendar.LunarResourceVersion, owner.Locale);
    }

    /// <summary>读取独立 M 函数的准确归属, 缺失、损坏或含未知字段时不承认绑定.</summary>
    /// <param name="function">需要核实其生成来源和目标表的命名表达式.</param>
    /// <returns>符合当前完整格式的记录; 不能核实时返回 null.</returns>
    private static FunctionOwner? ReadFunctionOwner(TOM.NamedExpression function)
    {
        try
        {
            var payload = ModelConfigurationOwnership.ReadSection(function.Annotations, FunctionSection);
            var owner = payload?.Deserialize<FunctionOwner>();
            return owner is { SchemaVersion: 1, Locale: "zh-cn" or "en-us" } && !string.IsNullOrEmpty(owner.GeneratorVersion)
                && JsonNode.DeepEquals(payload, JsonSerializer.SerializeToNode(owner)) ? owner : null;
        }
        catch (JsonException) { return null; }
    }

    /// <summary>替换原数据源时, 如其他 M 查询仍依赖同一函数则保留原函数并拒绝整次替换.</summary>
    internal static void RequireIndependentReplacementFunction(TOM.Table table, ModelConfigurationCalendarFunction? binding, CancellationToken token)
    {
        if (binding is null) return;
        var model = table.Model!;
        var queries = model.Expressions.Where(expression => expression.Kind == TOM.ExpressionKind.M && expression.Name != binding.FunctionName)
            .Select(expression => expression.Expression)
            .Concat(model.Tables.Where(other => other != table).SelectMany(other => other.Partitions)
                .Select(partition => partition.Source).OfType<TOM.MPartitionSource>().Select(source => source.Expression));
        if (queries.Any(ReferencesFunction)) throw FunctionConflict();
        foreach (var other in model.Tables.Where(other => other != table && other.RefreshPolicy is not null))
            if (other.RefreshPolicy is not TOM.BasicRefreshPolicy policy || ReferencesFunction(policy.SourceExpression)
                || ReferencesFunction(policy.PollingExpression)) throw FunctionConflict();

        // 空策略表达式不执行查询; 动态 M 或无法核实的引用仍阻止函数替换.
        bool ReferencesFunction(string? expression) => !string.IsNullOrEmpty(expression)
            && PowerQueryFormatter.MayReferenceQuery(expression, binding.FunctionName, token);
    }

    /// <summary>表归属不覆盖独立函数; 必须同时核验代码、调用、Kind及唯一绑定.</summary>
    private static void VerifyFunction(TOM.Table table, CalendarDocument document)
    {
        var binding = document.Function;
        var function = binding is null ? null : table.Model?.Expressions.Find(binding.FunctionName);
        if (binding is null || binding.FunctionName != ScaffoldCalendarM.FunctionName || function is null || function.Name != binding.FunctionName || function.Kind != TOM.ExpressionKind.M
            || binding.GeneratorVersion != document.GeneratorVersion
            || binding.GeneratorVersion != ScaffoldCalendarM.FunctionGeneratorVersion
            || binding.ResourceVersion != ScaffoldCalendar.LunarResourceVersion
            || function.QueryGroup?.Name != "functions"
            || binding.Locale is not ("zh-cn" or "en-us") || function.Annotations.Find("PBI_ResultType")?.Value != "Function"
            || ReadFunctionOwner(function) != new FunctionOwner(1, table.Name, binding.GeneratorVersion, binding.Locale)
            || !CalendarProgramPlanner.HasSingleImportPartition(table) || table.Partitions[0].Source is not TOM.MPartitionSource source
            || CalendarProgramPlanner.CodeHash(function.Expression) != binding.DefinitionHash || CalendarProgramPlanner.CodeHash(source.Expression) != binding.InvocationHash)
            throw FunctionConflict();
        ModelConfigurationOwnership.Require(function, function.Annotations);
        CalendarProgramPlanner.RequireName(table.Model!, binding.FunctionName, table, binding);
    }

    /// <summary>在调用方拥有的同一候选模型内写函数; 已有绑定必须在更改表之前核验.</summary>
    private static void WriteFunction(TOM.Table table, ScaffoldCalendarProgram program, ModelConfigurationCalendarFunction? binding)
    {
        var model = table.Model ?? throw FunctionConflict();
        CalendarProgramPlanner.RequireName(model, program.FunctionName, table, binding);
        var function = model.Expressions.Find(program.FunctionName);
        if (function is null)
        {
            function = new TOM.NamedExpression { Name = program.FunctionName, Kind = TOM.ExpressionKind.M };
            model.Expressions.Add(function);
        }
        function.Expression = program.FunctionExpression;
        function.Description = program.Locale == "en-us" ? "Calendar function generated by pbi-utils." : "pbi-utils 生成的日期函数.";
        var group = model.QueryGroups.Find("functions");
        if (group is null)
        {
            group = new TOM.QueryGroup { Folder = "functions" };
            model.QueryGroups.Add(group);
        }
        function.QueryGroup = group;
        if (function.Annotations.Find("PBI_ResultType") is { } prior) function.Annotations.Remove(prior);
        function.Annotations.Add(new TOM.Annotation { Name = "PBI_ResultType", Value = "Function" });
        ModelConfigurationOwnership.SetSection(function.Annotations, FunctionSection,
            JsonSerializer.SerializeToNode(new FunctionOwner(1, table.Name, program.GeneratorVersion, program.Locale)));
        ModelConfigurationOwnership.Mark(function, function.Annotations);
    }

    private static AppException FunctionConflict() => new("CONFIGURATION_CALENDAR_FUNCTION_CONFLICT", "日期函数缺失、已改变或绑定无效, 未覆盖", 3);
}
