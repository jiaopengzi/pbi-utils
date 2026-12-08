// FilePath    : pbi-utils\src\PbiUtils.Infrastructure\Storage\PublicationRejection.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 识别同目录重命名被 Windows 明确拒绝的结果.

namespace PbiUtils.Infrastructure.Storage;

/// <summary>仅用于单次同目录移动失败, 不据目标存在或一般 I/O 异常推断未发布.</summary>
internal static class PublicationRejection
{
    /// <summary>仅匹配拒绝访问、共享冲突和锁冲突的精确 Win32 HRESULT.</summary>
    internal static bool IsAccessDenied(Exception error) => error is IOException or UnauthorizedAccessException
        && unchecked((uint)error.HResult) is 0x80070005 or 0x80070020 or 0x80070021;

    /// <summary>禁止覆盖的同目录移动还可能被既有同名文件或目录拒绝.</summary>
    internal static bool IsDenied(Exception error) => IsAccessDenied(error)
        || error is IOException && unchecked((uint)error.HResult) is 0x80070050 or 0x800700B7;
}
