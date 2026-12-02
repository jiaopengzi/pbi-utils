# FilePath    : pbi-utils\scripts\LicenseNoticeText.psm1
# Author      : jiaopengzi
# Blog        : https://jiaopengzi.com
# Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
# Description : 从已固定的原文和组件归属生成安装器与离线阅读共用的许可文本.

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$script:Line = "`r`n"
$script:Paragraph = "`r`n`r`n"

<#
.SYNOPSIS 将原文按 Windows 行尾和单个段间空行排版, 保持非空行文字和缩进.
.PARAMETER Lines 从原文解码的逐行文本, 或项目说明的纯文本行.
.OUTPUTS 以单个 CRLF 结束的非空正文, 空正文返回空串.
#>
function Format-PbiNoticeBody([string[]]$Lines) {
    $text = [Text.StringBuilder]::new()
    $pendingBlank = $false
    foreach ($line in $Lines) {
        if ([string]::IsNullOrWhiteSpace($line)) {
            $pendingBlank = $text.Length -gt 0
            continue
        }
        if ($pendingBlank) { $null = $text.Append($script:Line) }
        $null = $text.Append($line).Append($script:Line)
        $pendingBlank = $false
    }
    return $text.ToString()
}

<#
.SYNOPSIS 将项目说明的 Markdown 标题、行内标记和双列表格转换为纯文本, 保留外部链接.
.PARAMETER Lines 仅限项目第三方来源说明, 不处理上游许可原文.
.OUTPUTS 排版后的说明正文. 源码仓库相对链接保留可读标题.
#>
function Format-PbiNoticeOverview([string[]]$Lines) {
    $plain = @(foreach ($line in $Lines) {
        if ($line -match '^\s*\|(?:\s*:?-+:?\s*\|)+\s*$' -or $line -match '^\s*\|\s*用途\s*\|\s*来源与许可\s*\|\s*$') { continue }
        $plainLine = $line -creplace '^#{1,6}\s+', '' -creplace '\*\*([^*]+)\*\*', '$1' -creplace '`([^`]+)`', '$1'
        $plainLine = [regex]::Replace($plainLine, '\[([^\]]+)\]\(([^)]+)\)', {
            param($link)
            $label = $link.Groups[1].Value
            $target = $link.Groups[2].Value
            if ($target -match '^https?://') { return "$label ($target)" }
            return $label
        })
        $plainLine -creplace '^\s*\|\s*(.*?)\s*\|\s*(.*?)\s*\|\s*$', '$1 — $2'
    })
    return Format-PbiNoticeBody $plain
}

<#
.SYNOPSIS 将包来源转成可读位置, 保留存储库地址及包在仓库中的子目录.
.PARAMETER Source 来源清单原值, 为字符串、npm 仓库对象或空值.
.OUTPUTS 可读来源字符串. 包内文档的默认来源继承组件来源.
#>
function Format-PbiNoticeSource($Source) {
    if ($Source -is [Collections.IDictionary]) {
        $url = ([string]$Source['url']) -creplace '^git\+(?=https?://)', ''
        $directory = [string]$Source['directory']
        if ($url -and $directory) { return "$url ($directory)" }
        return $url
    }
    if ($Source -ceq 'package') { return '' }
    return ([string]$Source) -creplace '^git\+(?=https?://)', ''
}

<#
.SYNOPSIS 用同一字节快照复核原文哈希和生成正文, 不修改原件.
.PARAMETER Path 已由发布流程核验归属的可读原件或派生展示文本.
.PARAMETER Sha256 应有的完整哈希.
.OUTPUTS 规范排版的完整正文. 哈希异常、读写异常或原文为空时抛错.
#>
function Read-PbiNoticeBody([string]$Path, [string]$Sha256) {
    $bytes = [IO.File]::ReadAllBytes($Path)
    $actual = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($bytes))
    if ($actual -cne $Sha256) { throw "License display document hash mismatch: $Path" }
    $reader = [IO.StreamReader]::new([IO.MemoryStream]::new($bytes, $false))
    try { $body = Format-PbiNoticeBody ($reader.ReadToEnd() -split '\r\n|\r|\n') }
    finally { $reader.Dispose() }
    if (!$body) { throw "Empty license display document: $Path" }
    return $body
}

