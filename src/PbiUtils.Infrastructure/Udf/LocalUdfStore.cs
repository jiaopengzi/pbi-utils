// FilePath    : pbi-utils\src\PbiUtils.Infrastructure\Udf\LocalUdfStore.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 本地函数的稳定 ID、跨进程锁、基线复核及原子存储.

using Microsoft.AnalysisServices.Tabular.Tmdl;
using PbiUtils.Infrastructure.Storage;
using PbiUtils.Infrastructure.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using PbiUtils.Application.Udf;
using PbiUtils.Core;

using PbiUtils.Infrastructure.Udf.Packages;

namespace PbiUtils.Infrastructure.Udf;

/// <summary>所有路径均从宿主用户根与内部稳定 ID 构造.</summary>
public sealed class LocalUdfStore(string? userDataRoot = null) : ILocalUdfStore
{
    private readonly string _root = Path.Combine(userDataRoot ?? RuntimeEnvironment.UserDataDirectory(), "udf", "local-packages");
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, RespectRequiredConstructorParameters = true };
    /// <inheritdoc />
    public Task<IReadOnlyList<LocalUdfEntry>> ListAsync(CancellationToken cancellationToken) => Run<IReadOnlyList<LocalUdfEntry>>(() =>
    {
        using var gate = Gate();
        return ReadEntries(cancellationToken);
    }, cancellationToken);
    /// <inheritdoc />
    public Task<LocalUdfEntry> GetAsync(string id, CancellationToken cancellationToken) => Run(() => { using var gate = Gate(); return Read(id); }, cancellationToken);
    /// <inheritdoc />
    public Task<LocalUdfEntry> CreateAsync(LocalUdfDefinition definition, CancellationToken cancellationToken, Action? committing = null) => Run(() =>
    {
        using var gate = Gate(); var function = Validate(definition); EnsureUnique(definition, null, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested(); return Write(null, definition, function, committing);
    }, cancellationToken);
    /// <inheritdoc />
    public Task<LocalUdfEntry> UpdateAsync(string id, string baseline, LocalUdfDefinition definition, CancellationToken cancellationToken, Action? committing = null, bool fork = false) => Run(() =>
    {
        using var gate = Gate();
        var source = Read(id);
        CheckBaseline(source, baseline);
        var function = Validate(definition);
        // 版本操作由调用者明确选择, 改名也不能改变普通编辑的版本身份.
        var sameVersion = StringComparer.Ordinal.Equals(source.Definition.Version, definition.Version);
        if (fork && sameVersion)
            throw new AppException("UDF_LOCAL_FORK_VERSION_REQUIRED", "派生本地函数时请输入与来源不同的版本号");
        if (!fork && !sameVersion)
            throw new AppException("UDF_LOCAL_VERSION_IMMUTABLE", "编辑本地函数不能修改版本号, 请派生新版本");
        // 派生与新建共用容量和冲突检查, 保留来源及其依赖引用.
        var destinationId = fork ? null : id;
        EnsureUnique(definition, destinationId, cancellationToken);
        CheckBaseline(Read(id), baseline);
        cancellationToken.ThrowIfCancellationRequested();
        return Write(destinationId, definition, function, committing);
    }, cancellationToken);
    /// <inheritdoc />
    public Task DeleteAsync(string id, string baseline, CancellationToken cancellationToken, Action? committing = null) => Run(() =>
    { using var gate = Gate(); CheckBaseline(Read(id), baseline); cancellationToken.ThrowIfCancellationRequested(); CheckBaseline(Read(id), baseline); committing?.Invoke(); File.Delete(PathFor(id)); return true; }, cancellationToken);

    /// <summary>在调用方持有独占锁时读取全部精确版本, 损坏、未知或同名同 tag 的重复存量均失败, 不任意选择一个 GUID.</summary>
    private LocalUdfEntry[] ReadEntries(CancellationToken cancellationToken)
    {
        var files = Directory.EnumerateFiles(_root, "*.json").Take(2049).ToArray();
        if (files.Length > 2048) throw new AppException("UDF_STORE_LIMIT", "本地函数数量超出限制");
        var entries = new List<LocalUdfEntry>();
        var versions = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var entry = Read(Path.GetFileNameWithoutExtension(path));
            if (!versions.TryGetValue(entry.Definition.Name, out var tags)) versions[entry.Definition.Name] = tags = new(StringComparer.Ordinal);
            if (!tags.Add(entry.Definition.Version)) throw new AppException("UDF_STORE_INVALID", "本地函数存在同名同版本的重复记录, 请核对本地函数库");
            entries.Add(entry);
        }
        return [.. entries];
    }

    /// <summary>写入前在同一锁内核验名称和精确 tag 唯一, 更新排除自己的稳定 ID, 冲突不写入任何文件.</summary>
    private void EnsureUnique(LocalUdfDefinition definition, string? ownId, CancellationToken cancellationToken)
    {
        var entries = ReadEntries(cancellationToken);
        if (entries.Any(entry => entry.Id != ownId && entry.Definition.Name.Equals(definition.Name, StringComparison.OrdinalIgnoreCase) && entry.Definition.Version == definition.Version))
            throw new AppException("UDF_LOCAL_VERSION_EXISTS", "本地函数已存在同名同版本, 请编辑已有版本或使用不同版本号");
        if (ownId is null && entries.Length >= 2048) throw new AppException("UDF_STORE_LIMIT", "本地函数数量超出限制");
    }

    private FileStream Gate() { UserDataStore.Check(_root); Directory.CreateDirectory(_root); UserDataStore.Check(_root); return UserDataStore.Lock(Path.Combine(_root, ".store.lock")); }
    /// <summary>只接受宿主签发的 32 位小写十六进制 ID, 拒绝用无效标识查询其他文件.</summary>
    private string PathFor(string id)
    {
        if (id is not { Length: 32 } || !id.All(char.IsAsciiHexDigitLower)) throw new AppException("UDF_LOCAL_ID_INVALID", "本地函数标识无效");
        var path = Path.Combine(_root, id + ".json"); UserDataStore.Check(path); return path;
    }
    /// <summary>按稳定 ID 打开当前条目. 区分已删除、存储损坏及文件读取故障, 保留其余业务校验错误.</summary>
    private LocalUdfEntry Read(string id)
    {
        var path = PathFor(id);
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length > 256 * 1024) throw new AppException("UDF_STORE_INVALID", "本地函数文件超出限制");
            var bytes = new byte[(int)stream.Length];
            stream.ReadExactly(bytes);
            using var document = UdfJson.Parse(bytes);
            var saved = document.RootElement.Deserialize<Saved>(Json);
            if (saved?.Definition is null || saved.Definition.Dependencies?.Any(dependency => dependency is null) == true)
                throw new AppException("UDF_STORE_INVALID", "本地函数文件损坏");
            if (saved.SchemaVersion != 1 || saved.Id != id) throw new AppException("UDF_STORE_INVALID", "本地函数存储版本或身份无效");
            return new(id, Hash(bytes), saved.Definition)
            {
                Function = Validate(saved.Definition),
                UpdatedAt = File.GetLastWriteTimeUtc(stream.SafeFileHandle)
            };
        }
        catch (FileNotFoundException) { throw new AppException("UDF_LOCAL_NOT_FOUND", "本地函数不存在或已删除"); }
        catch (JsonException) { throw new AppException("UDF_STORE_INVALID", "本地函数文件损坏"); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        { throw new AppException("UDF_STORE_READ_FAILED", "无法读取本地函数文件, 请检查访问权限或文件占用情况", 4); }
    }
    /// <summary>在独占锁下写入已核验的目标. 未指定目标 ID 时分配独立身份, 回执失败不发布, 成功返回实际保存的 ID 和基线.</summary>
    private LocalUdfEntry Write(string? destinationId, LocalUdfDefinition definition, UdfFunction function, Action? committing)
    {
        var id = destinationId ?? Guid.NewGuid().ToString("N");
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new Saved(1, id, definition), Json);
        if (bytes.Length > 256 * 1024) throw new AppException("UDF_STORE_LIMIT", "本地函数完整定义超出存储限制");
        var path = PathFor(id);
        committing?.Invoke();
        UserDataStore.Write(path, bytes);
        return new(id, Hash(bytes), definition) { Function = function, UpdatedAt = File.GetLastWriteTimeUtc(path) };
    }
    /// <summary>校验本地定义及 TOM 元数据, 文档格式错误返回字段错误, 其他异常沿原路径反馈.</summary>
    /// <param name="definition">待写入或读取的完整本地函数定义.</param>
    private static UdfFunction Validate(LocalUdfDefinition definition)
    {
        UdfValidation.LocalDefinition(definition);
        if (!IsLocalIcon(definition.Metadata?.IconDataUrl))
            throw new AppException("UDF_METADATA_INVALID", "本地函数包图标须为不超过 16 KiB 的静态 PNG 或自包含静态 SVG");
        try
        {
            var parsed = DaxLibPackageReader.ParseFunctions(definition.Tmdl);
            if (parsed.Count != 1 || parsed[0].Name != definition.Name || string.IsNullOrWhiteSpace(parsed[0].Expression))
                throw new AppException("UDF_DEFINITION_INVALID", "TMDL 必须仅定义一个与清单名称相同的函数");
            return parsed[0];
        }
        catch (Exception error) when (error is TmdlFormatException or TmdlSerializationException || error is AppException { Code: "UDF_PACKAGE_INVALID" })
        {
            throw new AppException("UDF_DEFINITION_INVALID", "本地函数元数据格式无效");
        }
    }
    /// <summary>仅显式单条读取生成安装脚本; 使用与 DAXLib 相同的 TOM 序列化流程.</summary>
    public static LocalUdfEntry WithInstallTmdl(LocalUdfEntry entry) =>
        entry with { InstallTmdl = DaxLibPackageReader.InstallScript(entry.Definition.Tmdl) };

    /// <summary>按精确 MIME 和规范 Base64 核验本地图标. 只返回验证结果, 不访问文件路径或网络.</summary>
    private static bool IsLocalIcon(string? data)
    {
        if (string.IsNullOrEmpty(data)) return true;
        const string png = "data:image/png;base64,";
        const string svg = "data:image/svg+xml;base64,";
        var vector = data.StartsWith(svg, StringComparison.Ordinal);
        if (!vector && !data.StartsWith(png, StringComparison.Ordinal)) return false;
        var encoded = data.AsSpan(vector ? svg.Length : png.Length);
        var bytes = new byte[16 * 1024];
        if (!Convert.TryFromBase64Chars(encoded, bytes, out var length) || !encoded.SequenceEqual(Convert.ToBase64String(bytes, 0, length))) return false;
        return vector ? LocalUdfSvgIcon.Valid(bytes.AsSpan(0, length)) : UdfPackageMetadataReader.IsStaticPng(bytes[..length], 16 * 1024, 512);
    }

    private static void CheckBaseline(LocalUdfEntry entry, string baseline) { if (entry.Baseline != baseline) throw new AppException("UDF_BASELINE_CHANGED", "本地函数已改变, 请重新读取"); }
    private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
    private static Task<T> Run<T>(Func<T> action, CancellationToken cancellationToken) => Task.Run(() => { cancellationToken.ThrowIfCancellationRequested(); return action(); }, cancellationToken);
    private sealed record Saved(int SchemaVersion, string Id, LocalUdfDefinition Definition);
}
