// FilePath    : pbi-utils\src\PbiUtils.Infrastructure\Scaffolding\ScaffoldPlanStore.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 受限持久计划及真实文件清单, 只访问由摘要和宿主派生的固定位置.

using PbiUtils.Infrastructure.Storage;
using PbiUtils.Infrastructure.Input;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using PbiUtils.Application.Scaffolding;
using PbiUtils.Core;

using PbiUtils.Application.Input;

namespace PbiUtils.Infrastructure.Scaffolding;

/// <summary>状态在跨进程锁内推进, 不将 staging 路径作为可编辑输入.</summary>
internal sealed record ScaffoldPlanReceipt(int SchemaVersion, ScaffoldPlan Plan, string State, ScaffoldResult? Result = null);

/// <summary>记录格式和目录由产品控制, 损坏时保留文件并拒绝继续.</summary>
internal sealed class ScaffoldPlanStore(string userRoot)
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow };
    private readonly string root = Path.Combine(Path.GetFullPath(userRoot), "scaffold", "plans");
    private string sweepCursor = Guid.NewGuid().ToString("N");

    /// <summary>每次最多检查64条记录, 轮转游标避免大量已发布记录长期遮挡遗弃预览.</summary>
    internal IReadOnlyList<string> SweepCandidates()
    {
        UserDataStore.Check(root);
        if (!Directory.Exists(root)) return [];
        var names = Directory.EnumerateFiles(root, "*.json", SearchOption.TopDirectoryOnly)
            .Select(Path.GetFileNameWithoutExtension).OfType<string>().Where(InputValidation.IsDigest)
            .Order(StringComparer.Ordinal).ToArray();
        var candidates = names.Where(name => string.CompareOrdinal(name, sweepCursor) > 0)
            .Concat(names.Where(name => string.CompareOrdinal(name, sweepCursor) <= 0)).Take(64).ToArray();
        if (candidates.Length > 0) sweepCursor = candidates[^1];
        return candidates;
    }

    /// <summary>按摘要取得独占文件锁, 不接受客户端任意文件名.</summary>
    internal FileStream Lease(string digest)
    {
        _ = FilePath(digest);
        UserDataStore.Check(root);
        Directory.CreateDirectory(root);
        UserDataStore.Check(root);
        return UserDataStore.Lock(Path.Combine(root, digest + ".lock"));
    }

    /// <summary>验证规范记录及其不可变内容摘要.</summary>
    internal ScaffoldPlanReceipt Read(string digest) => Parse(ReadBytes(FilePath(digest)), digest);

    /// <summary>按已核验的路径读取有界计划回执, 缺失或超限时拒绝.</summary>
    private static byte[] ReadBytes(string path)
    {
        UserDataStore.Check(path);
        if (!File.Exists(path) || new FileInfo(path).Length > 32 * 1024 * 1024) throw Invalid();
        return File.ReadAllBytes(path);
    }

    /// <summary>业务读取与应用内重置按当前请求模型验证完整计划, 不另外打开路径.</summary>
    private static ScaffoldPlanReceipt Parse(byte[] bytes, string digest)
    {
        if (!InputValidation.IsDigest(digest) || bytes.Length > 32 * 1024 * 1024) throw Invalid();
        try
        {
            using var document = JsonDocument.Parse(bytes);
            JsonInputValidation.RejectDuplicates(document.RootElement);
            var receipt = JsonSerializer.Deserialize<ScaffoldPlanReceipt>(bytes, Json) ?? throw Invalid();
            if (receipt.SchemaVersion != 1 || receipt.Plan.Digest != digest || Digest(receipt.Plan) != digest
                || receipt.Plan.Id.Length != 32 || !receipt.Plan.Id.All(char.IsAsciiHexDigit)
                || receipt.State is not ("prepared" or "committing" or "published" or "discarded")) throw Invalid();
            ScaffoldValidation.Validate(receipt.Plan.Request);
            return receipt;
        }
        catch (JsonException) { throw Invalid(); }
    }

    /// <summary>完整重置前检查全部持久计划, prepared 可以放弃, committing 必须先恢复核验; 无效记录不能删除追溯材料.</summary>
    internal void RequireResetSafe(bool uninstall, CancellationToken token)
    {
        UserDataStore.Check(root);
        if (!Directory.Exists(root)) return;
        foreach (var file in Directory.EnumerateFiles(root, "*.json", SearchOption.TopDirectoryOnly))
        {
            token.ThrowIfCancellationRequested();
            ValidateResetReceipt(ReadBytes(file), Path.GetFileNameWithoutExtension(file), uninstall);
        }
    }

    /// <summary>清理只读取回执状态并核验落盘时的原始计划摘要, 当前请求模板的字段变化不影响已完成的发布.</summary>
    /// <param name="bytes">预检或固定句柄读取的有界回执.</param>
    /// <param name="digest">文件名绑定的计划摘要. 损坏、未知状态或未决提交均阻止清理.</param>
    /// <param name="uninstall">卸载仅判断能否删除回执; 应用内重置继续核验当前完整请求.</param>
    internal static void ValidateResetReceipt(byte[] bytes, string digest, bool uninstall)
    {
        var state = uninstall ? ReadStoredState(bytes, digest) : Parse(bytes, digest).State;
        if (state == "committing") throw new AppException("EXECUTION_NEEDS_VERIFICATION", "仍有模型或文件执行结果待核验或待保存, 请先完成核验再重置", 3);
    }

    /// <summary>读取已绑定文件名、计划身份及原始摘要的回执状态, 未知格式或状态抛错.</summary>
    private static string ReadStoredState(byte[] bytes, string digest)
    {
        if (!InputValidation.IsDigest(digest) || bytes.Length > 32 * 1024 * 1024) throw Invalid();
        try
        {
            using var document = JsonDocument.Parse(bytes);
            var receipt = document.RootElement;
            JsonInputValidation.RejectDuplicates(receipt);
            if (receipt.ValueKind != JsonValueKind.Object || !receipt.TryGetProperty("schemaVersion", out var version)
                || version.ValueKind != JsonValueKind.Number || !version.TryGetInt32(out var schema) || schema != 1
                || !receipt.TryGetProperty("state", out var state) || state.ValueKind != JsonValueKind.String
                || !receipt.TryGetProperty("plan", out var plan) || plan.ValueKind != JsonValueKind.Object
                || !plan.TryGetProperty("id", out var id) || id.ValueKind != JsonValueKind.String
                || !Guid.TryParseExact(id.GetString(), "N", out _) || !MatchesStoredDigest(plan, digest)) throw Invalid();
            var value = state.GetString();
            return value is "prepared" or "published" or "discarded" or "committing" ? value : throw Invalid();
        }
        catch (JsonException) { throw Invalid(); }
    }

    /// <summary>仅清空原始计划顶层 digest 的字符串内容, 保留其他字节和属性顺序重算写入时的 SHA256.</summary>
    private static bool MatchesStoredDigest(JsonElement plan, string digest)
    {
        var bytes = Encoding.UTF8.GetBytes(plan.GetRawText());
        var reader = new Utf8JsonReader(bytes);
        while (reader.Read())
        {
            if (reader.CurrentDepth != 1 || reader.TokenType != JsonTokenType.PropertyName || !reader.ValueTextEquals("digest")) continue;
            if (!reader.Read() || reader.TokenType != JsonTokenType.String || reader.ValueIsEscaped || !reader.ValueTextEquals(digest)) return false;
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            hash.AppendData(bytes.AsSpan(0, checked((int)reader.TokenStartIndex + 1)));
            hash.AppendData(bytes.AsSpan(checked((int)reader.BytesConsumed - 1)));
            return Convert.ToHexStringLower(hash.GetHashAndReset()) == digest;
        }
        return false;
    }

    /// <summary>调用方持锁时原子写回状态, 不覆盖未知格式.</summary>
    internal void Write(ScaffoldPlanReceipt receipt) => UserDataStore.Write(FilePath(receipt.Plan.Digest), JsonSerializer.SerializeToUtf8Bytes(receipt, Json));

    /// <summary>摘要绑定计划的全部不可变字段, 状态和回执不参与重算.</summary>
    internal static string Digest(ScaffoldPlan plan) => Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(plan with { Digest = "" }, Json)));

    /// <summary>只接受64位小写摘要作为存储键.</summary>
    private string FilePath(string digest)
    {
        if (!InputValidation.IsDigest(digest)) throw Invalid();
        return Path.Combine(root, digest + ".json");
    }

    /// <summary>固定诊断不输出计划正文.</summary>
    private static AppException Invalid() => new("INVALID_SCAFFOLD_PLAN", "脚手架计划已失效或内容无效, 请重新预览", 3);
}
