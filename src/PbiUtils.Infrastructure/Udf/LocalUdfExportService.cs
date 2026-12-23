// FilePath    : pbi-utils\src\PbiUtils.Infrastructure\Udf\LocalUdfExportService.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 验证 DAX Lib 源目录并按本地函数预览摘要发布完整批次.

using System.Text.Json;
using PbiUtils.Application.Udf;
using PbiUtils.Core;
using PbiUtils.Infrastructure.Mcp;
using PbiUtils.Infrastructure.Projects;
using PbiUtils.Infrastructure.Storage;

namespace PbiUtils.Infrastructure.Udf;

/// <summary>单个源包的清单身份、本包函数和需预先安装的外部函数.</summary>
public sealed record LocalUdfExportPackage(string PackageId, string Version, LocalUdfExportFunction[] Functions, LocalUdfExportFunction[] Prerequisites,
    LocalUdfExportCandidate[] Candidates, string IndexMode, string IndexMarkdown);

/// <summary>导出计划及实际写入范围. 文件路径相对于用户选定的本地目录.</summary>
public sealed record LocalUdfExportResult(string Directory, LocalUdfExportPackage[] Packages, string[] Files, string[] OverwriteFiles, string Digest,
    string[] RemovedFiles, string[] UnchangedFiles, LocalUdfExportIssue[] Issues);

/// <summary>GUI、CLI、MCP 共用的 DAX Lib 源目录导出. 用户维护清单和工作流, 发布函数定义、文档、包索引和版本清单.</summary>
public sealed class LocalUdfExportService(LocalUdfStore local)
{
    /// <summary>只读检查现有模板和本地版本, 不创建输出目录或修改文件.</summary>
    /// <param name="directory">一个模板根或以包 ID 为一级子目录的仓库根.</param>
    /// <param name="options">首次导出、沿用锁定或显式调整版本与索引.</param>
    /// <param name="token">准备阶段允许取消.</param>
    /// <returns>覆盖范围及绑定输入和目标的摘要. 无匹配包、清单或内容无效时拒绝.</returns>
    public Task<LocalUdfExportResult> PreviewAsync(string directory, LocalUdfExportOptions? options, CancellationToken token)
        => local.WithExportSnapshotAsync(entries => Prepare(directory, entries, options, token).Result, token);

    /// <summary>核验预览摘要后在本地库锁内暂存和提交, 不调用 Git 或访问模型.</summary>
    /// <param name="directory">预览时选择的完整本机目录.</param>
    /// <param name="digest">同一批次预览返回的内容摘要.</param>
    /// <param name="allowOverwrite">显式确认替换预览中的既有文件.</param>
    /// <param name="allowRemoval">显式确认移除函数及对应的未修改文档.</param>
    /// <param name="options">与预览相同的版本和索引选项.</param>
    /// <param name="token">提交边界前允许取消, 之后排空.</param>
    /// <param name="committing">登记宿主不可取消提交边界, 登记失败不发布.</param>
    /// <returns>实际回读成功的批次. 过期预览或未经确认的覆盖不写入.</returns>
    public Task<LocalUdfExportResult> ExportAsync(string directory, string digest, bool allowOverwrite, bool allowRemoval,
        LocalUdfExportOptions? options, Action committing, CancellationToken token)
        => local.WithExportSnapshotAsync(entries =>
        {
            var plan = Prepare(directory, entries, options, token);
            if (plan.Result.Digest != digest) throw Changed();
            if (plan.Result.Issues.Length > 0) throw new AppException("UDF_EXPORT_SELECTION", "请先解决函数版本或依赖冲突", 3);
            if (!allowRemoval && plan.Result.Packages.Any(p => p.Candidates.Any(c => c.Status == "removed")))
                throw new AppException("UDF_EXPORT_REMOVAL_REQUIRED", "请确认移除所选函数及其已生成的文档", 3);
            if (!allowOverwrite && plan.Result.OverwriteFiles.Length != 0)
                throw new AppException("UDF_EXPORT_OVERWRITE_REQUIRED", "请先确认覆盖预览中的 DAX Lib 源文件", 3);
            try
            {
                Publish(plan, committing, token);
                return plan.Result;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                throw new AppException("UDF_EXPORT_IO", "无法完成 DAX Lib 导出, 请核对目标权限、文件占用及暂存目录", 4);
            }
        }, token);

