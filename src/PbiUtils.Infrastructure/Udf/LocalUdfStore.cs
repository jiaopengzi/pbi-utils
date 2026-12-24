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
    // 给通过 4 MiB 请求预算的内容保留 JSON 转义所需空间, 统一限制整个存储文件.
    private const int MaximumFileBytes = 24 * 1024 * 1024;
    private const int ListIconBudget = 2 * 1024 * 1024;
    private readonly string _root = Path.Combine(userDataRoot ?? RuntimeEnvironment.UserDataDirectory(), "udf", "local-packages");
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, RespectRequiredConstructorParameters = true };
    /// <inheritdoc />
    public Task<IReadOnlyList<LocalUdfEntry>> ListAsync(CancellationToken cancellationToken) => Run<IReadOnlyList<LocalUdfEntry>>(() =>
    {
        using var gate = Gate();
        return ReadEntries(cancellationToken, ListIconBudget);
    }, cancellationToken);

    /// <summary>在本地库独占锁内读取已验证的精确版本并完成导出, 不让保存穿过最终基线核验.</summary>
    /// <param name="export">只消费本次内存定义的导出操作, 不重入本地存储.</param>
    /// <param name="token">准备阶段的取消令牌.</param>
    /// <returns>预览或发布结果. 存储损坏、冲突及导出错误原样传播.</returns>
    internal Task<LocalUdfExportResult> WithExportSnapshotAsync(Func<LocalUdfEntry[], Task<LocalUdfExportResult>> export, CancellationToken token)
        => Task.Run(async () =>
        {
            using var gate = Gate();
            return await export(ReadEntries(token)).ConfigureAwait(false);
        }, token);

    /// <summary>仅在导出快照持锁期间按需读取选中函数的原图, 不受列表图标预算影响.</summary>
    /// <param name="entry">由快照提供的精确记录, 已确认含图标路径.</param>
    /// <returns>本地库已验证的 PNG 字节. 基线改变或图片缺失时中止导出.</returns>
    internal byte[] ReadExportIcon(LocalUdfEntry entry)
    {
        var current = Read(entry.Id);
        if (current.Baseline != entry.Baseline || current.Definition.Metadata?.IconDataUrl is not { Length: > 0 } data)
            throw LocalUdfExportService.Changed();
        return Convert.FromBase64String(data["data:image/png;base64,".Length..]);
    }

    /// <inheritdoc />
    public Task<LocalUdfEntry> GetAsync(string id, CancellationToken cancellationToken) => Run(() => { using var gate = Gate(); return Read(id); }, cancellationToken);
    /// <inheritdoc />
    public Task<LocalUdfEntry> GetWithReadmeImagesAsync(string id, CancellationToken cancellationToken, int? imageOffset = 0,
        bool includeImagePaths = false) => Run(() =>
    {
        if (imageOffset < 0) throw new AppException("INVALID_ARGUMENT", "说明图片读取偏移量须为非负整数");
        using var gate = Gate();
        var state = ReadState(id);
        var (images, nextOffset) = imageOffset is { } offset
            ? LocalUdfReadmeImages.Read(_root, state.Entry, offset, cancellationToken) : (null, null);
        return state.Entry with
        {
            ReadmeImages = images,
            ReadmeImageNextOffset = nextOffset,
            ReadmeImagePaths = includeImagePaths ? LocalUdfReadmeImages.ReadPaths(_root, state.Entry, state.ImageHighWater) : null
        };
    }, cancellationToken);
    /// <inheritdoc />
    public Task<LocalUdfImage> SaveImageAsync(LocalUdfImageUpload upload, CancellationToken cancellationToken, Action? committing = null) => Run(() =>
    {
        if (upload is null || (upload.Id is null) != (upload.Baseline is null)) throw LocalUdfReadmeImages.InvalidDraft();
        UdfValidation.PackageIdentity(upload.Name, upload.Version);
        var bytes = LocalUdfReadmeImages.Decode(upload.DataUrl);
        using var gate = Gate();
        var source = upload.Id is { } id ? ReadState(id) : null;
        if (source is not null) CheckBaseline(source.Entry, upload.Baseline!);
        return LocalUdfReadmeImages.Stage(_root, upload, bytes, source?.Entry, source?.ImageHighWater ?? 0, committing, cancellationToken);
    }, cancellationToken);
    /// <inheritdoc />
    public Task<bool> DiscardImageDraftAsync(LocalUdfImageDraftDiscard draft, CancellationToken cancellationToken, Action? committing = null) => Run(() =>
    {
        using var gate = Gate();
        return LocalUdfReadmeImages.DiscardDraft(_root, draft, committing, cancellationToken);
    }, cancellationToken);
    /// <inheritdoc />
    public Task<LocalUdfEntry> CreateAsync(LocalUdfDefinition definition, CancellationToken cancellationToken, Action? committing = null) => Run(() =>
    {
        using var gate = Gate();
        var function = Validate(definition);
        EnsureUnique(definition, null, cancellationToken);
        return Write(null, null, definition, function, null, committing, cancellationToken);
    }, cancellationToken);
    /// <inheritdoc />
    public Task<LocalUdfEntry> UpdateAsync(string id, string baseline, LocalUdfDefinition definition, CancellationToken cancellationToken, Action? committing = null, bool fork = false) => Run(() =>
    {
        using var gate = Gate();
        var source = ReadState(id);
        CheckBaseline(source.Entry, baseline);
        var function = Validate(definition);
        // 版本操作由调用者明确选择, 改名也不能改变普通编辑的版本身份.
        var sameVersion = StringComparer.Ordinal.Equals(source.Entry.Definition.Version, definition.Version);
        if (fork && sameVersion)
            throw new AppException("UDF_LOCAL_FORK_VERSION_REQUIRED", "派生本地函数时请输入与来源不同的版本号");
        if (!fork && !sameVersion)
            throw new AppException("UDF_LOCAL_VERSION_IMMUTABLE", "编辑本地函数不能修改版本号, 请派生新版本");
        // 派生与新建共用容量和冲突检查, 保留来源及其依赖引用.
        var destinationId = fork ? null : id;
        var entries = EnsureUnique(definition, destinationId, cancellationToken);
        return Write(destinationId, source, definition, function, entries, committing, cancellationToken);
    }, cancellationToken);
    /// <inheritdoc />
    public Task DeleteAsync(string id, string baseline, CancellationToken cancellationToken, Action? committing = null) => Run(() =>
    {
        using var gate = Gate();
        var source = Read(id);
        CheckBaseline(source, baseline);
        var entries = LocalUdfReadmeImages.HasSharedHashReference(source.Definition.Description)
            ? EntriesForImageCleanup(id, cancellationToken) : null;
        cancellationToken.ThrowIfCancellationRequested();
        CheckBaseline(Read(id), baseline);
        var path = PathFor(id);
        committing?.Invoke();
        try { File.Delete(path); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // 删除被占用或权限拒绝时, 只有锁内重新读取仍为原定义才能确定没有提交.
            if (OriginalDefinitionRemains(path, baseline, null)) throw RolledBack();
            throw;
        }
        try
        {
            LocalUdfReadmeImages.CleanupVersion(_root, source, "", entries);
            LocalUdfReadmeImages.CleanupOwnedDrafts(_root, id);
        }
        catch (Exception error) when (ImageIoFailure(error)) { throw ImageCleanupFailed(deleted: true); }
        return true;
    }, cancellationToken);

    /// <summary>在调用方持有独占锁时读取全部精确版本, 损坏、未知或同名同 tag 的重复存量均失败, 不任意选择一个 GUID.</summary>
    private LocalUdfEntry[] ReadEntries(CancellationToken cancellationToken, int remainingIconChars = 0)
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
            // 超出列表总预算时只省略预览数据, 精确详情仍可按 ID 读取原图.
            if (entry.Definition.Metadata is { IconDataUrl: { Length: > 0 } icon } metadata)
            {
                if (icon.Length <= remainingIconChars) remainingIconChars -= icon.Length;
                else entry = entry with { Definition = entry.Definition with { Metadata = metadata with { IconDataUrl = null } } };
            }
            entries.Add(entry);
        }
        return [.. entries];
    }

    /// <summary>写入前在同一锁内核验名称和精确 tag 唯一, 更新排除自己的稳定 ID, 冲突不写入任何文件.</summary>
    private LocalUdfEntry[] EnsureUnique(LocalUdfDefinition definition, string? ownId, CancellationToken cancellationToken)
    {
        var entries = ReadEntries(cancellationToken);
        if (entries.Any(entry => entry.Id != ownId && entry.Definition.Name.Equals(definition.Name, StringComparison.OrdinalIgnoreCase) && entry.Definition.Version == definition.Version))
            throw new AppException("UDF_LOCAL_VERSION_EXISTS", "本地函数已存在同名同版本, 请编辑已有版本或使用不同版本号");
        if (ownId is null && entries.Length >= 2048) throw new AppException("UDF_STORE_LIMIT", "本地函数数量超出限制");
        return entries;
    }

    /// <summary>删除单条时其他条目损坏不妨碍删除该条, 但不得在无法证明无引用时清理共享旧图.</summary>
    private LocalUdfEntry[]? EntriesForImageCleanup(string id, CancellationToken token)
    {
        try { return [.. ReadEntries(token).Where(entry => entry.Id != id)]; }
        catch (Exception error) when (ImageIoFailure(error)) { return null; }
    }

    private FileStream Gate() { UserDataStore.Check(_root); Directory.CreateDirectory(_root); UserDataStore.Check(_root); return UserDataStore.Lock(Path.Combine(_root, ".store.lock")); }
    /// <summary>只接受宿主签发的 32 位小写十六进制 ID, 拒绝用无效标识查询其他文件.</summary>
    private string PathFor(string id)
    {
        if (id is not { Length: 32 } || !id.All(char.IsAsciiHexDigitLower)) throw new AppException("UDF_LOCAL_ID_INVALID", "本地函数标识无效");
        var path = Path.Combine(_root, id + ".json"); UserDataStore.Check(path); return path;
    }
    /// <summary>按稳定 ID 打开当前条目. 区分已删除、存储损坏及文件读取故障, 保留其余业务校验错误.</summary>
    private LocalUdfEntry Read(string id) => ReadState(id).Entry;

    /// <summary>同一次原子读取取得定义、真实基线及该精确版本的图片高水位.</summary>
    private StoredEntry ReadState(string id)
    {
        var path = PathFor(id);
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length > MaximumFileBytes) throw new AppException("UDF_STORE_INVALID", "本地函数文件超出限制");
            var bytes = new byte[(int)stream.Length];
            stream.ReadExactly(bytes);
            using var document = UdfJson.Parse(bytes);
            var saved = document.RootElement.Deserialize<Saved>(Json);
            if (saved?.Definition is null || saved.Definition.Dependencies?.Any(dependency => dependency is null) == true)
                throw new AppException("UDF_STORE_INVALID", "本地函数文件损坏");
            if (saved.SchemaVersion != 1 || saved.Id != id || saved.ImageHighWater < 0 || saved.Definition.ImageDraftId is not null)
                throw new AppException("UDF_STORE_INVALID", "本地函数存储版本或身份无效");
            var definition = NormalizeIcon(saved.Definition, rejectInvalid: false);
            var function = Validate(definition);
            var entry = new LocalUdfEntry(id, Hash(bytes), definition)
            {
                Function = function,
                EquivalentDependencyBaselines = saved.Bindings?.Read(definition, function) ?? [],
                UpdatedAt = File.GetLastWriteTimeUtc(stream.SafeFileHandle)
            };
            return new(entry, saved.ImageHighWater);
        }
        catch (FileNotFoundException) { throw new AppException("UDF_LOCAL_NOT_FOUND", "本地函数不存在或已删除"); }
        catch (JsonException) { throw new AppException("UDF_STORE_INVALID", "本地函数文件损坏"); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        { throw new AppException("UDF_STORE_READ_FAILED", "无法读取本地函数文件, 请检查访问权限或文件占用情况", 4); }
    }
    /// <summary>在独占锁下写入已核验的目标. 未指定目标 ID 时分配独立身份, 回执失败不发布, 成功返回实际保存的 ID 和基线.</summary>
    private LocalUdfEntry Write(string? destinationId, StoredEntry? source, LocalUdfDefinition definition, UdfFunction function,
        LocalUdfEntry[]? entries, Action? committing, CancellationToken token)
    {
        // 标签分隔符只在保存时校验, 让旧清单仍可读取并编辑修正.
        if (definition.Metadata?.Tags.Contains('\uFF0C') == true)
            throw new AppException("UDF_LOCAL_TAGS_SEPARATOR_INVALID", "标签请使用英文逗号 (,) 分隔");
        var id = destinationId ?? Guid.NewGuid().ToString("N");
        definition = NormalizeIcon(definition, rejectInvalid: true);
        var plan = LocalUdfReadmeImages.Prepare(_root, id, definition, source?.Entry, source?.ImageHighWater ?? 0, token);
        definition = definition with { Description = plan.Markdown, ImageDraftId = null };
        UdfValidation.LocalDefinition(definition);
        var bindings = destinationId is null ? null : LocalUdfBindings.Preserve(source!.Entry, definition, function, entries!);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new Saved(1, id, definition, plan.HighWater, bindings), Json);
        if (bytes.Length > MaximumFileBytes) throw new AppException("UDF_STORE_LIMIT", "本地函数完整定义超出存储限制");
        var path = PathFor(id);
        if (source is not null) CheckBaseline(Read(source.Entry.Id), source.Entry.Baseline);
        token.ThrowIfCancellationRequested();
        committing?.Invoke();
        var created = new List<string>();
        var attemptingPublication = false;
        try
        {
            LocalUdfReadmeImages.Materialize(plan, created);
            attemptingPublication = true;
            UserDataStore.Write(path, bytes);
        }
        catch (Exception error)
        {
            var original = destinationId is null ? null : source!.Entry.Baseline;
            var attempted = attemptingPublication ? bytes : null;
            if (!attemptingPublication || OriginalDefinitionRemains(path, original, attempted))
            {
                // 先恢复本轮图片, 再核验原定义. 清理失败或外部变化均保留原错误和待核验回执.
                var restored = false;
                try { LocalUdfReadmeImages.RollBack(plan, created); restored = true; }
                catch (Exception cleanup) when (ImageIoFailure(cleanup)) { UdfCleanupNotice.Mark(error); }
                if (restored && OriginalDefinitionRemains(path, original, attempted)) throw RolledBack();
            }
            throw;
        }
        var cleanupFailed = false;
        try
        {
            if (destinationId is not null && source is not null)
                LocalUdfReadmeImages.CleanupVersion(_root, source.Entry, definition.Description, [.. entries!.Where(entry => entry.Id != id)], definition);
        }
        catch (Exception error) when (ImageIoFailure(error)) { cleanupFailed = true; }
        try { LocalUdfReadmeImages.CleanupDraft(plan.Draft); }
        catch (Exception error) when (ImageIoFailure(error)) { cleanupFailed = true; }
        if (cleanupFailed) throw ImageCleanupFailed(deleted: false);
        return new(id, Hash(bytes), definition)
        {
            Function = function,
            EquivalentDependencyBaselines = bindings?.Baselines ?? [],
            UpdatedAt = File.GetLastWriteTimeUtc(path)
        };
    }

    /// <summary>核验目标路径仍为原基线或新建前的缺失状态. attempted 仅在尝试发布定义时传入, 无法区分新旧内容时返回 false.</summary>
    private static bool OriginalDefinitionRemains(string path, string? originalBaseline, byte[]? attempted)
    {
        try
        {
            UserDataStore.Check(path);
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            var hash = Convert.ToHexStringLower(SHA256.HashData(stream));
            return hash == originalBaseline && (attempted is null || hash != Hash(attempted));
        }
        catch (FileNotFoundException) { return originalBaseline is null; }
        catch (Exception error) when (ImageIoFailure(error)) { return false; }
    }

    private static bool ImageIoFailure(Exception error) => error is AppException or IOException or UnauthorizedAccessException;
    /// <summary>仅在锁内已确认原定义和本次图片恢复后返回明确失败, 不包含底层文件路径.</summary>
    private static AppException RolledBack() => new("UDF_LOCAL_ROLLED_BACK", "本地函数操作失败，原定义未改变。请检查文件占用或访问权限后重试。", 4);
    private static AppException ImageCleanupFailed(bool deleted) => new("UDF_LOCAL_IMAGE_CLEANUP_FAILED",
        deleted ? "本地函数已删除, 但说明图片清理未完成" : "本地函数已保存, 但说明图片清理未完成", 4);
    /// <summary>校验本地定义及 TOM 元数据, 文档格式错误返回字段错误, 其他异常沿原路径反馈.</summary>
    /// <param name="definition">待写入或读取的完整本地函数定义.</param>
    private static UdfFunction Validate(LocalUdfDefinition definition)
    {
        UdfValidation.LocalDefinition(definition);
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

    /// <summary>验证本地图标并补齐默认包内路径. 写入时拒绝无效图标; 读回时保留函数和实际存储基线.</summary>
    private static LocalUdfDefinition NormalizeIcon(LocalUdfDefinition definition, bool rejectInvalid)
    {
        if (definition.Metadata is not { } metadata) return definition;
        var data = metadata.IconDataUrl;
        if (!string.IsNullOrEmpty(data) && !IsLocalIcon(data))
        {
            if (rejectInvalid) throw new AppException("UDF_METADATA_INVALID", "本地函数图标必须为有效的 PNG 图片");
            data = null;
        }
        var path = string.IsNullOrEmpty(data) ? null : LocalUdfMetadata.DefaultIcon;
        return definition with { Metadata = metadata with { Icon = path, IconDataUrl = data } };
    }

    /// <summary>按精确 MIME、规范 Base64 与 PNG 结构核验图标, 不访问文件路径或网络.</summary>
    private static bool IsLocalIcon(string? data)
    {
        const string png = "data:image/png;base64,";
        if (data is null || !data.StartsWith(png, StringComparison.Ordinal)) return false;
        var encoded = data.AsSpan(png.Length);
        var bytes = new byte[encoded.Length / 4 * 3];
        if (!Convert.TryFromBase64Chars(encoded, bytes, out var length) || !encoded.SequenceEqual(Convert.ToBase64String(bytes, 0, length))) return false;
        return UdfPackageMetadataReader.IsLocalIconPng(bytes.AsSpan(0, length));
    }

    private static void CheckBaseline(LocalUdfEntry entry, string baseline) { if (entry.Baseline != baseline) throw new AppException("UDF_BASELINE_CHANGED", "本地函数已改变, 请重新读取"); }
    private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
    private static Task<T> Run<T>(Func<T> action, CancellationToken cancellationToken) => Task.Run(() => { cancellationToken.ThrowIfCancellationRequested(); return action(); }, cancellationToken);
    private sealed record StoredEntry(LocalUdfEntry Entry, int ImageHighWater);
    private sealed record Saved(int SchemaVersion, string Id, LocalUdfDefinition Definition,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] int ImageHighWater = 0,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] LocalUdfBindings? Bindings = null);
}
