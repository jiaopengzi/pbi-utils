// FilePath    : pbi-utils\src\PbiUtils.Infrastructure\SampleData\Model\ScaffoldSampleDependencies.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 按零售示例的实际定义补齐新建模型所需的日期、计算组及函数依赖.

using PbiUtils.Application.Calendar;
using PbiUtils.Application.Calendar.TimeIntelligence;
using PbiUtils.Application.Code.Dax;
using PbiUtils.Application.SampleData;
using PbiUtils.Application.Udf;
using PbiUtils.Core;
using PbiUtils.Infrastructure.Calendar;
using PbiUtils.Infrastructure.Models.Configuration;
using TOM = Microsoft.AnalysisServices.Tabular;

namespace PbiUtils.Infrastructure.SampleData.Model;

/// <summary>只为新建工程补齐依赖. 已有模型不因导入样例而获得升级或覆盖权限.</summary>
internal static class ScaffoldSampleDependencies
{
    /// <summary>沿用示例日期字段, 将范围绑定到本轮请求及真实事实日期, 不复制演示年份.</summary>
    /// <param name="source">带有已核验日历归属的示例模型.</param>
    /// <param name="options">本轮模拟数据配置.</param>
    /// <param name="storage">已经生成且尚未发布的 CSV.</param>
    /// <param name="token">逐行检查日期时响应取消.</param>
    /// <returns>新建日期选项. 日历定义无效或公历越界时由日期生成器拒绝.</returns>
    internal static ScaffoldCalendarOptions Calendar(TOM.Model source, SampleDataOptions options, SampleCsvStorage storage, CancellationToken token)
    {
        var (first, last) = ScaffoldCalendarWriter.SampleDateRange(options, storage, skipMissing: false, token);
        var calendar = ScaffoldCalendarWriter.ReadOptions(source.Tables["Calendar"]);
        var fields = ScaffoldCalendarFields.Resolve(calendar).Select(column => column.Field);
        if (first.Year < 2000 || last.Year > 2099)
            fields = fields.Where(id => !ScaffoldCalendarFields.Get(id).RequiresLunar);
        var start = FormattableString.Invariant($"{first.Year:D4}-01-01");
        var end = FormattableString.Invariant($"{last.Year:D4}-12-31");
        return calendar with
        {
            StartYear = first.Year,
            EndYear = last.Year,
            Fields = [.. fields],
            NumberedColumns = false,
            Overrides = calendar.Overrides?.Where(item => string.CompareOrdinal(item.Date, start) >= 0
                && string.CompareOrdinal(item.Date, end) <= 0).ToArray()
        };
    }

    /// <summary>将缺失的示例计算组与显式选择交给同一批次分配优先级, 保留用户模板已有的组.</summary>
    /// <param name="model">待创建的私有模型.</param>
    /// <param name="source">内嵌示例模型.</param>
    /// <param name="selected">用户明确选择的目录项, 原数组保持不变.</param>
    /// <returns>去重后的目录项. 同名普通表或不具备工具提示字段的组不能充当依赖.</returns>
    internal static string[] Queries(TOM.Model model, TOM.Model source, string[]? selected)
    {
        List<string> result = [.. selected ?? []];
        foreach (var name in new[] { "Unit", DwmqhyCalculationGroup.Id })
        {
            if (result.Contains(name) || source.Tables.Find(name)?.CalculationGroup is null) continue;
            if (model.Tables.Find(name) is not { } table) result.Add(name);
            else if (table.CalculationGroup is null || name == DwmqhyCalculationGroup.Id
                && (!table.Columns.ContainsName(name) || !table.Columns.ContainsName("说明")))
                throw new AppException("SCAFFOLD_OBJECT_CONFLICT", $"模拟数据所需的计算组 {name} 与模板对象冲突", 2);
        }
        return [.. result];
    }

