// FilePath    : pbi-utils\scripts\DocumentationReview\CatalogReviewFiles.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 读写文档差异与审阅文件, 在提交前复核文件指纹并原子替换.

using System.Security.Cryptography;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace PbiUtils.Tools.DocumentationReview;

/// <summary>维护工具的 JSON 文件边界及单写者提交.</summary>
internal static class CatalogReviewFiles
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = true,
        NewLine = "\n"
    };

    /// <summary>读取指定文件并返回同一批字节的 SHA-256; 读取、解析或取消失败时抛出异常.</summary>
    internal static async Task<(T Value, string Hash)> ReadAsync<T>(string path, CancellationToken token) where T : class
    {
        var bytes = await File.ReadAllBytesAsync(path, token).ConfigureAwait(false);
        var value = JsonSerializer.Deserialize<T>(bytes, Json) ?? throw new IOException($"JSON 文件为空: {path}");
        return (value, Hash(bytes));
    }

    /// <summary>取得旧差异的指纹; 已有其他内容时保护该文件, 拒绝将其作为检查输出.</summary>
    internal static async Task<string?> ExistingDiffHashAsync(string path, CancellationToken token)
    {
        if (!File.Exists(path)) return null;
        var bytes = await File.ReadAllBytesAsync(path, token).ConfigureAwait(false);
        if (bytes.Length == 0) return Hash(bytes);
        try
        {
            var diff = JsonSerializer.Deserialize<CatalogDiff>(bytes, Json);
            if (diff?.SchemaVersion == CatalogReviewWorkflow.CurrentSchema && diff.Changes is not null &&
                !string.IsNullOrWhiteSpace(diff.BaselineSha256)) return Hash(bytes);
        }
        catch (JsonException error)
        {
            throw new IOException($"差异输出路径已有其他内容, 请指定新的差异文件: {path}", error);
        }
        throw new IOException($"差异输出路径已有其他内容, 请指定新的差异文件: {path}");
    }

    /// <summary>校验输出文件名和父目录; 无法作为文件使用的目标会抛出 IOException.</summary>
    internal static void ValidateOutput(string path)
    {
        var filename = Path.GetFileName(path);
        if (string.IsNullOrWhiteSpace(filename) || filename.AsSpan().ContainsAny(Path.GetInvalidFileNameChars()))
            throw new IOException("输出路径需要有效的文件名.");
        if (Directory.Exists(path))
            throw new IOException($"输出路径是目录: {path}");
        if (!Directory.Exists(Path.GetDirectoryName(path)))
            throw new IOException($"输出路径的父目录不存在或无法访问: {path}");
    }

    /// <summary>读取现有文件的字节指纹; 没有文件时返回 null, 读取或取消失败时抛出异常.</summary>
    internal static async Task<string?> FingerprintAsync(string path, CancellationToken token) =>
        File.Exists(path) ? Hash(await File.ReadAllBytesAsync(path, token).ConfigureAwait(false)) : null;

    /// <summary>在当前仓库串行提交维护结果; 已有写入者时抛出 IOException, 释放后删除本次创建的锁.</summary>
    internal static FileStream Lock(string catalog)
    {
        var lockPath = catalog + ".review.lock";
        try { return new FileStream(lockPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose); }
        catch (IOException error) when (File.Exists(lockPath))
        {
            throw new IOException("另一个文档维护命令正在写入, 请等待后重试.", error);
        }
    }

    /// <summary>验证输入未变化后提交同目录暂存文件; 写入失败、输入过期或取消时清理暂存.</summary>
    internal static async Task WriteAsync<T>(string path, T value, bool overwrite,
        IReadOnlyList<(string Path, string? Hash)> inputs, CancellationToken token)
    {
        var stage = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllBytesAsync(stage, JsonSerializer.SerializeToUtf8Bytes(value, Json), token).ConfigureAwait(false);
            foreach (var (input, hash) in inputs)
            {
                var current = await FingerprintAsync(input, token).ConfigureAwait(false);
                if (current != hash)
                    throw new IOException($"输入文件已变化, 请重新执行检查和审阅: {input}");
            }
            token.ThrowIfCancellationRequested();
            File.Move(stage, path, overwrite);
        }
        finally { File.Delete(stage); }
    }

    /// <summary>计算本次读取的原始文件字节指纹.</summary>
    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
}
