// FilePath    : pbi-utils\src\PbiUtils.Infrastructure\Calendar\ScaffoldCalendarWriter.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 以日期语义而非旧编号映射离线日历, 保留既有关系与计算引用.

using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using PbiUtils.Application.Scaffolding;
using PbiUtils.Core;
using PbiUtils.Application.SampleData;
using PbiUtils.Infrastructure.SampleData;
using TOM = Microsoft.AnalysisServices.Tabular;

using PbiUtils.Infrastructure.Models.Configuration;
using PbiUtils.Infrastructure.Input;
using PbiUtils.Infrastructure.SampleData.Model;

using PbiUtils.Infrastructure.Models;

using PbiUtils.Application.Calendar;
using PbiUtils.Application.Models.Configuration;

namespace PbiUtils.Infrastructure.Calendar;

/// <summary>现有表保留兼容列, 不破坏报表和 CalendarMirror 的既有字段引用.</summary>
internal static partial class ScaffoldCalendarWriter
{
    internal const string OptionsSection = "Calendar";
    private sealed record CalendarMapping(string Name, string SourceColumn, string Field);
    private sealed record CalendarDocument(int SchemaVersion, ScaffoldCalendarOptions Options, string? StorageMode = null,
        string? GeneratorVersion = null, string? ResourceVersion = null, CalendarMapping[]? Columns = null,
        ModelConfigurationCalendarFunction? Function = null);

    /// <summary>判断表是否声明日期配置. 损坏的归属记录仍交给严格回读处理.</summary>
    /// <param name="table">需要检查的模型表.</param>
    /// <returns>表已声明日期配置或共享注解无法验证时为 true.</returns>
    internal static bool HasOptions(TOM.Table table) => ModelConfigurationOwnership.HasSection(table.Annotations, OptionsSection);

