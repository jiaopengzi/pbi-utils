// FilePath    : pbi-utils\src\PbiUtils.Infrastructure\Commands\CommandInput.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 解析 CLI 公共选项和有大小限制的严格 JSON 请求.

using System.Text.Json;
using PbiUtils.Application.Scaffolding;
using PbiUtils.Core;
using PbiUtils.Infrastructure.Input;
using PbiUtils.Infrastructure.Storage;

namespace PbiUtils.Infrastructure.Commands;

/// <summary>新命令共用严格选项与 JSON 边界, 不执行 shell 或加载任意代码.</summary>
public static class CommandInput
{
    private static readonly JsonSerializerOptions Json = ScaffoldInputJson.Create();

    /// <summary>未知、重复、缺值和不适用开关均失败, json 只可出现一次.</summary>
    public static Dictionary<string, string> Options(string[] args, int offset, string[] valueOptions, string[] flags)
    {
        Dictionary<string, string> result = [];
        for (var index = offset; index < args.Length; index++)
        {
            var option = args[index];
            if (result.ContainsKey(option)) throw Invalid();
            if (option == "--json" || flags.Contains(option, StringComparer.Ordinal)) { result.Add(option, ""); continue; }
            if (!valueOptions.Contains(option, StringComparer.Ordinal) || ++index >= args.Length || args[index].StartsWith("--", StringComparison.Ordinal)) throw Invalid();
            result.Add(option, args[index]);
        }
        return result;
    }

    /// <summary>读取业务必需值, 不补隐含路径或批准.</summary>
    public static string Required(IReadOnlyDictionary<string, string> values, string name) =>
        values.TryGetValue(name, out var value) && !string.IsNullOrWhiteSpace(value) ? value : throw Invalid();

    /// <summary>有界 UTF-8 严格请求, 拒绝重复属性与未知字段.</summary>
    public static async Task<T> RequestAsync<T>(string path, CancellationToken token)
    {
        UserDataStore.Check(path);
        if (!File.Exists(path) || new FileInfo(path).Length > 4 * 1024 * 1024) throw Invalid();
        var bytes = await File.ReadAllBytesAsync(path, token);
        if (bytes.Length > 4 * 1024 * 1024) throw Invalid();
        try
        {
            using var document = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 16 });
            if (document.RootElement.ValueKind != JsonValueKind.Object) throw Invalid();
            JsonInputValidation.RejectDuplicates(document.RootElement);
            return document.RootElement.Deserialize<T>(Json) ?? throw Invalid();
        }
        catch (JsonException) { throw Invalid(); }
    }

    /// <summary>固定参数提示, 不回显任意正文或路径.</summary>
    public static AppException Invalid() => new("INVALID_ARGUMENT", "命令参数无效, 请查看 --help 并检查必需参数");
}
