// FilePath    : pbi-utils\src\PbiUtils.Application\Code\CodeFormatting.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 定义 CLI、Desktop 和 MCP 共享的本地格式化操作、结果和传输预算.

using PbiUtils.Application.Code.PowerQuery;
using PbiUtils.Application.Code.Dax;
using PbiUtils.Application.Code.Tmdl;
using System.Text.Json;
using PbiUtils.Core;

namespace PbiUtils.Application.Code;

/// <summary>成功时返回完整的本地格式化源码; 格式化过程不执行源码.</summary>
/// <param name="Language">源码语言标识.</param>
/// <param name="Text">已通过输出预算校验的完整文本.</param>
public sealed record CodeFormatResult(string Language, string Text)
{
    /// <summary>格式化操作只产生文本, 序列化时固定返回 false.</summary>
    public bool Executed { get; }
}

/// <summary>以公开操作名绑定语言和本地格式化实现. 三端发现与执行使用相同的白名单.</summary>
public sealed class CodeFormatting
{
    public const int MaximumTextLength = 16000;

    /// <summary>规范操作名及其格式化器. DAX 使用默认 Long 策略.</summary>
    public static IReadOnlyList<CodeFormatting> All { get; } = Array.AsReadOnly<CodeFormatting>([
        new("m", "Power Query M", PowerQueryFormatter.Format),
        new("dax", "DAX", (code, token) => DaxFormatter.Format(code, DaxFormattingStyle.Long, token)),
        new("tmdl", "TMDL", TmdlFormatter.Format)
    ]);

    private readonly Func<string, CancellationToken, string> format;
    public string Language { get; }
    public string DisplayName { get; }
    public string Name { get; }

    /// <summary>为固定语言登记公开名称和格式化函数, 不接受外部注册.</summary>
    private CodeFormatting(string language, string displayName, Func<string, CancellationToken, string> format)
    {
        Language = language;
        Name = "format_" + language;
        DisplayName = displayName;
        this.format = format;
    }

    /// <summary>按精确的公开操作名查找格式化器, 未登记的名称按参数错误拒绝.</summary>
    public static CodeFormatting ForOperation(string name) =>
        All.FirstOrDefault(operation => operation.Name == name) ?? throw new AppException("INVALID_ARGUMENT", "未知格式化操作");

    /// <summary>按本操作的固定语言排版, 校验完整输出及 JSON 预算.</summary>
    /// <param name="code">需要保留词元和字符串的原始代码, 不执行任何表达式.</param>
    /// <param name="token">在共享扫描、布局和验证阶段传播取消.</param>
    /// <returns>完整的格式化代码, 不返回局部结果.</returns>
    /// <exception cref="AppException">语言、语法或输入输出预算无效.</exception>
    /// <exception cref="OperationCanceledException">格式化被调用方取消.</exception>
    public CodeFormatResult Format(string code, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(code) || code.Length > MaximumTextLength) throw new AppException("VALIDATION_ERROR", "代码长度必须为 1–16000 字符");
        var result = format(code, token);
        if (result.Length > MaximumTextLength || JsonSerializer.Serialize(result).Length > 24000) throw new AppException("TOOL_RESULT_LIMIT", "格式化输出超出工具预算, 原代码保持不变", 3);
        return new(Language, result);
    }
}
