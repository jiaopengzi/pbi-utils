// FilePath    : pbi-utils\src\PbiUtils.Infrastructure\Udf\LocalUdfReadmeImages.Layout.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 本地 UDF 说明图片的可读目录、归属验证和相对路径约束.

using System.Text.Json;
using System.Text.RegularExpressions;
using PbiUtils.Core;
using PbiUtils.Infrastructure.Storage;

namespace PbiUtils.Infrastructure.Udf;

internal static partial class LocalUdfReadmeImages
{
    private static string LegacyFolder(string root, string id, string version) => Path.Combine(root, id, version, ImageDirectory);

    private static ImageScope Scope(string root, string name, string version) => new(Path.Combine(root, ImageDirectory), name + "-" + version);

    /// <summary>按 Windows 文件名比较规则定位物理目录. 别名和来源不明的目录不能被新条目认领.</summary>
    private static string CheckScope(ImageScope scope, string? id)
    {
        var folder = FindScope(scope);
        if (folder is null) return scope.Folder;
        if (id is null || ReadScopeOwner(folder) != id) throw ScopeConflict();
        return folder;
    }

    /// <summary>浏览与清理只使用该稳定条目拥有的目录, 从不读取或移除另一条目的图片.</summary>
    private static string? FindOwnedScope(ImageScope scope, string id)
    {
        try
        {
            var folder = FindScope(scope);
            return folder is not null && ReadScopeOwner(folder) == id ? folder : null;
        }
        catch (AppException error) when (error.Code == "UDF_LOCAL_IMAGE_SCOPE_CONFLICT") { return null; }
    }

    private static string? FindScope(ImageScope scope)
    {
        var dot = scope.Name.IndexOf('.');
        if (DeviceName().IsMatch(dot < 0 ? scope.Name.AsSpan() : scope.Name.AsSpan(0, dot))) throw ScopeConflict();
        UserDataStore.Check(scope.Parent);
        if (File.Exists(scope.Parent)) throw ScopeConflict();
        if (!Directory.Exists(scope.Parent)) return null;
        var matches = Directory.EnumerateFileSystemEntries(scope.Parent)
            .Where(path => Path.GetFileName(path).Equals(scope.Name, StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
        if (matches.Length == 0) return null;
        if (matches.Length != 1) throw ScopeConflict();
        UserDataStore.Check(matches[0]);
        if (!Directory.Exists(matches[0])) throw ScopeConflict();
        return matches[0];
    }

    private static string? ReadScopeOwner(string folder)
    {
        var marker = Path.Combine(folder, ScopeOwnerFile);
        UserDataStore.Check(marker);
        if (Directory.Exists(marker)) return null;
        try
        {
            using var stream = new FileStream(marker, FileMode.Open, FileAccess.Read, FileShare.Read);
            return stream.Length <= 128 ? JsonSerializer.Deserialize<ScopeOwner>(stream, Json)?.Id : null;
        }
        catch (Exception error) when (error is FileNotFoundException or JsonException) { return null; }
    }

    /// <summary>仅在已拥有目录不含其他文件时移除标记和空目录, 保留未知附加文件.</summary>
    private static void RemoveEmptyScope(string folder)
    {
        if (Directory.EnumerateFileSystemEntries(folder).Any(path => Path.GetFileName(path) != ScopeOwnerFile)) return;
        RemoveFile(Path.Combine(folder, ScopeOwnerFile));
        RemoveEmpty(folder);
    }

    private static string? ScopedFileName(string reference, string prefix)
    {
        if (!reference.StartsWith(prefix, StringComparison.Ordinal)) return null;
        var name = reference[prefix.Length..];
        return Number(name) is null ? null : name;
    }

    private static int? PublishedNumber(string reference)
    {
        if (!reference.StartsWith(ImagePrefix, StringComparison.Ordinal)) return null;
        var separator = reference.IndexOf('/', ImagePrefix.Length);
        if (separator < 0 || !SafeScope().IsMatch(reference.AsSpan(ImagePrefix.Length, separator - ImagePrefix.Length))) return null;
        return Number(reference[(separator + 1)..]);
    }

    /// <summary>文件名限定为安全的单层 PNG. 受管编号要求正整数和最少三位, 其他旧名仅通过现有引用保留.</summary>
    private static string? LegacyFileName(string reference)
    {
        if (!reference.StartsWith(ImagePrefix, StringComparison.Ordinal) || !reference.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
            return null;
        var name = reference[ImagePrefix.Length..];
        var stem = name.AsSpan(0, name.Length - 4);
        if (stem.Length is 0 or > 128 || !SafeName().IsMatch(stem) || DeviceName().IsMatch(stem)) return null;
        return name;
    }

    private static AppException ScopeConflict() => new("UDF_LOCAL_IMAGE_SCOPE_CONFLICT", "说明图片目录与其他版本冲突或归属无法核验");

    [GeneratedRegex(@"\A[A-Za-z0-9_-]+\z", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex SafeName();
    [GeneratedRegex(@"\A[A-Za-z0-9_.+-]{1,229}\z", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex SafeScope();
    [GeneratedRegex(@"\A(?:con|prn|aux|nul|com[0-9]|lpt[0-9])\z", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.NonBacktracking)]
    private static partial Regex DeviceName();

    internal sealed record ImageScope(string Parent, string Name)
    {
        internal string Folder => Path.Combine(Parent, Name);
        internal string Prefix => ImagePrefix + Name + "/";
    }
    private sealed record ScopeOwner(string Id);
}
