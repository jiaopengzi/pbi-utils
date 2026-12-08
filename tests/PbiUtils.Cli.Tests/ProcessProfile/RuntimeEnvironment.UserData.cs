// FilePath    : pbi-utils\tests\PbiUtils.Cli.Tests\ProcessProfile\RuntimeEnvironment.UserData.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 仅编入 CLI 进程测试副本, 让测试、CLI 和后台共享同一轮隔离用户目录.

namespace PbiUtils.Infrastructure.Diagnostics;

public sealed partial class RuntimeEnvironment
{
    /// <summary>测试副本缺少本轮临时目录时直接失败, 绝不回退到实际用户目录.</summary>
    /// <returns>本轮测试目录下的产品数据根.</returns>
    /// <exception cref="InvalidOperationException">没有有效的测试目录.</exception>
    public static string UserDataDirectory()
    {
        var profile = Environment.GetEnvironmentVariable("PBI_CLI_TEST_PROFILE");
        if (profile is null || !Path.IsPathFullyQualified(profile) || !Directory.Exists(profile)
            || !Path.GetFileName(profile).StartsWith("pbi-cli-profile-", StringComparison.Ordinal))
            throw new InvalidOperationException("CLI 进程测试缺少独立用户目录.");
        return Path.Combine(profile, ".pbi-utils");
    }
}
