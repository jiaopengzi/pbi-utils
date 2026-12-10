// FilePath    : pbi-utils\src\PbiUtils.Infrastructure\SampleData\SampleDataAdapter.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 隔离生成, 安全目录复核, 基线冲突检测与两目录发布恢复.

using PbiUtils.Application.Logging;
using System.Collections.Concurrent;
using System.Globalization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using PbiUtils.Application;
using PbiUtils.Application.SampleData;
using PbiUtils.Core;
using PbiUtils.Infrastructure.Calendar;

using static PbiUtils.Infrastructure.SampleData.SampleOutputDirectory;
using static PbiUtils.Infrastructure.SampleData.SampleDataPublication;

namespace PbiUtils.Infrastructure.SampleData;

/// <summary>完整上游数据与模板的外部适配器, 不调用 Go, Desktop 或远程服务.</summary>
public sealed class SampleDataAdapter(ILogger<SampleDataAdapter>? logger = null) : ISampleDataAdapter
{
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> Gates = new(StringComparer.OrdinalIgnoreCase);
    private readonly ILogger logger = logger ?? NullLogger<SampleDataAdapter>.Instance;

    /// <summary>轻量选择检查不解析 CSV, 让损坏数据仍可在明确覆盖后重新生成.</summary>
    public Task<SampleDataState> SelectAsync(string outputPath, CancellationToken cancellationToken) =>
        ExecuteAsync(outputPath, root =>
        {
            var storage = new SampleCsvStorage(Path.Combine(root, "data"));
            // 选择状态保守认定任何已知产物都需要覆盖确认, 包括基础表缺失的目录.
            return new SampleDataState(root, SampleTables.AllFiles.Any(storage.Exists) || Directory.Exists(Path.Combine(root, "pbip")), null, []);
        }, cancellationToken);

    /// <inheritdoc/>
    public Task<string> SelectVerificationDirectoryAsync(string outputPath, CancellationToken cancellationToken) =>
        ExecuteAsync(outputPath, root => root, cancellationToken, ValidateRoot);

    /// <summary>在后台读取实际 CSV 统计, 同一目录的管理操作串行.</summary>
    public Task<SampleDataState> InspectAsync(string outputPath, CancellationToken cancellationToken) =>
        ExecuteAsync(outputPath, root => Inspect(root, root, cancellationToken), cancellationToken);

    /// <inheritdoc/>
    public Task<TimeIntelligenceSampleResult> VerifyTimeIntelligenceAsync(string outputPath, Action? beginCommit, CancellationToken cancellationToken) =>
        ExecuteAsync(outputPath, root =>
        {
            const string project = "TimeIntelligence";
            const string entry = project + ".pbip";
            var destination = Path.Combine(root, project);
            RequireNewDirectory(destination);
            // 已选父目录可能有写权限而其上一级没有. 若父目录尚未创建, 在同盘上级暂存并于提交时创建.
            var stage = CreateStage(Directory.Exists(root) ? destination : root);
            var published = false;
            try
            {
                SampleResources.WriteTemplateFiles(stage, "pbip/" + project + "/", null, cancellationToken);
                if (!File.Exists(Path.Combine(stage, entry))) throw new AppException("SAMPLE_IO_FAILED", "验证工程缺少 PBIP 入口.", 4);
                ValidateRoot(root);
                RequireNewDirectory(destination);
                cancellationToken.ThrowIfCancellationRequested();
                beginCommit?.Invoke();
                Directory.CreateDirectory(root);
                try { Directory.Move(stage, destination); }
                catch (IOException error) when ((error.HResult & 0xffff) is 80 or 183) { throw OutputExists(); }
                published = true;
                return new TimeIntelligenceSampleResult(Path.Combine(destination, entry));
            }
            finally { if (!published) CleanupStage(stage); }
        }, cancellationToken, ValidateRoot);

    /// <summary>拒绝已存在的文件、目录和重解析节点, 避免覆盖先前生成或用户维护的工程.</summary>
    private static void RequireNewDirectory(string destination)
    {
        try { _ = File.GetAttributes(destination); }
        catch (FileNotFoundException) { return; }
        catch (DirectoryNotFoundException) { return; }
        throw OutputExists();
    }

