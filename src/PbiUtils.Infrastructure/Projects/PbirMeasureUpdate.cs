// FilePath    : pbi-utils\src\PbiUtils.Infrastructure\Projects\PbirMeasureUpdate.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 对已绑定的增强 PBIR 单独准备、核验和原子替换度量引用, 不写入语义模型.

using PbiUtils.Application.Models;
using PbiUtils.Core;
using PbiUtils.Infrastructure.Models;
using PbiUtils.Infrastructure.Storage;
using static PbiUtils.Infrastructure.Projects.ChangeWorkspaceFiles;

namespace PbiUtils.Infrastructure.Projects;

/// <summary>只处理本轮已核实的本地报表. 原引擎提交、Desktop 身份和重载由外层负责.</summary>
public sealed class PbirMeasureUpdate
{
    private readonly string root;
    private readonly string entry;
    private readonly string report;
    private readonly string definition;
    private readonly string modelDescriptor;
    private readonly Dictionary<string, string> before;
    private readonly Dictionary<string, string> after;
    private readonly Dictionary<string, byte[]> updates = new(StringComparer.OrdinalIgnoreCase);
    private int consumed;

    /// <summary>实际需要写入的报表文件数量, 不计模型文件和未变更的定义.</summary>
    public int ChangedFileCount => updates.Count;
    /// <summary>没有命中的绑定时不需要创建文件事务.</summary>
    public bool HasChanges => updates.Count > 0;

