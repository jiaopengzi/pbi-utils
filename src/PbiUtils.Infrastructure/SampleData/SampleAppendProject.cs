// FilePath    : pbi-utils\src\PbiUtils.Infrastructure\SampleData\SampleAppendProject.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 核对追加目标的 PBIP 绑定及直接样例归属, 在同一隔离目录更新日期与资产指纹.

using Microsoft.AnalysisServices.Tabular.Extensions;
using PbiUtils.Application.SampleData;
using PbiUtils.Application.Code.PowerQuery;
using PbiUtils.Core;
using PbiUtils.Infrastructure.Calendar;
using PbiUtils.Infrastructure.Code.PowerQuery;
using PbiUtils.Infrastructure.Models.Configuration;
using PbiUtils.Infrastructure.Models.Pbip;
using PbiUtils.Infrastructure.Projects;
using PbiUtils.Infrastructure.SampleData.Model;
using PbiUtils.Infrastructure.Scaffolding;
using TOM = Microsoft.AnalysisServices.Tabular;

namespace PbiUtils.Infrastructure.SampleData;

/// <summary>只持有本轮 staging 中已验证的脚手架模型. 两棵子树由原示例发布事务统一复核、提交与回滚.</summary>
internal sealed class SampleAppendProject(TOM.Database database, string definition, ConfigurationOwnership ownership, TOM.Table? calendar) : IDisposable
{
    /// <summary>沿唯一 PBIP 的报表绑定找到真实模型. 纯 CSV 与独立 demo 继续使用其原有增量流程.</summary>
    /// <param name="stage">已经完整复制 data 与 pbip 的本轮隔离根.</param>
    /// <param name="root">实际选择的输出根, 用于核对脚手架的 M 根参数.</param>
    /// <param name="locale">本次追加使用的语言, 用于报告数据绑定和文件错误.</param>
    /// <param name="token">读取绑定和校验文件时响应取消.</param>
    /// <returns>由调用方释放的脚手架暂存模型. 不能同步的绑定、映射或被修改的资产在打开写入器前报错.</returns>
    internal static async Task<SampleAppendProject?> OpenAsync(string stage, string root, string locale, CancellationToken token)
    {
        if (Directory.EnumerateFiles(root, "*.pbip").Any()) throw Unsupported();
        var pbip = Path.Combine(stage, "pbip");
        if (!Directory.Exists(pbip)) return null;
        var entries = Directory.GetFiles(pbip, "*.pbip");
        if (entries.Length != 1) throw Unsupported();
        var snapshot = await new ProjectReader().ReadAsync(entries[0], token).ConfigureAwait(false);
        var descriptor = snapshot.Files.Single(file => Path.GetFileName(file.Path) == "definition.pbism");
        var modelRoot = Path.GetDirectoryName(Path.Combine(pbip, descriptor.Path))!;
        if (snapshot.ModelFormat != "TMDL") throw Unsupported();
        if (File.Exists(Path.Combine(modelRoot, ".pbi", "unappliedChanges.json")))
            throw new AppException("UNAPPLIED_CHANGES", "模型存在未应用的 Power Query 更改, 请先在 Desktop 中处理后再追加.", 3);
        var definition = Path.Combine(modelRoot, "definition");
        var database = TOM.TmdlSerializer.DeserializeDatabaseFromFolder(definition);
        var retained = false;
        try
        {
            var model = database.Model;
            var ownership = ModelConfigurationOwnership.ReadRoles(model);
            var parameter = model.Expressions.Find("PbiUtilsProjectRoot");
            if (parameter is null && Path.GetFileName(entries[0]) == "demo.pbip" && descriptor.Path == "demo.SemanticModel/definition.pbism"
                && ownership.Roles.Count == 1 && ownership.Roles.GetValueOrDefault("Calendar") == "calendar" && ownership.Assets.Count == 0
                && model.Expressions.Find("Path") is { Kind: TOM.ExpressionKind.M } dataPath && File.Exists(Path.Combine(pbip, SampleResources.CalendarPath)))
            {
                VerifyDemoFiles(model, dataPath, stage, root, locale, token);
                return null;
            }
            if (parameter is null || ownership.Retail || ownership.Roles.Values.Any(role => role == "sample-compatible" || ScaffoldDataWriter.RoleFiles.ContainsKey(role)))
                throw Unsupported();
            ModelConfigurationOwnership.Require(parameter, parameter.Annotations);
            if (!parameter.Expression.Equals(PowerQueryLiterals.Text(root) + " meta [IsParameterQuery=true, Type=\"Text\", IsParameterQueryRequired=true]", StringComparison.OrdinalIgnoreCase))
                throw new AppException("SAMPLE_PROJECT_BINDING", "当前模型的 PbiUtilsProjectRoot 未绑定所选目录, 请先在模型配置中核对工程根目录.", 3);
            foreach (var file in SampleTables.AllFiles)
            {
                var tableName = Path.GetFileNameWithoutExtension(file);
                if (ownership.Roles.GetValueOrDefault(tableName) != "sample-direct" || model.Tables.Find(tableName) is not { } table) throw Unsupported();
                ModelConfigurationOwnership.Require(table, table.Annotations);
                var relative = "data/" + file;
                var path = Path.Combine(stage, relative);
                if (!File.Exists(path) || ownership.Assets.GetValueOrDefault(relative) != ModelConfigurationOwnership.FileHash(path, token))
                    throw new AppException("CONFIGURATION_ASSET_CONFLICT", "示例 CSV 缺少生成归属、已被修改或删除, 未追加数据.", 3);
            }
            var calendars = ownership.Roles.Where(pair => pair.Value == "calendar").Select(pair => pair.Key).ToArray();
            if (calendars.Length > 1) throw Unsupported();
            var calendar = calendars.Length == 0 ? null : model.Tables.Find(calendars[0]) ?? throw Unsupported();
            if (calendar is not null) ScaffoldCalendarWriter.IsSelfContained(calendar);
            foreach (var relation in model.Relationships.OfType<TOM.SingleColumnRelationship>())
            {
                if (UntrackedDateBinding(relation.FromColumn, relation.ToColumn) || UntrackedDateBinding(relation.ToColumn, relation.FromColumn))
                    throw Unsupported();
            }
            retained = true;
            return new(database, definition, ownership, calendar);

            // 角色只标记工具生成的表, 用户可独立改变关系. 同时检查两个端点以识别反向绑定.
            bool UntrackedDateBinding(TOM.Column fact, TOM.Column other) =>
                fact.DataType == TOM.DataType.DateTime && ownership.Roles.GetValueOrDefault(fact.Table.Name) == "sample-direct"
                && ownership.Roles.GetValueOrDefault(other.Table.Name) != "sample-direct" && other.Table != calendar;
        }
        finally { if (!retained) database.Dispose(); }
    }

