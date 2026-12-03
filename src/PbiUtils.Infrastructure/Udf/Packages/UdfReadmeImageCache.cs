// FilePath    : pbi-utils\src\PbiUtils.Infrastructure\Udf\Packages\UdfReadmeImageCache.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 按 DAXLib 精确包与原始地址独立缓存已验证的说明图片, 不修改目录或选择基线.

using System.Security.Cryptography;
using System.Text;
using PbiUtils.Application.Udf;
using PbiUtils.Infrastructure.Storage;

namespace PbiUtils.Infrastructure.Udf.Packages;

/// <summary>每图独立原子写入, 网络期间不持锁. 只清理本目录内符合摘要命名的最早缓存文件.</summary>
internal sealed class UdfReadmeImageCache(string root, UdfPackage package)
{
    private readonly string folder = Path.Combine(root, "udf", "readme-images");
    private const int MaxFiles = 512;
    private const int MaxBytes = 64 * 1024 * 1024;

    /// <summary>缓存键包含包身份、内容摘要和完整引用, 外部名称不能构造磁盘路径.</summary>
    private string FileFor(string url) => Path.Combine(folder, Convert.ToHexStringLower(SHA256.HashData(
        Encoding.UTF8.GetBytes(string.Join('\n', package.Id, package.Version, package.Hash, url)))) + ".image");

    /// <summary>只复用完整且仍通过静态 PNG 校验的图片. 缺失、损坏或并发退役时重新获取.</summary>
    internal string? Read(string url)
    {
        var path = FileFor(url);
        UserDataStore.Check(path);
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            if (stream.Length is <= 32 or > UdfReadmeImages.MaxImageBytes + 32) return null;
            Span<byte> digest = stackalloc byte[32];
            stream.ReadExactly(digest);
            var bytes = new byte[stream.Length - 32];
            stream.ReadExactly(bytes);
            return digest.SequenceEqual(SHA256.HashData(bytes)) ? UdfReadmeImages.Encode(bytes) : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>短暂跨进程锁内复核并合并成功结果. 锁等待服从取消, 同一图片只保存首次有效内容.</summary>
    internal async Task<string> SaveAsync(string url, string data, CancellationToken token)
    {
        try { return await PersistAsync(url, data, token).ConfigureAwait(false); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or PbiUtils.Core.AppException { Code: "USER_DATA_BUSY" })
        {
            // 可选缓存暂不可写时仍展示本次已验证图片. 取消和危险路径错误继续上抛.
            token.ThrowIfCancellationRequested();
            return data;
        }
    }

    /// <summary>在同一短锁内检查容量、回收旧条目并原子写入. 存储异常留给调用方分类.</summary>
    private async Task<string> PersistAsync(string url, string data, CancellationToken token)
    {
        UserDataStore.Check(folder);
        Directory.CreateDirectory(folder);
        UserDataStore.Check(folder);
        using var gate = await LockAsync(token).ConfigureAwait(false);
        if (Read(url) is { } existing) return existing;
        var path = FileFor(url);
        var bytes = Convert.FromBase64String(data[UdfReadmeImages.Prefix.Length..]);
        var files = new DirectoryInfo(folder).EnumerateFiles("*.image")
            .Where(file => file.Name.Length == 70 && file.Name[..64].All(char.IsAsciiHexDigitLower) && file.FullName != path)
            .OrderBy(file => file.LastWriteTimeUtc).ToArray();
        var total = files.Sum(file => file.Length) + bytes.Length + 32;
        for (var i = 0; i < files.Length && (files.Length - i >= MaxFiles || total > MaxBytes); i++)
        {
            token.ThrowIfCancellationRequested();
            UserDataStore.Check(files[i].FullName);
            total -= files[i].Length;
            files[i].Delete();
        }
        token.ThrowIfCancellationRequested();
        UserDataStore.Write(path, [.. SHA256.HashData(bytes), .. bytes]);
        return data;
    }

    /// <summary>跨窗口写入只串行化短暂的磁盘操作. 被取消时不重试.</summary>
    private async Task<FileStream> LockAsync(CancellationToken token)
    {
        for (var attempt = 0; ; attempt++)
        {
            token.ThrowIfCancellationRequested();
            try { return UserDataStore.Lock(Path.Combine(folder, "cache.lock")); }
            catch (PbiUtils.Core.AppException error) when (error.Code == "USER_DATA_BUSY" && attempt < 20)
            {
                await Task.Delay(25, token).ConfigureAwait(false);
            }
        }
    }
}
