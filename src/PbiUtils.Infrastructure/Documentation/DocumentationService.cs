// FilePath    : pbi-utils\src\PbiUtils.Infrastructure\Documentation\DocumentationService.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 从随包目录提供离线查询和网站导出.

using System.Globalization;
using System.IO.Compression;
using System.Text.Json;
using PbiUtils.Application.Documentation;
using PbiUtils.Core;
using PbiUtils.Core.Documentation;

namespace PbiUtils.Infrastructure.Documentation;

/// <summary>桌面、CLI 与 MCP 共用的文档服务; 查询和导出使用同一份程序集资源.</summary>
public sealed class DocumentationService
{
    private const string Resource = "PbiUtils.Documentation/catalog.json.br";
    private static readonly Lazy<DocSnapshot> Seed = new(LoadBundled);
    private readonly Lazy<DocSnapshot> catalog = Seed;
    internal static DocSnapshot Bundled => Seed.Value;

    /// <summary>在随包目录中查询一页函数; 参数无效、资源缺失或取消时传播错误.</summary>
    public Task<DocPage> QueryAsync(DocQuery request, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return Task.FromResult(DocumentationIndex.Query(catalog.Value, request));
    }

    /// <summary>从随包目录生成四个网站文件; 已有同名文件时须显式确认覆盖.</summary>
    public Task<DocExportResult> ExportAsync(string outputPath, bool allowOverwrite, CancellationToken token, Action? beginCommit = null,
        Func<CancellationToken, Task<bool>>? confirmOverwrite = null)
    {
        token.ThrowIfCancellationRequested();
        return DocumentationWebsite.ExportAsync(catalog.Value, outputPath, allowOverwrite, beginCommit, confirmOverwrite, token);
    }

    /// <summary>按需解压并验证随包目录, 资源缺失、损坏或内容无效时报告目录错误.</summary>
    private static DocSnapshot LoadBundled()
    {
        using var input = typeof(DocumentationService).Assembly.GetManifestResourceStream(Resource) ?? throw Invalid();
        try
        {
            using var json = new BrotliStream(input, CompressionMode.Decompress);
            var snapshot = JsonSerializer.Deserialize<DocSnapshot>(json, JsonSerializerOptions.Web);
            Validate(snapshot);
            if (snapshot!.ReviewedVersion != snapshot.Version) throw Invalid();
            return snapshot;
        }
        catch (JsonException) { throw Invalid(); }
        catch (InvalidDataException) { throw Invalid(); }
        catch (InvalidOperationException) { throw Invalid(); }
    }

    /// <summary>核实审阅后的目录字段、唯一成员及链接标识; 内容无效时报告错误.</summary>
    public static void Validate(DocSnapshot? snapshot)
    {
        if (snapshot?.Entries is not { Length: > 0 and <= 20000 } entries || snapshot.SchemaVersion != DocSnapshot.CurrentSchema
            || !TryTimestamp(snapshot.Version, out var captured) || !TryTimestamp(snapshot.ReviewedVersion, out var reviewed)
            || captured < reviewed || snapshot.Attribution is not { } attribution || !Text(attribution.Zh, 512) || !Text(attribution.En, 512))
            throw Invalid();
        var keys = new HashSet<(string, string, string)>();
        var indexed = new Dictionary<(string Language, string Slug), DocEntry>();
        foreach (var entry in entries)
        {
            if (entry is null || entry.Language is not ("dax" or "m") || !Text(entry.Name, 200) || !Segment(entry.Slug)
                || !Segment(entry.Category) || !Text(entry.CategoryZh, 160) || !Text(entry.CategoryEn, 160)
                || !Summary(entry.SummaryEn, entry.Name) || !Summary(entry.SummaryZh, entry.Name)
                || !SourceHash(entry.SourceHashEn) || !SourceHash(entry.SourceHashZh)
                || (entry.GuideSlug is { } guide && (entry.Language != "dax" || !Segment(guide)))
                || !keys.Add((entry.Language, entry.Category, entry.Name))) throw Invalid();
            if (!indexed.TryAdd((entry.Language, entry.Slug), entry))
            {
                var previous = indexed[(entry.Language, entry.Slug)];
                if (previous.Category == entry.Category || previous.Name != entry.Name || previous.GuideSlug != entry.GuideSlug
                    || previous.SummaryEn != entry.SummaryEn || previous.SummaryZh != entry.SummaryZh
                    || previous.SourceHashEn != entry.SourceHashEn || previous.SourceHashZh != entry.SourceHashZh) throw Invalid();
            }
        }
        if (Count(snapshot, "dax") == 0 || Count(snapshot, "m") == 0) throw Invalid();
    }

    /// <summary>限定链接标识为单一路径段, 拒绝导航、查询或主机注入.</summary>
    private static bool Segment(string? value) => value is { Length: > 0 and <= 160 } && char.IsAsciiLetterOrDigit(value[0])
        && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.');

    /// <summary>限制可见标识长度并排除控制字符.</summary>
    private static bool Text(string? value, int max) => !string.IsNullOrWhiteSpace(value) && value.Length <= max && !value.Any(char.IsControl);

    /// <summary>核验快照的采集时间或审阅基线时间, 拒绝畸形及超长值.</summary>
    private static bool TryTimestamp(string? value, out DateTimeOffset date)
    {
        date = default;
        return value is { Length: > 0 and <= 48 }
            && DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out date);
    }

    /// <summary>验证可供读者搜索的单段简介, 拒绝旧版的语法占位.</summary>
    private static bool Summary(string? text, string name)
    {
        if (!Text(text, 8192)) return false;
        var value = text!.Trim();
        if (value.StartsWith("Syntax:", StringComparison.OrdinalIgnoreCase) || value.StartsWith("语法：", StringComparison.Ordinal)
            || value.StartsWith("语法:", StringComparison.Ordinal) || value.StartsWith("```", StringComparison.Ordinal)) return false;
        if (!value.StartsWith(name, StringComparison.OrdinalIgnoreCase)) return true;
        var tail = value.AsSpan(name.Length).TrimStart();
        if (tail.IsEmpty) return false;
        if (tail[0] != '(') return true;
        // 裸 DAX 签名以右括号结束, M 签名还可能跟 as 返回类型. 后续有解释的自然语言仍可保留.
        var end = tail.LastIndexOf(')');
        if (end < 0) return true;
        var suffix = tail[(end + 1)..].Trim();
        return !suffix.IsEmpty && !suffix.StartsWith("as ", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>校验当前规范中的 SHA-256 指纹文本, 值由采集器按语种生成.</summary>
    private static bool SourceHash(string? value) => value is { Length: 64 } && value.All(char.IsAsciiHexDigitUpper);

    /// <summary>在一个语言目录内计算唯一函数名总数.</summary>
    private static int Count(DocSnapshot snapshot, string language) =>
        snapshot.Entries.Where(e => e.Language == language).DistinctBy(e => e.Name).Count();

    /// <summary>报告随包目录无效, 诊断不携带目录正文.</summary>
    private static AppException Invalid() => new("DOCUMENTATION_INVALID", "随包文档目录格式或内容无效", 3);
}
