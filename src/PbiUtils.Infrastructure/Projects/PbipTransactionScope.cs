// FilePath    : pbi-utils\src\PbiUtils.Infrastructure\Projects\PbipTransactionScope.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 固定离线事务的 PBIP、绑定模型和报表及业务资产范围, 在源和暂存使用同一套清单.

using PbiUtils.Application.Models;
using PbiUtils.Core;
using PbiUtils.Infrastructure.Storage;
using PbiUtils.Infrastructure.TemplateMeasures;
using static PbiUtils.Infrastructure.Projects.ChangeWorkspaceFiles;

namespace PbiUtils.Infrastructure.Projects;

/// <summary>记录相对于事务根的绑定路径, 不遍历同级工程、用户文件或 Git 历史.</summary>
internal sealed record PbipTransactionScope(string Entry, string Report, string Model)
{
    /// <summary>从权威读取器实际访问的绑定文件确定事务范围, 兼容嵌套 PBIP 布局.</summary>
    /// <param name="snapshot">当前入口重新读取的模型和报表清单.</param>
    /// <param name="root">宿主由入口确定的工程根目录.</param>
    /// <returns>可在源目录及私有暂存目录重复使用的相对路径.</returns>
    internal static PbipTransactionScope Bind(ProjectSnapshot snapshot, string root)
    {
        var directory = Path.GetDirectoryName(snapshot.ProjectPath)!;
        string FolderOf(string definition)
        {
            var file = snapshot.Files.Single(file => Path.GetFileName(file.Path).Equals(definition, StringComparison.OrdinalIgnoreCase));
            return Path.GetRelativePath(root, Path.GetDirectoryName(Resolve(directory, file.Path, directory))!);
        }
        return new(Path.GetRelativePath(root, snapshot.ProjectPath), FolderOf("definition.pbir"), FolderOf("definition.pbism"));
    }

    /// <summary>计算选中定义、报表资源和项目业务资产的完整指纹, 只检查选中模型的待应用查询.</summary>
    /// <param name="root">本轮的工程根或其暂存根.</param>
    /// <param name="token">枚举和逐块计算指纹的取消令牌.</param>
    /// <returns>按根相对路径记录的文件指纹, 包括新增和删除的检测范围.</returns>
    /// <exception cref="AppException">路径不安全、模型存在草稿或选中内容超过预算.</exception>
    internal Dictionary<string, string> Inventory(string root, CancellationToken token)
    {
        var model = Path.Combine(root, Model);
        var report = Path.Combine(root, Report);
        var pending = Path.Combine(model, ".pbi", "unappliedChanges.json");
        UserDataStore.Check(pending);
        if (File.Exists(pending)) throw new AppException("UNAPPLIED_CHANGES", "当前模型存在未应用的更改, 请先在 Desktop 处理", 3);

        Dictionary<string, string> files = new(StringComparer.Ordinal);
        long size = 0;
        long definitionBytes = 0;
        foreach (var path in new[] {
            Path.Combine(root, Entry), Path.Combine(report, "definition.pbir"), Path.Combine(report, "report.json"),
            Path.Combine(model, "definition.pbism"), Path.Combine(model, "model.bim"), Path.Combine(root, TemplateMeasureConfigurationFile.RelativePath) })
        {
            UserDataStore.Check(path);
            if (File.Exists(path)) Add(path);
        }
        foreach (var directory in new[] {
            Path.Combine(model, "definition"), Path.Combine(report, "definition"), Path.Combine(report, "StaticResources"),
            Path.Combine(report, "CustomVisuals"), Path.Combine(root, "data"), Path.Combine(root, "config") })
        {
            UserDataStore.Check(directory);
            if (Directory.Exists(directory)) Walk(directory);
        }
        return files;

        // 同级 CSV 资产使用独立的大容量预算; 每个实际文件只计入一次.
        void Add(string path)
        {
            token.ThrowIfCancellationRequested();
            CheckNoLinks(path);
            var relative = Path.GetRelativePath(root, path).Replace('\\', '/');
            if (files.ContainsKey(relative)) return;
            var length = new FileInfo(path).Length;
            size += length;
            if (!relative.StartsWith("data/", StringComparison.OrdinalIgnoreCase) || !Path.GetExtension(path).Equals(".csv", StringComparison.OrdinalIgnoreCase))
                definitionBytes += length;
            if (size > 8L * 1024 * 1024 * 1024 || definitionBytes > 128L * 1024 * 1024 || files.Count >= 10000)
                throw new AppException("PROJECT_TOO_LARGE", "工程定义或资产超出独立大小限制", 3);
            files.Add(relative, FileHash(path, token));
        }

        // 仅递归已核对的目录, 版本库元数据既不参与预算也不复制.
        void Walk(string directory)
        {
            token.ThrowIfCancellationRequested();
            CheckNoLinks(directory);
            foreach (var file in Directory.EnumerateFiles(directory))
                if (!Path.GetFileName(file).Equals(".git", StringComparison.OrdinalIgnoreCase)) Add(file);
            foreach (var child in Directory.EnumerateDirectories(directory))
                if (!Path.GetFileName(child).Equals(".git", StringComparison.OrdinalIgnoreCase)) Walk(child);
        }
    }
}
