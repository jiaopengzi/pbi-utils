# FilePath    : pbi-utils\.github\scripts\release-bundle.ps1
# Author      : jiaopengzi
# Blog        : https://jiaopengzi.com
# Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
# Description : 从两种模式的独立 ZIP 生成或验证共享说明与完整性清单, 错误终止发布.

<#
.SYNOPSIS 创建或验证同一次构建的发布包, 发布端不重新生成说明.
.PARAMETER Mode Download 下载并验证已有发行版; Create 生成说明和清单; Verify 校验完整共享包.
.PARAMETER Directory 双 ZIP 目录, Download 模式在此下载两个原始附件.
.PARAMETER Reuse 验证从已有发行版下载的附件时, 使用原标签说明.
.OUTPUTS 验证结果; 输入、归属、内容或摘要不符时抛错.
#>
param([Parameter(Mandatory)][ValidateSet('Create', 'Verify', 'Download')][string]$Mode,
    [Parameter(Mandatory)][string]$Directory,
    [switch]$Reuse)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
Import-Module "$PSScriptRoot/../../scripts/ReleaseAutomation.psm1" -Force
if ($Reuse -and $Mode -cne 'Verify') { throw '复用标记仅用于已有发行版的共享包复验' }
$tagRef = "refs/tags/$env:RELEASE_TAG"
$tagType = git cat-file -t $tagRef
if ($LASTEXITCODE -ne 0 -or $tagType -cne 'tag') { throw '必须使用已存在的注释标签' }
$commit = git rev-parse "$tagRef^{commit}"
if ($LASTEXITCODE -ne 0 -or $commit -cnotmatch '^[0-9a-f]{40}$') { throw '标签提交无效' }
$spec = if ($Mode -ceq 'Download' -or $Reuse) {
    Get-PbiTaggedReleaseSpec -RepositoryRoot $PWD -Tag $env:RELEASE_TAG
} else {
    Get-PbiCommitReleaseSpec -RepositoryRoot $PWD -Commit $commit -ExpectedTag $env:RELEASE_TAG
}
$context = $spec.Context
Assert-PbiReleaseAncestry -RepositoryRoot $PWD -Commit $commit -SourceBranchPattern $context.SourceBranchPattern
if ($Mode -ceq 'Download') {
    $json = (& gh api "repos/$env:GITHUB_REPOSITORY/releases/tags/$env:RELEASE_TAG") -join "`n"
    if ($LASTEXITCODE -ne 0) { throw '已有 GitHub 发行版读取失败, 不重新构建或创建发行版' }
    $release = $json | ConvertFrom-Json
    if ($release.tag_name -cne $env:RELEASE_TAG -or $release.name -cne $env:RELEASE_TAG -or
        $release.draft -isnot [bool] -or $release.draft -or $release.prerelease -isnot [bool] -or
        $release.prerelease -ne $context.Prerelease -or $release.assets -isnot [array] -or
        $release.assets.Count -ne $context.Packages.Count) { throw '已有发行版身份或附件数量不符' }
    # GitHub 不保证附件顺序, 全部元数据通过后才下载, 同名或缺包时不产生部分下载.
    $assets = foreach ($package in $context.Packages) {
        $archiveName = $package.ArchiveName
        $asset = @($release.assets | Where-Object name -CEQ $archiveName)
        $url = "https://github.com/$env:GITHUB_REPOSITORY/releases/download/$env:RELEASE_TAG/$archiveName"
        if ($asset.Count -ne 1 -or $asset[0].browser_download_url -cne $url -or
            $asset[0].size -isnot [long] -or $asset[0].size -le 0 -or $asset[0].size -gt 100000000 -or
            $asset[0].digest -cnotmatch '\Asha256:[0-9a-f]{64}\z') { throw "已有发行版附件不符: $archiveName" }
        $asset[0]
    }
    $null = New-Item -ItemType Directory -Path $Directory -Force
    foreach ($asset in $assets) {
        & gh release download $env:RELEASE_TAG --pattern $asset.name --dir $Directory --repo $env:GITHUB_REPOSITORY
        if ($LASTEXITCODE -ne 0) { throw "已有发布 ZIP 下载失败: $($asset.name)" }
        $zipPath = Join-Path $Directory $asset.name
        if ((Get-Item -LiteralPath $zipPath).Length -ne $asset.size -or
            $asset.digest -cne ('sha256:' + (Get-FileHash -LiteralPath $zipPath).Hash.ToLowerInvariant())) { throw "已有发布 ZIP 长度或 SHA256 不符: $($asset.name)" }
    }
}
$Directory = (Get-Item -LiteralPath $Directory).FullName
$files = @(Get-ChildItem -LiteralPath $Directory -Force)
$allowedNames = $context.Packages.ArchiveName + @('release-notes.md', 'release-manifest.json')
foreach ($file in $files) {
    if ($file.PSIsContainer -or $file.LinkType -or $file.Name -cnotin $allowedNames) { throw '发布目录包含非预期文件或链接' }
}
$expectedNotes = $spec.Notes
$packages = foreach ($package in $context.Packages) {
    if ($package.ArchiveName -cnotin $files.Name) { throw "发布目录缺少 $($package.ArchiveName)" }
    $zipPath = Join-Path $Directory $package.ArchiveName
    $installerHash = Get-PbiArchivedInstallerHash $zipPath $package.InstallerName
    $expectedNotes = Add-PbiInstallerHash $expectedNotes $package.InstallerName $installerHash
    [ordered]@{
        dotNetMode = $package.DotNetMode; archive = $package.ArchiveName
        size = (Get-Item -LiteralPath $zipPath).Length; sha256 = (Get-FileHash -LiteralPath $zipPath).Hash
        installer = $package.InstallerName; installerSha256 = $installerHash
    }
}
$notesPath = Join-Path $Directory 'release-notes.md'
$manifestPath = Join-Path $Directory 'release-manifest.json'
if ($Mode -ceq 'Download' -and $release.body.TrimEnd() -cne $expectedNotes.TrimEnd()) { throw '已有发布说明与 EXE 摘要不符' }
if ($Mode -cne 'Verify') { [IO.File]::WriteAllText($notesPath, $expectedNotes) }
if ([IO.File]::ReadAllText($notesPath) -cne $expectedNotes) { throw '共享发布说明与标签或 EXE 摘要不符' }
# 固定属性和包顺序并统一使用单行 UTF-8 JSON, Windows 构建与 Linux 复验可精确比对完整清单.
$expectedManifest = [ordered]@{
    tag = $env:RELEASE_TAG; commit = $commit; packages = $packages; notesSha256 = (Get-FileHash -LiteralPath $notesPath).Hash
} | ConvertTo-Json -Depth 4 -Compress
if ($Mode -cne 'Verify') {
    [IO.File]::WriteAllText($manifestPath, $expectedManifest)
} else {
    if ([IO.File]::ReadAllText($manifestPath) -cne $expectedManifest) { throw '双包发布清单校验失败' }
    Copy-Item -LiteralPath $notesPath -Destination ./release-notes.md
}
foreach ($package in $packages) {
    Write-Output "Verified $($package.archive): bytes=$($package.size), SHA256=$($package.sha256), EXE SHA256=$($package.installerSha256)"
}