    /// <summary>从本轮最终度量出发补齐内嵌函数的传递调用. 显式安装的函数保留其版本与锁, 不为示例伪造包来源.</summary>
    /// <param name="model">已合并模板度量和显式 UDF 的新建模型.</param>
    /// <param name="source">内嵌示例模型, 仅其定义的函数可被补充.</param>
    /// <param name="token">扫描表达式时检查取消.</param>
    /// <returns>实际新增的内嵌函数名称. 模板同名异义或表达式无法扫描时拒绝发布.</returns>
    internal static IReadOnlyList<string> AddFunctions(TOM.Model model, TOM.Model source, CancellationToken token)
    {
        var added = new List<string>();
        var measures = model.Tables["Measure"].Measures.Where(measure => source.Tables["Measure"].Measures.ContainsName(measure.Name));
        foreach (var function in RequiredFunctions(source, measures, token))
        {
            if (model.Functions.Find(function.Name) is { } existing)
            {
                if (existing.Expression.ReplaceLineEndings() != function.Expression.ReplaceLineEndings())
                    throw new AppException("SCAFFOLD_OBJECT_CONFLICT", $"模拟数据所需函数 {function.Name} 与模板已有定义冲突", 2);
                continue;
            }
            model.Database.CompatibilityLevel = Math.Max(1702, model.Database.CompatibilityLevel);
            var copy = function.Clone();
            model.Functions.Add(copy);
            ModelConfigurationOwnership.Mark(copy, copy.Annotations);
            added.Add(copy.Name);
        }
        return added;
    }

    /// <summary>已有模型仅安装依赖已就绪的度量. 缺少计算组或函数时不给当前模型隐式升级或覆写这些对象.</summary>
    /// <param name="model">已有模型, 仅读取可用的组和函数.</param>
    /// <param name="source">内嵌示例定义.</param>
    /// <param name="definitions">本批候选度量.</param>
    /// <param name="warnings">记录因依赖缺失而略过的度量.</param>
    /// <param name="token">分析表达式期间响应取消.</param>
    /// <param name="installation">同批已冻结的显式安装项, 后续由常规安装流程核验权限及版本锁.</param>
    /// <returns>可安装的定义. 表达式无法解析时拒绝继续.</returns>
    internal static TOM.Measure[] AvailableMeasures(TOM.Model model, TOM.Model source, TOM.Measure[] definitions,
        List<string> warnings, CancellationToken token, UdfResolution? installation = null)
    {
        var period = model.Tables.Find(DwmqhyCalculationGroup.Id);
        var hasPeriod = period?.CalculationGroup is not null && period.Columns.ContainsName(period.Name) && period.Columns.ContainsName("说明");
        var missing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var measure in definitions)
        {
            if (model.Tables.Find("Measure")?.Measures.ContainsName(measure.Name) == true) continue;
            if (!hasPeriod && DwmqhyCalculationGroup.Tooltips.ContainsKey(measure.Name)
                || RequiredFunctions(source, [measure], token).Any(function => !Available(function)))
                missing.Add(measure.Name);
        }
        if (missing.Count == 0) return definitions;
        warnings.Add("未安装所需计算组或函数, 已略过模拟度量值: " + string.Join(", ", missing));
        return [.. definitions.Where(measure => !missing.Contains(measure.Name))];

        // 仅凭同名无法确认函数参数及行为. 与新建流程一样, 只复用定义一致的函数.
        bool Available(TOM.Function function)
        {
            var expression = installation?.Functions.FirstOrDefault(item =>
                item.Function.Name.Equals(function.Name, StringComparison.OrdinalIgnoreCase))?.Function.Expression
                ?? model.Functions.Find(function.Name)?.Expression;
            return expression?.ReplaceLineEndings() == function.Expression.ReplaceLineEndings();
        }
    }

    /// <summary>从度量及动态格式出发遍历实际调用的示例函数, 忽略注释、字符串及内置函数.</summary>
    /// <param name="source">提供函数定义的示例模型.</param>
    /// <param name="measures">本次待安装的度量.</param>
    /// <param name="token">扫描期间响应取消.</param>
    /// <returns>引用的内嵌函数. 词法结构损坏时拒绝按不完整依赖发布.</returns>
    private static IEnumerable<TOM.Function> RequiredFunctions(TOM.Model source, IEnumerable<TOM.Measure> measures, CancellationToken token)
    {
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var pending = new Queue<string>();
        foreach (var measure in measures)
        {
            pending.Enqueue(measure.Expression);
            if (measure.FormatStringDefinition is { } format) pending.Enqueue(format.Expression);
        }
        while (pending.TryDequeue(out var expression))
        {
            if (!DaxFormatter.TryReadFunctionCalls(expression, out var calls, token))
                throw new AppException("SAMPLE_TEMPLATE_INVALID", "无法核实模拟数据的函数依赖", 4);
            foreach (var function in source.Functions)
            {
                if (!calls.Contains(function.Name) || !visited.Add(function.Name)) continue;
                pending.Enqueue(function.Expression);
                yield return function;
            }
        }
    }
}
