// FilePath    : pbi-utils\src\PbiUtils.Infrastructure\SampleData\SampleAppendPublication.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 按冻结的前后摘要发布脚手架追加文件, 保留并发内容并逐项核验回滚结果.

using System.Security.Cryptography;
using System.Text.Json;
using PbiUtils.Core;
using PbiUtils.Infrastructure.Projects;
using PbiUtils.Infrastructure.Scaffolding;
using PbiUtils.Infrastructure.Storage;

namespace PbiUtils.Infrastructure.SampleData;

/// <summary>只接受私有 staging 已验证的既有文件替换. 全程不以覆盖移动替换其他写入者的路径.</summary>
internal static class SampleAppendPublication
{
    private const string RecoveryRequired = "SAMPLE_RECOVERY_REQUIRED";

    /// <summary>提交开始后逐个核验并移出原件, 安装冻结的新内容. 失败时恢复仍匹配的文件, 保留冲突现场.</summary>
    /// <param name="root">已通过完整基线复核的工程.</param>
    /// <param name="stage">本轮私有暂存目录, 同时保存按相对路径排列的回滚材料.</param>
    /// <param name="changes">变化文件的精确前后 SHA-256.</param>
    /// <param name="retainStage">仅在回滚未能确认完成时阻止外层清理.</param>
    internal static void Publish(string root, string stage, IReadOnlyList<FileChange> changes, ref bool retainStage)
    {
        var moved = new List<(FileChange File, bool Installed)>();
        try
        {
            // 预先保存路径与两侧摘要, 即使部分文件另有改动也能按清单核验保留的原件.
            var manifest = CheckedPath(stage, "append-changes.json");
            using (var output = new FileStream(manifest, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                JsonSerializer.Serialize(output, changes);
            foreach (var file in changes)
            {
                var target = CheckedPath(root, file.Path);
                var source = CheckedPath(stage, file.Path);
                var backup = PrivatePath(stage, "rollback", file.Path);
                RequireHash(source, file.AfterHash);
                TakeExpected(target, backup, file.BeforeHash);
                moved.Add((file, false));
                UserDataStore.Check(target);
                File.Move(source, target);
                moved[^1] = (file, true);
            }
            VerifyPublished(root, changes);
        }
        catch (Exception failure) when (IsFileError(failure))
        {
            var recovered = failure is not AppException { Code: RecoveryRequired };
            foreach (var (file, installed) in moved.AsEnumerable().Reverse())
                if (!Restore(root, stage, file, installed)) recovered = false;
            if (recovered) throw new AppException(SampleDataPublication.RolledBack, "追加发布失败. 本轮修改已撤回, 原有文件及并发修改已保留.", 4);
            retainStage = true;
            throw new AppException(RecoveryRequired, $"部分追加文件无法安全恢复, 请核对当前文件、变更清单和本轮原件: {stage}", 4);
        }
    }

    /// <summary>持有全部已核验目标的只读句柄直到最后一项通过, 防止前一项在本次回读中再次改变.</summary>
    private static void VerifyPublished(string root, IReadOnlyList<FileChange> changes)
    {
        var handles = new List<FileStream>();
        try
        {
            foreach (var file in changes)
            {
                var input = File.OpenRead(CheckedPath(root, file.Path));
                handles.Add(input);
                if (Convert.ToHexStringLower(SHA256.HashData(input)) != file.AfterHash) throw Changed();
            }
        }
        finally { foreach (var handle in handles) handle.Dispose(); }
    }

    /// <summary>移走公开路径前后分别核对实际字节. 若两个检查之间目录项被替换, 原样归还实际移走的文件.</summary>
    private static void TakeExpected(string target, string privateFile, string? expected)
    {
        RequireHash(target, expected);
        File.Move(target, privateFile);
        try { RequireHash(privateFile, expected); }
        catch (Exception failure) when (IsFileError(failure))
        {
            try { UserDataStore.Check(target); File.Move(privateFile, target); }
            catch (Exception restore) when (IsFileError(restore))
            { throw new AppException(RecoveryRequired, "并发目录项已改变, 移出的文件已保留在暂存目录.", 4); }
            throw;
        }
    }

    /// <summary>恢复单项实际移动过的原件. 缺失或改写的已发布目标由外部写入者保留, 不确定时返回 false.</summary>
    /// <param name="root">原项目根.</param>
    /// <param name="stage">本轮清单和 rollback 所在私有目录.</param>
    /// <param name="file">本轮冻结的路径及前后摘要.</param>
    /// <param name="installed">本轮新文件是否已成功移入公开路径.</param>
    internal static bool Restore(string root, string stage, FileChange file, bool installed)
    {
        try
        {
            var target = CheckedPath(root, file.Path);
            if (File.Exists(target) && ChangeWorkspaceFiles.FileHash(target, default) == file.BeforeHash) return true;
            var backup = PrivatePath(stage, "rollback", file.Path);
            RequireHash(backup, file.BeforeHash);
            // 保留原始材料直至恢复回读通过; 外部修改冲突时不销毁唯一原件.
            var restored = PrivatePath(stage, "restore", file.Path);
            File.Copy(backup, restored);
            RequireHash(restored, file.BeforeHash);
            if (installed) TakeExpected(target, PrivatePath(stage, "withdrawn", file.Path), file.AfterHash);
            UserDataStore.Check(target);
            File.Move(restored, target);
            RequireHash(target, file.BeforeHash);
            return true;
        }
        catch (Exception failure) when (IsFileError(failure)) { return false; }
    }

    /// <summary>按已校验相对路径在本轮私有目录中预留父目录, 不复用或覆盖已有文件.</summary>
    private static string PrivatePath(string stage, string folder, string relative)
    {
        var path = CheckedPath(Path.Combine(stage, folder), relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        return path;
    }

    /// <summary>验证绝对位置未越出根目录并逐级拒绝链接.</summary>
    private static string CheckedPath(string root, string relative)
    {
        var path = ScaffoldModelFiles.Inside(root, relative);
        UserDataStore.Check(path);
        return path;
    }

    /// <summary>逐块核对既有文件的精确内容, 缺失、占用或内容不符均拒绝下一步移动.</summary>
    private static void RequireHash(string path, string? expected)
    {
        UserDataStore.Check(path);
        if (ChangeWorkspaceFiles.FileHash(path, default) != expected) throw Changed();
    }

    /// <summary>保留能够明确报告本地文件状态的异常类型.</summary>
    private static bool IsFileError(Exception error) => error is IOException or UnauthorizedAccessException or AppException;

    /// <summary>提交期间被冻结的输入或输出与磁盘上的真实字节不一致.</summary>
    private static AppException Changed() => new("SAMPLE_BASELINE_CHANGED", "追加文件在发布期间发生改变.", 4);
}
