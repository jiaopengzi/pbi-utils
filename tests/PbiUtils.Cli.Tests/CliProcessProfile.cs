// FilePath    : pbi-utils\tests\PbiUtils.Cli.Tests\CliProcessProfile.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 为一次 CLI 测试及其所有子进程分配独占临时用户目录, 在后台排空后回收.

using System.Runtime.CompilerServices;
using PbiUtils.Core;
using PbiUtils.Infrastructure.Diagnostics;
using PbiUtils.Infrastructure.Execution;
using PbiUtils.Infrastructure.Storage;

namespace PbiUtils.Cli.Tests;

/// <summary>测试程序集与真实 apphost 加载同一份测试适配器, 不更改 Windows 用户设置.</summary>
internal static class CliProcessProfile
{
    private static readonly string Profile = Directory.CreateTempSubdirectory("pbi-cli-profile-").FullName;
    internal static string Root => Path.Combine(Profile, ".pbi-utils");

    /// <summary>在任何测试或回执清理之前验证实际加载的程序集. 缺失测试适配器时禁止运行.</summary>
    /// <exception cref="InvalidOperationException">测试输出混入产品目录适配器.</exception>
    [ModuleInitializer]
    internal static void Initialize()
    {
        Environment.SetEnvironmentVariable("PBI_CLI_TEST_PROFILE", Profile);
        if (RuntimeEnvironment.UserDataDirectory() != Root)
            throw new InvalidOperationException("CLI 进程测试未加载隔离目录适配器, 请重新构建测试项目.");
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Cleanup();
    }

    /// <summary>等待本轮 Host 自然退出. 有未决提交、占用或目录异常时保留现场并报告, 不清理其他目录.</summary>
    private static void Cleanup()
    {
        try
        {
            UserDataStore.Check(Profile);
            if (Directory.Exists(Root))
            {
                for (var attempt = 0; ; attempt++)
                {
                    try
                    {
                        using var lease = UserDataSessionLease.Acquire(Root, exclusive: true);
                        new ExecutionJournal(Root).RequireResetSafe();
                        break;
                    }
                    catch (AppException error) when (error.Code == "USER_DATA_BUSY" && attempt < 100) { Thread.Sleep(100); }
                }
            }
            Directory.Delete(Profile, recursive: true);
        }
        catch (Exception error)
        {
            Console.Error.WriteLine($"CLI 测试目录未清理: {Profile} ({error.Message})");
            Environment.ExitCode = 1;
        }
    }
}
