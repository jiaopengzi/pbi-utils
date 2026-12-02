# FilePath    : pbi-utils\scripts\ThirdPartyLicenses.psm1
# Author      : jiaopengzi
# Blog        : https://jiaopengzi.com
# Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
# Description : 离线生成和验证完整第三方许可分发包, 将实际发布依赖与全文及机器清单绑定.

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSScriptRoot 'ThirdPartyLicenseSources.psm1') -Force
Import-Module (Join-Path $PSScriptRoot 'LicenseNoticeText.psm1') -Force
$script:LicenseDocumentPrefix = 'licenses/documents/'

<# .SYNOPSIS 建立已写入文件的相对路径、长度和 SHA-256 清单项; 输入目录和文件, 失败直接抛错. #>
function Get-PbiLicenseFileRecord([string]$Root, [string]$Path) {
    $full = Get-PbiLicenseSafePath $Root $Path
    $item = Get-Item -LiteralPath $full
    return @{ path = [IO.Path]::GetRelativePath($Root, $full).Replace('\', '/'); length = $item.Length; sha256 = (Get-FileHash -LiteralPath $full -Algorithm SHA256).Hash }
}

<# .SYNOPSIS 获取原文的分发扩展名; 保留 RTF 与 PDF 的打开方式, 其余可读原文使用 TXT. #>
function Get-PbiLicenseDocumentExtension([string]$Name) {
    $extension = [IO.Path]::GetExtension($Name).ToLowerInvariant()
    if ($extension -cin @('.pdf', '.rtf')) { return $extension }
    return '.txt'
}

<#
.SYNOPSIS 为原文字节生成安装器可访问的短路径.
.PARAMETER Sha256 原文的完整 SHA-256, 清单另存并校验完整值.
.PARAMETER Extension 同组原文的分发扩展名.
.OUTPUTS 以散列前 16 位命名的相对路径.
#>
function Get-PbiLicenseDocumentPath([string]$Sha256, [string]$Extension) {
    return $script:LicenseDocumentPrefix + $Sha256.Substring(0, 16).ToLowerInvariant() + $Extension
}

<# .SYNOPSIS 对目录记录的内嵌资源身份取稳定 SHA-256; 输入为解析后的仓库清单, 只忽略本轮重新编译的 NSIS. #>
function Get-PbiLicenseResourceIdentitySha256($Catalog) {
    [string[]]$identities = @(foreach ($resource in $Catalog.resources | Where-Object name -CNE 'NSIS-COPYING') {
        ConvertTo-Json -Compress -InputObject @($resource.scope, $resource.name, $resource.version, $resource['npmPackage'])
    })
    [Array]::Sort($identities, [StringComparer]::Ordinal)
    return [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($identities -join "`n")))
}

<##
.SYNOPSIS 提取独立于生成文档清单的适用许可要求, 只保留离线核验所需字段.
.PARAMETER Ecosystem 来源生态; 静态资源另外记录分发范围与可选前端包身份.
.PARAMETER Name 实际发布组件名, 包括 deps 中的 runtimepack 前缀.
.PARAMETER Entry 对应仓库原始目录项, 文档使用上游名称及 SHA-256.
.OUTPUTS 投影后的许可要求记录, 缺少必需资料时抛错.
##>
function New-PbiCatalogLicenseRequirement([string]$Ecosystem, [string]$Name, $Entry) {
    $requirement = @{ ecosystem = $Ecosystem; name = $Name; version = $Entry.version; license = $Entry.license; files = @() }
    $requirement.files = @(foreach ($file in $Entry.files) {
        $document = @{ sourceDocument = [IO.Path]::GetFileName($file.path); source = $file.source; sha256 = $file.sha256 }
        if ($file.Contains('displayOf')) { $document.displayOf = $file.displayOf }
        $document
    })
    if ($Ecosystem -ceq 'resource') {
        $requirement.scope = $Entry.scope
        if ($Entry.Contains('npmPackage')) { $requirement.npmPackage = $Entry.npmPackage }
    }
    return $requirement
}

<# .SYNOPSIS 将文档名、来源、散列与可选展示关系序列化为可精确比较的单条离线核验记录. #>
function Get-PbiLicenseDocumentIdentity($Document) {
    return ConvertTo-Json -Compress -InputObject @($Document.sourceDocument, $Document.source, $Document.sha256, $Document['displayOf'])
}

<##
.SYNOPSIS 从已合并 staging 的 deps、前端实际产物和固定来源清单生成离线许可包.
.PARAMETER RepositoryRoot 含 LICENSE、THIRD-PARTY-NOTICES.md、licenses/catalog.json 的仓库根.
.PARAMETER PublishRoot 已合并本轮发布的 staging 根, 不应已有生成的 licenses 目录.
.PARAMETER Scope Core 含 CLI/Host; All 另含前端实际产物及桌面资源.
.OUTPUTS 返回生成的清单对象; 缺失、未知许可、版本/哈希不匹配、根文档生成期间变化、链接、I/O 失败抛错.
##>
function Export-PbiLicenseBundle {
    [CmdletBinding()]
    param([Parameter(Mandatory)][string]$RepositoryRoot, [Parameter(Mandatory)][string]$PublishRoot, [Parameter(Mandatory)][ValidateSet('Core', 'All')][string]$Scope)
    $repository = Get-PbiLicenseSafePath $RepositoryRoot $RepositoryRoot
    $publish = Get-PbiLicenseSafePath $PublishRoot $PublishRoot
    if (!(Test-Path -LiteralPath $publish -PathType Container)) { throw 'License publish staging does not exist.' }
    $catalogPath = Get-PbiLicenseSafePath $repository (Join-Path $repository 'licenses/catalog.json')
    $catalogBytes = [IO.File]::ReadAllBytes($catalogPath)
    $catalog = [Text.UTF8Encoding]::new($false, $true).GetString($catalogBytes).TrimStart([char]0xFEFF) | ConvertFrom-Json -AsHashtable
    if ($catalog.schemaVersion -ne 1) { throw 'Unsupported license catalog schema.' }
    $inputHashes = @{ 'licenses/catalog.json' = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($catalogBytes)) }
    if ($Scope -ceq 'All') {
        $packagePath = Get-PbiLicenseSafePath $repository (Join-Path $repository 'web/package.json')
        $inputHashes['web/package.json'] = (Get-FileHash -LiteralPath $packagePath -Algorithm SHA256).Hash
    }
    $dependencies = Get-PbiPublishedLicenseDependencies $publish
    $components = @()
    foreach ($key in $dependencies.Packages.Keys | Sort-Object) { $components += Get-PbiNugetLicenseComponent $repository $key $dependencies.Packages[$key] $catalog }
    $frontend = if ($Scope -ceq 'All') {
        Read-PbiFrontendLicenseEvidence $publish (Get-PbiLicenseSafePath $repository (Join-Path $repository 'web/pnpm-lock.yaml'))
    }
    if ($frontend) { $inputHashes['web/pnpm-lock.yaml'] = $frontend.LockSha256 }
    $resources = @(Get-PbiApplicableLicenseResources $catalog $Scope (${frontend}?.Identities))
    if ($Scope -ceq 'All') {
        $npm = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
        $npm.UnionWith($frontend.Identities)
        foreach ($helper in $resources | Where-Object { $_.Contains('npmPackage') }) {
            $null = $npm.Remove("$($helper.npmPackage)/$($helper.version)")
        }
        $components += @(Get-PbiNpmLicenseComponents $repository $catalog $npm)
    }
    # 仅固定当次实际发行对象的审核条款, 开发目录与完整依赖声明不进入载荷.
    $catalogPackages = @{}
    foreach ($package in $catalog.packages) {
        $key = "$($package.ecosystem)/$($package.name)/$($package.version)"
        if ($catalogPackages.ContainsKey($key)) { throw "Duplicate catalog package: $key" }
        $catalogPackages[$key] = $package
    }
    $catalogRequirements = @(foreach ($component in $components) {
        # deps 的 runtimepack 前缀仅用于真实发布身份, 审核目录仍使用 NuGet 原名.
        $name = if ($component.ecosystem -ceq 'nuget') { $component.name -replace '^runtimepack\.', '' } else { $component.name }
        $key = "$($component.ecosystem)/$name/$($component.version)"
        if ($catalogPackages.ContainsKey($key)) { New-PbiCatalogLicenseRequirement $component.ecosystem $component.name $catalogPackages[$key] }
    }
    foreach ($resource in $resources) { New-PbiCatalogLicenseRequirement 'resource' $resource.name $resource })
    foreach ($resource in $resources) {
        $components += @{ ecosystem = 'resource'; name = $resource.name; version = $resource.version; license = $resource.license; copyright = ''; source = $resource.source; documents = @(Get-PbiCatalogDocuments $repository $resource) }
    }
    # 各生态来源先按原始字节识别, 同组若有 RTF 或 PDF 源文件则优先保留该打开方式.
    $sourceHashes = @{}
    $documentExtensions = @{}
    foreach ($component in $components) {
        foreach ($document in $component.documents) {
            if (!$sourceHashes.ContainsKey($document.Path)) { $sourceHashes[$document.Path] = (Get-FileHash -LiteralPath $document.Path -Algorithm SHA256).Hash }
            if ($document.DisplayOf) { continue }
            $hash = $sourceHashes[$document.Path]
            $extension = Get-PbiLicenseDocumentExtension $document.Relative
            if (!$documentExtensions.ContainsKey($hash) -or $extension -clt $documentExtensions[$hash]) { $documentExtensions[$hash] = $extension }
        }
    }
    $writtenDocuments = @{}
    $textPaths = @{}
    $projectLicense = Get-PbiLicenseSafePath $repository (Join-Path $repository 'LICENSE')
    $noticeSource = Get-PbiLicenseSafePath $repository (Join-Path $repository 'THIRD-PARTY-NOTICES.md')
    if (!(Test-Path -LiteralPath $projectLicense -PathType Leaf) -or (Get-Item -LiteralPath $projectLicense).Length -eq 0) { throw 'Missing distribution document: LICENSE' }
    if (!(Test-Path -LiteralPath $noticeSource -PathType Leaf)) { throw 'Missing distribution document: THIRD-PARTY-NOTICES.md' }
    $projectLicenseHash = (Get-FileHash -LiteralPath $projectLicense -Algorithm SHA256).Hash
    # 以同一份 Markdown 字节生成展示文本和来源哈希, 仅交付生成后的 TXT.
    $noticeBytes = [IO.File]::ReadAllBytes($noticeSource)
    if (!$noticeBytes.Length) { throw 'Missing distribution document: THIRD-PARTY-NOTICES.md' }
    $noticeSourceSha256 = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($noticeBytes))
    $noticeReader = [IO.StreamReader]::new([IO.MemoryStream]::new($noticeBytes, $false))
    try { $noticeLines = $noticeReader.ReadToEnd() -split '\r\n|\r|\n' }
    finally { $noticeReader.Dispose() }
    $licenseRoot = Get-PbiLicenseSafePath $publish (Join-Path $publish 'licenses')
    if (Test-Path -LiteralPath $licenseRoot) { throw 'License output directory already exists; use a fresh publish staging.' }
    $null = New-Item -ItemType Directory -Path $licenseRoot
    $files = [Collections.Generic.List[object]]::new()
    $manifestComponents = [Collections.Generic.List[object]]::new()
    $componentIdentities = @{}
    $projectLicenseOutput = Get-PbiLicenseSafePath $publish (Join-Path $publish 'LICENSE')
    Copy-Item -LiteralPath $projectLicense -Destination $projectLicenseOutput
    $fileRecord = Get-PbiLicenseFileRecord $publish $projectLicenseOutput
    if ($fileRecord.sha256 -cne $projectLicenseHash) { throw 'Distribution document changed during generation: LICENSE' }
    $files.Add($fileRecord)
    foreach ($component in $components) {
        $identity = "$($component.ecosystem)/$($component.name)/$($component.version)"
        if ($componentIdentities.ContainsKey($identity)) { throw "Duplicate license component identity: $identity" }
        $componentIdentities[$identity] = $true
        $record = @{ ecosystem = $component.ecosystem; name = $component.name; version = $component.version; license = $component.license; copyright = $component.copyright; source = $component.source; files = @() }
        if ($component.ContainsKey('dependencies')) { $record.dependencies = $component.dependencies }
        $documentReferences = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
        foreach ($document in $component.documents | Sort-Object Relative, Source) {
            $hash = $sourceHashes[$document.Path]
            if (!$documentReferences.Add("$($document.Relative)`n$($document.Source)`n$hash")) { continue }
            $reference = @{ sha256 = $hash; sourceDocument = $document.Relative; source = $document.Source; aggregate = $document.Aggregate }
            if ($document.DisplayOf) {
                $reference.displayOf = $document.DisplayOf
                $textPaths[$hash] = $document.Path
                $record.files += $reference
                continue
            }
            $relative = Get-PbiLicenseDocumentPath $hash $documentExtensions[$hash]
            if (!$writtenDocuments.ContainsKey($hash)) {
                $destination = Get-PbiLicenseSafePath $publish (Join-Path $publish $relative)
                if (Test-Path -LiteralPath $destination) { throw "Conflicting license document path: $relative" }
                $null = [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($destination))
                Copy-Item -LiteralPath $document.Path -Destination $destination
                $fileRecord = Get-PbiLicenseFileRecord $publish $destination
                if ($fileRecord.sha256 -cne $hash) { throw "License document changed during generation: $($document.Relative)" }
                $files.Add($fileRecord)
                $writtenDocuments[$hash] = $true
            }
            $reference.path = $relative
            $record.files += $reference
            if ($document.Aggregate) { $textPaths[$hash] = Join-Path $publish $relative }
        }
        if (!$record.files.Count) { throw "Empty component license documents: $($component.name)" }
        $manifestComponents.Add($record)
    }
    $aggregatePath = Get-PbiLicenseSafePath $publish (Join-Path $publish 'THIRD-PARTY-NOTICES.txt')
    Write-PbiLicenseNoticeText -Path $aggregatePath -ProjectLicensePath $projectLicenseOutput -NoticeLines $noticeLines -Components ($manifestComponents.ToArray()) -TextPaths $textPaths
    $files.Add((Get-PbiLicenseFileRecord $publish $aggregatePath))
    if ((Get-FileHash -LiteralPath $projectLicense -Algorithm SHA256).Hash -cne $projectLicenseHash) { throw 'Distribution document changed during generation: LICENSE' }
    if ((Get-FileHash -LiteralPath $noticeSource -Algorithm SHA256).Hash -cne $noticeSourceSha256) { throw 'Distribution document changed during generation: THIRD-PARTY-NOTICES.md' }
    foreach ($relative in $inputHashes.Keys) {
        $source = Get-PbiLicenseSafePath $repository (Join-Path $repository $relative)
        if ((Get-FileHash -LiteralPath $source -Algorithm SHA256).Hash -cne $inputHashes[$relative]) { throw "License source changed during generation: $relative" }
    }
    $manifest = @{
        schemaVersion = 3; scope = $Scope; noticeSourceSha256 = $noticeSourceSha256; sourceHashes = $inputHashes
        resourceIdentitiesSha256 = Get-PbiLicenseResourceIdentitySha256 $catalog; catalogRequirements = $catalogRequirements
        dependencyDescriptors = @($dependencies.Descriptors); components = @($manifestComponents.ToArray()); files = @($files.ToArray() | Sort-Object path)
    }
    if ($frontend) { $manifest.frontendEvidenceSha256 = $frontend.Sha256 }
    $manifest | ConvertTo-Json -Depth 30 -Compress | Set-Content -LiteralPath (Join-Path $licenseRoot 'manifest.json') -Encoding utf8
    Assert-PbiLicenseBundle -PublishRoot $publish
    return $manifest
}

