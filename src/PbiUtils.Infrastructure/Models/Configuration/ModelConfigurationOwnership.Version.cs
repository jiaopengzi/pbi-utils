// FilePath    : pbi-utils\src\PbiUtils.Infrastructure\Models\Configuration\ModelConfigurationOwnership.Version.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 同一 TOM 对象内合并发布来源、归属摘要与业务元数据的版本注解.

using System.Text.Json;
using System.Text.Json.Nodes;
using PbiUtils.Core;
using PbiUtils.Infrastructure.Input;
using TOM = Microsoft.AnalysisServices.Tabular;

namespace PbiUtils.Infrastructure.Models.Configuration;

internal static partial class ModelConfigurationOwnership
{
    /// <summary>按 TOM 的名称语义识别唯一的版本注解.</summary>
    private static bool IsVersion(string? name) => string.Equals(name, Version, StringComparison.OrdinalIgnoreCase);

    /// <summary>解析非 UDF 的合并注解. 根字段必须唯一; 读取单个业务字段时单独验证该字段的内容.</summary>
    /// <param name="json">实际注解的内容.</param>
    /// <param name="section">校验并复制的业务字段; null 返回可供合并的整个对象.</param>
    /// <returns>脱离原解析器的 JSON 值; 缺少指定字段时返回 Undefined.</returns>
    /// <exception cref="JsonException">内容不满足 JSON 对象规则.</exception>
    private static JsonElement ReadVersion(string? json, string? section = null)
    {
        if (json is null) throw new JsonException();
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object) throw new JsonException();
        var fields = new HashSet<string>(StringComparer.Ordinal);
        if (root.EnumerateObject().Any(property => !fields.Add(property.Name))) throw new JsonException();
        if (section is null) return root.Clone();
        if (!root.TryGetProperty(section, out var payload)) return default;
        if (payload.ValueKind == JsonValueKind.Null) throw new JsonException();
        JsonInputValidation.RejectDuplicates(payload);
        return payload.Clone();
    }

    /// <summary>读取指定的业务字段. 缺少注解或字段返回 null, 无效 JSON 或显式 null 抛出 JsonException.</summary>
    /// <param name="annotations">当前对象的注解集合, 函数的纯文本版本由 UDF 流程单独读取.</param>
    /// <param name="section">同一对象内的字段名.</param>
    internal static JsonNode? ReadSection(ICollection<TOM.Annotation> annotations, string section)
    {
        var annotation = annotations.SingleOrDefault(value => IsVersion(value.Name));
        if (annotation is null) return null;
        var payload = ReadVersion(annotation.Value, section);
        return payload.ValueKind == JsonValueKind.Undefined ? null : payload.Deserialize<JsonNode>();
    }

    /// <summary>判断对象是否记录该字段. 损坏时交由字段的正式读取入口拒绝使用.</summary>
    internal static bool HasSection(ICollection<TOM.Annotation> annotations, string section)
    {
        try { return ReadSection(annotations, section) is not null; }
        catch (JsonException) { return true; }
    }

    /// <summary>合并当前发布标签和指定字段, 保持其余字段. null 移除本字段, 仅明确恢复路径可重建损坏注解.</summary>
    /// <param name="annotations">已验证或新建对象的可写注解.</param>
    /// <param name="section">要更新的字段名.</param>
    /// <param name="payload">新值, 写入时复制以保留调用方持有的节点.</param>
    /// <param name="replaceInvalid">允许已授权的恢复操作重建无效内容.</param>
    /// <param name="removeSection">同一操作要撤销的关联字段, 与主字段一起写入.</param>
    /// <exception cref="JsonException">非恢复操作遇到无效注解.</exception>
    internal static void SetSection(ICollection<TOM.Annotation> annotations, string section, JsonNode? payload,
        bool replaceInvalid = false, string? removeSection = null)
    {
        var annotation = annotations.SingleOrDefault(value => IsVersion(value.Name));
        JsonObject version;
        try { version = annotation is null ? [] : JsonObject.Create(ReadVersion(annotation.Value))!; }
        catch (JsonException) when (replaceInvalid) { version = []; }
        // 构建从根目录 version 注入完整发布标签. 修订版本不改变被覆盖业务定义的归属摘要.
        version["Version"] = Product.ReleaseTag;
        if (payload is null) version.Remove(section);
        else version[section] = payload.DeepClone();
        if (removeSection is not null) version.Remove(removeSection);
        // 字段的写入顺序不影响合并后的模型定义, 业务字段内部的列表顺序按原样保存.
        var fields = version.OrderBy(property => property.Key == "Version" ? "" : property.Key, StringComparer.Ordinal)
            .ToDictionary(property => property.Key, property => property.Value, StringComparer.Ordinal);
        var json = JsonSerializer.Serialize(fields);
        if (annotation?.Name == Version) annotation.Value = json;
        else
        {
            if (annotation is not null) annotations.Remove(annotation);
            annotations.Add(new TOM.Annotation { Name = Version, Value = json });
        }
    }

    /// <summary>从用于计算指纹的副本中剔除发布标签和已有摘要, 保留规范化的业务字段.</summary>
    /// <param name="annotation">完整可写定义副本中的版本注解.</param>
    /// <returns>无剩余业务字段时返回 true, 计算方可以移除整个注解.</returns>
    private static bool RemoveProvenance(JsonObject annotation)
    {
        JsonObject version;
        try
        {
            var payload = ReadVersion(annotation["value"]?.GetValue<string>());
            JsonInputValidation.RejectDuplicates(payload);
            version = JsonObject.Create(payload)!;
        }
        catch (JsonException) { return false; }
        version.Remove("Version");
        version.Remove("SHA256");
        if (version.Count == 0) return true;
        annotation["name"] = Version;
        annotation["value"] = Canonical(version)!.ToJsonString();
        return false;
    }
}