    private sealed record Plan(LocalUdfExportResult Result, Dictionary<string, byte[]> Files, FileChange[] Changes, Dictionary<string, string> Inputs);

    /// <summary>按受限模板布局生成完整候选, 将目录、原始清单、函数基线、发布前后文件摘要共同绑定到确认.</summary>
    private static Plan Prepare(string directory, LocalUdfEntry[] entries, LocalUdfExportOptions? options, CancellationToken token)
    {
        try
        {
            var root = McpLocalPath.Resolve(directory);
            if (root.Length > 2048 || Path.GetDirectoryName(root) is null || !Directory.Exists(root)) throw InvalidDirectory();
            var files = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
            var inputs = new Dictionary<string, string>(StringComparer.Ordinal);
            var targets = new Dictionary<string, (string Prefix, LocalUdfExportSource Source, LocalUdfExportLock? Previous, byte[]? Readme)>();
            var before = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
            var packages = new List<LocalUdfExportPackage>();
            var issues = new List<LocalUdfExportIssue>();
            var removed = new List<FileChange>();
            foreach (var prefix in PackageRoots(root, entries, token))
            {
                token.ThrowIfCancellationRequested();
                var source = LocalUdfExportSource.Read(root, prefix, inputs);
                var previous = LocalUdfExportLock.Read(source.Id, Read(prefix + "functions.lock.json", LocalUdfExportLock.MaxBytes));
                targets.Add(source.Id, (prefix, source, previous, Read(prefix + "src/README.md", 100 * 1024)));
            }
            if (targets.Count == 0) throw InvalidDirectory();
            var pins = targets.ToDictionary(t => t.Key, t => t.Value.Previous?.Functions
                .Select(f => new LocalUdfExportPin(f.Name, f.Version, f.Hash)).ToArray());
            var selections = LocalUdfExportSelection.Select(entries, pins, options, e => LocalUdfExportLock.Member(e).Hash, issues, token);
            foreach (var (prefix, source, previous, readme) in targets.Values)
            {
                token.ThrowIfCancellationRequested();
                var selection = selections[source.Id];
                var index = LocalUdfExportIndex.Build(source, selection, readme, options?.IndexPosition);
                packages.Add(new(source.Id, source.Version,
                    [.. selection.Functions.Select(e => new LocalUdfExportFunction(e.Definition.Name, e.Definition.Version))],
                    [.. selection.Prerequisites.Select(d => new LocalUdfExportFunction(d.Function, d.Version))],
                    selection.Candidates, index.Mode, index.Markdown));
                if (issues.Count > 0) continue;
                source.Generate(prefix, selection, index, files, token);
                foreach (var member in previous?.Functions ?? [])
                {
                    var name = prefix + LocalUdfExportLock.Document(member.Name);
                    if (files.ContainsKey(name)) continue;
                    var bytes = Read(name, 256 * 1024);
                    if (bytes is null) continue;
                    if (LocalUdfExportLock.DocumentHash(LocalUdfExportIndex.Decode(bytes)) != member.DocumentHash)
                        throw new AppException("UDF_EXPORT_DOC_CHANGED", "待移除的函数文档已被手工修改, 请先移走或备份");
                    removed.Add(new(name, before[name], null));
                }
            }
            var outputs = files.Select(pair => new FileChange(pair.Key,
                before.TryGetValue(pair.Key, out var prior) ? prior : Hash(root, pair.Key, token), ChangeWorkspaceFiles.Hash(pair.Value))).ToArray();
            var unchanged = outputs.Where(c => c.BeforeHash == c.AfterHash).ToArray();
            foreach (var same in unchanged) inputs.Add(same.Path, same.BeforeHash!);
            var changes = removed.Concat(outputs.Where(c => c.BeforeHash != c.AfterHash)).ToArray();
            var baselines = selections.Values.SelectMany(s => s.Functions).Select(e => new { e.Id, e.Baseline }).ToArray();
            var digest = ChangeWorkspaceFiles.Hash(JsonSerializer.SerializeToUtf8Bytes(new
            {
                root,
                options,
                inputs,
                before,
                baselines,
                packages,
                issues,
                changes
            }));
            var result = new LocalUdfExportResult(root, [.. packages], [.. files.Keys],
                [.. changes.Where(c => c.BeforeHash is not null && c.AfterHash is not null).Select(c => c.Path)], digest,
                [.. removed.Select(c => c.Path)], [.. unchanged.Select(c => c.Path)], [.. issues]);
            return new(result, files, changes, inputs);

            // 将读取的原文同其摘要绑定. 不在合并之后另取新基线, 防止覆盖中途发生的人工修改.
            byte[]? Read(string relative, int limit)
            {
                var path = Path.Combine(root, relative);
                UserDataStore.Check(path);
                if (Directory.Exists(path)) throw InvalidDirectory();
                if (!File.Exists(path))
                {
                    before.Add(relative, null);
                    return null;
                }
                using var stream = File.OpenRead(path);
                if (stream.Length > limit) throw new AppException("UDF_EXPORT_LIMIT", "导出文件超过大小限制");
                var bytes = new byte[stream.Length];
                stream.ReadExactly(bytes);
                before.Add(relative, ChangeWorkspaceFiles.Hash(bytes));
                return bytes;
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { throw InvalidDirectory(); }
    }

    /// <summary>优先识别标准单包. 多包只检查本地限定名可以对应的直接子目录, 不递归遍历仓库.</summary>
    private static IEnumerable<string> PackageRoots(string root, LocalUdfEntry[] entries, CancellationToken token)
    {
        if (HasManifest(root))
        {
            yield return "";
            yield break;
        }
        var candidates = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in entries)
        {
            var name = entry.Definition.Name;
            for (var i = name.IndexOf('.'); i > 0; i = name.IndexOf('.', i + 1))
                if (name[i - 1] != '.' && !SampleData.SampleOutputDirectory.IsDeviceName(name[..i])) candidates.Add(name[..i]);
        }
        // 上次导出的包可能已经没有任何本地版本, 仍需在预览中显示缺失记录.
        foreach (var child in new DirectoryInfo(root).EnumerateDirectories())
        {
            token.ThrowIfCancellationRequested();
            if (child.Name.StartsWith('.') || child.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
            var path = Path.Combine(child.FullName, "functions.lock.json");
            UserDataStore.Check(path);
            if (File.Exists(path)) candidates.Add(child.Name);
        }
        foreach (var id in candidates)
        {
            token.ThrowIfCancellationRequested();
            if (HasManifest(Path.Combine(root, id))) yield return id + "/";
        }

        // 在探测文件是否存在之前拒绝链接, 包括缺失文件的上级目录.
        static bool HasManifest(string path)
        {
            var file = Path.Combine(path, "src", "manifest.daxlib");
            UserDataStore.Check(file);
            return File.Exists(file);
        }
    }

    /// <summary>锁定目标, 持久化全部暂存字节后再次核验, 提交后由共享发布器逐项回读或恢复.</summary>
    private static void Publish(Plan plan, Action committing, CancellationToken token)
    {
        var root = plan.Result.Directory;
        var lockFile = Path.Combine(root, ".pbi-utils-udf-export.lock");
        UserDataStore.Check(lockFile);
        using var lease = new FileStream(lockFile, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
        var stage = Path.Combine(root, ".pbi-utils-udf-stage-" + Guid.NewGuid().ToString("N"));
        UserDataStore.Check(stage);
        Directory.CreateDirectory(stage);
        ExportPublicationResult? status = null;
        var directories = new HashSet<string>(StringComparer.Ordinal) { stage };
        var staged = new List<string>();
        var inputLeases = new List<FileStream>();
        try
        {
            foreach (var change in plan.Changes)
            {
                var name = change.Path;
                token.ThrowIfCancellationRequested();
                var path = Path.Combine(stage, name);
                UserDataStore.Check(path);
                var parent = Path.GetDirectoryName(path)!;
                for (var current = parent; current != stage; current = Path.GetDirectoryName(current)!) directories.Add(current);
                Directory.CreateDirectory(parent);
                UserDataStore.Check(path);
                if (change.AfterHash is null)
                {
                    staged.Add(path);
                    continue;
                }
                using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                staged.Add(path);
                output.Write(plan.Files[name]);
                output.Flush(true);
            }
            // Windows 上持有清单和图标的只读共享句柄, 防止签发回执至文件发布期间被替换.
            foreach (var (relative, baseline) in plan.Inputs)
            {
                token.ThrowIfCancellationRequested();
                var path = Path.Combine(root, relative);
                UserDataStore.Check(path);
                inputLeases.Add(File.OpenRead(path));
                if (Hash(root, relative, token) != baseline) throw Changed();
            }
            if (plan.Changes.Any(c => Hash(root, c.Path, token) != c.BeforeHash || Hash(stage, c.Path, token) != c.AfterHash)) throw Changed();
            token.ThrowIfCancellationRequested();
            committing();
            status = ExportPublicationResult.RecoveryRequired;
            status = ExportFilePublication.Publish(root, stage, plan.Changes);
            if (status == ExportPublicationResult.RecoveryRequired)
                throw new AppException("UDF_EXPORT_RECOVERY_REQUIRED", "无法确认导出文件已恢复, 已保留暂存目录及原件, 请核验", 4);
            if (status == ExportPublicationResult.RolledBack) throw new AppException("UDF_EXPORT_FAILED", "导出失败, 本次 DAX Lib 写入已回滚", 4);
        }
        finally
        {
            foreach (var input in inputLeases) input.Dispose();
            if (status != ExportPublicationResult.RecoveryRequired) Cleanup(staged, directories, status);
        }
    }

    /// <summary>仅回收本轮暂存和换出文件. 清理异常须保留发布或回滚的已知事实, 不将已完成的写入当作可重试.</summary>
    private static void Cleanup(List<string> staged, HashSet<string> directories, ExportPublicationResult? status)
    {
        try
        {
            foreach (var path in staged)
            {
                UserDataStore.Check(path);
                UserDataStore.Check(path + ".original");
                File.Delete(path);
                File.Delete(path + ".original");
            }
            foreach (var directory in directories.OrderByDescending(d => d.Length))
            {
                UserDataStore.Check(directory);
                if (Directory.Exists(directory)) Directory.Delete(directory);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or AppException)
        {
            throw status == ExportPublicationResult.Published
                ? new AppException("UDF_EXPORT_CLEANUP_FAILED", "DAX Lib 文件已导出, 但未能清理暂存目录", 4)
                : new AppException("UDF_EXPORT_FAILED", "导出失败且未能清理暂存目录, 请核对目标目录", 4);
        }
    }

    /// <summary>只接受普通文件, 缺失时返回 null, 目录冲突或重解析点拒绝.</summary>
    private static string? Hash(string root, string relative, CancellationToken token)
    {
        var path = Path.Combine(root, relative);
        UserDataStore.Check(path);
        if (Directory.Exists(path)) throw InvalidDirectory();
        return File.Exists(path) ? ChangeWorkspaceFiles.FileHash(path, token) : null;
    }

    /// <summary>拒绝错误目录, 不泄漏客户端传入的路径.</summary>
    internal static AppException InvalidDirectory() => new("UDF_EXPORT_DIRECTORY", "请选择含 src/manifest.daxlib 和 src/lib 的 DAX Lib 包目录或其多包仓库根目录");

    /// <summary>过期预览不允许继续提交.</summary>
    private static AppException Changed() => new("UDF_EXPORT_CHANGED", "本地函数或目标文件已改变, 请重新预览", 3);
}
