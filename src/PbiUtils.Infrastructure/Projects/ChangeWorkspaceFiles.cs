// FilePath    : pbi-utils\src\PbiUtils.Infrastructure\Projects\ChangeWorkspaceFiles.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 复用 PBIP 文件快照、路径核验与逐文件恢复, 不持有准备计划或提交状态.

using PbiUtils.Infrastructure.Storage;
using PbiUtils.Infrastructure.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using PbiUtils.Application;
using PbiUtils.Core;
using PbiUtils.Infrastructure.Scaffolding;

using PbiUtils.Infrastructure.Models.Configuration;

namespace PbiUtils.Infrastructure.Projects;

/// <summary>本轮事务的根相对文件路径与替换前后 SHA-256; null 表示文件不存在.</summary>
internal sealed record FileChange(string Path, string? BeforeHash, string? AfterHash);

/// <summary>文件操作只消费 owner 提供的已冻结事实, 不决定模型写入权限或提交时机.</summary>
internal static class ChangeWorkspaceFiles
{
    /// <summary>同一 PBIP 的模型与报表事务共用当前用户下的跨进程写租约.</summary>
    /// <param name="entry">宿主已核实的完整 PBIP 入口.</param>
    /// <param name="userDirectory">宿主管理的用户根, 空值使用当前用户目录.</param>
    /// <returns>调用方在提交与回读完成后释放的独占文件锁.</returns>
    /// <exception cref="AppException">租约路径含链接或已有操作持锁.</exception>
    internal static FileStream LockProject(string entry, string? userDirectory)
    {
        var transactionRoot = Path.Combine(userDirectory ?? RuntimeEnvironment.UserDataDirectory(), "transactions", "pbip");
        UserDataStore.Check(transactionRoot);
        Directory.CreateDirectory(transactionRoot);
        var identity = Hash(Encoding.UTF8.GetBytes(Path.GetFullPath(entry).ToUpperInvariant()));
        return UserDataStore.Lock(Path.Combine(transactionRoot, identity + ".lock"));
    }

    /// <summary>只向事务自有的普通文件复制字节, 不将来源的只读位或其他属性带入暂存和回滚目录.</summary>
    /// <param name="from">本轮核验的来源文件.</param>
    /// <param name="destination">事务私有目录中的目标文件.</param>
    /// <param name="overwrite">仅替换已复制到暂存中的配置资产时启用.</param>
    /// <param name="token">可在复制大文件的各个块之间取消.</param>
    /// <returns>文件复制结束且两侧句柄已释放的任务.</returns>
    /// <exception cref="IOException">来源或目标无法完整读写.</exception>
    internal static async Task CopyPrivateFileAsync(string from, string destination, bool overwrite, CancellationToken token)
    {
        UserDataStore.Check(from);
        UserDataStore.Check(destination);
        using var input = new FileStream(from, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, useAsync: true);
        using var output = new FileStream(destination, overwrite ? FileMode.Create : FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, useAsync: true);
        await input.CopyToAsync(output, token).ConfigureAwait(false);
    }

    /// <summary>大资产逐块复制到同目录临时文件后替换, 不将 CSV 整块载入内存.</summary>
    internal static void CopyAtomic(string from, string destination)
    {
        UserDataStore.Check(from); UserDataStore.Check(destination);
        var temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var input = new FileStream(from, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.SequentialScan))
            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { input.CopyTo(output, 65536); output.Flush(true); }
            UserDataStore.Check(destination); UserDataStore.Check(temporary); File.Move(temporary, destination, true);
        }
        finally { UserDataStore.Check(temporary); if (File.Exists(temporary)) File.Delete(temporary); }
    }

    /// <summary>回滚从本轮已验证的磁盘备份流式恢复, 外部改写继续保留并报待核验.</summary>
    internal static bool RestoreWrittenFilesFromBackup(string source, string backup, IReadOnlyList<FileChange> changes, IReadOnlyList<string> written)
    {
        var complete = true;
        var byPath = changes.ToDictionary(change => change.Path, StringComparer.Ordinal);
        foreach (var file in written.Reverse())
        {
            try
            {
                var destination = Path.Combine(source, file); UserDataStore.Check(destination);
                var change = byPath[file];
                var current = File.Exists(destination) ? FileHash(destination, CancellationToken.None) : null;
                if (current == change.BeforeHash) continue;
                if (current != change.AfterHash) { complete = false; continue; }
                if (change.BeforeHash is null) { if (File.Exists(destination)) File.Delete(destination); continue; }
                var original = Path.Combine(backup, file); UserDataStore.Check(original);
                if (!File.Exists(original) || FileHash(original, CancellationToken.None) != change.BeforeHash) { complete = false; continue; }
                CopyAtomic(original, destination);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or AppException) { complete = false; }
        }
        return complete;
    }

    /// <summary>完整文件清单必须一致, 包括新增和删除.</summary>
    internal static void AssertSame(Dictionary<string, string> expected, Dictionary<string, string> current)
    {
        if (expected.Count != current.Count || expected.Any(p => current.GetValueOrDefault(p.Key) != p.Value))
            throw new AppException("STALE_BASELINE", "源工程或 staging 已改变, 请重新预览", 3);
    }
    /// <summary>计算文件或计划指纹.</summary>
    internal static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
    /// <summary>所有整树清单均逐块计算, 不按文件大小分配内存.</summary>
    internal static string FileHash(string path, CancellationToken token) => ModelConfigurationOwnership.FileHash(path, token);
    /// <summary>判断规范路径是否位于根中.</summary>
    internal static bool Inside(string root, string path) => Path.GetRelativePath(root, path) is var r && r != ".." && !r.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) && !Path.IsPathRooted(r);
    /// <summary>只解析 staging 内已存在的相对绑定.</summary>
    internal static string Resolve(string from, string relative, string root)
    {
        if (Path.IsPathRooted(relative) || relative.Contains(':')) throw new AppException("UNSAFE_PROJECT_PATH", "不支持绝对绑定");
        var path = Path.GetFullPath(Path.Combine(from, relative));
        if (!Inside(root, path)) throw new AppException("UNSAFE_PROJECT_PATH", "路径超出工程");
        CheckNoLinks(path);
        return path;
    }
    /// <summary>不跟随目标或父级的文件链接, 网络目录不作为发布根.</summary>
    internal static void CheckNoLinks(string path)
    {
        if (path.StartsWith("\\\\", StringComparison.Ordinal)) throw new AppException("UNSAFE_PROJECT_PATH", "仅支持本机目录", 3);
        for (var current = path; current is not null; current = Path.GetDirectoryName(current))
            if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0) throw new AppException("UNSAFE_PROJECT_PATH", "路径包含链接或重解析点", 3);
    }
}
