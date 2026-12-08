// FilePath    : pbi-utils\src\PbiUtils.Infrastructure\Diagnostics\RuntimeEnvironment.UserData.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 产品唯一用户数据目录, 固定绑定 Windows 用户配置文件夹.

namespace PbiUtils.Infrastructure.Diagnostics;

public sealed partial class RuntimeEnvironment
{
    /// <summary>获取用户级数据目录, 不创建目录或写入安装路径.</summary>
    /// <returns>当前用户的产品数据目录.</returns>
    public static string UserDataDirectory() => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".pbi-utils");
}