    /// <summary>核对独立报表的真实 Path 和查询/分区直接引用的 CSV. 仅读取本轮暂存文件, 不访问模型中指定的其他位置.</summary>
    /// <param name="model">实际报表绑定的 TOM 模型.</param>
    /// <param name="parameter">模型内的 M 文本目录参数.</param>
    /// <param name="stage">保存完整文件快照的本轮临时工程根.</param>
    /// <param name="root">用户选择的最终工程根, 用于路径核验与诊断.</param>
    /// <param name="locale">显示绑定和缺失文件详情的语言.</param>
    /// <param name="token">检查源表达式和文件时响应取消.</param>
    /// <exception cref="AppException">绑定不匹配、引用无法核实或文件缺失, 均在打开追加写入器前拒绝.</exception>
    private static void VerifyDemoFiles(TOM.Model model, TOM.NamedExpression parameter, string stage, string root, string locale, CancellationToken token)
    {
        var expected = Path.Combine(root, "data");
        var actual = PowerQueryFormatter.ReadTextParameter(parameter.Expression, token);
        if (actual is null || actual.Any(char.IsControl) || !Path.IsPathFullyQualified(actual))
            throw new AppException("SAMPLE_PROJECT_BINDING", locale == "en-us"
                ? $"The absolute directory in the report's Path parameter could not be verified. Select or bind the data directory {expected}."
                : $"无法核实报表 Path 的绝对目录. 请选择或绑定数据目录 {expected}.", 3);
        if (!string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(actual)), expected, StringComparison.OrdinalIgnoreCase))
            throw new AppException("SAMPLE_PROJECT_BINDING", locale == "en-us"
                ? $"The report's Path parameter points to {actual}. The selected data directory is {expected}. Check the binding before appending."
                : $"报表 Path 绑定的数据目录为 {actual}, 本次选择的数据目录为 {expected}. 请核对后再追加.", 3);

        // 事实、目标及生成和汇总使用的维表须与报表读取同一文件, 排除同目录旧快照. 区县不参与这条关系链.
        var queryNames = model.Expressions.Select(item => item.Name).Concat(model.Tables.Select(item => item.Name)).ToHashSet(StringComparer.Ordinal);
        foreach (var file in new[] { SampleTables.FileInventory, SampleTables.FileOrder, SampleTables.FileOrderItem, SampleTables.FileSaleTarget,
            SampleTables.FileProduct, SampleTables.FileStore, SampleTables.FileCustomer,
            SampleTables.FileCity, SampleTables.FileProvince, SampleTables.FileRegion })
            VerifyAppendPartition(model, parameter.Name, file, queryNames, locale, token);

        var queries = model.Expressions.Where(item => item.Kind == TOM.ExpressionKind.M && item != parameter).Select(item => item.Expression)
            .Concat(model.Tables.SelectMany(table => table.Partitions).Select(partition => partition.Source).OfType<TOM.MPartitionSource>().Select(source => source.Expression));
        var missing = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var query in queries)
        {
            var references = PowerQueryFormatter.ReadDirectFileReferences(query, parameter.Name, null, token) ?? throw UnknownFileBinding();
            foreach (var suffix in references)
            {
                if (suffix.Length < 2 || suffix[0] is not ('\\' or '/')) throw UnknownFileBinding();
                var file = suffix[1..];
                if (!file.EndsWith(".csv", StringComparison.OrdinalIgnoreCase) || file.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
                    || SampleOutputDirectory.IsDeviceName(file)) throw UnknownFileBinding();
                if (!File.Exists(Path.Combine(stage, "data", file))) missing.Add(file);
            }
        }
        if (missing.Count > 0)
            throw new AppException("SAMPLE_REPORT_CSV_MISSING", locale == "en-us"
                ? $"The report references missing CSV files: {string.Join(", ", missing)}. Restore them before appending."
                : $"报表引用的 CSV 缺失: {string.Join(", ", missing)}. 请恢复文件后再追加.", 3);
    }

    /// <summary>验证独立示例待写或校验关系的表有唯一导入分区, 且其直接文件引用明确绑定当前 CSV. 无法核实时报告表、分区和文件.</summary>
    /// <param name="model">报表实际绑定的模型.</param>
    /// <param name="parameter">已验证指向所选 data 目录的参数名.</param>
    /// <param name="file">追加实际读取或写入的标准 CSV 文件名.</param>
    /// <param name="queryNames">当前模型的查询名称, 用于排除遮蔽内置 M 函数的绑定.</param>
    /// <param name="locale">绑定诊断的语言.</param>
    /// <param name="token">读取分区 M 引用时响应取消.</param>
    /// <exception cref="AppException">分区缺失、来源不明确或实际文件与写入目标不同.</exception>
    private static void VerifyAppendPartition(TOM.Model model, string parameter, string file, IReadOnlySet<string> queryNames, string locale, CancellationToken token)
    {
        var tableName = Path.GetFileNameWithoutExtension(file);
        var table = model.Tables.Find(tableName);
        if (table?.Partitions.Count != 1)
        {
            var names = table is null || table.Partitions.Count == 0 ? "[]" : string.Join(", ", table.Partitions.Select(item => item.Name));
            throw new AppException("SAMPLE_PROJECT_BINDING", locale == "en-us"
                ? $"Table {tableName} requires one import partition bound to {file}. Found partitions: {names}."
                : $"表 {tableName} 需要一个直接读取 {file} 的导入分区. 实际分区: {names}.", 3);
        }

        var partition = table.Partitions[0];
        var references = partition.Source is TOM.MPartitionSource source
            ? PowerQueryFormatter.ReadDirectFileReferences(source.Expression, parameter, queryNames, token) : null;
        var mode = partition.Mode == TOM.ModeType.Default ? model.DefaultMode : partition.Mode;
        if (mode == TOM.ModeType.Import && references is { Count: 1 } && references[0].Length > 1
            && references[0][0] is '/' or '\\' && references[0][1..].Equals(file, StringComparison.OrdinalIgnoreCase)) return;

        var actual = references is { Count: > 0 } ? string.Join(", ", references) : locale == "en-us" ? "(unverified)" : "(无法核实)";
        throw new AppException("SAMPLE_PROJECT_BINDING", locale == "en-us"
            ? $"Table {tableName}, partition {partition.Name}: actual file binding {actual}. Expected an import partition reading {file}."
            : $"表 {tableName} 的分区 {partition.Name} 实际文件绑定为 {actual}. 预期导入分区读取 {file}.", 3);
    }

    /// <summary>以新事实的真实日期扩展已绑定日历, 更新十一张已验证 CSV 的摘要, 并逐对象回读验证.</summary>
    /// <param name="stage">与模型共用事务的隔离工程根.</param>
    /// <param name="options">本轮已核验的增量选项.</param>
    /// <param name="storage">包含新旧记录的完整暂存表.</param>
    /// <param name="token">准备和回读期间响应取消, 失败时原工程保留.</param>
    /// <returns>实际改变且已经回读验证的原有文件, 路径相对本轮 staging. 发布只替换这些资产.</returns>
    internal List<FileChange> Update(string stage, SampleDataOptions options, SampleCsvStorage storage, CancellationToken token)
    {
        var write = new HashSet<string>(StringComparer.Ordinal);
        var changed = new List<FileChange>();
        if (calendar is not null)
        {
            var years = ScaffoldCalendarWriter.ExpandForSample(calendar, options, null, storage, token);
            if (ScaffoldCalendarWriter.SetSampleYears(calendar, years.StartYear, years.EndYear, true, token))
                write.Add("tables/" + calendar.Name);
        }
        foreach (var file in SampleTables.AllFiles)
        {
            var relative = "data/" + file;
            var hash = ModelConfigurationOwnership.FileHash(Path.Combine(stage, relative), token);
            if (ownership.Assets[relative] == hash) continue;
            changed.Add(new(relative, ownership.Assets[relative], hash));
            ownership.Assets[relative] = hash;
        }
        if (changed.Count > 0)
        {
            ModelConfigurationOwnership.SetRoles(database.Model, ownership);
            write.Add("model");
        }
        foreach (var document in database.ToTmdl())
        {
            token.ThrowIfCancellationRequested();
            var path = ScaffoldModelFiles.Inside(definition, document.LogicalPath);
            if (!write.Remove(Path.GetRelativePath(definition, path).Replace('\\', '/'))) continue;
            var destination = path + ".tmdl";
            // SDK 文档须对应已经加载的模型文件; 非标准拆分不创建猜测的替代路径.
            if (!File.Exists(destination)) throw Unsupported();
            var before = ModelConfigurationOwnership.FileHash(destination, token);
            using (var stream = File.Create(destination)) document.WriteTo(stream);
            changed.Add(new(Path.GetRelativePath(stage, destination), before, ModelConfigurationOwnership.FileHash(destination, token)));
        }
        if (write.Count != 0) throw Unsupported();
        using var actual = TOM.TmdlSerializer.DeserializeDatabaseFromFolder(definition);
        if (ModelConfigurationReadback.Fingerprint(database) != ModelConfigurationReadback.Fingerprint(actual))
            throw new AppException("SAMPLE_MODEL_VERIFY", "追加后的模型日历或配置归属回读不一致, 已保留原工程.", 4);
        return changed;
    }

    /// <summary>独立报表目录或文件名不能从直接 M 绑定核实时, 向调用方说明支持的来源.</summary>
    private static AppException UnknownFileBinding() => new("SAMPLE_PROJECT_BINDING", "无法核实示例报表引用的文件. 请核对查询与分区是否直接使用 Path 及其 data 目录内的 CSV 文件名.", 3);

    /// <summary>未核实的资产映射需要由模型配置入口整体处理.</summary>
    private static AppException Unsupported() => new("SAMPLE_PROJECT_UNSUPPORTED", "示例追加需要唯一的本地 PBIP、直接绑定十一张 CSV 的 TMDL 模型及可核验的日期角色. 请在该模型的配置中处理自定义映射.", 3);

    /// <summary>释放本轮私有模型, 不建立 Desktop 引擎连接.</summary>
    public void Dispose() => database.Dispose();
}