    /// <summary>选项和实际列映射由完整对象归属保护; 未知版本不推断为已停用CSV.</summary>
    private static CalendarDocument ReadDocument(TOM.Table table)
    {
        try
        {
            var json = ModelConfigurationOwnership.ReadSection(table.Annotations, OptionsSection)?.ToJsonString() ?? "null";
            using var parsed = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 16 });
            JsonInputValidation.RejectDuplicates(parsed.RootElement);
            var document = parsed.RootElement.Deserialize<CalendarDocument>();
            if (document is null || document.SchemaVersion != 3 || document.Options is null || document.Options.TableName != table.Name) throw new JsonException();
            var properties = parsed.RootElement.EnumerateObject().Select(value => value.Name).ToArray();
            string[] allowed = ["SchemaVersion", "Options", "StorageMode", "GeneratorVersion", "ResourceVersion", "Columns", "Function"];
            if (properties.Length != allowed.Length || !properties.ToHashSet(StringComparer.Ordinal).SetEquals(allowed)) throw new JsonException();
            if (document.StorageMode != "function-m"
                || document.GeneratorVersion != ScaffoldCalendarM.FunctionGeneratorVersion
                || document.ResourceVersion != ScaffoldCalendar.LunarResourceVersion || document.Columns is null) throw new JsonException();
            var storedOptions = parsed.RootElement.GetProperty("Options");
            var previousOverrides = PreviousOverrides(storedOptions);
            var previous = previousOverrides is not null
                || document.Options.Fields?.Contains(CalendarColumnPlanner.RetiredHoliday, StringComparer.Ordinal) == true
                || document.Columns.Any(value => value?.Field == CalendarColumnPlanner.RetiredHoliday);
            // 仅在整张表与原函数/调用均通过归属和指纹核验后, 接受旧方案的已知形状.
            if (previous) ModelConfigurationOwnership.Require(table, table.Annotations);
            VerifyFunction(table, document);
            var options = ReadStoredOptions(storedOptions, document, previous, previousOverrides);
            ScaffoldCalendar.ValidateOptions(options);
            var columns = table.Columns.OfType<TOM.DataColumn>().ToArray();
            if (document.Columns.Length != columns.Length || document.Columns.Any(value => value is null)
                || document.Columns.Select(value => value.Name).Distinct(StringComparer.Ordinal).Count() != columns.Length
                || document.Columns.Any(value => columns.SingleOrDefault(column => column.Name == value.Name) is not { } column
                    || column.SourceColumn != value.SourceColumn
                    || column.DataType.ToString() != (value.Field == CalendarColumnPlanner.RetiredHoliday ? "String" : ScaffoldCalendarFields.Get(value.Field).DataType))) throw new JsonException();
            ScaffoldCalendar.ValidateOptions(options, document.Columns.Where(value => value.Field != CalendarColumnPlanner.RetiredHoliday)
                .Select(value => ScaffoldCalendarFields.Get(value.Field)).ToArray());
            return document with { Options = options };
        }
        catch (JsonException) { throw new AppException("CONFIGURATION_CALENDAR_OPTIONS_REQUIRED", "已有日期表缺少可验证的生成选项, 请先明确配置日期范围", 3); }
    }

    /// <summary>只回读工具记录的选项, 不从任意M推导更新权限.</summary>
    internal static ScaffoldCalendarOptions ReadOptions(TOM.Table table) => ReadDocument(table).Options;

    /// <summary>从已核验归属的表读取展示选项、实际名称到语义的映射及函数名. 生成记录不一致时抛出业务错误.</summary>
    /// <param name="table">调用方已核验完整归属的模型日期表.</param>
    /// <returns>同一次验证得到的选项、实际列映射和已绑定函数名.</returns>
    internal static (ScaffoldCalendarOptions Options, Dictionary<string, string> Fields, string FunctionName) ReadConfiguration(TOM.Table table)
    {
        var document = ReadDocument(table);
        return (document.Options, document.Columns!.ToDictionary(column => column.Name, column => column.Field, StringComparer.Ordinal), document.Function!.FunctionName);
    }

    /// <summary>按独立示例请求调整年份, 保留已有字段、分区、函数定义及其余选项.</summary>
    /// <param name="table">本轮暂存模型的示例日期表, 归属或函数绑定改变时拒绝更新.</param>
    /// <param name="start">请求开始年份.</param>
    /// <param name="end">请求结束年份.</param>
    /// <param name="expandOnly">增量保留已有范围, 全量使用请求范围.</param>
    /// <param name="token">编译调用时使用的取消令牌.</param>
    /// <returns>是否需要写回日期表文档. 超出实际字段的年份范围时抛出业务错误.</returns>
    internal static bool SetSampleYears(TOM.Table table, int start, int end, bool expandOnly, CancellationToken token)
    {
        ModelConfigurationOwnership.Require(table, table.Annotations);
        var document = ReadDocument(table);
        var options = document.Options with
        {
            StartYear = expandOnly ? Math.Min(start, document.Options.StartYear) : start,
            EndYear = expandOnly ? Math.Max(end, document.Options.EndYear) : end
        };
        if (options == document.Options) return false;
        var binding = document.Function!;
        var mapping = document.Columns!.Select(column => new ScaffoldCalendarColumn(column.SourceColumn, column.Field)).ToArray();
        var program = ScaffoldCalendarM.Compile(options, mapping, binding.Locale, binding.FunctionName, token);
        ((TOM.MPartitionSource)table.Partitions[0].Source).Expression = program.InvocationExpression;
        ModelConfigurationOwnership.SetSection(table.Annotations, OptionsSection, JsonSerializer.SerializeToNode(document with
        {
            Options = options,
            Function = binding with { InvocationHash = CalendarProgramPlanner.CodeHash(program.InvocationExpression) }
        }));
        ModelConfigurationOwnership.Mark(table, table.Annotations);
        return true;
    }

    /// <summary>完整归属、当前 schema3 与函数绑定都有效才接受日期定义.</summary>
    internal static bool IsSelfContained(TOM.Table table)
    {
        ModelConfigurationOwnership.Require(table, table.Annotations);
        _ = ReadDocument(table);
        return true;
    }

    /// <summary>读取真实列到语义的映射, 历史错号只按固定后缀解释.</summary>
    internal static IReadOnlyList<ScaffoldCalendarColumn> ReadMapping(TOM.Table table)
    {
        var document = HasOptions(table) ? ReadDocument(table) : null;
        return table.Columns.OfType<TOM.DataColumn>().Select(column => new ScaffoldCalendarColumn(column.SourceColumn,
            document?.Columns?.Single(value => value.Name == column.Name).Field ?? Semantic(column.Name))).ToArray();
    }

    /// <summary>从真实表读取模型名和源列; 供冻结摘要及候选回核共用.</summary>
    internal static ModelConfigurationCalendarOutput CaptureOutput(TOM.Table table, IReadOnlySet<string> priorNames)
    {
        var mapping = ReadMapping(table).ToDictionary(value => value.Name, value => value.Field, StringComparer.Ordinal);
        return new(table.Name, table.Columns.OfType<TOM.DataColumn>().Select(column =>
            new ModelConfigurationCalendarColumn(column.Name, column.SourceColumn, mapping[column.SourceColumn], !priorNames.Contains(column.Name))).ToArray(), FunctionBinding(table));
    }

    /// <summary>持续配置与创建共享事实日期及目标月末规则, 只扩展范围而保留原类型与工作日覆盖.</summary>
    /// <param name="table">归属已核实的现有日期表.</param>
    /// <param name="sampleOptions">本轮真实示例日期选项, 不需要创建请求.</param>
    /// <param name="selectedCalendar">可选明确日期配置, 仅同一目标时约束事实覆盖范围.</param>
    /// <param name="storage">本轮准备阶段生成的真实示例数据.</param>
    /// <param name="token">逐行核查事实日期时的取消令牌.</param>
    /// <returns>保留其他生成选项并扩展至完整事实年份的日期配置.</returns>
    /// <exception cref="AppException">日期生成归属或明确日期范围无效.</exception>
    internal static ScaffoldCalendarOptions ExpandForSample(TOM.Table table, SampleDataOptions sampleOptions,
        ScaffoldCalendarOptions? selectedCalendar, SampleCsvStorage storage, CancellationToken token)
    {
        var options = ReadOptions(table);
        var (start, end) = DefaultYears(table, selectedCalendar, sampleOptions, storage, token);
        return options with { StartYear = start, EndYear = end };
    }
    /// <summary>生成内置日期角色与明确选择的独立日期表, 不猜测用户模板角色.</summary>
    /// <param name="model">本轮调用方拥有的完整模型.</param>
    /// <param name="calendar">明确选择的日期配置, null 保留已有模板日期角色.</param>
    /// <param name="sampleOptions">可选事实日期范围, 不隐式生成或刷新数据.</param>
    /// <param name="locale">生成代码使用的已验证语言.</param>
    /// <param name="builtin">调用方已核实的内置资源身份.</param>
    /// <param name="stage">调用方拥有的创建 staging 目录.</param>
    /// <param name="results">调用方聚合的生成结果, 不表示真实刷新成功.</param>
    /// <param name="warnings">调用方聚合的生成提示.</param>
    /// <param name="token">编译及事实日期核查中的取消令牌.</param>
    /// <param name="sample">本轮可选示例数据, 与调用方同一预算和生命周期绑定.</param>
    /// <param name="explicitCalendarRole">模板显式声明的日期角色, 不按近似名称猜测.</param>
    /// <exception cref="AppException">日期映射、目标名称或生成规则冲突时拒绝.</exception>
    internal static void Apply(TOM.Model model, ScaffoldCalendarOptions? calendar, SampleDataOptions? sampleOptions, string locale, bool builtin, string stage,
        List<ScaffoldTableResult> results, List<string> warnings, CancellationToken token, SampleCsvStorage? sample = null,
        string? explicitCalendarRole = null)
    {
        TOM.Table? existing = builtin ? model.Tables.Find("Calendar") : explicitCalendarRole is null ? null : model.Tables.Find(explicitCalendarRole);
        if (existing is not null)
        {
            var selected = calendar?.TableName == existing.Name ? calendar : null;
            var (Start, End) = DefaultYears(existing, calendar, sampleOptions, sample, token);
            // 复用已生成的工程时仅扩展年份, 保持字段选集及编号与原关系、计算组的实际引用一致.
            var options = selected ?? (HasOptions(existing)
                ? ReadOptions(existing) with { StartYear = Start, EndYear = End }
                : new ScaffoldCalendarOptions("full", Start, End, existing.Name));
            if (builtin && selected is not null) ScaffoldTemplateCalendarShape.Apply(model, existing, selected, model.Tables.ContainsName("CalendarMirror"));
            Write(existing, options, selected is not null, stage, results, warnings, token, locale);
        }
        if (calendar is { } requested && requested.TableName != existing?.Name)
        {
            if (model.Tables.ContainsName(requested.TableName)) throw new AppException("SCAFFOLD_OBJECT_CONFLICT", "日期表名称与模板对象冲突", 2);
            var table = new TOM.Table { Name = requested.TableName, DataCategory = "Time" };
            model.Tables.Add(table);
            Write(table, requested, true, stage, results, warnings, token, locale);
        }
    }

    /// <summary>内置默认范围来自源角色, 选模拟时范围扩展至完整事实年份.</summary>
    /// <param name="table">已有模板或生成日期表.</param>
    /// <param name="calendar">可选本轮日期配置, 仅对应当前表时约束范围.</param>
    /// <param name="sampleOptions">可选示例事实日期, 不代替实际 CSV 最早和最晚日期.</param>
    /// <param name="storage">可选真实示例存储, 按行核查事实日期和目标有效起止日期.</param>
    /// <param name="token">逐行核查中的取消令牌.</param>
    /// <returns>模板已有年份与本轮完整事实日期的最小覆盖范围.</returns>
    /// <exception cref="AppException">无法证明已有年份或明确选择未覆盖事实日期时拒绝.</exception>
    private static (int Start, int End) DefaultYears(TOM.Table table, ScaffoldCalendarOptions? calendar,
        SampleDataOptions? sampleOptions, SampleCsvStorage? storage, CancellationToken token)
    {
        var expression = (table.Partitions[0].Source as TOM.MPartitionSource)?.Expression ?? "";
        var match = MyRegex().Match(expression);
        var recorded = HasOptions(table) ? ReadOptions(table) : null;
        if (recorded is null && !match.Success && calendar?.TableName != table.Name) throw new AppException("SCAFFOLD_CALENDAR_MAPPING", "模板日期角色没有明确年份", 2);
        var start = recorded?.StartYear ?? (match.Success ? int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture) : calendar!.StartYear);
        var end = recorded?.EndYear ?? (match.Success ? int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture) : calendar!.EndYear);
        if (sampleOptions is { } sample)
        {
            var (first, last) = SampleDateRange(sample, storage, skipMissing: false, token);
            start = Math.Min(start, first.Year);
            end = Math.Max(end, last.Year);
            if (calendar is { } selected && selected.TableName == table.Name && (selected.StartYear > first.Year || selected.EndYear < last.Year))
                throw new AppException("SCAFFOLD_CALENDAR_COVERAGE", "日期表范围未覆盖模拟事实日期, 请调整年份", 2);
        }
        return (start, end);
    }

    /// <summary>从请求及暂存 CSV 读取实际事实日期边界, 包括非活动关系使用的送货日期.</summary>
    /// <param name="sample">本轮请求范围, 没有事实时仍覆盖该区间.</param>
    /// <param name="storage">可选的暂存事实表; 已移除且模型未引用的表无需扫描.</param>
    /// <param name="skipMissing">独立报表已核验实际引用后允许跳过未引用的缺表; 脚手架要求完整事实.</param>
    /// <param name="token">每条事实记录之间响应取消.</param>
    /// <returns>覆盖全部事实的首末日期. 无效的日期或 CSV 不能发布.</returns>
    internal static (DateOnly First, DateOnly Last) SampleDateRange(SampleDataOptions sample, SampleCsvStorage? storage, bool skipMissing, CancellationToken token)
    {
        var (first, last) = sample.Validate();
        if (storage is not null)
        {
            // 日期角色包括非活动送货关系, 不把生日等普通日期字段纳入事实覆盖.
            foreach (var (file, columns) in new (string File, int[] Columns)[] { (SampleTables.FileOrder, [3, 4]), (SampleTables.FileInventory, [4]), (SampleTables.FileCustomer, [5]), (SampleTables.FileSaleTarget, [5, 6]) })
            {
                if (skipMissing && !storage.Exists(file)) continue;
                foreach (var row in storage.Read(file))
                {
                    token.ThrowIfCancellationRequested();
                    foreach (var column in columns)
                    {
                        if (row[column].Length == 0) continue;
                        // 与追加历史校验一致, 接受日期两侧空白, 避免通过校验后在扩展日历时解析失败.
                        var date = DateOnly.ParseExact(row[column].Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture);
                        if (date < first) first = date;
                        if (date > last) last = date;
                    }
                }
            }
        }
        return (first, last);
    }

    /// <summary>编译 M 并更新日期表; 显式替换按本次配置生成字段并核实关系列, 映射或归属失败抛错.</summary>
    internal static void Write(TOM.Table table, ScaffoldCalendarOptions options, bool addSelected, string? stage,
        List<ScaffoldTableResult> results, List<string> warnings, CancellationToken token, string? locale = null, CalendarTableReplacement? replacement = null,
        CalendarRelationshipResolution[]? calendarRelationships = null)
    {
        token.ThrowIfCancellationRequested();
        if (options.TableName != table.Name) throw new AppException("SCAFFOLD_CALENDAR_MAPPING", "日期目标名称与实际表不一致", 2);
        CalendarProgramPlanner.RequireTableName(table.Model ?? throw new AppException("SCAFFOLD_CALENDAR_MAPPING", "日期表必须属于当前模型", 2), table.Name);
        var binding = replacement is null ? FunctionBinding(table) : replacement.Binding;
        CalendarProgramPlanner.RequireName(table.Model!, ScaffoldCalendarM.FunctionName, table, binding);
        CalendarProgramPlanner.RequireSingleBinding(table.Model!, table, binding, token);
        var prior = table.Columns.OfType<TOM.DataColumn>().ToArray();
        IReadOnlyList<ModelConfigurationCalendarColumn> priorMapping = replacement is not null ? [replacement.Key] : CaptureOutput(table, new HashSet<string>(StringComparer.Ordinal)).Columns;
        IReadOnlySet<string>? required = null;
        if (replacement is null && addSelected && HasOptions(table))
        {
            ModelConfigurationOwnership.Require(table, table.Annotations);
            required = CalendarColumnProtection.RequiredFields(table);
        }
        var planned = CalendarColumnPlanner.PlanColumns(options, priorMapping, addSelected, required);
        var mirror = required is null ? null : CalendarGeneratedMirror.Find(table);
        var rename = required is null ? null : CalendarColumnRename.Prepare(table, options, priorMapping, planned, token);
        if (required is not null) CalendarGeneratedLinguisticMetadata.Apply(table, priorMapping, planned);
        rename?.Apply();
        Action? rebind = null;
        if (replacement is not null)
        {
            rebind = CalendarRelationshipChanges.Inspect(table, planned, options).Prepare(calendarRelationships, locale ?? "zh-cn");
            if (calendarRelationships is not null)
            {
                options = CalendarColumnPlanner.IncludeRelationshipFields(options, calendarRelationships);
                planned = CalendarColumnPlanner.PlanColumns(options, priorMapping, addSelected, required);
            }
        }
        var selected = ScaffoldCalendarFields.Resolve(options);
        var names = planned.Select(column => column.Name).ToHashSet(StringComparer.Ordinal);
        var removed = replacement is not null ? CalendarRelationshipChanges.RemovedColumns(table, planned)
            : [.. prior.Where(column => !names.Contains(column.Name))];
        // 生成排序只在辅助列同时输出时有效; 先解除指向待删除列的引用, 避免 TOM 留下已移除对象.
        foreach (var column in table.Columns.OfType<TOM.DataColumn>().Where(column => column.SortByColumn is not null && removed.Contains(column.SortByColumn))) column.SortByColumn = null;
        foreach (var column in removed) table.Columns.Remove(column);
        foreach (var item in planned)
        {
            // 同名同类型的导入列原位更新, 保留模型关系端点及 lineage.
            if (table.Columns.Find(item.Name) is TOM.DataColumn existing)
            {
                if (replacement is not null && existing.Name != item.Name) existing.Name = item.Name;
                if (replacement is not null && item.Field != "Dates" && existing.IsKey) existing.IsKey = false;
                existing.SourceColumn = item.SourceColumn;
                continue;
            }
            if (!item.Added || table.Columns.ContainsName(item.Name))
                throw new AppException("SCAFFOLD_COLUMN_TYPE_MISMATCH", "日期字段与已有对象冲突", 2);
            table.Columns.Add(new TOM.DataColumn { Name = item.Name, SourceColumn = item.SourceColumn, DataType = Enum.Parse<TOM.DataType>(ScaffoldCalendarFields.Get(item.Field).DataType) });
        }
        rebind?.Invoke();
        var mapping = planned.Select(value => new CalendarMapping(value.Name, value.SourceColumn, value.Field)).ToList();
        if (prior.Length == 0) table.Columns[mapping.First(value => value.Field == "Dates").Name].IsKey = true;
        if (replacement is not null)
        {
            table.Columns[replacement.Key.Name].IsKey = true;
            table.DataCategory = "Time";
        }
        if (mapping.Any(item => !selected.Any(value => value.Field == item.Field)))
            warnings.Add($"{table.Name}: 为保留现有关系和报表引用, 保留必要兼容列");
        var normalized = options with
        {
            Fields = [.. selected.Select(column => column.Field)],
            Workdays = ScaffoldCalendar.ValidateWorkdays(options.Workdays),
            Overrides = [.. (options.Overrides ?? []).OrderBy(value => value.Date, StringComparer.Ordinal)]
        };
        if (mapping.Any(value => table.Columns[value.Name].DataType.ToString() != ScaffoldCalendarFields.Get(value.Field).DataType))
            throw new AppException("SCAFFOLD_COLUMN_TYPE_MISMATCH", "日期已有字段与语义类型不一致", 2);
        var program = ScaffoldCalendarM.Compile(normalized, mapping.Select(value => new ScaffoldCalendarColumn(value.SourceColumn, value.Field)).ToArray(),
            locale ?? binding?.Locale ?? "zh-cn", cancellationToken: token);
        WriteFunction(table, program, binding);
        ModelImportPartition.Set(table, program.InvocationExpression, nativeDate: true);
        var applyFieldOrder = replacement is not null || addSelected && (options.NumberedColumns == true
            || mapping.Any(item => item.Field == "Description" || item.Field.EndsWith("Short", StringComparison.Ordinal)));
        if (applyFieldOrder)
        {
            // 记录显示顺序而不移除现有 TOM 列对象, 保留 lineage、引用及冻结映射顺序.
            var ordinal = 1;
            foreach (var item in mapping.OrderBy(item => ScaffoldCalendarFields.OutputOrder(item.Field)))
                table.Columns[item.Name].DisplayOrdinal = ordinal++;
        }
        foreach (var item in mapping)
        {
            var column = table.Columns[item.Name];
            if (replacement?.Key.Name == column.Name) continue;
            ApplyYearFormat(column, item.Field);
            // 英文年月标签跨百年重复, 不能绑定多个不同的完整年月排序键.
            var sortField = item.Field == "YearMonthUS" && options.EndYear - options.StartYear >= 100 ? null : ScaffoldCalendarFields.Get(item.Field).SortBy;
            var sort = sortField is null ? null : mapping.FirstOrDefault(value => value.Field == sortField);
            // 仅存在明确辅助字段时绑定; 首字母标签不设置无效排序.
            column.SortByColumn = sort is null ? null : table.Columns[sort.Name];
        }
        CalendarGeneratedMirror.Apply(table, mirror, planned, applyFieldOrder, rename?.Renames);
        ModelConfigurationOwnership.SetSection(table.Annotations, OptionsSection, JsonSerializer.SerializeToNode(new CalendarDocument(3, normalized,
            "function-m", ScaffoldCalendarM.FunctionGeneratorVersion, ScaffoldCalendar.LunarResourceVersion, [.. mapping], CalendarProgramPlanner.Capture(program))),
            replaceInvalid: replacement is not null);
        rename?.Complete();
        if (stage is not null) results.Add(new(table.Name, new DateOnly(options.EndYear, 12, 31).DayNumber - new DateOnly(options.StartYear, 1, 1).DayNumber + 1, 0, "populated"));
    }
    /// <summary>缩写的年份及复合整数补齐显示位数, 完整年份字段保留原来格式.</summary>
    /// <param name="column">由当前模型候选拥有的日期表或其镜像列.</param>
    /// <param name="field">完整映射已核验的字段语义.</param>
    internal static void ApplyYearFormat(TOM.Column column, string field)
    {
        var format = field switch
        {
            "YearShort" or "LunarYearShort" => "00",
            "YearMonthShort" or "YearQuarterShort" => "0000",
            _ => null
        };
        if (format is not null) column.FormatString = format;
    }

    /// <summary>旧列编号并不可靠, 仅使用固定定义的语义部分.</summary>
    internal static string Semantic(string name) => name switch
    {
        "日期" => "Dates",
        "天" => "Day",
        "月份" => "MonthM",
        "年月" => "YearMonthM",
        "年" => "FY00",
        _ => name.StartsWith('C') && name.IndexOf('_') is var index && index > 0 ? name[(index + 1)..] : name
    };
    [GeneratedRegex(@"fxCalendar\(\s*(\d{4})\s*,\s*(\d{4})", RegexOptions.CultureInvariant)]
    private static partial Regex MyRegex();
}