    /// <summary>提交前检查及原子目录移动使用相同的目标占用错误.</summary>
    private static AppException OutputExists() => new("OUTPUT_EXISTS", "输出目录已包含 TimeIntelligence, 请选择其他目录.", 3);

    /// <summary>复制受控两子树后流式生成, 完成模板和统计后一次发布; 失败保留原目录.</summary>
    /// <param name="beforeCommit">基线核验后等待的可靠回执钩子; 等待结束后再次核验基线与取消.</param>
    public Task<SampleDataResponse> GenerateAsync(string outputPath, SampleDataOptions options, bool incremental, bool overwrite,
        IProgress<SampleDataProgress>? progress, Action? beginCommit, CancellationToken cancellationToken, Func<CancellationToken, Task>? beforeCommit = null) =>
        ExecuteAwaitableAsync(outputPath, async root =>
        {
            var (start, end) = options.Validate();
            if (!incremental) SampleResources.RequireDemoDateRange(start, end, options.Locale);
            var existing = new SampleCsvStorage(Path.Combine(root, "data"));
            if (incremental) SampleTables.RequireAppendFiles(existing, options.Locale);
            if (!incremental && (SampleTables.AllFiles.Any(existing.Exists) || Directory.Exists(Path.Combine(root, "pbip"))) && !overwrite)
                throw new AppException("SAMPLE_OVERWRITE_REQUIRED", "目录已有示例数据, 请先明确确认覆盖.", 3);
            var baseline = Fingerprint(root, cancellationToken);
            var stage = CreateStage(root);
            var retainStage = false;
            try
            {
                CopyTree(Path.Combine(root, "data"), Path.Combine(stage, "data"), cancellationToken);
                CopyTree(Path.Combine(root, "pbip"), Path.Combine(stage, "pbip"), cancellationToken);
                var pbip = Path.Combine(stage, "pbip");
                using var project = incremental ? await SampleAppendProject.OpenAsync(stage, root, options.Locale, cancellationToken).ConfigureAwait(false) : null;
                var hasTemplate = project is null && (!incremental || Directory.Exists(pbip));
                if (hasTemplate && incremental) SampleResources.RequireDemoDateRange(start, end, options.Locale);
                var calendar = hasTemplate ? SampleResources.PrepareCalendar(pbip, start.Year, end.Year, incremental, cancellationToken) : null;
                var storage = new SampleCsvStorage(Path.Combine(stage, "data"));
                var lastPercent = 0.0;
                var generator = new SampleDataGenerator(options, SampleResources.Load(), new InlineProgress(value =>
                {
                    // 直接使用生成进度, 不拼接第二段百分比; 发布前不宣称整个任务完成.
                    lastPercent = Math.Clamp(value.Percent, lastPercent, 99);
                    if (value.Stage != "stageDone") progress?.Report(value with { Percent = lastPercent });
                }));
                // 独立报表已核实分区, 脚手架已核实模型归属和 CSV 摘要. 两者均按真实地区链生成, 纯 CSV 不要求地区表.
                var result = incremental ? generator.AppendIncremental(storage, hasTemplate || project is not null, cancellationToken) : generator.GenerateAll(storage, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                progress?.Report(new(lastPercent, "stagePbip"));
                var projectFiles = project?.Update(stage, options, storage, cancellationToken);
                if (hasTemplate)
                {
                    var (first, last) = ScaffoldCalendarWriter.SampleDateRange(options, storage, skipMissing: true, cancellationToken);
                    SampleResources.RequireDemoDateRange(first, last, options.Locale);
                    if (first.Year != start.Year || last.Year != end.Year)
                        calendar = SampleResources.PrepareCalendar(pbip, first.Year, last.Year, incremental, cancellationToken);
                    SampleResources.WriteTemplate(pbip, Path.Combine(root, "data"), calendar, incremental, cancellationToken);
                }
                progress?.Report(new(lastPercent, "stageSummary"));
                var state = Inspect(stage, root, cancellationToken);
                if (beforeCommit is not null)
                {
                    ValidateBaseline(root, baseline, cancellationToken);
                    await beforeCommit(cancellationToken).ConfigureAwait(false);
                }
                // 回执持久化期间允许取消或外部更改; Publish 再核基线后才切入不可取消的文件事务.
                Publish(root, stage, baseline, beginCommit, ref retainStage, cancellationToken, projectFiles);
                // 发布事实优先于进度观察者; 显示或 stderr 失败不能把已生成产物改报失败.
                try { progress?.Report(new(100, "stageDone")); }
                catch (Exception error)
                {
                    using var operation = BusinessLog.Begin(logger, "SampleData.Progress");
                    operation.Fail(error);
                }
                return new SampleDataResponse(state, result);
            }
            finally { if (!retainStage) CleanupStage(stage); }
        }, cancellationToken);

    /// <summary>在隔离目录删除固定 CSV 和整个 PBIP, 原生确认范围由调用宿主负责.</summary>
    public Task<SampleDataState> ClearAsync(string outputPath, Action? beginCommit, CancellationToken cancellationToken) =>
        ExecuteAsync(outputPath, root =>
        {
            if (!Directory.Exists(root)) return Inspect(root, root, cancellationToken);
            var baseline = Fingerprint(root, cancellationToken);
            var stage = CreateStage(root);
            var retainStage = false;
            try
            {
                CopyTree(Path.Combine(root, "data"), Path.Combine(stage, "data"), cancellationToken);
                var data = Path.Combine(stage, "data");
                foreach (var name in SampleTables.AllFiles.Where(_ => Directory.Exists(data)))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    File.Delete(Path.Combine(data, name));
                }
                if (Directory.Exists(data) && !Directory.EnumerateFileSystemEntries(data).Any()) Directory.Delete(data);
                var state = Inspect(stage, root, cancellationToken);
                Publish(root, stage, baseline, beginCommit, ref retainStage, cancellationToken);
                return state;
            }
            finally { if (!retainStage) CleanupStage(stage); }
        }, cancellationToken);

