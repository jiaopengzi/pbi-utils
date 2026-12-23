// FilePath    : pbi-utils\src\PbiUtils.Infrastructure\Storage\ExportFilePublication.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 文档和 UDF 导出共用现有目录内的多文件发布、回读与回滚.

using PbiUtils.Core;
using PbiUtils.Infrastructure.Projects;

namespace PbiUtils.Infrastructure.Storage;

/// <summary>既有目录内已完成暂存的固定文件集的提交结果. 无法证明已回滚时必须保留暂存.</summary>
internal enum ExportPublicationResult { Published, RolledBack, RecoveryRequired }

/// <summary>仅在调用方持锁且已进入提交阶段后使用. 路径均由业务端固定, 不接受外部文件列表.</summary>
internal static class ExportFilePublication
{
    /// <summary>原子替换每个既有文件并保留实际被换出的字节; 逐个记录进入回滚集合的目标.</summary>
    /// <param name="root">已核验的本机输出根目录.</param>
    /// <param name="stage">同卷暂存根, 使用与目标相同的相对路径.</param>
    /// <param name="changes">含前后摘要的固定文件集, 新增文件的前摘要为 null, 经确认移除时后摘要为 null.</param>
    /// <returns>实际回读结果. 文件或链接检查失败时仅恢复仍属于本轮的写入.</returns>
    internal static ExportPublicationResult Publish(string root, string stage, IReadOnlyList<FileChange> changes)
    {
        var published = new List<FileChange>();
        var created = new Stack<string>();
        FileChange? installing = null;
        try
        {
            foreach (var change in changes)
            {
                var target = Path.Combine(root, change.Path);
                var source = Path.Combine(stage, change.Path);
                var backup = source + ".original";
                if (Hash(target, default) != change.BeforeHash || Hash(source, default) != change.AfterHash) throw new IOException("导出文件基线已变化");
                UserDataStore.Check(backup);
                if (change.BeforeHash is null)
                {
                    var missing = new Stack<string>();
                    for (var parent = Path.GetDirectoryName(target)!; !Directory.Exists(parent); parent = Path.GetDirectoryName(parent)!)
                    {
                        UserDataStore.Check(parent);
                        missing.Push(parent);
                    }
                    foreach (var parent in missing)
                    {
                        UserDataStore.Check(parent);
                        Directory.CreateDirectory(parent);
                        created.Push(parent);
                    }
                    UserDataStore.Check(target);
                }
                installing = change;
                if (change.BeforeHash is null) File.Move(source, target);
                else if (change.AfterHash is null) File.Move(target, backup);
                else File.Replace(source, target, backup);
                published.Add(change);
                installing = null;
                if (Hash(backup, default) != change.BeforeHash) throw new IOException("导出文件基线已变化");
            }
            if (changes.Any(change => Hash(Path.Combine(root, change.Path), default) != change.AfterHash)) throw new IOException("导出文件基线已变化");
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or AppException)
        {
            var retain = false;
            // Windows 的替换失败可能留下中间态, 先确认尚未记为成功的这一个目标.
            if (installing is not null)
            {
                try { retain = Hash(Path.Combine(root, installing.Path), default) != installing.BeforeHash; }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or AppException) { retain = true; }
            }
            foreach (var change in published.AsEnumerable().Reverse())
                if (!Restore(root, stage, change)) retain = true;
            foreach (var directory in created)
            {
                try
                {
                    UserDataStore.Check(directory);
                    if (Directory.Exists(directory) && !Directory.EnumerateFileSystemEntries(directory).Any()) Directory.Delete(directory);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or AppException) { retain = true; }
            }
            return retain ? ExportPublicationResult.RecoveryRequired : ExportPublicationResult.RolledBack;
        }
        return ExportPublicationResult.Published;
    }

    /// <summary>只撤回本次写出的内容; 其他写入者已改动的文件保留给人工核对.</summary>
    private static bool Restore(string root, string stage, FileChange change)
    {
        try
        {
            var target = Path.Combine(root, change.Path);
            var displaced = Path.Combine(stage, change.Path);
            var backup = displaced + ".original";
            if (Hash(displaced, default) is not null || Hash(target, default) != change.AfterHash) return false;
            // 再核验实际换出的字节. 若其他写入者在摘要核验后修改目标, 暂存保留其版本供恢复.
            if (change.BeforeHash is null)
            {
                File.Move(target, displaced);
                if (Hash(displaced, default) == change.AfterHash) return Hash(target, default) is null;
                File.Move(displaced, target);
                return false;
            }
            var original = Hash(backup, default);
            if (original is null) return false;
            if (change.AfterHash is null)
            {
                File.Move(backup, target);
                return original == change.BeforeHash && Hash(target, default) == original;
            }
            File.Replace(backup, target, displaced);
            return original == change.BeforeHash && Hash(target, default) == original && Hash(displaced, default) == change.AfterHash;
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or AppException) { return false; }
    }

    /// <summary>核验普通文件与祖先路径后读取散列, 缺失返回 null, 同名目录或链接拒绝.</summary>
    private static string? Hash(string path, CancellationToken token)
    {
        UserDataStore.Check(path);
        if (Directory.Exists(path)) throw new IOException("导出目标被目录占用");
        return File.Exists(path) ? ChangeWorkspaceFiles.FileHash(path, token) : null;
    }
}
