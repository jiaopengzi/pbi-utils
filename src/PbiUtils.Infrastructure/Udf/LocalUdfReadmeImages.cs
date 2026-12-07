// FilePath    : pbi-utils\src\PbiUtils.Infrastructure\Udf\LocalUdfReadmeImages.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 在函数精确版本中存储说明图片, 以独立草稿暂存并维护单调编号.

using System.Buffers;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using PbiUtils.Application.Udf;
using PbiUtils.Core;
using PbiUtils.Infrastructure.Storage;
using PbiUtils.Infrastructure.Udf.Packages;

namespace PbiUtils.Infrastructure.Udf;

/// <summary>调用方持有本地函数库锁. 图片位置来自经验证的函数名、精确 tag 和文件名.</summary>
internal static partial class LocalUdfReadmeImages
{
    private const string ImageDirectory = "images";
    private const string ImagePrefix = ImageDirectory + "/";
    private const string OwnerFile = "owner.json";
    private const string ScopeOwnerFile = ".owner.json";
    private const int MaxBytes = 2 * 1024 * 1024;
    private const int MaxDimension = 4096;
    private const int MaxDocumentCharacters = 4 * 1024 * 1024;
    private static readonly SearchValues<char> LowerHex = SearchValues.Create("0123456789abcdef");
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true
    };

    /// <summary>解码有界的规范 PNG 地址. 格式、内容或容量错误均在获取写锁前返回.</summary>
    internal static byte[] Decode(string dataUrl)
    {
        if (dataUrl is null || !dataUrl.StartsWith(UdfReadmeImages.Prefix, StringComparison.Ordinal) ||
            dataUrl.Length > UdfReadmeImages.Prefix.Length + (MaxBytes + 2) / 3 * 4)
            throw Invalid();
        var encoded = dataUrl.AsSpan(UdfReadmeImages.Prefix.Length);
        var bytes = new byte[encoded.Length / 4 * 3];
        if (!Convert.TryFromBase64Chars(encoded, bytes, out var count) || !encoded.SequenceEqual(Convert.ToBase64String(bytes, 0, count)))
            throw Invalid();
        Array.Resize(ref bytes, count);
        if (!UdfPackageMetadataReader.IsStaticPng(bytes, MaxBytes, MaxDimension)) throw Invalid();
        return bytes;
    }

    /// <summary>按当前版本及本草稿的高水位分配编号. 回执成功后才写入, 同内容重复粘贴仍有独立编号.</summary>
    internal static LocalUdfImage Stage(string root, LocalUdfImageUpload upload, byte[] bytes, LocalUdfEntry? source,
        int savedHighWater, Action? committing, CancellationToken token)
    {
        var draft = DraftFolder(root, upload.DraftId);
        var owner = new DraftOwner(source?.Id, source?.Baseline);
        try
        {
            var exists = CheckOwner(draft, owner);
            if (upload.RequireExistingDraft && !exists) throw InvalidDraft();
            var scope = Scope(root, upload.Name, upload.Version);
            CheckScope(scope, source is not null && source.Definition.Version == upload.Version ? source.Id : null);
            var (_, highWater) = Existing(root, source, savedHighWater);
            var number = NextNumber(Math.Max(highWater, HighestNumber(draft)));
            var name = NumberName(number);
            var reference = scope.Prefix + name;
            token.ThrowIfCancellationRequested();
            committing?.Invoke();
            SweepExpiredDrafts(root, upload.DraftId);
            Directory.CreateDirectory(draft);
            if (!exists) UserDataStore.Write(Path.Combine(draft, OwnerFile), JsonSerializer.SerializeToUtf8Bytes(owner, Json));
            UserDataStore.Write(Path.Combine(draft, name), bytes);
            UserDataStore.Write(Path.Combine(draft, name + ".json"), JsonSerializer.SerializeToUtf8Bytes(reference, Json));
            return new(reference);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw SaveFailed();
        }
    }

    /// <summary>准备定义原子提交所需的文件来源与 Markdown. 仅复制仍引用的图片, 保留废弃编号的高水位.</summary>
    internal static ImagePlan Prepare(string root, string id, LocalUdfDefinition definition, LocalUdfEntry? source,
        int savedHighWater, CancellationToken token)
    {
        var target = Scope(root, definition.Name, definition.Version);
        var draft = definition.ImageDraftId is { } draftId ? DraftFolder(root, draftId) : null;
        if (draft is not null && !CheckOwner(draft, new(source?.Id, source?.Baseline))) throw InvalidDraft();

        var (original, highWater) = Existing(root, source, savedHighWater);
        var staged = draft is null ? new Dictionary<string, Migration>(StringComparer.Ordinal) : Staged(draft);
        if (draft is not null) highWater = Math.Max(highWater, HighestNumber(draft));
        var issued = original.Values.Concat(staged.Values).ToLookup(image => image.Number);
        var sourceScope = source is null ? null : Scope(root, source.Definition.Name, source.Definition.Version);
        var rebasing = sourceScope is not null && sourceScope.Prefix != target.Prefix;
        var selected = new Dictionary<string, string>(StringComparer.Ordinal);
        var markdown = new StringBuilder(definition.Description.Length);
        var previousEnd = 0;
        foreach (var path in References(definition.Description))
        {
            token.ThrowIfCancellationRequested();
            var reference = path.Value;
            if (!staged.TryGetValue(reference, out var migrated) && !original.TryGetValue(reference, out migrated))
            {
                if (Number(ScopedFileName(reference, target.Prefix)) is not { } reserved) continue;
                highWater = Math.Max(highWater, reserved);
                // Fork 草稿已经显示目标链接. 仅在同一来源和草稿实际签发的附件中按编号解析.
                if (rebasing) migrated = issued[reserved].SingleOrDefault();
                if (migrated is null) continue;
            }
            if (ReadPng(migrated.Source) is null) throw InvalidDraft();
            var name = NumberName(migrated.Number);
            if (selected.TryGetValue(name, out var previous) && !StringComparer.OrdinalIgnoreCase.Equals(previous, migrated.Source))
                throw ScopeConflict();
            markdown.Append(definition.Description, previousEnd, path.Index - previousEnd).Append(target.Prefix).Append(name);
            previousEnd = path.Index + path.Length;
            selected[name] = migrated.Source;
        }
        markdown.Append(definition.Description, previousEnd, definition.Description.Length - previousEnd);
        var description = markdown.ToString();
        if (rebasing && FindOwnedScope(sourceScope!, source!.Id) is { } oldFolder &&
            HasUnresolvedReference(description, sourceScope!.Prefix, Files(oldFolder).Select(Path.GetFileName).OfType<string>()))
            throw new AppException("UDF_LOCAL_IMAGE_REFERENCE_UNRESOLVED", "部分说明图片链接无法迁移, 请检查 Markdown 中的原版本图片路径");
        var destination = selected.Count == 0 ? target.Folder : CheckScope(target, id);
        var copies = selected.Where(pair => !StringComparer.OrdinalIgnoreCase.Equals(pair.Value, Path.Combine(destination, pair.Key)))
            .ToDictionary(StringComparer.Ordinal);
        return new(target, destination, id, draft, description, highWater, copies);
    }

    /// <summary>提交定义前写入新文件, 从不覆盖已存在的不同图片. 只有真正新建的目标纳入撤销范围.</summary>
    internal static void Materialize(ImagePlan plan, List<string> created)
    {
        try
        {
            if (plan.Copies.Count == 0) return;
            if (CheckScope(plan.Scope, plan.Id) != plan.Destination) throw ScopeConflict();
            Directory.CreateDirectory(plan.Destination);
            var owner = Path.Combine(plan.Destination, ScopeOwnerFile);
            if (!File.Exists(owner))
            {
                UserDataStore.Write(owner, JsonSerializer.SerializeToUtf8Bytes(new ScopeOwner(plan.Id), Json));
                created.Add(owner);
            }
            foreach (var (name, source) in plan.Copies)
            {
                var bytes = ReadPng(source) ?? throw Invalid();
                var target = Path.Combine(plan.Destination, name);
                UserDataStore.Check(target);
                var previous = TryRead(target);
                if (previous is not null)
                {
                    if (!previous.AsSpan().SequenceEqual(bytes)) throw SaveFailed();
                    continue;
                }
                if (File.Exists(target)) throw SaveFailed();
                UserDataStore.Write(target, bytes);
                created.Add(target);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw SaveFailed();
        }
    }

    /// <summary>发布成功后回收未引用的受管图片. 相对路径仍出现于文档时保守保留.</summary>
    internal static void CleanupVersion(string root, LocalUdfEntry source, string markdown, IReadOnlyList<LocalUdfEntry>? retained,
        LocalUdfDefinition? current = null)
    {
        var scope = Scope(root, source.Definition.Name, source.Definition.Version);
        if (FindOwnedScope(scope, source.Id) is { } ownedFolder)
        {
            var retainedPrefix = current is null ? scope.Prefix : Scope(root, current.Name, current.Version).Prefix;
            var sameScope = StringComparer.OrdinalIgnoreCase.Equals(scope.Prefix, retainedPrefix);
            foreach (var file in Files(ownedFolder))
            {
                var name = Path.GetFileName(file);
                if (Number(name) is not null && (!sameScope || !Mentions(markdown, retainedPrefix + name))) RemoveFile(file);
            }
            RemoveEmptyScope(ownedFolder);
        }

        var folder = LegacyFolder(root, source.Id, source.Definition.Version);
        var sharedFolder = Path.Combine(root, ImageDirectory);
        var cleanedShared = false;
        var ownedLegacy = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in References(source.Definition.Description).Select(path => LegacyFileName(path.Value)).OfType<string>())
        {
            if (Number(name) is not null) continue;
            var owned = Path.Combine(folder, name);
            if (ReadPng(owned) is not null) ownedLegacy.Add(name);
            else if (retained is not null && IsHashName(name) && !Mentions(markdown, ImagePrefix + name) &&
                !retained.Any(entry => Mentions(entry.Definition.Description, ImagePrefix + name)))
            {
                var shared = Path.Combine(sharedFolder, name);
                if (ReadPng(shared, name) is not null)
                {
                    RemoveFile(shared);
                    cleanedShared = true;
                }
            }
        }
        foreach (var file in Files(folder))
        {
            var name = Path.GetFileName(file);
            if ((Number(name) is not null || ownedLegacy.Contains(name)) && !Mentions(markdown, ImagePrefix + name)) RemoveFile(file);
        }
        RemoveEmpty(folder);
        RemoveEmpty(Path.GetDirectoryName(folder)!);
        RemoveEmpty(Path.Combine(root, source.Id));
        if (cleanedShared) RemoveEmpty(sharedFolder);
    }

    /// <summary>清理已消费草稿的受管文件, 其他未知内容保持原样.</summary>
    internal static void CleanupDraft(string? folder, bool removeStagingRoot = true)
    {
        if (folder is null) return;
        foreach (var file in Files(folder))
        {
            var name = Path.GetFileName(file);
            if (Number(name) is not null || name.EndsWith(".json", StringComparison.Ordinal) && Number(name[..^5]) is not null) RemoveFile(file);
        }
        RemoveFile(Path.Combine(folder, OwnerFile));
        RemoveEmpty(folder);
        if (removeStagingRoot) RemoveEmpty(Path.GetDirectoryName(folder)!);
    }

    /// <summary>只有说明仍含旧全局摘要路径时, 删除才需要复核其他精确条目的引用.</summary>
    internal static bool HasSharedHashReference(string markdown) =>
        References(markdown).Any(path => LegacyFileName(path.Value) is { } name && IsHashName(name));

    /// <summary>删除版本后只清理由已验证草稿清单绑定该 ID 的目录, 不扩大所有权检查.</summary>
    internal static void CleanupOwnedDrafts(string root, string id)
    {
        var staging = Path.Combine(root, ".image-drafts");
        UserDataStore.Check(staging);
        if (!Directory.Exists(staging)) return;
        foreach (var folder in Directory.EnumerateDirectories(staging))
        {
            if (!IsDraftId(Path.GetFileName(folder))) continue;
            DraftOwner? owner;
            try { owner = ReadOwner(folder); }
            catch (Exception error) when (error is AppException or IOException or UnauthorizedAccessException) { continue; }
            if (owner?.Id == id && owner.Baseline is { Length: 64 } baseline && baseline.AsSpan().IndexOfAnyExcept(LowerHex) < 0)
                CleanupDraft(folder, removeStagingRoot: false);
        }
        RemoveEmpty(staging);
    }

    /// <summary>仅在调用方确认旧定义仍权威时调用, 清理由本次写入的新文件.</summary>
    internal static void RollBack(ImagePlan plan, IReadOnlyList<string> created)
    {
        foreach (var file in created.Reverse()) RemoveFile(file);
        if (created.Any(file => Path.GetFileName(file) == ScopeOwnerFile)) RemoveEmpty(plan.Destination);
    }

    /// <summary>按去重后的 Markdown 引用次序分批返回有效 PNG; 偏移量指向首个未交付的有效图片.</summary>
    internal static (IReadOnlyDictionary<string, string>? Images, int? NextOffset) Read(string root, LocalUdfEntry entry,
        int offset, CancellationToken token)
    {
        var images = new Dictionary<string, string>(StringComparer.Ordinal);
        var scope = Scope(root, entry.Definition.Name, entry.Definition.Version);
        var ownerFolder = FindOwnedScope(scope, entry.Id);
        var legacyFolder = LegacyFolder(root, entry.Id, entry.Definition.Version);
        var remaining = MaxDocumentCharacters;
        var index = offset;
        foreach (var reference in References(entry.Definition.Description).Select(path => path.Value).Distinct(StringComparer.Ordinal).Skip(offset))
        {
            token.ThrowIfCancellationRequested();
            var currentOffset = index++;
            byte[]? bytes = null;
            if (ScopedFileName(reference, scope.Prefix) is { } owned && ownerFolder is not null)
                bytes = ReadPng(Path.Combine(ownerFolder, owned));
            else if (LegacyFileName(reference) is { } name)
            {
                bytes = ReadPng(Path.Combine(legacyFolder, name));
                if (bytes is null && IsHashName(name)) bytes = ReadPng(Path.Combine(root, ImageDirectory, name), name);
            }
            if (bytes is null) continue;
            var length = UdfReadmeImages.Prefix.Length + (bytes.Length + 2) / 3 * 4;
            if (images.Count == 32 || length > remaining) return (images, currentOffset);
            images.Add(reference, UdfReadmeImages.Prefix + Convert.ToBase64String(bytes));
            remaining -= length;
        }
        return (images.Count == 0 ? null : images, null);
    }

    /// <summary>按已保存原文为旧文件保留编号, 识别旧名称中的正整数后缀并避开已分配的编号.</summary>
    private static (Dictionary<string, Migration> References, int HighWater) Existing(string root, LocalUdfEntry? source, int savedHighWater)
    {
        var existing = new Dictionary<string, Migration>(StringComparer.Ordinal);
        if (source is null) return (existing, savedHighWater);
        var scope = Scope(root, source.Definition.Name, source.Definition.Version);
        var owned = FindOwnedScope(scope, source.Id);
        var legacy = LegacyFolder(root, source.Id, source.Definition.Version);
        var names = References(source.Definition.Description).Select(path => path.Value).Distinct(StringComparer.Ordinal).ToArray();
        HashSet<int> occupied = owned is null ? [] : [.. Files(owned).Select(path => Number(Path.GetFileName(path))).OfType<int>()];
        var highWater = Math.Max(savedHighWater, Math.Max(HighestNumber(legacy), occupied.DefaultIfEmpty().Max()));
        var oldFiles = new List<(string Reference, string Path, int? Number, bool Exact)>();
        foreach (var path in names)
        {
            if (ScopedFileName(path, scope.Prefix) is { } current)
            {
                var number = Number(current)!.Value;
                occupied.Add(number);
                highWater = Math.Max(highWater, number);
                if (owned is not null && ReadPng(Path.Combine(owned, current)) is not null)
                    existing.Add(path, new(number, Path.Combine(owned, current)));
                continue;
            }
            if (LegacyFileName(path) is not { } name) continue;
            var old = Path.Combine(legacy, name);
            var numeric = Number(name);
            if (numeric is { } reserved) highWater = Math.Max(highWater, reserved);
            if (ReadPng(old) is null)
            {
                if (!IsHashName(name)) continue;
                old = Path.Combine(root, ImageDirectory, name);
                if (ReadPng(old, name) is null) continue;
            }
            var suffix = numeric ?? (IsHashName(name) ? null : LegacyNumber(name));
            if (suffix is { } prior) highWater = Math.Max(highWater, prior);
            oldFiles.Add((path, old, suffix, numeric is not null));
        }
        foreach (var file in oldFiles.OrderByDescending(file => file.Exact))
        {
            var number = file.Number.GetValueOrDefault();
            if (number == 0 || !file.Exact && number <= savedHighWater || !occupied.Add(number))
            {
                highWater = NextNumber(highWater);
                number = highWater;
            }
            existing.Add(file.Reference, new(number, file.Path));
        }
        return (existing, highWater);
    }

    /// <summary>返回已核验的原始图片路径和迁移文件名, 供 Fork 草稿回填精确目标路径.</summary>
    internal static IReadOnlyDictionary<string, string>? ReadPaths(string root, LocalUdfEntry entry, int savedHighWater)
    {
        var (references, _) = Existing(root, entry, savedHighWater);
        return references.Count == 0 ? null : references.ToDictionary(pair => pair.Key, pair => NumberName(pair.Value.Number), StringComparer.Ordinal);
    }

    /// <summary>草稿清单只允许解析曾为该图片准确签发的相对地址.</summary>
    private static Dictionary<string, Migration> Staged(string folder)
    {
        var result = new Dictionary<string, Migration>(StringComparer.Ordinal);
        foreach (var file in Files(folder))
        {
            var name = Path.GetFileName(file);
            if (Number(name) is not { } number) continue;
            var sidecar = file + ".json";
            UserDataStore.Check(sidecar);
            if (!File.Exists(sidecar)) continue;
            using var stream = new FileStream(sidecar, FileMode.Open, FileAccess.Read, FileShare.Read);
            try
            {
                var reference = stream.Length <= 512 ? JsonSerializer.Deserialize<string>(stream, Json) : null;
                if (reference is null || PublishedNumber(reference) != number || !result.TryAdd(reference, new(number, file))) throw InvalidDraft();
            }
            catch (JsonException) { throw InvalidDraft(); }
        }
        return result;
    }

    /// <summary>旧名末段可能含正整数, 如 func-003.png. 只接受可转换且有界的十进制后缀.</summary>
    private static int? LegacyNumber(string name)
    {
        var stem = name.AsSpan(0, name.Length - 4);
        var suffix = stem[(stem.LastIndexOf('-') + 1)..];
        return suffix.Length <= 10 && int.TryParse(suffix, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number > 0
            ? number : null;
    }

    /// <summary>只允许首次绑定, 或完全相同的源身份与基线. 缺失清单的残留目录不能被认领.</summary>
    private static bool CheckOwner(string folder, DraftOwner expected)
    {
        var owner = ReadOwner(folder);
        if (owner is not null && owner != expected) throw InvalidDraft();
        return owner is not null;
    }

    /// <summary>打开确切草稿的有界所有者清单, 无效或不可证实的所有权不允许复用.</summary>
    private static DraftOwner? ReadOwner(string folder)
    {
        UserDataStore.Check(folder);
        if (!Directory.Exists(folder)) return null;
        var path = Path.Combine(folder, OwnerFile);
        UserDataStore.Check(path);
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length > 256) throw InvalidDraft();
            return JsonSerializer.Deserialize<DraftOwner>(stream, Json) ?? throw InvalidDraft();
        }
        catch (FileNotFoundException) when (!Directory.EnumerateFileSystemEntries(folder).Any()) { return null; }
        catch (Exception error) when (error is FileNotFoundException or JsonException) { throw InvalidDraft(); }
    }

    /// <summary>草稿身份为固定格式随机值, 拒绝未知字段来源和任何文件路径.</summary>
    private static string DraftFolder(string root, string draftId)
    {
        if (!IsDraftId(draftId)) throw InvalidDraft();
        return Path.Combine(root, ".image-drafts", draftId);
    }

    private static bool IsDraftId(string draftId) => draftId is { Length: 32 } && draftId.AsSpan().IndexOfAnyExcept(LowerHex) < 0;

    private static bool IsHashName(string name) => name.Length == 68 && name.EndsWith(".png", StringComparison.Ordinal) &&
        name.AsSpan(0, 64).IndexOfAnyExcept(LowerHex) < 0;

    private static int? Number(string? name) => name is not null && name.EndsWith(".png", StringComparison.Ordinal) &&
        int.TryParse(name.AsSpan(0, name.Length - 4), NumberStyles.None, CultureInfo.InvariantCulture, out var number) &&
        number > 0 && name == NumberName(number) ? number : null;

    private static string NumberName(int number) => number.ToString("D3", CultureInfo.InvariantCulture) + ".png";
    private static int NextNumber(int number) => number < int.MaxValue ? number + 1 : throw new AppException("UDF_LOCAL_IMAGE_LIMIT", "本地说明图片编号已用尽");
    private static int HighestNumber(string folder) => Files(folder).Select(path => Number(Path.GetFileName(path)) ?? 0).DefaultIfEmpty().Max();

    private static bool Mentions(string markdown, string reference) => markdown.Contains(reference, StringComparison.OrdinalIgnoreCase);

    /// <summary>已存在路径始终先拒绝重解析点, 再按有界文件内容读取及验证.</summary>
    private static byte[]? ReadPng(string path, string? hashName = null)
    {
        UserDataStore.Check(path);
        var bytes = TryRead(path);
        return bytes is not null && UdfPackageMetadataReader.IsStaticPng(bytes, MaxBytes, MaxDimension) &&
            (hashName is null || hashName.AsSpan(0, 64).SequenceEqual(Convert.ToHexStringLower(SHA256.HashData(bytes)))) ? bytes : null;
    }

    private static byte[]? TryRead(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length > MaxBytes) return null;
            var bytes = new byte[(int)stream.Length];
            stream.ReadExactly(bytes);
            return bytes;
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    private static IEnumerable<string> Files(string folder)
    {
        UserDataStore.Check(folder);
        return Directory.Exists(folder) ? Directory.EnumerateFiles(folder) : [];
    }

    private static void RemoveFile(string file)
    {
        UserDataStore.Check(file);
        if (File.Exists(file)) File.Delete(file);
    }

    private static void RemoveEmpty(string folder)
    {
        UserDataStore.Check(folder);
        if (Directory.Exists(folder) && !Directory.EnumerateFileSystemEntries(folder).Any()) Directory.Delete(folder);
    }

    internal static AppException InvalidDraft() => new("UDF_LOCAL_IMAGE_DRAFT_INVALID", "说明图片草稿无效或已关闭, 请重新打开编辑后粘贴图片");
    private static AppException Invalid() => new("UDF_LOCAL_IMAGE_INVALID", "说明图片须为不超过 2 MiB、宽高均不超过 4096 像素的静态 PNG");
    private static AppException SaveFailed() => new("UDF_LOCAL_IMAGE_SAVE_FAILED", "无法保存本地说明图片, 请检查访问权限或文件占用情况", 4);

    internal sealed record ImagePlan(ImageScope Scope, string Destination, string Id, string? Draft, string Markdown, int HighWater,
        Dictionary<string, string> Copies);
    private sealed record Migration(int Number, string Source);
    private sealed record DraftOwner(string? Id, string? Baseline);
}