    /// <summary>只读准备当前增强报表的度量变更计划, 不在确认之前创建临时文件.</summary>
    /// <param name="project">宿主通过 ProjectReader 从单一 PBIP 入口读取的权威磁盘快照.</param>
    /// <param name="changes">同一模型操作冻结的绑定变化, 不接受客户端指定写入文件.</param>
    /// <param name="token">读取、计算指纹及遍历引用时的取消令牌.</param>
    /// <returns>只包含原始绑定、文件指纹和需要写入的最终报表字节的计划.</returns>
    /// <exception cref="AppException">入口不受支持、绑定变化、路径不安全或无法无损同步引用.</exception>
    public static PbirMeasureUpdate Prepare(ProjectSnapshot project, ReportMeasureChanges changes, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (project.ReportFormat != "PBIR" || project.ReportVersion != "4.0" || !Path.IsPathFullyQualified(project.ProjectPath)
            || !Path.GetExtension(project.ProjectPath).Equals(".pbip", StringComparison.OrdinalIgnoreCase))
            throw new AppException("UNSUPPORTED_ENTRY", "同步度量引用需要本机增强 PBIR 工程", 3);
        try { return new(project, changes, token); }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) { throw Changed(); }
    }

    /// <summary>绑定入口及定义目录. 只允许原始清单中的报表文件进入写集合, 其余定义只用于并发复核.</summary>
    private PbirMeasureUpdate(ProjectSnapshot project, ReportMeasureChanges changes, CancellationToken token)
    {
        entry = Path.GetFullPath(project.ProjectPath);
        root = Path.GetDirectoryName(entry)!;
        CheckNoLinks(entry);
        var scope = PbipTransactionScope.Bind(project, root);
        report = Resolve(root, scope.Report, root);
        definition = Resolve(report, "definition", report);
        var model = Resolve(root, scope.Model, root);
        ReportMeasureReferences.RequireSeparateDefinition(model, definition);
        modelDescriptor = Path.Combine(model, "definition.pbism");
        var prefix = Relative(definition) + "/";
        var observed = project.Files.ToDictionary(file => file.Path, file => file.Sha256, StringComparer.OrdinalIgnoreCase);
        before = Inventory(token);
        after = new(before, StringComparer.OrdinalIgnoreCase);
        foreach (var (path, hash) in before)
        {
            if (observed.TryGetValue(path, out var expected))
            {
                if (hash != expected) throw Changed();
            }
            else if (!path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) || ReportMeasureReferences.IsReferenceFile(path)
                || Path.GetFileName(path).Equals("pages.json", StringComparison.OrdinalIgnoreCase)) throw Changed();
        }
        foreach (var file in project.Files)
        {
            token.ThrowIfCancellationRequested();
            if (!file.Path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
            if (!before.ContainsKey(file.Path)) throw Changed();
            if (!ReportMeasureReferences.IsReferenceFile(file.Path) || changes.Renames.Count == 0 && changes.Removed.Count == 0) continue;
            var path = Resolve(root, file.Path, definition);
            using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (input.Length > 8 * 1024 * 1024) throw Changed();
            var bytes = new byte[(int)input.Length];
            input.ReadExactly(bytes);
            if (Hash(bytes) != file.Sha256) throw Changed();
            var result = ReportMeasureReferences.Rewrite(bytes, changes, token);
            if (ReferenceEquals(bytes, result)) continue;
            if (result.Length > 8 * 1024 * 1024) throw new AppException("PROJECT_TOO_LARGE", "更新后的报表文件超出读取限制", 3);
            updates.Add(file.Path, result);
            after[file.Path] = Hash(result);
        }
    }

    /// <summary>复核原始入口、报表绑定及完整报表定义. 任一新增、删除或内容变化均拒绝继续.</summary>
    public void VerifyOriginal(CancellationToken token) => AssertSame(before, Inventory(token));

    /// <summary>重载前后检查实际磁盘结果与本轮预期一致, 不以文件时间或模型回复作为证明.</summary>
    public void VerifyApplied(CancellationToken token) => AssertSame(after, Inventory(token));

    /// <summary>一次性发布已冻结的报表文件, 不重载 Desktop 或更改模型.</summary>
    /// <param name="token">准备及逐项替换间的取消令牌. 已替换的文件发生错误时先完成恢复.</param>
    /// <exception cref="AppException">计划已消费、原件变化、事务失败或恢复未确认.</exception>
    public void Apply(CancellationToken token) => Apply(null, token);

    /// <summary>使用与离线事务一致的入口锁. 测试可指定隔离的用户根, 产品使用默认根.</summary>
    internal void Apply(string? userDirectory, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (Interlocked.Exchange(ref consumed, 1) != 0) throw new AppException("PLAN_NOT_FOUND", "报表更新计划已使用", 3);
        if (!HasChanges) { VerifyOriginal(token); return; }
        using var lease = LockProject(entry, userDirectory);
        VerifyOriginal(token);
        var stage = Path.Combine(root, ".pbi-utils-stage-" + Guid.NewGuid().ToString("N"));
        var retain = false;
        var owned = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        List<FileChange> written = [];
        try
        {
            foreach (var (file, bytes) in updates)
            {
                token.ThrowIfCancellationRequested();
                var path = Path.Combine(stage, file) + ".pending";
                UserDataStore.Check(path);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                CheckNoLinks(Path.GetDirectoryName(path)!);
                using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                owned.Add(path);
                output.Write(bytes);
                output.Flush(true);
            }
            VerifyOriginal(token);
            foreach (var file in updates.Keys)
            {
                token.ThrowIfCancellationRequested();
                var target = Resolve(root, file, definition);
                var backup = Path.Combine(stage, file);
                var pending = backup + ".pending";
                CheckNoLinks(pending);
                UserDataStore.Check(backup);
                if (File.Exists(backup) || FileHash(pending, token) != after[file] || FileHash(target, token) != before[file]) throw Changed();
                try { File.Replace(pending, target, backup); }
                catch
                {
                    // 系统替换失败可能已换出原文件. 未证明仍处于原状态时保留实际材料, 不猜测覆盖.
                    retain = File.Exists(backup) || !File.Exists(pending) || !File.Exists(target);
                    throw;
                }
                owned.Remove(pending);
                owned.Add(backup);
                written.Add(new(file, before[file], after[file]));
                CheckNoLinks(backup);
                var actual = FileHash(backup, CancellationToken.None);
                if (actual == before[file]) continue;
                // 最后一次校验和原子交换之间的并发写入也必须恢复, 不能用更早的快照覆盖它.
                written[^1] = written[^1] with { BeforeHash = actual };
                throw Changed();
            }
            VerifyApplied(token);
        }
        catch (Exception failure)
        {
            if (!RestoreWrittenFilesFromBackup(root, stage, written, [.. written.Select(change => change.Path)]) || retain)
                throw new AppException("RESTORE_REQUIRED", "报表更新未能完整恢复, 已保留本轮原件及外部修改, 请核验报表文件", 4);
            Cleanup(stage, owned, failure);
            if (failure is IOException or UnauthorizedAccessException)
                throw new AppException("CHANGE_ROLLED_BACK", "报表文件被占用或无法写入, 本轮报表修改已回滚", 4);
            throw;
        }
        Cleanup(stage, owned, null);
    }

    /// <summary>建立完整报表定义清单. 不遍历其他工程、模型正文或 Desktop 缓存.</summary>
    private Dictionary<string, string> Inventory(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var legacy = Path.Combine(report, "report.json");
        UserDataStore.Check(legacy);
        if (File.Exists(legacy)) throw Changed();
        long total = 0;
        try
        {
            Add(entry);
            Add(Path.Combine(report, "definition.pbir"));
            Add(modelDescriptor);
            Walk(definition);
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) { throw Changed(); }
        return result;

        // 逐层检查再枚举, 避免一次递归枚举跟随 junction.
        void Walk(string directory)
        {
            token.ThrowIfCancellationRequested();
            CheckNoLinks(directory);
            foreach (var file in Directory.EnumerateFiles(directory)) Add(file);
            foreach (var child in Directory.EnumerateDirectories(directory)) Walk(child);
        }

        // 复用离线工程定义大小上限. 所有未参与改写的定义也必须保持原样.
        void Add(string path)
        {
            token.ThrowIfCancellationRequested();
            CheckNoLinks(path);
            total += new FileInfo(path).Length;
            if (total > 128L * 1024 * 1024 || result.Count >= 10000)
                throw new AppException("PROJECT_TOO_LARGE", "报表定义超出工程读取限制", 3);
            if (!result.TryAdd(Relative(path), FileHash(path, token))) throw Changed();
        }
    }

    /// <summary>只删除本次计划明确持有的相对文件和已空父目录, 不清理其他内容.</summary>
    private static void Cleanup(string stage, HashSet<string> owned, Exception? failure)
    {
        try
        {
            var directories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var path in owned)
            {
                UserDataStore.Check(path);
                File.Delete(path);
                for (var directory = Path.GetDirectoryName(path); directory is not null && Inside(stage, directory);
                    directory = Path.GetDirectoryName(directory))
                    directories.Add(directory);
            }
            foreach (var directory in directories.OrderByDescending(value => value.Length))
            {
                UserDataStore.Check(directory);
                Directory.Delete(directory);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or AppException)
        {
            var original = failure as AppException;
            throw new AppException(original?.Code ?? "STAGING_RETAINED",
                (failure is null ? "报表更新已写入" : original?.Message ?? "报表文件未能更新") + ", 本轮报表暂存尚未清理", original?.ExitCode ?? 4);
        }
    }

    /// <summary>按 ProjectReader 的口径保留相对入口目录的路径和原始拼写.</summary>
    private string Relative(string path) => Path.GetRelativePath(root, path).Replace('\\', '/');

    /// <summary>不向客户端传递本机文件路径和报表正文.</summary>
    private static AppException Changed() => new("STALE_BASELINE", "报表文件或绑定已变化, 请重新核对当前工程", 3);
}
