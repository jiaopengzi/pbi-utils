// FilePath    : pbi-utils\src\PbiUtils.Infrastructure\Projects\PbirJsonEdits.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 按 PBIR 结构定位字符串和查询来源, 仅替换对应的 UTF-8 字节范围.

using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace PbiUtils.Infrastructure.Projects;

/// <summary>只登记原树节点, 不改变枚举次序. 保存时原样复制 BOM、缩进、换行和其他值的转义.</summary>
internal sealed class PbirJsonEdits
{
    private static readonly JsonSerializerOptions EncodingOptions = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private readonly Dictionary<JsonValue, string> strings = [];
    private readonly Dictionary<JsonArray, List<byte[]>> additions = [];

    /// <summary>登记已解析的原字符串与最终值, 拼写一致时不改动已有转义.</summary>
    internal void Replace(JsonValue original, string value)
    {
        if (original.GetValue<string>() != value) strings[original] = value;
    }

    /// <summary>跨表移动且查询没有目标表别名时, 在本级非空 From 数组末尾追加独立实体来源.</summary>
    internal void AppendSource(JsonArray from, string alias, string table)
    {
        if (!additions.TryGetValue(from, out var values)) additions.Add(from, values = []);
        values.Add(JsonSerializer.SerializeToUtf8Bytes(new { Name = alias, Entity = table, Type = 0 }, EncodingOptions));
    }

    /// <summary>同步遍历解析树与原文词元, 只替换已登记节点, 无变化时直接返回 source.</summary>
    /// <param name="source">与 root 完全一致的原始报表定义字节.</param>
    /// <param name="start">跳过可选 UTF-8 BOM 后的首字节偏移.</param>
    /// <param name="root">未修改的结构树, 与输入同序且无重复键.</param>
    /// <param name="token">逐节点观察取消, 不写入任何文件.</param>
    /// <returns>保持未涉及字节的报表定义.</returns>
    /// <exception cref="JsonException">原文和结构不一致.</exception>
    internal byte[] Apply(byte[] source, int start, JsonNode root, CancellationToken token)
    {
        if (strings.Count == 0 && additions.Count == 0) return source;
        using var output = new MemoryStream(source.Length);
        var offset = 0;
        var reader = new Utf8JsonReader(source.AsSpan(start));
        Copy(root, ref reader);
        output.Write(source.AsSpan(offset));
        return output.ToArray();

        // JSON 属性名和结束符也占用独立词元. 只在命中的字符串或数组右括号处切开原始字节.
        void Copy(JsonNode? node, ref Utf8JsonReader cursor)
        {
            token.ThrowIfCancellationRequested();
            if (!cursor.Read()) throw new JsonException();
            switch (node)
            {
                case JsonObject obj:
                    foreach (var pair in obj)
                    {
                        if (!cursor.Read() || cursor.TokenType != JsonTokenType.PropertyName) throw new JsonException();
                        Copy(pair.Value, ref cursor);
                    }
                    if (!cursor.Read() || cursor.TokenType != JsonTokenType.EndObject) throw new JsonException();
                    break;
                case JsonArray array:
                    foreach (var item in array) Copy(item, ref cursor);
                    if (!cursor.Read() || cursor.TokenType != JsonTokenType.EndArray) throw new JsonException();
                    if (additions.TryGetValue(array, out var entries))
                    {
                        CopyUntil(checked(start + (int)cursor.TokenStartIndex));
                        foreach (var entry in entries)
                        {
                            output.WriteByte((byte)',');
                            output.Write(entry);
                        }
                    }
                    break;
                case JsonValue scalar when strings.TryGetValue(scalar, out var replacement):
                    if (cursor.TokenType != JsonTokenType.String) throw new JsonException();
                    CopyUntil(checked(start + (int)cursor.TokenStartIndex));
                    output.Write(JsonSerializer.SerializeToUtf8Bytes(replacement, EncodingOptions));
                    offset = checked(start + (int)cursor.BytesConsumed);
                    break;
            }
        }

        // 尚未输出的连续区间包含上个替换点到当前词元前的全部原文.
        void CopyUntil(int end)
        {
            output.Write(source.AsSpan(offset, end - offset));
            offset = end;
        }
    }
}
