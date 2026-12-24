// FilePath    : pbi-utils\src\PbiUtils.Infrastructure\Udf\LocalUdfManifestSync.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 按字段合并 DAX Lib 清单和 PNG 图标, 保留包作者的手工编辑并记录下次比较用的指纹.

using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using PbiUtils.Application.Input;
using PbiUtils.Application.Udf;
using PbiUtils.Core;
using PbiUtils.Infrastructure.Projects;
using PbiUtils.Infrastructure.Udf.Packages;

namespace PbiUtils.Infrastructure.Udf;

/// <summary>清单字段单独记录在包根, 不改变发布器严格校验的函数锁结构, 不向 src 写入跟踪信息.</summary>
internal static class LocalUdfManifestSync
{
    private sealed record Field(string? Hash, bool Managed);
    private sealed record Snapshot(int SchemaVersion, string PackageId, Dictionary<string, Field> Fields);

    private static readonly string[] Names = ["$schema", "id", "version", "authors", "description", "tags",
        "releaseNotes", "projectUrl", "repositoryUrl", "icon", "readme"];
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        WriteIndented = true,
        NewLine = "\n"
    };

    /// <summary>从本次实际选中的函数计算清单, 将清单、图标和字段指纹加入同一文件事务.</summary>
    /// <param name="source">已验证的原清单或用户在本轮确认的新包草稿.</param>
    /// <param name="prefix">宿主限定的包相对路径.</param>
    /// <param name="creating">是否新建包, 新建时四个表单字段无条件以确认值为准.</param>
    /// <param name="selection">已锁定版本及依赖的函数集合.</param>
    /// <param name="store">持锁读取选中函数的原始图标.</param>
    /// <param name="read">记录原始文件基线的有界读取函数.</param>
    /// <param name="files">批次待发布文件. 仅接收固定名称.</param>
    /// <param name="token">逐图标响应取消.</param>
    /// <returns>合并后的源包和发生变化的清单字段, 含手工编辑及图标内容变化. 格式或图标不合法时中止预览.</returns>
    internal static (LocalUdfExportSource Source, string[] Changes) Prepare(LocalUdfExportSource source, string prefix, bool creating,
        LocalUdfExportSelection selection, LocalUdfStore store, Func<string, int, byte[]?> read,
        Dictionary<string, byte[]> files, CancellationToken token)
    {
        var lockPath = prefix + "manifest.lock.json";
        var previous = ReadSnapshot(read(lockPath, 8192), source.Id);
        if (creating && previous is not null) throw LocalUdfExportService.Changed();
        using var document = UdfJson.Parse(source.Parts["manifest.daxlib"]);
        var original = document.RootElement.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString()!);
        var fields = new Dictionary<string, string>(original);
        var tracked = new Dictionary<string, Field>();
        var changed = new HashSet<string>();
        var functions = selection.Functions.OrderBy(e => e.Definition.Name, StringComparer.OrdinalIgnoreCase).ToArray();
        var metadata = functions.Select(e => e.Definition.Metadata).ToArray();
        var authors = LocalUdfExportVersions.JoinValues(metadata.Select(m => m?.Authors));
        var tags = LocalUdfExportVersions.JoinValues(metadata.Select(m => m?.Tags));
        var conflicts = new HashSet<string>();
        var repository = Unique("repositoryUrl", metadata.Select(m => m?.RepositoryUrl));
        var homepage = Unique("projectUrl", metadata.Select(m => m?.ProjectUrl));
        var notes = Unique("releaseNotes", metadata.Select(m => m?.ReleaseNotes));
        var icon = SelectIcon(functions, store, conflicts, token);
        var iconPath = prefix + "src/icon.png";
        // 已有未声明的 PNG 也要先校验并保留. 清单已声明但图片丢失时, 只从无歧义的有效图标补齐.
        var priorIcon = original.ContainsKey("icon") || icon is not null ? read(iconPath, LocalUdfExportSource.MaxAsset) : null;
        if (priorIcon is not null && !UdfPackageMetadataReader.IsStaticPng(priorIcon, LocalUdfExportSource.MaxAsset)) throw Invalid();
        var repairIcon = original.ContainsKey("icon") && priorIcon is null;
        if (repairIcon && icon is null) throw Invalid();

        // 先确定包最终使用的仓库地址, 再为缺少主页的包提供链接. 清单序列化仍按 schema 顺序.
        foreach (var name in Names.OrderBy(name => name == "projectUrl"))
        {
            var old = original.GetValueOrDefault(name);
            var last = previous?.Fields[name];
            var currentHash = name == "icon" && repairIcon ? null : Fingerprint(name, old, priorIcon);
            var inherited = name switch
            {
                "authors" => authors.Length <= 128 ? authors : null,
                "description" => LocalUdfExportVersions.Summary(metadata),
                "tags" => tags.Length <= 128 ? tags : null,
                "releaseNotes" => notes,
                "projectUrl" => homepage ?? fields.GetValueOrDefault("repositoryUrl"),
                "repositoryUrl" => repository,
                "icon" => icon is null ? null : LocalUdfMetadata.DefaultIcon,
                _ => null
            };
            if (string.IsNullOrWhiteSpace(inherited)) inherited = null;
            var required = name is "authors" or "description";
            var fixedField = name is "$schema" or "id" or "version" or "readme";
            var manual = last is not null && (last.Hash != currentHash || !last.Managed);
            // 首次接管只补空缺. 之后仅当上次自动填入的值仍未被改过时跟随精确版本.
            var managed = !fixedField && !manual && (last is not null || old is null ||
                (old == inherited && (name != "icon" || SameImage(priorIcon, icon))));
            if (name == "icon" && repairIcon) managed = true;
            if (managed && !conflicts.Contains(name) && !(name == "tags" && tags.Length > 128))
            {
                if (inherited is not null) fields[name] = inherited;
                else if (!required) fields.Remove(name);
            }
            if (name == "icon" && fields.ContainsKey(name))
            {
                if (old is null && priorIcon is not null && !SameImage(priorIcon, icon)) managed = false;
                var bytes = managed && icon is not null ? icon : priorIcon ?? throw Invalid();
                source.Parts["icon.png"] = bytes;
                files.Add(iconPath, bytes);
            }
            // 清空声明不删除旧图标文件. 图标比较实际 PNG 内容, 不仅比较固定路径.
            var hash = Fingerprint(name, fields.GetValueOrDefault(name), source.Parts.GetValueOrDefault("icon.png"));
            tracked.Add(name, new(hash, managed));
            if (creating ? hash is not null : hash != currentHash || last is not null && hash != last.Hash)
                changed.Add(name);
        }
        if (creating || fields.Count != original.Count || fields.Any(p => p.Value != original.GetValueOrDefault(p.Key)))
        {
            var ordered = Names.Where(fields.ContainsKey).ToDictionary(name => name, name => fields[name]);
            source.Parts["manifest.daxlib"] = LocalUdfExportSource.SerializeManifest(ordered);
        }
        if (fields["description"] != source.Description && fields["description"].Contains("pbi-utils:functions:", StringComparison.OrdinalIgnoreCase))
            throw Invalid();
        files.Add(prefix + LocalUdfExportSource.ManifestPath, source.Parts["manifest.daxlib"]);
        files.Add(lockPath, Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new Snapshot(1, source.Id, tracked), Json) + "\n"));
        return (source with { Description = fields["description"] }, [.. Names.Where(changed.Contains)]);

        // 多函数没有一致的非空值时保持现有包信息, 不把排序靠前的成员当成包的唯一来源.
        string? Unique(string name, IEnumerable<string?> candidates)
        {
            var values = candidates.Where(v => !string.IsNullOrWhiteSpace(v)).Distinct(StringComparer.Ordinal).Take(2).ToArray();
            if (values.Length < 2) return values.FirstOrDefault();
            conflicts.Add(name);
            return null;
        }
    }

    /// <summary>逐个读取选中函数的有效静态 PNG. 多种不同图标不自动选取, 不读取未选版本.</summary>
    private static byte[]? SelectIcon(LocalUdfEntry[] functions, LocalUdfStore store, HashSet<string> conflicts, CancellationToken token)
    {
        byte[]? selected = null;
        foreach (var entry in functions)
        {
            token.ThrowIfCancellationRequested();
            if (entry.Definition.Metadata?.Icon is null) continue;
            var bytes = store.ReadExportIcon(entry);
            if (!UdfPackageMetadataReader.IsStaticPng(bytes, LocalUdfExportSource.MaxAsset)) throw Invalid();
            if (selected is not null && !SameImage(selected, bytes))
            {
                conflicts.Add("icon");
                return null;
            }
            selected = bytes;
        }
        return selected;
    }

    /// <summary>比较两个已校验图标的原始文件内容.</summary>
    private static bool SameImage(byte[]? one, byte[]? two) => one.AsSpan().SequenceEqual(two);

    /// <summary>使用值的原始内容比较, JSON 排版不影响单个字段的指纹.</summary>
    private static string? Fingerprint(string name, string? value, byte[]? icon) =>
        value is null ? null : ChangeWorkspaceFiles.Hash(name == "icon" ? icon ?? throw Invalid() : Encoding.UTF8.GetBytes(value));

    /// <summary>只接受当前包的完整字段集, 损坏时不得当作未跟踪的清单重新覆盖.</summary>
    private static Snapshot? ReadSnapshot(byte[]? bytes, string id)
    {
        if (bytes is null) return null;
        try
        {
            using var document = UdfJson.Parse(bytes);
            var state = document.RootElement.Deserialize<Snapshot>(Json);
            if (state is not { SchemaVersion: 1 } || state.PackageId != id || state.Fields.Count != Names.Length ||
                Names.Any(name => !state.Fields.TryGetValue(name, out var field) || field is null ||
                    field.Hash is not null && !InputValidation.IsDigest(field.Hash))) throw Invalid();
            return state;
        }
        catch (JsonException) { throw Invalid(); }
    }

    private static AppException Invalid() => new("UDF_EXPORT_MANIFEST", "请核对包清单、manifest.lock.json 和图标。图标须为不超过 100 KiB、长宽不超过 1024 的静态 PNG");
}
