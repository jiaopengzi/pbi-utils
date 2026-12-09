# FilePath    : pbi-utils\scripts\ThirdPartyLicenseSources.psm1
# Author      : jiaopengzi
# Blog        : https://jiaopengzi.com
# Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
# Description : 解析发布依赖和离线许可来源, 统一路径边界、版权和固定版本核验.

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

<#
.SYNOPSIS 核验规范路径及各级现有项, 返回绝对路径.
.PARAMETER Root 许可来源或发布根目录.
.PARAMETER Path 待读取或创建的路径, 允许尚未创建.
.OUTPUTS 规范绝对路径; 越界、重解析点及属性读取错误直接抛错.
#>
function Get-PbiLicenseSafePath([string]$Root, [string]$Path) {
    $base = [IO.Path]::GetFullPath($Root).TrimEnd([IO.Path]::DirectorySeparatorChar, [IO.Path]::AltDirectorySeparatorChar)
    $full = [IO.Path]::GetFullPath($Path)
    if ($full -ne $base -and !$full.StartsWith($base + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) { throw "License path escapes its root: $Path" }
    $current = $full
    while ($current) {
        try {
            $attributes = [IO.File]::GetAttributes($current)
            if (($attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) { throw "License path must not contain a link: $current" }
        }
        catch [IO.FileNotFoundException], [IO.DirectoryNotFoundException] {
            # 待写入路径可能尚不存在, 继续检查上级目录以拒绝祖先中的链接.
        }
        $parent = [IO.Path]::GetDirectoryName($current)
        if ($parent -eq $current) { break }
        $current = $parent
    }
    return $full
}

<# .SYNOPSIS 从目录递归取得许可/NOTICE/COPYING/版权文档; 跳过子依赖目录, 链接或读取失败直接抛错. #>
function Get-PbiLicenseDocuments([string]$Directory) {
    $pending = [Collections.Generic.Stack[string]]::new()
    $pending.Push((Get-PbiLicenseSafePath $Directory $Directory))
    while ($pending.Count -gt 0) {
        foreach ($item in Get-ChildItem -LiteralPath $pending.Pop() -Force) {
            if ($item.PSIsContainer -and $item.Name -in @('node_modules', '.git')) { continue }
            if (($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) { throw "Package content must not contain a link: $($item.FullName)" }
            if ($item.PSIsContainer) { $pending.Push($item.FullName); continue }
            if ($item.Name -match '(?i)(licen[cs]e|notice|copying|copyright)' -and $item.Extension -notin @('.dll', '.exe', '.pdb', '.xml', '.json', '.js', '.map', '.ts', '.cs')) {
                if ($item.Length -eq 0) { throw "Empty license document: $($item.FullName)" }
                [pscustomobject]@{ Path = $item.FullName; Relative = [IO.Path]::GetRelativePath($Directory, $item.FullName).Replace('\', '/'); Source = 'package'; Aggregate = $item.Extension -notin @('.rtf', '.pdf'); DisplayOf = $null }
            }
        }
    }
}

<# .SYNOPSIS 读取发布 deps 中活动目标的运行时资产包及原始描述哈希; 缺活动目标、身份冲突或读取失败抛错. #>
function Get-PbiPublishedLicenseDependencies([string]$PublishRoot) {
    $packages = @{}
    $descriptors = @()
    foreach ($file in Get-ChildItem -LiteralPath $PublishRoot -Filter '*.deps.json' -File | Sort-Object Name) {
        $null = Get-PbiLicenseSafePath $PublishRoot $file.FullName
        $deps = Get-Content -LiteralPath $file.FullName -Raw | ConvertFrom-Json -AsHashtable
        if (!$deps.ContainsKey('libraries') -or !$deps.ContainsKey('targets') -or !$deps.ContainsKey('runtimeTarget') -or
            !$deps.targets.Contains($deps.runtimeTarget.name)) { throw "Invalid published deps: $($file.Name)" }
        $target = $deps.targets[$deps.runtimeTarget.name]
        foreach ($entry in $deps.libraries.GetEnumerator()) {
            if ($entry.Value.type -notin @('package', 'runtimepack') -or !$target.Contains($entry.Key)) { continue }
            $component = $target[$entry.Key]
            $assets = @('runtime', 'native', 'resources', 'runtimeTargets' | Where-Object { $component.Contains($_) } | ForEach-Object { $component[$_].Keys } |
                Where-Object { $_ -and [IO.Path]::GetFileName($_) -ne '_._' })
            if (!$assets.Count) { continue }
            if ($entry.Key -notmatch '^([A-Za-z0-9_.-]+)/([A-Za-z0-9_.+-]+)$') { throw "Invalid published package identity: $($entry.Key)" }
            if ($packages.ContainsKey($entry.Key) -and ($packages[$entry.Key] | ConvertTo-Json -Compress) -cne ($entry.Value | ConvertTo-Json -Compress)) { throw "Conflicting published dependency metadata: $($entry.Key)" }
            $packages[$entry.Key] = $entry.Value
        }
        $descriptors += @{ path = $file.Name; sha256 = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash }
    }
    if (!$descriptors.Count) { throw 'Published dependency descriptors are missing.' }
    return @{ Packages = $packages; Descriptors = $descriptors }
}

<# .SYNOPSIS 将固定目录中的补充许可证按版本及哈希读取; 返回文档列表, 缺失或漂移时抛错. #>
function Get-PbiCatalogDocuments([string]$RepositoryRoot, $Entry) {
    foreach ($file in $Entry.files) {
        $full = Get-PbiLicenseSafePath $RepositoryRoot (Join-Path $RepositoryRoot $file.path)
        if (!(Test-Path -LiteralPath $full -PathType Leaf) -or (Get-Item -LiteralPath $full).Length -eq 0) { throw "Missing catalog license: $($file.path)" }
        if ((Get-FileHash -LiteralPath $full -Algorithm SHA256).Hash -cne $file.sha256) { throw "Catalog license hash mismatch: $($file.path)" }
        $displayOf = $file['displayOf']
        $extension = [IO.Path]::GetExtension($full)
        if ($file.Contains('displayOf')) {
            $original = @($Entry.files | Where-Object {
                [IO.Path]::GetFileName($_.path) -ceq $displayOf -and $_.source -ceq $file.source -and
                $_['archiveEntry'] -ceq $file['archiveEntry'] -and !$_.Contains('displayOf')
            })
            if ($extension -cne '.txt' -or $displayOf -isnot [string] -or !$displayOf.EndsWith('.rtf', [StringComparison]::Ordinal) -or
                !$file['archiveEntry'] -or $original.Count -ne 1) { throw "Invalid reviewed license display source: $($file.path)" }
        }
        [pscustomobject]@{ Path = $full; CatalogPath = $file.path; Relative = [IO.Path]::GetFileName($full); Source = $file.source; Aggregate = $extension -notin @('.rtf', '.pdf'); DisplayOf = $displayOf }
    }
}

<#
.SYNOPSIS 从本地包缓存定位 NuGet 包, 校验 nuspec 精确身份和可用的依赖哈希.
.PARAMETER RepositoryRoot 仓库根目录.
.PARAMETER Key name/version 或 runtimepack.name/version.
.PARAMETER Library 发布清单或依赖资产中的包元数据.
.OUTPUTS 包目录、身份和 nuspec 元数据; 缺包、身份冲突或哈希不符时抛错.
#>
function Get-PbiNugetLicensePackage([string]$RepositoryRoot, [string]$Key, $Library) {
    $parts = $Key.Split('/')
    $name = $parts[0] -replace '^runtimepack\.', ''
    $version = $parts[1]
    $relative = "$($name.ToLowerInvariant())/$($version.ToLowerInvariant())"
    $roots = @()
    if ($env:NUGET_PACKAGES) { $roots += $env:NUGET_PACKAGES }
    else {
        $assets = Join-Path $RepositoryRoot 'src/PbiUtils.Cli/obj/project.assets.json'
        if (Test-Path -LiteralPath $assets -PathType Leaf) { $roots += @((Get-Content -LiteralPath $assets -Raw | ConvertFrom-Json -AsHashtable).packageFolders.Keys) }
        $roots += (Join-Path ([Environment]::GetFolderPath('UserProfile')) '.nuget/packages')
    }
    $directory = $null
    foreach ($root in $roots) {
        $candidate = Get-PbiLicenseSafePath $root (Join-Path $root $relative)
        if (Test-Path -LiteralPath $candidate -PathType Container) { $directory = $candidate; break }
    }
    if (!$directory) { throw "Missing restored NuGet package: $Key" }
    $specPath = Get-PbiLicenseSafePath $directory (Join-Path $directory "$($name.ToLowerInvariant()).nuspec")
    [xml]$spec = Get-Content -LiteralPath $specPath -Raw
    $metadata = $spec.SelectSingleNode('/*[local-name()="package"]/*[local-name()="metadata"]')
    $id = $metadata.SelectSingleNode('*[local-name()="id"]').InnerText
    $actualVersion = $metadata.SelectSingleNode('*[local-name()="version"]').InnerText
    if ($id -ine $name -or $actualVersion -cne $version) { throw "NuGet identity mismatch: $Key" }
    if ($Library.ContainsKey('sha512') -and $Library.sha512) {
        $hashPath = Get-PbiLicenseSafePath $directory (Join-Path $directory '.nupkg.metadata')
        $cacheMetadata = Get-Content -LiteralPath $hashPath -Raw | ConvertFrom-Json -AsHashtable
        if (('sha512-' + $cacheMetadata.contentHash) -cne $Library.sha512) { throw "NuGet content identity mismatch: $Key" }
    }
    return @{ name = $name; version = $version; directory = $directory; metadata = $metadata }
}

<#
.SYNOPSIS 从已核验的 NuGet 包及固定补充来源收集完整可分发许可.
.PARAMETER RepositoryRoot 仓库根目录.
.PARAMETER Key name/version 或 runtimepack.name/version.
.PARAMETER Library 发布清单或依赖资产中的包元数据.
.PARAMETER Catalog 精确版本的离线许可补充清单.
.OUTPUTS 可分发包记录; 缺少文件或未知许可抛错.
#>
function Get-PbiNugetLicenseComponent([string]$RepositoryRoot, [string]$Key, $Library, $Catalog) {
    $package = Get-PbiNugetLicensePackage $RepositoryRoot $Key $Library
    $name = $package.name
    $version = $package.version
    $directory = $package.directory
    $metadata = $package.metadata
    $licenseNode = $metadata.SelectSingleNode('*[local-name()="license"]')
    $license = if ($licenseNode) { $licenseNode.InnerText } else { '' }
    $override = @($Catalog.packages | Where-Object { $_.ecosystem -eq 'nuget' -and $_.name -ieq $name -and $_.version -ceq $version })
    if ($override.Count -gt 1) { throw "Duplicate catalog package: $Key" }
    # Windows 运行时包含适用独立条款的 DLL, 每个实际版本都必须收录对应的离线原文.
    if ($name -in @('Microsoft.NETCore.App.Runtime.win-x64', 'Microsoft.WindowsDesktop.App.Runtime.win-x64') -and
        ($override.Count -ne 1 -or !$override[0].files.Count)) { throw "Unreviewed Windows runtime license: $Key" }
    $documents = @(Get-PbiLicenseDocuments $directory)
    if ($override.Count -eq 1) {
        if ($licenseNode -and $licenseNode.GetAttribute('type') -eq 'expression' -and $license -cne $override[0].declaredLicense) { throw "NuGet declared license changed: $Key" }
        $license = $override[0].license
        $documents += @(Get-PbiCatalogDocuments $RepositoryRoot $override[0])
    } elseif (!$licenseNode -or $licenseNode.GetAttribute('type') -ne 'file') {
        if ($license -notin @('MIT', 'Apache-2.0', 'BSD-2-Clause', 'BSD-3-Clause', 'ISC') -or !@($documents | Where-Object Relative -Match '(?i)(licen[cs]e|copying)').Count) { throw "Unreviewed or missing NuGet license: $Key ($license)" }
    } else {
        $licenseFile = Get-PbiLicenseSafePath $directory (Join-Path $directory $license)
        if (!@($documents | Where-Object Path -EQ $licenseFile).Count) { throw "Missing declared NuGet license file: $Key" }
        $license = 'LicenseRef-' + $name
    }
    if (!@($documents | Where-Object Aggregate).Count) { throw "No readable license for NuGet package: $Key" }
    $copyrightNode = $metadata.SelectSingleNode('*[local-name()="copyright"]')
    $repositoryNode = $metadata.SelectSingleNode('*[local-name()="repository"]')
    return @{ ecosystem = 'nuget'; name = $Key.Split('/')[0]; version = $version; license = $license; copyright = $(if ($copyrightNode) { $copyrightNode.InnerText } else { '' }); source = $(if ($repositoryNode) { $repositoryNode.GetAttribute('url') } else { "https://www.nuget.org/packages/$name/$version" }); documents = $documents }
}

<#
.SYNOPSIS 校验前端构建记录与本轮发布的文件字节, 返回产物包身份和记录哈希.
.PARAMETER PublishRoot 包含实际 web 文件的发布目录.
.PARAMETER LockPath 生成时提供仓库的 pnpm 锁文件离线复核包身份; 已发布验证省略此参数.
.OUTPUTS 包身份、证据哈希和可选的锁文件哈希; 路径、文件集合、字节或身份无效时抛错.
#>
function Read-PbiFrontendLicenseEvidence([string]$PublishRoot, [string]$LockPath = '') {
    $web = Get-PbiLicenseSafePath $PublishRoot (Join-Path $PublishRoot 'web')
    $path = Get-PbiLicenseSafePath $web (Join-Path $web 'frontend-licenses.json')
    if (![IO.File]::Exists($path)) { throw 'Frontend license evidence is missing; rebuild the frontend.' }
    $bytes = [IO.File]::ReadAllBytes($path)
    $evidence = [Text.UTF8Encoding]::new($false, $true).GetString($bytes).TrimStart([char]0xFEFF) | ConvertFrom-Json -AsHashtable
    if ($evidence['schemaVersion'] -ne 1 -or $evidence['packages'] -isnot [array] -or $evidence['assets'] -isnot [array] -or
        !$evidence.packages.Count -or !$evidence.assets.Count) { throw 'Invalid frontend license evidence.' }
    $lock = $null
    $lockHash = $null
    if ($LockPath) {
        $lockBytes = [IO.File]::ReadAllBytes($LockPath)
        $lock = [Text.UTF8Encoding]::new($false, $true).GetString($lockBytes).TrimStart([char]0xFEFF)
        $lockHash = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($lockBytes))
    }
    $identities = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    foreach ($package in $evidence.packages) {
        if ($package.name -cnotmatch '^(?:@[a-z0-9_.-]+/)?[a-z0-9_.-]+$' -or $package.version -cnotmatch '^\d+\.\d+\.\d+(?:-[a-zA-Z0-9.-]+)?(?:\+[a-zA-Z0-9.-]+)?$' -or
            !$identities.Add("$($package.name)/$($package.version)")) { throw 'Invalid frontend emitted package identity.' }
        if ($LockPath) {
            $key = [regex]::Escape("$($package.name)@$($package.version)")
            if ($lock -cnotmatch "(?m)^  ['`"]?$key(?:['`"]?:|\()") { throw "Frontend emitted package is absent from the lockfile: $($package.name)/$($package.version)" }
        }
    }
    $assets = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($asset in $evidence.assets) {
        $relative = $asset.path
        if ($relative -isnot [string] -or !$relative -or $relative.Contains('\') -or $relative.Contains(':') -or
            @($relative.Split('/') | Where-Object { $_ -in @('', '.', '..') }).Count -or !$assets.Add($relative) -or
            $relative -ieq 'frontend-licenses.json' -or $asset.sha256 -notmatch '^[0-9a-f]{64}$') { throw 'Invalid frontend license asset path or hash.' }
        $file = Get-PbiLicenseSafePath $web (Join-Path $web $relative)
        if (![IO.File]::Exists($file) -or (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash -ne $asset.sha256) { throw "Frontend license asset hash mismatch: $relative" }
    }
    $code = @(Get-ChildItem -LiteralPath $web -File -Recurse -Force | Where-Object Extension -In @('.js', '.mjs', '.cjs', '.css', '.wasm', '.map'))
    if (!$code.Count -or @($code | Where-Object { !$assets.Contains([IO.Path]::GetRelativePath($web, $_.FullName).Replace('\', '/')) }).Count) {
        throw 'Frontend license evidence does not cover the emitted code files.'
    }
    return @{ Identities = $identities; Sha256 = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($bytes)); LockSha256 = $lockHash }
}

<#
.SYNOPSIS 选择当前分发范围内的固定素材和确实进入前端的构建辅助代码.
.PARAMETER Catalog 固定资源和精确许可来源.
.PARAMETER Scope Core 或 All.
.PARAMETER Identities 前端构建记录中的精确包身份.
.OUTPUTS 适用的资源条目, 辅助代码版本漂移时抛错.
#>
function Get-PbiApplicableLicenseResources($Catalog, [string]$Scope, $Identities) {
    foreach ($resource in $Catalog.resources) {
        if ($resource.scope -cnotin @('Core', 'All') -or !$resource.name -or !$resource.version -or !$resource.license -or !$resource.files.Count) {
            throw 'Static resource catalog is invalid.'
        }
        if ($resource.scope -ceq 'All' -and $Scope -cne 'All') { continue }
        if ($resource.Contains('npmPackage')) {
            $name = $resource.npmPackage
            if ($resource.scope -cne 'All' -or $name -cnotmatch '^(?:@[a-z0-9_.-]+/)?[a-z0-9_.-]+$') { throw 'Invalid frontend helper license resource.' }
            if (!$Identities.Contains("$name/$($resource.version)")) {
                if (@($Identities | Where-Object { $_.StartsWith("$name/", [StringComparison]::Ordinal) }).Count) { throw "Frontend helper license version changed: $name" }
                continue
            }
        }
        $resource
    }
}

<#
.SYNOPSIS 解析已安装的前端依赖和包内许可, 发布时仅返回构建实际收录的指定身份.
.PARAMETER RepositoryRoot 含锁文件、安装依赖和许可原文的仓库根.
.PARAMETER Catalog 固定的补充许可清单.
.PARAMETER EmittedPackages 构建实际收录且由分发包提供许可的精确身份.
.OUTPUTS 可分发包及全部许可原文; 身份无法解析、缺原文或未知条款时抛错.
#>
function Get-PbiNpmLicenseComponents([string]$RepositoryRoot, $Catalog, [Collections.Generic.HashSet[string]]$EmittedPackages) {
    $web = Join-Path $RepositoryRoot 'web'
    $null = Get-PbiLicenseSafePath $web (Join-Path $web 'node_modules')
    $raw = & node (Join-Path $PSScriptRoot 'LicenseNpmDependencies.mjs') $web
    if ($LASTEXITCODE -ne 0) { throw "Frontend license dependency discovery failed ($LASTEXITCODE)." }
    $closure = $raw | ConvertFrom-Json -AsHashtable
    $installed = @($closure.packages | ForEach-Object { "$($_.name)/$($_.version)" })
    $missing = @($EmittedPackages | Where-Object { $_ -cnotin $installed })
    if ($missing.Count) { throw "Frontend emitted packages are missing from the restored dependency closure: $($missing -join ', ')." }
    foreach ($package in $closure.packages) {
        if (!$EmittedPackages.Contains("$($package.name)/$($package.version)")) { continue }
        $license = $package.license
        $override = @($Catalog.packages | Where-Object { $_.ecosystem -eq 'npm' -and $_.name -ceq $package.name -and $_.version -ceq $package.version })
        $documents = @($package.directories | ForEach-Object { Get-PbiLicenseDocuments $_ })
        if ($override.Count -eq 1) {
            if ($license -cne $override[0].declaredLicense) { throw "npm declared license changed: $($package.name)" }
            foreach ($omitted in $override[0]['omitPackageDocuments']) {
                # 仅省去同一精确版本中已审阅但未选择的备选条款, 继续保留其他原件及版权.
                $originals = @($documents | Where-Object Relative -CEQ $omitted.path)
                if ($license -cnotmatch ' OR ' -or !$originals.Count -or
                    @($originals | Where-Object { (Get-FileHash -LiteralPath $_.Path).Hash -cne $omitted.sha256 }).Count) {
                    throw "Unreviewed omitted npm license document: $($package.name)/$($omitted.path)"
                }
                $documents = @($documents | Where-Object Relative -CNE $omitted.path)
            }
            $license = $override[0].license
            $documents += @(Get-PbiCatalogDocuments $RepositoryRoot $override[0])
        } elseif ($license -notin @('MIT', 'Apache-2.0', 'BSD-2-Clause', 'BSD-3-Clause', 'ISC')) { throw "Unreviewed npm license: $($package.name) ($license)" }
        if (!@($documents | Where-Object { $_.Aggregate -and ($override.Count -eq 1 -or $_.Relative -match '(?i)(licen[cs]e|copying)') }).Count) { throw "Missing npm license: $($package.name)/$($package.version)" }
        $dependencies = $package.dependencies | Where-Object { $EmittedPackages.Contains($_) }
        @{ ecosystem = 'npm'; name = $package.name; version = $package.version; license = $license; copyright = $package.copyright; source = $package.source; dependencies = @($dependencies); documents = $documents }
    }
}

Export-ModuleMember -Function Get-PbiLicenseSafePath, Get-PbiLicenseDocuments, Get-PbiPublishedLicenseDependencies, Get-PbiCatalogDocuments, Get-PbiNugetLicensePackage, Get-PbiNugetLicenseComponent, Get-PbiNpmLicenseComponents, Read-PbiFrontendLicenseEvidence, Get-PbiApplicableLicenseResources