    /// <summary>用纯词法目录键取得门闩, 在后台完整验证文件系统后执行业务, 不阻塞宿主 UI 或泄漏异常正文.</summary>
    private static Task<T> ExecuteAsync<T>(string outputPath, Func<string, T> action, CancellationToken cancellationToken, Func<string, string>? validate = null) =>
        ExecuteAwaitableAsync(outputPath, root => Task.FromResult(action(root)), cancellationToken, validate);

    /// <summary>持有同一目录门闩直到异步回执与发布排空; 同步文件 I/O 和清理仍在线程池执行.</summary>
    /// <param name="outputPath">宿主绑定或 CLI 明确提供的输出目录.</param>
    /// <param name="action">后台生成或读取操作, 必须等待其所有提交前钩子.</param>
    /// <param name="cancellationToken">准备阶段令牌; 提交后由具体事务排空.</param>
    /// <param name="validate">独立工程只核验输出根; 零售示例默认同时核验其两个资产目录.</param>
    /// <returns>业务实际结果; 文件系统错误转换为稳定错误.</returns>
    private static async Task<T> ExecuteAwaitableAsync<T>(string outputPath, Func<string, Task<T>> action, CancellationToken cancellationToken, Func<string, string>? validate = null)
    {
        var root = NormalizeOutput(outputPath);
        var gate = Gates.GetOrAdd(root, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken);
        try
        {
            return await Task.Run(async () =>
            {
                (validate ?? ValidateOutput)(root);
                return await action(root).ConfigureAwait(false);
            }, cancellationToken);
        }
        catch (IOException) { throw new AppException("SAMPLE_IO_FAILED", "示例文件读写失败, 请关闭占用文件的程序并检查目录权限.", 4); }
        catch (UnauthorizedAccessException) { throw new AppException("SAMPLE_ACCESS_DENIED", "无法访问示例目录, 请检查目录权限或重新选择.", 3); }
        finally { gate.Release(); }
    }

