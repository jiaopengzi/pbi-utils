// FilePath    : pbi-utils\src\PbiUtils.Infrastructure\Mcp\McpLocalPath.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 校验无界面业务明确指定的本机路径, 各用例继续检查用途、覆盖及目标身份.

using PbiUtils.Core;
using PbiUtils.Infrastructure.SampleData;
using PbiUtils.Infrastructure.Storage;

namespace PbiUtils.Infrastructure.Mcp;

public static class McpLocalPath
{
    /// <summary>解析显式盘符路径并检查祖先, 在访问文件之前拒绝网络位置、设备名和歧义段.</summary>
    /// <param name="value">客户端指定的完整本地路径.</param>
    /// <returns>用于相应用例进一步验证的规范路径.</returns>
    /// <exception cref="AppException">路径格式、驱动器或重解析节点不符合要求.</exception>
    public static string Resolve(string? value)
    {
        if (value is null || value.Length is < 3 or > 32767 || !char.IsAsciiLetter(value[0])
            || value[1] != ':' || value[2] is not ('\\' or '/')) throw Invalid();
        var parts = value[3..].TrimEnd('\\', '/').Split(['\\', '/'], StringSplitOptions.None);
        if (value.Length > 3 && parts.Any(part => part.Length == 0 || part.EndsWith('.') || part.EndsWith(' ')
            || part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || SampleOutputDirectory.IsDeviceName(part))) throw Invalid();
        var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(value));
        if (new DriveInfo(path[..3]).DriveType is DriveType.Network or DriveType.Unknown or DriveType.NoRootDirectory) throw Invalid();
        UserDataStore.Check(path);
        return path;
    }

    /// <summary>返回稳定的参数错误, 不回显路径.</summary>
    private static AppException Invalid() => new("INVALID_ARGUMENT", "需要无链接的本机绝对盘符路径");
}
