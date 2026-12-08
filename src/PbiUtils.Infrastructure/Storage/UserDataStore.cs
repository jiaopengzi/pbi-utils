// FilePath    : pbi-utils\src\PbiUtils.Infrastructure\Storage\UserDataStore.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 统一用户数据目录初始化与原子文件存储.

using PbiUtils.Infrastructure.Diagnostics;
using PbiUtils.Core;

namespace PbiUtils.Infrastructure.Storage;

/// <summary>仅在当前用户主目录初始化并管理产品数据.</summary>
public static class UserDataStore
{
    /// <summary>宿主初始化统一目录, 保留已存在的用户数据.</summary>
    public static string Initialize()
    {
        var root = RuntimeEnvironment.UserDataDirectory();
        Check(root);
        Directory.CreateDirectory(root);
        Check(root);
        return root;
    }

    /// <summary>拒绝路径本身与祖先中的链接, 不跟随重定向访问用户数据.</summary>
    public static void Check(string path)
    {
        for (var current = Path.GetFullPath(path); current is not null; current = Path.GetDirectoryName(current))
        {
            try { if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0) throw new AppException("UNSAFE_USER_DATA_PATH", "用户数据目录包含链接", 3); }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
        }
    }

    /// <summary>用跨进程文件锁拒绝同时保存, 不覆盖另一个实例的数据.</summary>
    public static FileStream Lock(string path)
    {
        Check(path);
        try { return new(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException) { throw new AppException("USER_DATA_BUSY", "另一实例正在更新用户数据, 请稍后重试", 3); }
    }

    /// <summary>同目录临时文件原子替换, 原文件在失败时保留.</summary>
    public static void Write(string path, byte[] bytes)
        => Replace(path, bytes, null);

    /// <summary>只用于单文件即完整业务提交的操作. 暂存及路径检查成功后才登记不可取消边界.</summary>
    /// <param name="path">已持业务锁的目标文件.</param>
    /// <param name="bytes">完整新内容.</param>
    /// <param name="committing">持久化提交边界, 失败不替换.</param>
    /// <param name="token">替换前最后检查取消.</param>
    /// <exception cref="AppException">系统明确拒绝替换时报告原文件未被本次操作替换.</exception>
    internal static void WriteSingle(string path, byte[] bytes, Action? committing, CancellationToken token)
        => Replace(path, bytes, () => { token.ThrowIfCancellationRequested(); committing?.Invoke(); });

    /// <summary>同目录写穿后一次替换. 多文件事务由上层判断整体结果, 不将单文件失败推广到整个事务.</summary>
    private static void Replace(string path, byte[] bytes, Action? beforeReplace)
    {
        Check(path);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            { stream.Write(bytes); stream.Flush(true); }
            Check(path); Check(temporary);
            beforeReplace?.Invoke();
            try { File.Move(temporary, path, true); }
            catch (Exception error) when (beforeReplace is not null && PublicationRejection.IsAccessDenied(error) && File.Exists(temporary))
            {
                // Windows 明确拒绝访问、共享或锁冲突, 且本次唯一临时文件仍在. 其他移动异常不能推定未发布.
                throw new AppException("USER_DATA_REPLACE_DENIED", "文件被占用或没有替换权限，本次未写入。请关闭占用文件的程序或检查权限后重试。", 3);
            }
        }
        finally { Check(temporary); if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
