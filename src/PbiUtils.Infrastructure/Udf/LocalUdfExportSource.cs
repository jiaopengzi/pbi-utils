// FilePath    : pbi-utils\src\PbiUtils.Infrastructure\Udf\LocalUdfExportSource.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 校验 DAX Lib 模板并使用 TOM 生成、回读源包定义和说明.

using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AnalysisServices.Tabular.Tmdl;
using PbiUtils.Application.Udf;
using PbiUtils.Core;
using PbiUtils.Infrastructure.Storage;
using PbiUtils.Infrastructure.Udf.Packages;
using TOM = Microsoft.AnalysisServices.Tabular;

namespace PbiUtils.Infrastructure.Udf;

/// <summary>已验证的源包. 原始清单与已声明图标经过核验后在内存中合并本轮选中函数的元数据.</summary>
internal sealed partial record LocalUdfExportSource(string Id, string Version, string Description, Dictionary<string, byte[]> Parts)
{
    internal const string ManifestPath = "src/manifest.daxlib";
    internal const int MaxAsset = 100 * 1024;
    private const string IdToken = "__PLACEHOLDER_PACKAGE_ID__";
    private const string VersionToken = "__PLACEHOLDER_PACKAGE_VERSION__";
    private static readonly JsonSerializerOptions ManifestJson = new()
    {
        WriteIndented = true,
        NewLine = "\n",
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    /// <summary>创建标准清单的初始字段. 选定实际函数版本后再合并可选信息和包内图标.</summary>
    /// <param name="draft">来自当前预览的包信息, 不可指定文件名或输出路径.</param>
    /// <returns>可供同一清单读取器校验的 UTF-8 字节. 拒绝会破坏后续 README 索引边界的说明.</returns>
    private static byte[] CreateManifest(LocalUdfExportManifest draft)
    {
        if (string.IsNullOrWhiteSpace(draft.Description) ||
            draft.Description.Contains("pbi-utils:functions:", StringComparison.OrdinalIgnoreCase)) throw Invalid();
        var fields = new Dictionary<string, string>
        {
            ["$schema"] = "https://raw.githubusercontent.com/daxlib/daxlib/refs/heads/main/schemas/manifest/1.0.0/manifest.1.0.0.schema.json",
            ["id"] = draft.Id,
            ["version"] = draft.Version,
            ["authors"] = draft.Authors,
            ["description"] = draft.Description,
            ["readme"] = "/README.md"
        };
        return SerializeManifest(fields);
    }

    /// <summary>将已校验的清单字段写为稳定的 UTF-8 JSON, 供预览、回读与发布共用.</summary>
    internal static byte[] SerializeManifest(Dictionary<string, string> fields) =>
        Encoding.UTF8.GetBytes(JsonSerializer.Serialize(fields, ManifestJson) + "\n");

    /// <summary>按清单 1.0.0 校验字段和固定文件布局, 不使用清单中的 URL 或路径访问任意资源.</summary>
    /// <param name="root">已验证的本机目录.</param>
    /// <param name="prefix">空串或经限定名验证的包目录前缀.</param>
    /// <param name="read">读取已有清单并记录基线. 在本轮实际选择确定后再读取和校验图标.</param>
    /// <param name="draft">仅缺少目标清单时允许传入, 使用与现有清单相同的校验.</param>
    /// <returns>已验证的清单身份和包内原始字节. 格式及布局冲突时整批拒绝.</returns>
    internal static LocalUdfExportSource Read(string root, string prefix, Func<string, int, byte[]?> read, LocalUdfExportManifest? draft)
    {
        var lib = Path.Combine(root, prefix + "src/lib");
        UserDataStore.Check(lib);
        // 缺少 lib 时由发布器与 functions.tmdl 一起创建, 不允许同名普通文件占用目录.
        if (File.Exists(lib)) throw LocalUdfExportService.InvalidDirectory();
        var parts = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var bytes = draft is null ? read(prefix + ManifestPath, MaxAsset) ?? throw LocalUdfExportService.Changed() : CreateManifest(draft);
            parts.Add("manifest.daxlib", bytes);
            using var document = UdfJson.Parse(bytes);
            var manifest = document.RootElement;
            if (manifest.ValueKind != JsonValueKind.Object) throw Invalid();
            foreach (var property in manifest.EnumerateObject())
            {
                if (property.Value.ValueKind != JsonValueKind.String) throw Invalid();
                var value = property.Value.GetString()!;
                var valid = property.Name switch
                {
                    "$schema" => value.Length <= 512,
                    "id" => IsPackageName(value),
                    "version" => value.Length <= 64 && PackageVersion().IsMatch(value),
                    "authors" or "tags" => value.Length <= 128,
                    "description" => value.Length <= 300,
                    "releaseNotes" => value.Length <= 1000,
                    "projectUrl" or "repositoryUrl" => value.Length <= 256 && Uri.TryCreate(value, UriKind.Absolute, out var uri) &&
                        uri.Scheme is "https" or "http" && uri.UserInfo.Length == 0,
                    "readme" => value == "/README.md",
                    "icon" => value == "/icon.png",
                    _ => false
                };
                if (!valid) throw Invalid();
            }
            var id = Required("id");
            var version = Required("version");
            UdfValidation.PackageIdentity(id, version);
            if (prefix.Length != 0 && !prefix.Equals(id + "/", StringComparison.OrdinalIgnoreCase)) throw Invalid();
            _ = Required("authors");
            return new(id, version, Required("description"), parts);

            string Required(string name) => manifest.TryGetProperty(name, out var field) && field.GetString() is { } value &&
                !string.IsNullOrWhiteSpace(value) ? value : throw Invalid();
        }
        catch (JsonException) { throw Invalid(); }
    }