    /// <summary>从固定表统计行数、字节及已覆盖截止日, 单独保留最晚下单日, 缺表只跳过该表.</summary>
    private static SampleDataState Inspect(string directory, string displayRoot, CancellationToken cancellationToken)
    {
        var before = LocalSampleDataCache.CaptureStamps(directory);
        var data = Path.Combine(directory, "data");
        var storage = new SampleCsvStorage(data);
        var hasData = SampleTables.AllFiles.Any(storage.Exists) || Directory.Exists(Path.Combine(directory, "pbip"));
        var stats = new List<SampleTableStat>();
        DateOnly? lastOrder = null;
        DateOnly? coveredThrough = null;
        foreach (var name in SampleTables.AllFiles)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!storage.Exists(name)) continue;
            var dateColumn = name switch
            {
                SampleTables.FileOrder => 3,
                SampleTables.FileInventory => 4,
                SampleTables.FileSaleTarget => 6,
                _ => -1,
            };
            long rows = 0;
            foreach (var row in storage.Read(name))
            {
                cancellationToken.ThrowIfCancellationRequested();
                rows++;
                if (dateColumn >= 0 && DateOnly.TryParseExact(row[dateColumn].AsSpan().Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
                {
                    if (name == SampleTables.FileOrder && (lastOrder is null || date > lastOrder)) lastOrder = date;
                    if (coveredThrough is null || date > coveredThrough) coveredThrough = date;
                }
            }
            stats.Add(new(Path.GetFileNameWithoutExtension(name), rows, new FileInfo(Path.Combine(data, name)).Length));
        }
        var after = LocalSampleDataCache.CaptureStamps(directory);
        return new(displayRoot, hasData, lastOrder?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), stats)
        {
            CoveredThrough = coveredThrough?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            // 发布沿用这些文件的时间戳; 外部文件在统计期间变化时不生成可复用缓存.
            FileStamps = before.SequenceEqual(after) ? after : null,
        };
    }

    /// <summary>保持缓存读写调用方的目录校验入口, 所有规则由共享目录策略负责.</summary>
    /// <param name="outputPath">宿主或 CLI 绑定的绝对目录.</param>
    /// <returns>安全规范路径; 非法、根目录或重解析目标抛出稳定错误.</returns>
    internal static string ValidateOutput(string outputPath) => SampleOutputDirectory.ValidateOutput(outputPath);

    /// <summary>核验隔离目录再清理; 发布后清理失败仅记录安全日志, 不改写已提交事实.</summary>
    private void CleanupStage(string stage)
    {
        try
        {
            if (!Path.GetFileName(stage).StartsWith(".pbi-utils-sample-", StringComparison.Ordinal)) throw InvalidOutput();
            RejectLinkedAncestors(stage);
            foreach (var entry in Walk(stage)) RejectLink(entry);
            // data/pbip 仍位于 staging 时仅含本轮 File.Copy 建立的私有副本. 保留原工程和回滚原件的文件属性.
            foreach (var name in new[] { "data", "pbip" })
            {
                var copy = Path.Combine(stage, name);
                if (!Directory.Exists(copy)) continue;
                foreach (var file in Walk(copy).Where(File.Exists))
                {
                    var attributes = File.GetAttributes(file);
                    if ((attributes & FileAttributes.ReadOnly) != 0) File.SetAttributes(file, attributes & ~FileAttributes.ReadOnly);
                }
            }
            Directory.Delete(stage, true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or AppException)
        {
            using var operation = BusinessLog.Begin(logger, "SampleData.Cleanup");
            operation.Fail(new AppException("SAMPLE_CLEANUP_REQUIRED", "隔离目录清理失败.", 4));
        }
    }

    /// <summary>在生成后台线程同步转发进度, 防止提交完成后才派发旧阶段.</summary>
    private sealed class InlineProgress(Action<SampleDataProgress> report) : IProgress<SampleDataProgress>
    {
        /// <summary>立即转发当前阶段.</summary>
        public void Report(SampleDataProgress value) => report(value);
    }
}
