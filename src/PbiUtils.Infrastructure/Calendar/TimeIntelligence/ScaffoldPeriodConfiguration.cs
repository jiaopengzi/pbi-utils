// FilePath    : pbi-utils\src\PbiUtils.Infrastructure\Calendar\TimeIntelligence\ScaffoldPeriodConfiguration.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 从实际完整生成定义核验并回读时间智能方案, 保存准确用户选择且不据此授予覆盖权限.

using PbiUtils.Application.Models;
using PbiUtils.Application.Calendar;
using System.Text.Json;
using PbiUtils.Application;
using PbiUtils.Application.Scaffolding;
using PbiUtils.Core;
using TOM = Microsoft.AnalysisServices.Tabular;

using PbiUtils.Application.Calendar.TimeIntelligence;
using PbiUtils.Infrastructure.Models.Configuration;

namespace PbiUtils.Infrastructure.Calendar.TimeIntelligence;

/// <summary>方案注解仅是读取提示, 必须由实际输出和完整归属共同证明; 人工修改后不返回陈旧方案.</summary>
internal static class ScaffoldPeriodConfiguration
{
    private const string OptionsSection = "TimeIntelligenceOptions";
    private static readonly HashSet<string> TemplateIds = ScaffoldTimeIntelligence.Templates.Select(value => value.Id).ToHashSet(StringComparer.Ordinal);
    // 历史方案中的单位选项不回传. 对旧输出只从经过完整核验的角色读取名称和目录规则.
    private sealed record Stored(int SchemaVersion, ScaffoldPeriodOptions Options);

    /// <summary>在调用者私有模型完成集合变更后保存准确选项, 不写磁盘或提交引擎.</summary>
    internal static void Write(TOM.Model model, ScaffoldPeriodOptions options)
    {
        ModelConfigurationOwnership.SetSection(model.Annotations, OptionsSection, JsonSerializer.SerializeToNode(new Stored(1, options)));
    }

    /// <summary>回读最近一次应用且仍可核验的设置; 无记录时从完整的统一生成集合推导.</summary>
    /// <param name="model">用于核验实际日期和度量绑定的模型.</param>
    /// <param name="verifiedOutputs">同一读取中已核验的实际期间输出, 省略时从模型读取.</param>
    /// <returns>仍可由实际生成定义验证的设置, 无可靠设置时返回 null, 其他基础度量的输出独立保留.</returns>
    internal static ScaffoldPeriodOptions? Read(TOM.Model model, ScaffoldPeriodMeasures.OwnedPeriod[]? verifiedOutputs = null)
    {
        try
        {
            var owned = verifiedOutputs ?? ScaffoldPeriodMeasures.ReadOwned(model);
            if (ModelConfigurationOwnership.ReadSection(model.Annotations, OptionsSection) is { } payload)
            {
                var stored = payload.Deserialize<Stored>();
                return stored is { SchemaVersion: 1, Options: not null } && Matches(model, stored.Options, owned, requireCompleteSet: false) ? stored.Options : null;
            }
            if (owned.Length == 0) return null;
            var bases = owned.Select(value => value.BaseMeasure).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
            var templates = owned.Select(value => value.TemplateId).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
            var first = owned[0];
            var suffix = "\\" + first.FolderLeaf;
            if (first.Measure.DisplayFolder?.EndsWith(suffix, StringComparison.Ordinal) != true) return null;
            var folder = first.Measure.DisplayFolder[..^suffix.Length];
            // 同一模板在不同基础度量上可使用不同格式. 按实际格式推导精度, 再由 Matches 核对每个角色的生成定义.
            var measures = owned.Select(value => value.Measure).ToLookup(measure => measure.FormatString?.EndsWith('%') == true);
            var numbers = Digits(measures[false]);
            var percents = Digits(measures[true], true);
            if (numbers < 0 || percents < 0) return null;
            ScaffoldPeriodOptions? result = null;
            foreach (var date in model.Tables.SelectMany(table => table.Columns).Where(column => column.DataType == TOM.DataType.DateTime))
            {
                var options = new ScaffoldPeriodOptions(date.Table.Name, date.Name, first.Measure.Table.Name, bases, templates, folder, numbers, percents);
                if (!Matches(model, options, owned, requireCompleteSet: true)) continue;
                if (result is not null) return null;
                result = options;
            }
            return result;
        }
        catch (Exception error) when (error is AppException or JsonException or ArgumentException)
        {
            // 读取不替用户修复归属或公式, 应用仍单独验证本次作用范围内的实际对象.
            return null;
        }
    }

