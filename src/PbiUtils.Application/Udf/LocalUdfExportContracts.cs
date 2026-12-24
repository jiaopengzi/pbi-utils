// FilePath    : pbi-utils\src\PbiUtils.Application\Udf\LocalUdfExportContracts.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 三端共享的 DAX Lib 函数选择、预览和锁定身份.

using System.Security.Cryptography;
using System.Text;

namespace PbiUtils.Application.Udf;

/// <summary>按包覆盖默认选择. 空版本明确排除, 预发行版本必须精确指定或已经锁定.</summary>
public sealed record LocalUdfExportChoice(string PackageId, string Name, string Version);

/// <summary>每个新包由用户确认的四个清单字段. 作者使用逗号分隔, 包版本与函数版本独立.</summary>
public sealed record LocalUdfExportManifest(string Id, string Version, string Authors, string Description);

/// <summary>导出选项. Manifest 只在没有包时创建根包. Manifests 只列出本次新增的子包, 与已有子包一起导出. 两者互斥.</summary>
public sealed record LocalUdfExportOptions(bool UpgradeStable = false, LocalUdfExportChoice[]? Choices = null, string? IndexPosition = null,
    LocalUdfExportManifest? Manifest = null, LocalUdfExportManifest[]? Manifests = null);

/// <summary>公开函数名及精确版本, 不暴露内部存储身份或源码.</summary>
public sealed record LocalUdfExportFunction(string Name, string Version);

/// <summary>按安装先后列出的包和所需成员. 无包归属的本地函数单独列出, 此时 Version 为函数版本.</summary>
public sealed record LocalUdfInstallStep(string Source, string? PackageId, string Version, string[] Functions);

/// <summary>上一次导出时的精确版本及内容摘要, 与包的版本号无关.</summary>
public sealed record LocalUdfExportPin(string Name, string Version, string Hash);

/// <summary>上次确认导出的版本及主动排除项. 排除按完整函数名判断, 同名的新版本仍服从已有选择.</summary>
public sealed record LocalUdfExportHistory(LocalUdfExportPin[] Pins, IReadOnlySet<string> ExcludedNameHashes)
{
    /// <summary>对完整函数名生成忽略大小写的匹配键, 避免在公开清单中列出未发布的函数原名.</summary>
    public static string NameHash(string name) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(name.ToUpperInvariant())));

    /// <summary>优先使用上次的精确版本. 首次出现时选最新稳定版, 主动跳过的函数保持未选.</summary>
    /// <param name="name">函数完整名称.</param>
    /// <param name="pin">已导出的版本, 本地版本缺失时也保留供用户处理.</param>
    /// <param name="stable">当前最新稳定版, 不存在时为空.</param>
    /// <param name="upgrade">用户主动要求为全部有稳定版的候选升级.</param>
    /// <returns>建议选用的精确版本, 空串表示不勾选.</returns>
    internal string Preferred(string name, LocalUdfExportPin? pin, string stable, bool upgrade)
    {
        if (upgrade && stable.Length > 0) return stable;
        if (pin is not null) return pin.Version;
        return ExcludedNameHashes.Count > 0 && ExcludedNameHashes.Contains(NameHash(name)) ? "" : stable;
    }
}

/// <summary>本地可用版本、锁定差异及所选版本的直接依赖. 无版本用空串表示.</summary>
public sealed record LocalUdfExportCandidate(string Name, string PreviousVersion, string LatestStable, string Version,
    string[] Versions, string Status, LocalUdfExportFunction[] Dependencies, bool AutoIncluded = false);

/// <summary>预览中可由重新选择解决的问题. 仅返回公开身份.</summary>
public sealed record LocalUdfExportIssue(string Code, string PackageId, string Name, string Detail);
