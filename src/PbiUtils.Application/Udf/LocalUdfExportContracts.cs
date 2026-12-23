// FilePath    : pbi-utils\src\PbiUtils.Application\Udf\LocalUdfExportContracts.cs
// Author      : jiaopengzi
// Blog        : https://jiaopengzi.com
// Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
// Description : 三端共享的 DAX Lib 函数选择、预览和锁定身份.

namespace PbiUtils.Application.Udf;

/// <summary>按包覆盖默认选择. 空版本明确排除, 预发行版本必须精确指定或已经锁定.</summary>
public sealed record LocalUdfExportChoice(string PackageId, string Name, string Version);

/// <summary>导出选项, 只在缺少标记时使用索引位置. 默认保留已有锁定组合.</summary>
public sealed record LocalUdfExportOptions(bool UpgradeStable = false, LocalUdfExportChoice[]? Choices = null, string? IndexPosition = null);

/// <summary>公开函数名及精确版本, 不暴露内部存储身份或源码.</summary>
public sealed record LocalUdfExportFunction(string Name, string Version);

/// <summary>上一次导出时的精确版本及内容摘要, 与包的版本号无关.</summary>
public sealed record LocalUdfExportPin(string Name, string Version, string Hash);

/// <summary>本地可用版本、锁定差异及所选版本的直接依赖. 无版本用空串表示.</summary>
public sealed record LocalUdfExportCandidate(string Name, string PreviousVersion, string LatestStable, string Version,
    string[] Versions, string Status, LocalUdfExportFunction[] Dependencies);

/// <summary>预览中可由重新选择解决的问题. 仅返回公开身份.</summary>
public sealed record LocalUdfExportIssue(string Code, string PackageId, string Name, string Detail);