    /// <summary>按包版本和实际成员初始化缺失的包日志. 首个二级标题只包含版本, 供发布脚本读取.</summary>
    /// <param name="selection">本次包内按依赖顺序排列的函数.</param>
    /// <returns>包根独立维护的 UTF-8 Markdown, 不参与后续清单同步.</returns>
    internal byte[] InitialChangelog(LocalUdfExportSelection selection)
    {
        var text = new StringBuilder($"# {Id} 更新日志\n\n## {Version}\n\n");
        foreach (var entry in selection.Functions)
            text.Append("- 新增 `").Append(entry.Definition.Name).Append('@').Append(entry.Definition.Version).Append("`。\n");
        return Encoding.UTF8.GetBytes(text.ToString());
    }

    /// <summary>在内存模拟官方工作流的占位符替换, 用包读取器逐个核对函数身份、表达式、注释和原有自定义注解.</summary>
    /// <param name="prefix">包在输出根下的相对目录前缀.</param>
    /// <param name="selection">已验证的函数及包含当前发布包的完整安装顺序.</param>
    /// <param name="index">已合并人工内容的包说明和函数索引.</param>
    /// <param name="files">写入供预览及提交共用的模板文件字节.</param>
    /// <param name="token">逐函数生成时检查取消. 超限、解析或回读不一致时拒绝整批.</param>
    internal void Generate(string prefix, LocalUdfExportSelection selection, LocalUdfExportIndex index, Dictionary<string, byte[]> files, CancellationToken token)
    {
        var tmdl = new StringBuilder();
        var members = new List<ExportMember>();
        try
        {
            foreach (var entry in selection.Functions)
            {
                token.ThrowIfCancellationRequested();
                var definition = entry.Definition;
                if (tmdl.Length > 0) tmdl.Append('\n');
                tmdl.Append(Serialize(definition)).Append('\n');
                var markdown = LocalUdfExportLock.Markdown(entry);
                if (LocalUdfReadmeImages.HasUnsupportedExportImage(markdown)) throw InvalidImage();
                files.Add(prefix + LocalUdfExportLock.Document(definition.Name), Encoding.UTF8.GetBytes(markdown));
                members.Add(LocalUdfExportLock.Member(entry));
                if (tmdl.Length > DaxLibPackageReader.MaxFileBytes) throw TooLarge();
            }
            files.Add(prefix + "functions.lock.json", new LocalUdfExportLock(1, Id, [.. members], selection.InstallationOrder,
                selection.ExcludedNameHashes.Length == 0 ? null : selection.ExcludedNameHashes).Serialize());
            var source = tmdl.ToString();
            if (index.Bytes.Length > MaxAsset || Encoding.UTF8.GetByteCount(source) > DaxLibPackageReader.MaxFileBytes) throw TooLarge();
            if (LocalUdfReadmeImages.HasUnsupportedExportImage(Encoding.UTF8.GetString(index.Bytes))) throw InvalidImage();
            var published = source.Replace(IdToken, Id, StringComparison.Ordinal).Replace(VersionToken, Version, StringComparison.Ordinal);
            Parts.Add("lib/functions.tmdl", Encoding.UTF8.GetBytes(published));
            Parts.Add("README.md", index.Bytes);
            var package = DaxLibPackageReader.ReadFiles(Parts, Id, Version);
            if (package.Functions.Count != selection.Functions.Length) throw InvalidFunctions();
            var functions = package.Functions.ToDictionary(f => f.Name, StringComparer.Ordinal);
            foreach (var entry in selection.Functions)
            {
                var expected = entry.Function!;
                if (!functions.TryGetValue(expected.Name, out var actual) || actual.Expression != expected.Expression || actual.Description != expected.Description ||
                    expected.Annotations.Any(pair => pair.Key is not ("DAXLIB_PackageId" or "DAXLIB_PackageVersion") &&
                        actual.Annotations.GetValueOrDefault(pair.Key) != pair.Value)) throw InvalidFunctions();
            }
            files.Add(prefix + "src/lib/functions.tmdl", Encoding.UTF8.GetBytes(source));
            files.Add(prefix + "src/README.md", Parts["README.md"]);
        }
        catch (Exception error) when (error is TmdlFormatException or TmdlSerializationException) { throw InvalidFunctions(); }
    }

