# FilePath    : pbi-utils\scripts\update-sample-manifest.ps1
# Author      : jiaopengzi
# Blog        : https://jiaopengzi.com
# Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
# Description : 按实际示例资源更新 SampleData/manifest.json, 保留原始来源信息.

<# .SYNOPSIS 独立同步示例资源清单, 失败时保留原清单并清理临时文件. #>
if ($MyInvocation.InvocationName -ne '.' -or !(Test-Path Variable:PbiInvocation)) {
    Import-Module (Join-Path $PSScriptRoot 'CommandRegistry.psm1') -Force
    # 真正的取消会跳过 catch, 独立入口在 finally 返回预设的取消码.
    $pbiExitCode = 130
    try { $pbiExitCode = Invoke-PbiEntry -Arguments $args -Action updateSampleManifest }
    catch { $pbiExitCode = 4; [Console]::Error.WriteLine($_.ToString()) }
    finally { exit $pbiExitCode }
}

<#
.SYNOPSIS 枚举实际嵌入的样例文件, 遇到链接、读取或枚举失败立即终止.
.PARAMETER Directory 当前枚举目录, 首次调用传 SampleData/Assets.
.OUTPUTS 与 PbiUtils.Infrastructure.csproj 资源范围一致的 FileInfo, 包含需要分发的隐藏文件.
#>
function Get-PbiSampleManifestFiles([IO.DirectoryInfo]$Directory) {
    if ($Directory.Attributes -band [IO.FileAttributes]::ReparsePoint) {
        throw "示例资源目录不能是链接: $($Directory.FullName)"
    }
    foreach ($child in Get-ChildItem -LiteralPath $Directory.FullName -Force -ErrorAction Stop) {
        # 与项目中的 SampleData/Assets 内嵌资源 Exclude 保持一致.
        if ($child.PSIsContainer) {
            if ($child.Name -ne '.mimosa') { Get-PbiSampleManifestFiles $child }
            continue
        }
        if ($Directory.Name -eq '.pbi' -and $child.Name -in @('localSettings.json', 'cache.abf')) { continue }
        if ($child.Attributes -band [IO.FileAttributes]::ReparsePoint) {
            throw "示例资源文件不能是链接: $($child.FullName)"
        }
        $child
    }
}

$sampleRoot = Get-Item -LiteralPath 'src/PbiUtils.Infrastructure/SampleData' -Force -ErrorAction Stop
$assetRoot = Get-Item -LiteralPath (Join-Path $sampleRoot.FullName 'Assets') -Force -ErrorAction Stop
$manifestFile = Get-Item -LiteralPath (Join-Path $sampleRoot.FullName 'manifest.json') -Force -ErrorAction Stop
if (!$assetRoot.PSIsContainer -or $manifestFile.PSIsContainer -or
    (($sampleRoot.Attributes -bor $manifestFile.Attributes) -band [IO.FileAttributes]::ReparsePoint)) {
    throw '示例资源根或清单路径无效.'
}
$originalBytes = [IO.File]::ReadAllBytes($manifestFile.FullName)
$originalHash = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($originalBytes))
$manifest = [Text.Encoding]::UTF8.GetString($originalBytes).TrimStart([char]0xFEFF) | ConvertFrom-Json -AsHashtable
if ($manifest -isnot [System.Collections.IDictionary] -or $manifest.files -isnot [System.Collections.IList] -or
    $manifest.upstream -isnot [string] -or !$manifest.upstream -or $manifest.commit -isnot [string] -or !$manifest.commit) {
    throw '示例资源清单缺少文件列表或来源信息.'
}
$original = $manifest | ConvertTo-Json -Depth 10

$entries = [Collections.Generic.SortedDictionary[string, object]]::new([StringComparer]::Ordinal)
foreach ($file in Get-PbiSampleManifestFiles $assetRoot) {
    $relativePath = [IO.Path]::GetRelativePath($assetRoot.FullName, $file.FullName).Replace('\', '/')
    $stream = [IO.File]::OpenRead($file.FullName)
    try {
        $entries.Add($relativePath, [ordered]@{
            sha256 = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($stream)).ToLowerInvariant()
            bytes = $stream.Length
            path = $relativePath
        })
    }
    finally { $stream.Dispose() }
}
foreach ($project in @('pbip/demo/demo.pbip', 'pbip/TimeIntelligence/TimeIntelligence.pbip')) {
    if (!$entries.ContainsKey($project)) { throw "示例工程缺少入口文件: $project" }
}

# 保持既有列表顺序, 删除失效条目, 新路径按 ordinal 顺序附在末尾.
$files = foreach ($entry in $manifest.files) {
    if ($entry.path -isnot [string] -or !$entry.path) { throw '示例资源清单中存在无效路径.' }
    if ($entries.ContainsKey($entry.path)) {
        $entries[$entry.path]
        $null = $entries.Remove($entry.path)
    }
}
$manifest.files = @($files) + @($entries.Values)
$updated = $manifest | ConvertTo-Json -Depth 10
if ($updated -ceq $original) {
    Write-PbiMessage '示例资源清单已是最新.' 'Success'
    return
}

$temporary = "$($manifestFile.FullName).$([Guid]::NewGuid().ToString('N')).tmp"
$pathBytes = [Text.Encoding]::UTF8.GetBytes($manifestFile.FullName.ToUpperInvariant())
$mutexName = 'Local\PbiUtils.SampleManifest.' + [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($pathBytes))
$mutex = [Threading.Mutex]::new($false, $mutexName)
$acquired = $false
try {
    [IO.File]::WriteAllText($temporary, $updated.Replace("`r`n", "`n") + "`n")
    # 将基线复核与替换放在同一临界区, 避免多个同步进程同时提交.
    try { $acquired = $mutex.WaitOne(0) } catch [Threading.AbandonedMutexException] { $acquired = $true }
    if (!$acquired) { throw '另一个 updateSampleManifest 正在提交清单, 请稍后重试.' }
    if ((Get-FileHash -LiteralPath $manifestFile.FullName -Algorithm SHA256).Hash -cne $originalHash) {
        throw '示例资源清单在同步期间发生变化, 请核对后重新运行 updateSampleManifest.'
    }
    [IO.File]::Move($temporary, $manifestFile.FullName, $true)
}
finally {
    try { if ($acquired) { $mutex.ReleaseMutex() } }
    finally {
        $mutex.Dispose()
        if ([IO.File]::Exists($temporary)) { [IO.File]::Delete($temporary) }
    }
}
Write-PbiMessage "已更新 SampleData/manifest.json, 共 $($manifest.files.Count) 个资源." 'Success'
