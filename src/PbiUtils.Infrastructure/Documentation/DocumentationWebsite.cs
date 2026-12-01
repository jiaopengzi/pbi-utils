// FilePath    : pbi-utils\src\PbiUtils.Infrastructure\Documentation\DocumentationWebsite.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 将四个网站 HTML 暂存、核对和提交到明确的本机目录并保护相邻文件.

using PbiUtils.Core;
using PbiUtils.Core.Documentation;
using PbiUtils.Infrastructure.Projects;
using PbiUtils.Infrastructure.Mcp;
using PbiUtils.Infrastructure.Storage;

namespace PbiUtils.Infrastructure.Documentation;

/// <summary>发布同一版本的四个普通文件; 新目录整组移入, 已有目录仅操作四个固定文件.</summary>
internal static class DocumentationWebsite
{
    /// <summary>写入临时文件后复核目标基线并进入不可取消提交; 失败按已执行步骤恢复或保留恢复材料.</summary>
    internal static async Task<DocExportResult> ExportAsync(DocSnapshot snapshot, string outputPath, bool overwrite,
        Action? beginCommit = null, Func<CancellationToken, Task<bool>>? confirmOverwrite = null, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        string root;
        try
        {
            if (outputPath.Length > 2048) throw InvalidDirectory();
            root = McpLocalPath.Resolve(outputPath);
            if (Path.GetDirectoryName(root) is null || File.Exists(root)) throw InvalidDirectory();
        }
        catch (AppException) { throw InvalidDirectory(); }
        var existing = Directory.Exists(root);
        var parent = existing ? root : Path.GetDirectoryName(root)!;
        if (!Directory.Exists(parent)) throw new AppException("VALIDATION_ERROR", "文档输出目录的父目录不存在");
        using var lease = existing ? Lock(root) : null;
        var files = DocumentationHtml.Views.Select(view => Path.Combine(root, view.File)).ToArray();
        var before = files.Select(file => Hash(file, token)).ToArray();
        if (!overwrite && before.Any(hash => hash is not null))
        {
            if (confirmOverwrite is null) throw new AppException("DOCUMENTATION_OVERWRITE_REQUIRED", "输出目录中已有同名 HTML 文件", 3);
            if (!await confirmOverwrite(token).ConfigureAwait(false)) throw new AppException("CANCELLED", "已取消覆盖文档", 130);
        }
        var stage = Path.Combine(parent, ".pbi-utils-doc-stage-" + Guid.NewGuid().ToString("N"));
        UserDataStore.Check(stage);
        Directory.CreateDirectory(stage);
        var changes = new List<FileChange>();
        var retain = false;
        try
        {
            foreach (var view in DocumentationHtml.Views)
            {
                token.ThrowIfCancellationRequested();
                var path = Path.Combine(stage, view.File);
                var html = DocumentationHtml.Render(snapshot, view.Language, view.View, token);
                UserDataStore.Check(path);
                await using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true))
                {
                    await using var writer = new StreamWriter(output, leaveOpen: true);
                    await writer.WriteAsync(html.AsMemory(), token).ConfigureAwait(false);
                    await writer.FlushAsync(token).ConfigureAwait(false);
                    output.Flush(true);
                }
                changes.Add(new(view.File, before[changes.Count], Hash(path, token)));
            }
            if (files.Where((file, i) => Hash(file, token) != before[i]).Any()
                || Directory.Exists(root) != existing) throw Changed();
            UserDataStore.Check(root);
            token.ThrowIfCancellationRequested();
            beginCommit?.Invoke();
            if (existing) Publish(root, stage, changes, ref retain);
            else
            {
                Directory.Move(stage, root);
                if (changes.Any(file => Hash(Path.Combine(root, file.Path), default) != file.AfterHash))
                    throw new AppException("DOCUMENTATION_RECOVERY_REQUIRED", "文档输出目录发布后未能确认", 4);
            }
            return new(snapshot.Version, files);
        }
        finally
        {
            if (!retain && Directory.Exists(stage))
            {
                // 只清理本轮命名的暂存与备份文件, 发现外来内容时保留目录并报告错误.
                foreach (var view in DocumentationHtml.Views)
                    foreach (var file in new[] { view.File, view.File + ".original" })
                    {
                        var owned = Path.Combine(stage, file);
                        UserDataStore.Check(owned);
                        File.Delete(owned);
                    }
                UserDataStore.Check(stage);
                Directory.Delete(stage);
            }
        }
    }

    /// <summary>串行化同一现有目录内的发布; 使用临时独占文件, 不接管或删除外来同名文件.</summary>
    private static FileStream Lock(string root)
    {
        var file = Path.Combine(root, ".pbi-utils-doc-export.lock");
        UserDataStore.Check(file);
        try { return new FileStream(file, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose); }
        catch (IOException) { throw new AppException("DOCUMENTATION_EXPORT_BUSY", "文档输出目录已被占用", 3); }
    }

    /// <summary>原子替换每个既有文件并保留实际被换出的字节; 逐个记录进入回滚集合的目标.</summary>
    private static void Publish(string root, string stage, List<FileChange> changes, ref bool retain)
    {
        var published = new List<FileChange>();
        FileChange? installing = null;
        try
        {
            foreach (var change in changes)
            {
                var target = Path.Combine(root, change.Path);
                var source = Path.Combine(stage, change.Path);
                var backup = source + ".original";
                if (Hash(target, default) != change.BeforeHash || Hash(source, default) != change.AfterHash) throw Changed();
                UserDataStore.Check(backup);
                installing = change;
                if (change.BeforeHash is null) File.Move(source, target);
                else File.Replace(source, target, backup);
                published.Add(change);
                installing = null;
                if (Hash(backup, default) != change.BeforeHash) throw Changed();
            }
            if (changes.Any(change => Hash(Path.Combine(root, change.Path), default) != change.AfterHash)) throw Changed();
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or AppException)
        {
            // Windows 的替换失败可能留下中间态, 先确认尚未记为成功的这一个目标.
            if (installing is not null)
            {
                try { retain = Hash(Path.Combine(root, installing.Path), default) != installing.BeforeHash; }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or AppException) { retain = true; }
            }
            foreach (var change in published.AsEnumerable().Reverse())
                if (!Restore(root, stage, change)) retain = true;
            if (retain) throw new AppException("DOCUMENTATION_RECOVERY_REQUIRED", "输出文件在恢复期间发生变化, 已保留暂存和原件", 4);
            throw new AppException("DOCUMENTATION_EXPORT_ROLLED_BACK", "导出失败, 本次写入已回滚", 4);
        }
    }

    /// <summary>只撤回本次写出的内容; 其他写入者已改动的文件保留给人工核对.</summary>
    private static bool Restore(string root, string stage, FileChange change)
    {
        try
        {
            var target = Path.Combine(root, change.Path);
            var backup = Path.Combine(stage, change.Path + ".original");
            if (Hash(target, default) != change.AfterHash) return false;
            if (change.BeforeHash is null)
            {
                File.Delete(target);
                return Hash(target, default) is null;
            }
            var original = Hash(backup, default);
            if (original is null) return false;
            File.Replace(backup, target, null);
            return Hash(target, default) == original;
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or AppException) { return false; }
    }

    /// <summary>核验普通本机文件并逐块取散列, 缺失返回 null, 同名目录或链接拒绝.</summary>
    private static string? Hash(string path, CancellationToken token)
    {
        UserDataStore.Check(path);
        if (Directory.Exists(path)) throw new AppException("DOCUMENTATION_EXPORT_CONFLICT", "文档文件名已被目录占用", 3);
        return File.Exists(path) ? ChangeWorkspaceFiles.FileHash(path, token) : null;
    }

    /// <summary>拒绝非本机、卷根、设备和普通文件目标.</summary>
    private static AppException InvalidDirectory() => new("VALIDATION_ERROR", "请选择有效的本机文档输出目录");

    /// <summary>表示准备期间的基线已变化.</summary>
    private static AppException Changed() => new("STALE_BASELINE", "文档输出目标已变化, 请重新导出", 3);
}