    /// <summary>只修改内存副本中的两个 DAX Lib 注解. 模板发布步骤执行全局替换, 因此其他位置不能含相同占位符.</summary>
    /// <param name="definition">已经存储校验的单函数定义.</param>
    /// <returns>没有安装脚本外壳的 TMDL, 保留原有函数属性.</returns>
    private static string Serialize(LocalUdfDefinition definition)
    {
        var function = DaxLibPackageReader.ParseFunctionModel(definition.Tmdl).Functions.Single();
        foreach (var key in new[] { "DAXLIB_PackageId", "DAXLIB_PackageVersion" })
            if (function.Annotations.Find(key) is { } prior) function.Annotations.Remove(prior);
        function.Annotations.Add(new TOM.Annotation { Name = "DAXLIB_PackageId", Value = IdToken });
        function.Annotations.Add(new TOM.Annotation { Name = "DAXLIB_PackageVersion", Value = VersionToken });
        var text = TOM.TmdlSerializer.SerializeObject(function, qualifyObject: false).ReplaceLineEndings("\n").TrimEnd('\n');
        if (text.IndexOf(IdToken, StringComparison.Ordinal) != text.LastIndexOf(IdToken, StringComparison.Ordinal) ||
            text.IndexOf(VersionToken, StringComparison.Ordinal) != text.LastIndexOf(VersionToken, StringComparison.Ordinal)) throw InvalidFunctions();
        return text;
    }

    /// <summary>清单和初始化建议使用同一包名长度与格式约束.</summary>
    internal static bool IsPackageName(string value) => value.Length <= 128 && PackageName().IsMatch(value);

    [GeneratedRegex(@"\A[A-Za-z_][A-Za-z0-9_]*(?:[.-][A-Za-z0-9_]+)*\z")]
    private static partial Regex PackageName();
    [GeneratedRegex(@"\A[0-9]+\.[0-9]+\.[0-9]+(?:-[a-zA-Z0-9]+)?\z")]
    private static partial Regex PackageVersion();

    private static AppException InvalidImage() => new("UDF_EXPORT_IMAGE", "DAX Lib 包和函数说明中的图片需要公开的网络地址, 请先替换本地或内嵌图片");
    private static AppException Invalid() => new("UDF_EXPORT_MANIFEST", "请核对 DAX Lib 清单字段、包目录名、/README.md 和可选的 /icon.png");
    private static AppException InvalidFunctions() => new("UDF_EXPORT_TMDL", "DAX Lib 发布注解与原函数冲突或 TMDL 回读不一致");
    private static AppException TooLarge() => new("UDF_EXPORT_LIMIT", "DAX Lib 包说明超过 100 KiB 或函数文件超过 32 MiB");
}