<#
.SYNOPSIS 生成 UTF-8 BOM 和 CRLF 的可读许可总览, 相同展示全文只写一次.
.PARAMETER Path 已核验的发布目录内聚合文件路径.
.PARAMETER ProjectLicensePath 已固定的项目许可副本.
.PARAMETER NoticeLines 已固定的项目说明源文本.
.PARAMETER Components 发布清单组件与原文引用, 派生展示文本通过 displayOf 指向同组件内原件.
.PARAMETER TextPaths 按完整 SHA-256 映射到已核验的原件或派生展示文本路径.
.OUTPUTS 无. 缺失来源、哈希变化或写入失败直接抛错.
#>
function Write-PbiLicenseNoticeText {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][string]$Path,
        [Parameter(Mandatory)][string]$ProjectLicensePath,
        [Parameter(Mandatory)][AllowEmptyCollection()][AllowEmptyString()][string[]]$NoticeLines,
        [Parameter(Mandatory)][AllowEmptyCollection()][object[]]$Components,
        [Parameter(Mandatory)][hashtable]$TextPaths
    )
    $bodies = [Collections.Generic.List[string]]::new()
    $idsByBody = [Collections.Generic.Dictionary[string,string]]::new([StringComparer]::Ordinal)
    $idsByHash = [Collections.Generic.Dictionary[string,string]]::new([StringComparer]::Ordinal)
    $text = [Text.StringBuilder]::new()
    $null = $text.Append('pbi-utils — Licenses and notices / 许可与声明').Append($script:Paragraph)
    $null = $text.Append('PROJECT LICENSE / 项目许可证').Append($script:Paragraph)
    $null = $text.Append((Format-PbiNoticeBody ([IO.File]::ReadAllLines($ProjectLicensePath)))).Append($script:Line)
    $null = $text.Append('THIRD-PARTY LICENSES AND NOTICES / 第三方许可与声明').Append($script:Paragraph)
    $null = $text.Append('Find the full terms by document number. Original file paths are listed in licenses/manifest.json. / 按编号查看许可全文。原件路径见 licenses/manifest.json。').Append($script:Paragraph)
    $overview = Format-PbiNoticeOverview $NoticeLines
    if ($overview) { $null = $text.Append($overview).Append($script:Line) }
    $null = $text.Append('COMPONENTS / 组件与许可').Append($script:Paragraph)

    foreach ($component in $Components) {
        $null = $text.Append("$($component.ecosystem) | $($component.name) | $($component.version) | $($component.license)").Append($script:Line)
        if (![string]::IsNullOrWhiteSpace($component.copyright)) {
            $null = $text.Append("  Copyright / 版权: $($component.copyright)").Append($script:Line)
        }
        $source = Format-PbiNoticeSource $component.source
        if ($source) { $null = $text.Append("  Source / 来源: $source").Append($script:Line) }
        foreach ($document in $component.files) {
            $label = $document.sourceDocument
            if ($document.Contains('displayOf')) { $label += " (readable copy / 阅读版: $($document.displayOf))" }
            $documentSource = Format-PbiNoticeSource $document.source
            if ($documentSource -and $documentSource -cne $source) { $label += " — $documentSource" }
            if (!$document.aggregate) {
                $null = $text.Append("  Original / 原件: $label").Append($script:Line)
                continue
            }
            $hash = $document.sha256
            if (!$idsByHash.ContainsKey($hash)) {
                if (!$TextPaths.ContainsKey($hash)) { throw "Missing license display document: $($document.sourceDocument)" }
                $body = Read-PbiNoticeBody $TextPaths[$hash] $hash
                if (!$idsByBody.ContainsKey($body)) {
                    $bodies.Add($body)
                    $idsByBody[$body] = 'L{0:D2}' -f $bodies.Count
                }
                $idsByHash[$hash] = $idsByBody[$body]
            }
            $null = $text.Append("  [$($idsByHash[$hash])] $label").Append($script:Line)
        }
        $null = $text.Append($script:Line)
    }
    if ($bodies.Count) {
        $null = $text.Append('LICENSE TEXTS / 许可原文').Append($script:Paragraph)
        for ($index = 0; $index -lt $bodies.Count; $index++) {
            if ($index) { $null = $text.Append($script:Line) }
            $null = $text.Append(('[L{0:D2}]' -f ($index + 1))).Append($script:Paragraph).Append($bodies[$index])
        }
    }
    [IO.File]::WriteAllText($Path, $text.ToString(), [Text.UTF8Encoding]::new($true))
}

Export-ModuleMember -Function Write-PbiLicenseNoticeText