    /// <summary>日期列改名后同步读取提示; 实际公式和归属仍须由调用方先安全更新, 下次读取重新完整证明.</summary>
    internal static void RenameDateBinding(TOM.Model model, string tableName, IReadOnlyDictionary<string, string> renames)
    {
        Stored? stored;
        try { stored = ModelConfigurationOwnership.ReadSection(model.Annotations, OptionsSection)?.Deserialize<Stored>(); }
        catch (JsonException) { return; }
        if (stored is { SchemaVersion: 1, Options: not null } && stored.Options.DateTable == tableName
            && renames.TryGetValue(stored.Options.DateColumn, out var next)) Write(model, stored.Options with { DateColumn = next });
    }

    /// <summary>核对最近记录中的期间定义供表单回填; 实际完整期间清单独立读取, 推导统一设置时要求全部定义一致.</summary>
    private static bool Matches(TOM.Model model, ScaffoldPeriodOptions options, ScaffoldPeriodMeasures.OwnedPeriod[] owned, bool requireCompleteSet)
    {
        if (options.BaseMeasures is null || options.Templates is null || options.BaseMeasures.Length > 200 || options.Templates.Length > 51
            || options.NumberDigits is < 0 or > 8 || options.PercentDigits is < 0 or > 8 || options.Templates.Any(id => !TemplateIds.Contains(id))
            || model.Tables.Find(options.DateTable)?.Columns.Find(options.DateColumn)?.DataType != TOM.DataType.DateTime
            || model.Tables.Find(options.MeasureTable) is null) return false;
        ModelNames.Validate(options.Folder);
        var all = model.Tables.SelectMany(table => table.Measures).ToDictionary(measure => measure.Name, StringComparer.OrdinalIgnoreCase);
        if (options.BaseMeasures.Any(name => !all.ContainsKey(name))) return false;
        var expected = options.BaseMeasures.SelectMany(basis => ScaffoldTimeIntelligence.Generate(basis, options, model.Tables.Select(table => table.Name))
            .Select(value => (Value: value, Base: basis))).ToArray();
        if (requireCompleteSet && expected.Length != owned.Length) return false;
        var byRole = owned.ToLookup(item => (item.BaseMeasure, item.TemplateId));
        return expected.All(value => byRole[(value.Base, value.Value.TemplateId)].Any(actual => actual.Measure.Table.Name == options.MeasureTable
            && Normalize(actual.Measure.Expression) == Normalize(value.Value.Expression) && actual.Measure.FormatString == value.Value.FormatString
            // 名称已按各自归属版本严格核验. 回读以实际角色、公式、格式和对应版本的目录为准.
            && actual.Measure.DisplayFolder == options.Folder + "\\" + actual.FolderLeaf));
    }

    /// <summary>旧对象只接受生成器支持的精度, 缺少该数值类别时使用默认2; 不猜测自定义格式.</summary>
    private static int Digits(IEnumerable<TOM.Measure> measures, bool percent = false)
    {
        var result = -1;
        foreach (var measure in measures)
        {
            var digits = Enumerable.Range(0, 9).FirstOrDefault(value => measure.FormatString == "#,0"
                + (value == 0 ? "" : "." + new string('0', value)) + (percent ? "%" : ""), -1);
            if (digits < 0 || result >= 0 && result != digits) return -1;
            result = digits;
        }
        return result < 0 ? 2 : result;
    }

    /// <summary>仅规范换行, 不忽略表达式词元和业务空白.</summary>
    private static string Normalize(string value) => value.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
}