<##
.SYNOPSIS 验证已生成许可包的精确文件集合、哈希、全文归属、静态来源和实际 deps 范围, 不访问网络或开发缓存.
.PARAMETER PublishRoot 已合并发布根目录.
.OUTPUTS 成功无输出; 文件缺失、额外、漂移、链接、身份不符或不可读时抛错.
##>
function Assert-PbiLicenseBundle {
    [CmdletBinding()]
    param([Parameter(Mandatory)][string]$PublishRoot)
    $publish = Get-PbiLicenseSafePath $PublishRoot $PublishRoot
    $manifestPath = Get-PbiLicenseSafePath $publish (Join-Path $publish 'licenses/manifest.json')
    $manifest = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json -AsHashtable
    if ($manifest.schemaVersion -ne 3 -or $manifest.scope -cnotin @('Core', 'All')) { throw 'Unsupported license manifest. Rebuild the publish directory with the current toolchain.' }
    $noticeSourceHash = $manifest['noticeSourceSha256']
    if ($noticeSourceHash -isnot [string] -or $noticeSourceHash -cnotmatch '^[0-9A-F]{64}$') { throw 'Invalid notice source hash in the license manifest.' }
    if (Test-Path -LiteralPath (Join-Path $publish 'THIRD-PARTY-NOTICES.md')) { throw 'Unexpected source Markdown in the published license bundle.' }
    $sourceHashes = $manifest['sourceHashes']
    $sourceKeys = @('licenses/catalog.json')
    if ($manifest.scope -ceq 'All') { $sourceKeys += @('web/package.json', 'web/pnpm-lock.yaml') }
    if ($sourceHashes -isnot [Collections.IDictionary] -or $sourceHashes.Count -ne $sourceKeys.Count -or
        @($sourceKeys | Where-Object { $_ -cnotin $sourceHashes.Keys -or $sourceHashes[$_] -isnot [string] -or $sourceHashes[$_] -cnotmatch '^[0-9A-F]{64}$' }).Count) {
        throw 'Invalid license source hashes in the license manifest.'
    }
    $resourceIdentitiesSha256 = $manifest['resourceIdentitiesSha256']
    if ($resourceIdentitiesSha256 -isnot [string] -or $resourceIdentitiesSha256 -cnotmatch '^[0-9A-F]{64}$') { throw 'Invalid license resource identity hash in the license manifest.' }
    $requiredFiles = @('LICENSE', 'THIRD-PARTY-NOTICES.txt')
    $expected = @{}
    $documentFiles = @{}
    foreach ($file in $manifest.files) {
        $relative = $file.path
        if ($relative -isnot [string] -or !$relative -or $relative.Contains('\') -or $relative.Contains(':') -or $relative.StartsWith('/') -or
            $relative.Split('/') -contains '..' -or $relative.Split('/') -contains '.' -or $relative.Split('/') -contains '' -or $relative -ieq 'licenses/manifest.json' -or
            ($relative -cnotin $requiredFiles -and !$relative.StartsWith($script:LicenseDocumentPrefix, [StringComparison]::Ordinal))) { throw "Invalid license manifest path: $relative" }
        if ($expected.ContainsKey($file.path)) { throw "Duplicate license manifest file: $($file.path)" }
        $full = Get-PbiLicenseSafePath $publish (Join-Path $publish $file.path)
        if ($file.sha256 -isnot [string] -or $file.sha256 -notmatch '^[0-9A-F]{64}$' -or !(Test-Path -LiteralPath $full -PathType Leaf) -or
            (Get-Item -LiteralPath $full).Length -ne $file.length -or (Get-FileHash -LiteralPath $full -Algorithm SHA256).Hash -cne $file.sha256) { throw "License file integrity mismatch: $($file.path)" }
        if ($relative.StartsWith($script:LicenseDocumentPrefix, [StringComparison]::Ordinal)) {
            $extension = [IO.Path]::GetExtension($relative)
            if ($extension -cnotin @('.txt', '.pdf', '.rtf') -or $relative -cne (Get-PbiLicenseDocumentPath $file.sha256 $extension) -or
                $documentFiles.ContainsKey($file.sha256)) { throw "Invalid or duplicate license document path: $relative" }
            $documentFiles[$file.sha256] = $relative
        }
        $expected[$file.path] = $file
    }
    foreach ($required in $requiredFiles) { if (!$expected.ContainsKey($required)) { throw "Required license file missing from manifest: $required" } }
    # 逐级核验后才遍历子目录, 空链接目录也不得逃过文件集合验证.
    $pending = [Collections.Generic.Stack[string]]::new()
    $pending.Push((Join-Path $publish 'licenses'))
    while ($pending.Count) {
        foreach ($file in Get-ChildItem -LiteralPath $pending.Pop() -Force) {
            $null = Get-PbiLicenseSafePath $publish $file.FullName
            if ($file.PSIsContainer) { $pending.Push($file.FullName); continue }
            if ($file.FullName -ieq $manifestPath) { continue }
            $relative = [IO.Path]::GetRelativePath($publish, $file.FullName).Replace('\', '/')
            if (!$expected.ContainsKey($relative)) { throw "Unlisted license file: $relative" }
        }
    }
    $published = Get-PbiPublishedLicenseDependencies $publish
    $requiredDescriptors = @('pbi-utils.deps.json', 'PbiUtils.Host.deps.json')
    if ($manifest.scope -ceq 'All') { $requiredDescriptors += 'PbiUtils.Desktop.deps.json' }
    if ((@($published.Descriptors.path | Sort-Object) -join "`n") -cne (@($requiredDescriptors | Sort-Object) -join "`n")) { throw 'Published dependency descriptor scope does not match the license manifest.' }
    # 哈希表字段枚举顺序可能随 PowerShell 进程改变, 只比较路径与内容身份, 不把 JSON 排版当作语义.
    $expectedDescriptors = @($manifest.dependencyDescriptors | Sort-Object path)
    $actualDescriptors = @($published.Descriptors | Sort-Object path)
    if ($expectedDescriptors.Count -ne $actualDescriptors.Count) { throw 'Published dependency descriptors do not match the license manifest.' }
    for ($index = 0; $index -lt $expectedDescriptors.Count; $index++) {
        if ($expectedDescriptors[$index].path -cne $actualDescriptors[$index].path -or
            $expectedDescriptors[$index].sha256 -cne $actualDescriptors[$index].sha256) { throw 'Published dependency descriptors do not match the license manifest.' }
    }
    $nuget = @{}
    $identities = @{}
    $resources = @{}
    $documentExtensions = @{}
    foreach ($component in $manifest.components) {
        $identity = "$($component.ecosystem)/$($component.name)/$($component.version)"
        if ($component.ecosystem -cnotin @('nuget', 'npm', 'resource') -or !$component.name -or !$component.version -or
            $identities.ContainsKey($identity) -or !$component.license -or !$component.files.Count) { throw "Invalid license component: $identity" }
        $identities[$identity] = $component
        $documentReferences = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
        foreach ($document in $component.files) {
            $sourceDocument = $document.sourceDocument
            $path = $document['path']
            $hash = $document['sha256']
            if ($hash -isnot [string] -or $hash -cnotmatch '^[0-9A-F]{64}$' -or
                $sourceDocument -isnot [string] -or !$sourceDocument -or $sourceDocument.Contains('\') -or $sourceDocument.Contains(':') -or $sourceDocument.StartsWith('/') -or
                $sourceDocument.Split('/') -contains '..' -or $sourceDocument.Split('/') -contains '.' -or $sourceDocument.Split('/') -contains '' -or
                $document.source -isnot [string] -or !$document.source -or
                !$documentReferences.Add("$sourceDocument`n$($document.source)`n$hash")) { throw "Missing or invalid component license: $identity" }
            $extension = Get-PbiLicenseDocumentExtension $sourceDocument
            if ($document.aggregate -isnot [bool] -or $document.aggregate -ne ($extension -ceq '.txt')) { throw "Invalid component license display format: $identity" }
            if ($document.Contains('displayOf')) {
                $original = @($component.files | Where-Object { $_.sourceDocument -ceq $document.displayOf -and
                    $_.source -ceq $document.source -and !$_.Contains('displayOf') -and !$_.aggregate })
                if ($document.Contains('path') -or $document.displayOf -isnot [string] -or
                    !$document.displayOf.EndsWith('.rtf', [StringComparison]::Ordinal) -or !$document.aggregate -or $original.Count -ne 1) {
                    throw "Invalid component license display source: $identity"
                }
                continue
            }
            if ($path -isnot [string] -or !$documentFiles.ContainsKey($hash) -or $path -cne $documentFiles[$hash] -or
                $hash -cne $expected[$path].sha256) { throw "Missing or invalid component license: $identity" }
            if (!$documentExtensions.ContainsKey($hash) -or $extension -clt $documentExtensions[$hash]) { $documentExtensions[$hash] = $extension }
        }
        if ($component.ecosystem -eq 'nuget') { $nuget["$($component.name)/$($component.version)"] = $true }
        if ($component.ecosystem -eq 'resource') { $resources[$identity] = $component }
    }
    if (@($published.Packages.Keys | Where-Object { !$nuget.ContainsKey($_) }).Count -or @($nuget.Keys | Where-Object { !$published.Packages.ContainsKey($_) }).Count) { throw 'Published NuGet dependency closure does not match the license manifest.' }
    $frontend = if ($manifest.scope -ceq 'All') {
        $record = Read-PbiFrontendLicenseEvidence $publish
        if ($manifest['frontendEvidenceSha256'] -cne $record.Sha256) { throw 'Frontend license evidence does not match the license manifest.' }
        $record
    }
    # 静态和补充许可按构建时固定的条款、原文身份和展示关系核验, 不读取开发缓存.
    $requirements = $manifest['catalogRequirements']
    if ($requirements -isnot [array]) { throw 'Invalid catalog license requirements in the license manifest.' }
    $seenRequirements = @{}
    $requiredResourceCount = 0
    $frontendComponents = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    foreach ($entry in $requirements) {
        if ($entry.ecosystem -cnotin @('resource', 'nuget', 'npm') -or !$entry.name -or !$entry.version -or !$entry.license -or $entry.files -isnot [array]) {
            throw 'Invalid catalog license requirement.'
        }
        $identity = "$($entry.ecosystem)/$($entry.name)/$($entry.version)"
        $component = $identities[$identity]
        if ($seenRequirements.ContainsKey($identity)) { throw "Duplicate catalog license requirement: $identity" }
        $seenRequirements[$identity] = $true
        if ($entry.ecosystem -ceq 'resource') {
            if ($entry.scope -cnotin @('Core', 'All') -or ($manifest.scope -ceq 'Core' -and $entry.scope -cne 'Core') -or !$entry.files.Count) {
                throw "Static resource catalog is invalid: $identity"
            }
            if (!$component -or $component.license -cne $entry.license) { throw "Static resource identity or license mismatch: $identity" }
            $requiredResourceCount++
            if ($entry.Contains('npmPackage')) {
                if (!$frontend -or $entry.scope -cne 'All' -or $entry.npmPackage -cnotmatch '^(?:@[a-z0-9_.-]+/)?[a-z0-9_.-]+$' -or
                    !$frontendComponents.Add("$($entry.npmPackage)/$($entry.version)")) { throw 'Invalid or duplicate frontend helper license.' }
            }
            $supplied = $component.files
            $mismatch = "Static resource documents do not match the catalog: $identity"
        } else {
            $mismatch = "Package license or supplemental documents do not match the catalog: $identity"
            if (!$component -or $component.license -cne $entry.license) { throw $mismatch }
            $supplied = @($component.files | Where-Object source -CNE 'package')
        }
        $expectedDocuments = @($entry.files | ForEach-Object { Get-PbiLicenseDocumentIdentity $_ } | Sort-Object -CaseSensitive)
        $suppliedDocuments = @($supplied | ForEach-Object { Get-PbiLicenseDocumentIdentity $_ } | Sort-Object -CaseSensitive)
        if (($expectedDocuments -join "`n") -cne ($suppliedDocuments -join "`n")) { throw $mismatch }
    }
    if ($resources.Count -ne $requiredResourceCount) { throw 'Static resource component scope does not match the catalog.' }
    foreach ($component in $manifest.components | Where-Object ecosystem -CNE 'resource') {
        $identity = "$($component.ecosystem)/$($component.name)/$($component.version)"
        if (!$seenRequirements.ContainsKey($identity) -and @($component.files | Where-Object source -CNE 'package').Count) {
            throw "Package license or supplemental documents do not match the catalog: $identity"
        }
    }
    foreach ($hash in $documentFiles.Keys) {
        if (!$documentExtensions.ContainsKey($hash) -or $documentFiles[$hash] -cne (Get-PbiLicenseDocumentPath $hash $documentExtensions[$hash])) {
            throw "Unreferenced or misnamed license document: $($documentFiles[$hash])"
        }
    }
    $npm = @($manifest.components | Where-Object ecosystem -CEQ 'npm')
    if ($frontend) {
        foreach ($component in $npm) {
            if (!$frontendComponents.Add("$($component.name)/$($component.version)")) { throw 'Duplicate frontend emitted package license.' }
            foreach ($dependency in $component.dependencies) {
                if (!$identities.ContainsKey("npm/$dependency")) { throw "Frontend emitted package dependency missing: $dependency" }
            }
        }
        if (!$frontend.Identities.SetEquals($frontendComponents)) { throw 'Frontend emitted package identities do not match the license manifest.' }
    } elseif ($npm.Count -or $manifest.Contains('frontendEvidenceSha256')) { throw 'Core license bundle must not contain frontend package records.' }
}

Export-ModuleMember -Function Export-PbiLicenseBundle, Assert-PbiLicenseBundle, Get-PbiLicenseResourceIdentitySha256
