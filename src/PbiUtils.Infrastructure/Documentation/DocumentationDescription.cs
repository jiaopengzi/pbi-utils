// FilePath    : pbi-utils\src\PbiUtils.Infrastructure\Documentation\DocumentationDescription.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 将 Learn 分类和详情的用途说明规范化为审阅指纹, 不保存或分发官方正文.

using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace PbiUtils.Infrastructure.Documentation;

/// <summary>短暂处理已发布 Markdown, 用长度定界分别绑定详情用途与跨分类说明.</summary>
internal static partial class DocumentationDescription
{
    /// <summary>移除可见链接的目标和排版差异, 保留参数、文字、单位、比较符与句读用于计算变更.</summary>
    internal static string Normalize(string value)
    {
        var visible = Link().Replace(value, "${text}").Replace("\x60", "", StringComparison.Ordinal)
            .Replace("**", "", StringComparison.Ordinal);
        return Whitespace().Replace(WebUtility.HtmlDecode(visible).Normalize(NormalizationForm.FormC), " ").Trim();
    }

    /// <summary>读取官方正文中 DAX 标题后的用途或 M 的 About 段; 其他合法布局使用页面版本标识追踪改动.</summary>
    internal static string? Detail(string markdown, string language, string locale)
    {
        var lines = markdown.ReplaceLineEndings("\n").Split('\n');
        int header = Array.FindIndex(lines, line => line.StartsWith("# ", StringComparison.Ordinal));
        if (header < 0) throw DocumentationSource.Incomplete();
        var metadata = lines.Take(header).ToArray();
        if (locale == "zh-cn" && metadata.Any(line => line.Equals("locale: en-us", StringComparison.OrdinalIgnoreCase))) return null;
        var start = header;
        if (language == "m")
            start = Array.FindIndex(lines, header + 1, line => line.Trim() is "## About" or "## 关于" or "## 简介" or "## 描述" or "## 说明");
        else if (lines[start].Trim() == "#")
        {
            // 部分 Learn 本地化 H1 把实际标题放到下一行.
            while (start + 1 < lines.Length && string.IsNullOrWhiteSpace(lines[start + 1])) start++;
            start++;
        }
        if (start >= 0 && start < lines.Length)
        {
            var prose = lines.Skip(start + 1).TakeWhile(line => !line.StartsWith('#') && !line.TrimStart().StartsWith("\x60\x60\x60", StringComparison.Ordinal))
                .Where(line => !line.Contains("![](", StringComparison.Ordinal) && !line.TrimStart().StartsWith('>'));
            var purpose = Normalize(string.Join(' ', prose));
            if (purpose.Length != 0 && (locale != "zh-cn" || Chinese().IsMatch(purpose))) return "purpose:" + purpose;
        }
        // 未发布译文返回独立标识; 无法提取用途时只接受官方 Markdown 提供的真实修订, 不用签名替代说明.
        var revision = Array.Find(metadata, line => line.StartsWith("gitcommit: ", StringComparison.Ordinal));
        var updated = Array.Find(metadata, line => line.StartsWith("updated_at: ", StringComparison.Ordinal));
        return !string.IsNullOrWhiteSpace(revision) && !string.IsNullOrWhiteSpace(updated)
            ? revision + "\n" + updated
            : throw DocumentationSource.Incomplete();
    }

    /// <summary>从一个语种详情及所有分类中的不重复说明计算哈希; 缺译有独立指纹以识别后续补译.</summary>
    internal static string Hash(string? detail, IEnumerable<string?> categoryTexts)
    {
        var input = new StringBuilder();
        Append(detail ?? "missing-translation");
        foreach (var text in categoryTexts.OfType<string>().Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)) Append(text);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(input.ToString())));

        // 长度定界避免正文或分类说明使用分隔符时造成拼接碰撞.
        void Append(string value) => input.Append(value.Length.ToString(System.Globalization.CultureInfo.InvariantCulture)).Append(':').Append(value);
    }

    [GeneratedRegex(@"\[(?<text>[^\[\]\r\n]+)\]\([^()\s]+\)", RegexOptions.CultureInvariant)]
    private static partial Regex Link();

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex Whitespace();

    [GeneratedRegex(@"[\u3400-\u9fff]", RegexOptions.CultureInvariant)]
    private static partial Regex Chinese();
}
