// FilePath    : pbi-utils\src\PbiUtils.Infrastructure\Udf\LocalUdfExportLock.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 生成可提交的函数版本清单, 隔离本地身份并校验文档归属.

using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using PbiUtils.Application.Input;
using PbiUtils.Application.Udf;
using PbiUtils.Core;
using PbiUtils.Infrastructure.Projects;
using PbiUtils.Infrastructure.Udf.Packages;

namespace PbiUtils.Infrastructure.Udf;

/// <summary>仓库只保留可公开的精确依赖, 不包含本地存储键、私有源或路径.</summary>
internal sealed record ExportDependency(string Name, string Version, string Source);

/// <summary>函数级元数据与内容指纹. 文档指纹单独用于移除前的归属核验.</summary>
internal sealed record ExportMember(string Name, string Version, string Hash, string DocumentHash, string Description, string Tags,
    string Authors, string ReleaseNotes, ExportDependency[] Dependencies);

/// <summary>包根目录的选择清单. 安装顺序由当前依赖和包清单重新计算, 不从上次导出的顺序推导版本.</summary>
internal sealed record LocalUdfExportLock(int SchemaVersion, string PackageId, ExportMember[] Functions,
    LocalUdfInstallStep[]? InstallationOrder = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string[]? ExcludedNameHashes = null)
{
    internal const int MaxBytes = 8 * 1024 * 1024;
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        WriteIndented = true,
        NewLine = "\n",
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    /// <summary>从已校验的函数名推导唯一相对文档路径, 拒绝设备名、目录分隔符及尾随点.</summary>
    internal static string Document(string name)
    {
        if (name.EndsWith('.') || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || SampleData.SampleOutputDirectory.IsDeviceName(name))
            throw new AppException("UDF_EXPORT_FILENAME", "函数名无法用作本地文档文件名");
        return "docs/functions/" + name + ".md";
    }

    /// <summary>按目标包 ID 读取上次锁定的函数. 可缺省安装顺序, 损坏或未知版本不降级为首次导出.</summary>
    internal static LocalUdfExportLock? Read(string id, byte[]? bytes)
    {
        if (bytes is null) return null;
        try
        {
            using var document = UdfJson.Parse(bytes);
            var value = document.RootElement.Deserialize<LocalUdfExportLock>(Json);
            if (value is not { SchemaVersion: 1, Functions.Length: > 0 and <= 1024 } || value.PackageId != id) throw Invalid();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in value.Functions)
            {
                if (item is null || !seen.Add(item.Name) || !item.Name.StartsWith(id + ".", StringComparison.OrdinalIgnoreCase) ||
                    !InputValidation.IsDigest(item.Hash) || !InputValidation.IsDigest(item.DocumentHash) ||
                    item.Description.Length > 300 || item.Authors.Length > 128 || item.Tags.Length > 128 ||
                    item.ReleaseNotes.Length > 1000 || item.Dependencies.Length > 128) throw Invalid();
                UdfValidation.PackageIdentity(item.Name, item.Version);
                _ = Document(item.Name);
                var dependencies = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var dep in item.Dependencies)
                {
                    if (dep is null || !dependencies.Add(dep.Name) || dep.Source is not ("local" or "daxlib" or "custom")) throw Invalid();
                    UdfValidation.PackageIdentity(dep.Name, dep.Version);
                }
            }
            if (document.RootElement.TryGetProperty("installationOrder", out _)) value.ValidateOrder();
            if (document.RootElement.TryGetProperty("excludedNameHashes", out _))
            {
                // 排除项只参与默认选择, 不得伪装成已发布成员, 也不能用于推导文件路径.
                if (value.ExcludedNameHashes is not { Length: > 0 } hashes) throw Invalid();
                var excluded = new HashSet<string>(StringComparer.Ordinal);
                foreach (var hash in hashes)
                    if (!InputValidation.IsDigest(hash) || !excluded.Add(hash)) throw Invalid();
                if (seen.Any(name => excluded.Contains(LocalUdfExportHistory.NameHash(name)))) throw Invalid();
            }
            return value;
        }
        catch (Exception error) when (error is JsonException or AppException) { throw Invalid(); }
    }

    /// <summary>验证公开来源、版本、无重复步骤及目标包成员. 不允许内部来源 ID 写入公开清单.</summary>
    /// <exception cref="AppException">顺序内容无效或末项与本包清单不符.</exception>
    private void ValidateOrder()
    {
        if (InstallationOrder is not { Length: > 0 }) throw Invalid();
        var packages = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var functions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var step in InstallationOrder)
        {
            if (step is null || step.Source is not ("local" or "daxlib" or "custom") || step.Functions is null)
                throw Invalid();
            if (step.PackageId is { } id)
            {
                UdfValidation.PackageIdentity(id, step.Version);
                if (!packages.Add(step.Source + "|" + id) || step.Source == "local" && step.Functions.Length == 0) throw Invalid();
            }
            else if (step.Source != "local" || step.Functions.Length != 1) throw Invalid();
            foreach (var name in step.Functions)
            {
                UdfValidation.PackageIdentity(name, step.Version);
                if (!functions.Add(name)) throw Invalid();
            }
        }
        var target = InstallationOrder[^1];
        if (target.Source != "local" || target.PackageId != PackageId ||
            !target.Functions.SequenceEqual(Functions.Select(f => f.Name), StringComparer.Ordinal)) throw Invalid();
    }

    /// <summary>校验本轮安装顺序并生成确定的 UTF-8 JSON, 无效或超出容量时拒绝发布.</summary>
    internal byte[] Serialize()
    {
        ValidateOrder();
        var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(this, Json) + "\n");
        return bytes.Length <= MaxBytes && Functions.Length <= 1024 ? bytes : throw Invalid();
    }

    /// <summary>保留函数 Markdown 正文和标题. 未填写正文时使用函数注释.</summary>
    internal static string Markdown(LocalUdfEntry entry)
    {
        var text = entry.Definition.Description;
        if (string.IsNullOrWhiteSpace(text)) text = entry.Function!.Description;
        if (string.IsNullOrWhiteSpace(text)) text = "# " + entry.Definition.Name;
        return text.ReplaceLineEndings("\n").TrimEnd('\n') + "\n";
    }

    /// <summary>归一化 Git 行尾差异, 对函数定义和将公开的元数据、文档、依赖生成摘要.</summary>
    internal static ExportMember Member(LocalUdfEntry entry)
    {
        var definition = entry.Definition;
        var metadata = definition.Metadata;
        var dependencies = definition.Dependencies.Select(d =>
        {
            UdfValidation.PackageIdentity(d.Function, d.Version);
            return new ExportDependency(d.Function, d.Version, d.Source is "local" or "daxlib" ? d.Source : "custom");
        }).OrderBy(d => d.Name, StringComparer.Ordinal).ToArray();
        var member = new ExportMember(definition.Name, definition.Version, "", DocumentHash(Markdown(entry)),
            metadata?.Description.ReplaceLineEndings("\n") ?? "", metadata?.Tags ?? "", metadata?.Authors ?? "",
            metadata?.ReleaseNotes?.ReplaceLineEndings("\n") ?? "", dependencies);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new { tmdl = definition.Tmdl.ReplaceLineEndings("\n"), member }, Json);
        return member with { Hash = ChangeWorkspaceFiles.Hash(bytes) };
    }

    /// <summary>移除文档之前允许 Git 自动转换 CRLF, 其他变化需要人工处理.</summary>
    internal static string DocumentHash(string text) => ChangeWorkspaceFiles.Hash(Encoding.UTF8.GetBytes(text.ReplaceLineEndings("\n")));

    private static AppException Invalid() => new("UDF_EXPORT_LOCK", "函数版本清单无效, 请检查 functions.lock.json");
}
