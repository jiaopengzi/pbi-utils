# FilePath    : pbi-utils\scripts\tests\license-bundle-tests.ps1
# Author      : jiaopengzi
# Blog        : https://jiaopengzi.com
# Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
# Description : 用独立真实文件、NuGet 元数据和前端依赖图验证离线许可完整性及失败边界.

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$root = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$licenseModule = Import-Module (Join-Path $root 'scripts/ThirdPartyLicenses.psm1') -Force -PassThru
$sandbox = Join-Path ([IO.Path]::GetTempPath()) ('pbi-utils-license-' + [Guid]::NewGuid().ToString('N'))
$savedNuget = $env:NUGET_PACKAGES
$count = 0

<# .SYNOPSIS 断言行为结果, 失败保留场景说明. #>
function Assert([bool]$Condition, [string]$Message) { if (!$Condition) { throw $Message } }
<# .SYNOPSIS 写入夹具 JSON, 自动建立父目录; 参数为路径和对象, 失败抛错. #>
function Write-Json([string]$Path, $Value) {
    $null = New-Item -ItemType Directory -Path (Split-Path $Path -Parent) -Force
    $Value | ConvertTo-Json -Depth 30 | Set-Content -LiteralPath $Path -Encoding utf8
}
<# .SYNOPSIS 验证操作失败且原因匹配, 防止其他错误误充负向成功. #>
function Assert-Fails([scriptblock]$Action, [string]$Pattern) {
    try { & $Action; throw 'Expected failure did not occur.' } catch { if ($_.Exception.Message -notmatch $Pattern) { throw } }
    $script:count++
}
<# .SYNOPSIS 创建包含必要入口 deps 的新发布夹具; 参数为场景名与范围, 返回目录. #>
function New-Publish([string]$Name, [string]$Scope = 'Core') {
    $directory = Join-Path $sandbox $Name
    $deps = @{
        runtimeTarget = @{ name = 'net10.0/win-x64' }
        targets = @{ 'net10.0/win-x64' = @{
            'Example/1.0.0' = @{ runtime = @{ 'Example.dll' = @{} } }
            'BuildOnly/1.0.0' = @{ runtime = @{ 'lib/_._' = @{} } }
        } }
        libraries = @{
            'Example/1.0.0' = @{ type = 'package'; sha512 = ''; path = 'example/1.0.0' }
            'BuildOnly/1.0.0' = @{ type = 'package'; path = 'buildonly/1.0.0' }
        }
    }
    foreach ($entry in @('pbi-utils', 'PbiUtils.Host')) { Write-Json (Join-Path $directory "$entry.deps.json") $deps }
    if ($Scope -eq 'All') {
        Write-Json (Join-Path $directory 'PbiUtils.Desktop.deps.json') $deps
        $asset = 'static/js/fixture.js'
        $path = Join-Path $directory "web/$asset"
        $null = New-Item -ItemType Directory -Path (Split-Path $path -Parent) -Force
        Set-Content -LiteralPath $path -Value 'export const value = 1;'
        $packages = @('app/1.0.0', 'a/1.0.0', 'actual/1.0.0', 'shared/1.0.0', 'x/1.0.0', 'x/2.0.0', 'buildtool/99.0.0', 'dual/1.0.0') | ForEach-Object {
            $name, $version = $_.Split('/')
            @{ name = $name; version = $version }
        }
        Write-Json (Join-Path $directory 'web/frontend-licenses.json') @{
            schemaVersion = 1
            assets = @(@{ path = $asset; sha256 = (Get-FileHash -LiteralPath $path).Hash.ToLowerInvariant() })
            packages = @($packages)
        }
    }
    return $directory
}
<# .SYNOPSIS 创建已安装 npm 包, 不调用网络或安装器; 参数为相对目录与声明, 返回物理路径. #>
function New-Npm([string]$Relative, [string]$Name, [string]$Version, $Dependencies = @{}) {
    $directory = Join-Path $repository "web/node_modules/$Relative"
    Write-Json (Join-Path $directory 'package.json') @{ name = $Name; version = $Version; license = 'MIT'; dependencies = $Dependencies }
    Set-Content -LiteralPath (Join-Path $directory 'LICENSE') -Value "MIT permission and warranty fixture: $Name $Version / copyright Original Author."
    return $directory
}

try {
    $repository = Join-Path $sandbox 'repository'
    $env:NUGET_PACKAGES = Join-Path $sandbox 'nuget'
    $package = Join-Path $env:NUGET_PACKAGES 'example/1.0.0'
    $null = New-Item -ItemType Directory -Path $package -Force
    $spec = '<package><metadata><id>Example</id><version>1.0.0</version><license type="file">LICENSE.txt</license><copyright>Original Package Author</copyright></metadata></package>'
    Set-Content -LiteralPath (Join-Path $package 'example.nuspec') -Value $spec
    $packageLicensePath = Join-Path $package 'LICENSE.txt'
    [IO.File]::WriteAllText($packageLicensePath, "`n  Original full license fixture`r`n`t`r`n`n  permission and warranty.`rFinal line.")
    $equivalentLicensePath = Join-Path $package 'LICENSE-ALTERNATE.txt'
    [IO.File]::WriteAllText($equivalentLicensePath, "  Original full license fixture`n`n  permission and warranty.`nFinal line.`n")
    Set-Content -LiteralPath (Join-Path $package 'NOTICE') -Value 'Upstream NOTICE must survive verbatim.'
    Write-Json (Join-Path $repository 'licenses/catalog.json') @{ schemaVersion = 1; packages = @(); resources = @() }
    Set-Content -LiteralPath (Join-Path $repository 'LICENSE') -Value 'Project MIT fixture.'
    Set-Content -LiteralPath (Join-Path $repository 'THIRD-PARTY-NOTICES.md') -Value @'
# Source acknowledgments fixture.

| 用途 | 来源与许可 |
| --- | --- |
| **Fixture** | [Repository-only notes](docs/fixture.md) and [Upstream](https://example.invalid/fixture) |
'@

    $core = New-Publish 'core'
    $manifest = Export-PbiLicenseBundle -RepositoryRoot $repository -PublishRoot $core -Scope Core
    Assert ($manifest.components.Count -eq 1 -and $manifest.components[0].version -eq '1.0.0') 'Core package identity must be exact.'
    $text = Get-Content -LiteralPath (Join-Path $core 'THIRD-PARTY-NOTICES.txt') -Raw
    Assert ([regex]::Matches($text, 'Original full license fixture').Count -eq 1) 'Exact normalized legal text must display once even when original bytes differ.'
    Assert ($text.Contains('Upstream NOTICE must survive verbatim.') -and $text.Contains('Project MIT fixture.') -and $text.Contains('Original Package Author')) 'Aggregate must preserve project license, upstream notice and copyright.'
    # 展示副本统一行尾及段间空行, 包内原文仍保留混合行尾、缩进和文件末尾状态.
    Assert ($text.Contains("PROJECT LICENSE / 项目许可证`r`n`r`nProject MIT fixture.`r`n`r`nTHIRD-PARTY LICENSES")) 'The project heading, its body and the next section must each be separated by one blank line.'
    Assert ($text.Contains("Source acknowledgments fixture.`r`n`r`nFixture — Repository-only notes and Upstream (https://example.invalid/fixture)`r`n`r`nCOMPONENTS / 组件与许可`r`n`r`nnuget | Example")) 'Render the project overview as readable text, preserving external URLs and component section spacing.'
    Assert ($text -cmatch '(?m)^  (\[L\d+\]) LICENSE-ALTERNATE\.txt\r\n  \1 LICENSE\.txt\r\n' -and
        $text.Contains("[L01]`r`n`r`n  Original full license fixture`r`n`r`n  permission and warranty.`r`nFinal line.`r`n`r`n[L02]")) 'Both original names must use the same text reference and the complete text must preserve indentation and adjacent body lines.'
    Assert ($text -cnotmatch '(?<!\r)\n|\r(?!\n)|(?:\r\n){3}' -and $text.EndsWith("Upstream NOTICE must survive verbatim.`r`n")) 'The aggregate must use CRLF, one paragraph gap and a single final line ending.'
    $packagedLicense = $manifest.components[0].files | Where-Object sourceDocument -CEQ 'LICENSE.txt'
    Assert ((Get-FileHash $packageLicensePath).Hash -ceq (Get-FileHash (Join-Path $core $packagedLicense.path)).Hash) 'Display formatting must preserve original package document bytes.'
    $equivalentLicense = $manifest.components[0].files | Where-Object sourceDocument -CEQ 'LICENSE-ALTERNATE.txt'
    Assert ($equivalentLicense.path -cne $packagedLicense.path -and
        (Get-FileHash $equivalentLicensePath).Hash -ceq (Get-FileHash (Join-Path $core $equivalentLicense.path)).Hash) 'Text deduplication must preserve the second raw document and its distinct hash.'
    $bytes = [IO.File]::ReadAllBytes((Join-Path $core 'THIRD-PARTY-NOTICES.txt'))
    Assert ($bytes[0] -eq 239 -and $bytes[1] -eq 187 -and $bytes[2] -eq 191) 'NSIS aggregate must be UTF-8 with BOM.'
    $count++
    Assert-PbiLicenseBundle -PublishRoot $core
    $licenseFile = Join-Path $core $manifest.components[0].files[0].path
    $original = [IO.File]::ReadAllBytes($licenseFile)
    Set-Content -LiteralPath $licenseFile -Value 'changed'
    Assert-Fails { Assert-PbiLicenseBundle -PublishRoot $core } 'integrity mismatch'
    [IO.File]::Delete($licenseFile)
    Assert-Fails { Assert-PbiLicenseBundle -PublishRoot $core } 'integrity mismatch'
    [IO.File]::WriteAllBytes($licenseFile, $original)
    Set-Content -LiteralPath (Join-Path $core 'licenses/unlisted.txt') -Value 'extra'
    Assert-Fails { Assert-PbiLicenseBundle -PublishRoot $core } 'Unlisted license'
    Remove-Item -LiteralPath (Join-Path $core 'licenses/unlisted.txt')
    $depsPath = Join-Path $core 'pbi-utils.deps.json'
    $depsBytes = [IO.File]::ReadAllBytes($depsPath)
    Add-Content -LiteralPath $depsPath -Value ' '
    Assert-Fails { Assert-PbiLicenseBundle -PublishRoot $core } 'dependency descriptors'
    [IO.File]::WriteAllBytes($depsPath, $depsBytes)

    # 在依赖文档复制期间真实改写仓库根声明, 防止聚合文本与独立 LICENSE 来自两次不同读取.
    foreach ($name in @('LICENSE', 'THIRD-PARTY-NOTICES.md')) {
        $documentPath = Join-Path $repository $name
        $documentBytes = [IO.File]::ReadAllBytes($documentPath)
        $mutation = @{ Trigger = (Join-Path $package 'LICENSE.txt'); Document = $documentPath; Applied = $false }
        try {
            & $licenseModule {
                param($state)
                $script:DocumentMutation = $state
                <# .SYNOPSIS 保持真实文件复制, 仅在指定依赖复制后改写夹具根文档以确定性复现并发变更. #>
                function script:Copy-Item([string]$LiteralPath, [string]$Destination) {
                    Microsoft.PowerShell.Management\Copy-Item -LiteralPath $LiteralPath -Destination $Destination
                    if (!$script:DocumentMutation.Applied -and $LiteralPath -ceq $script:DocumentMutation.Trigger) {
                        [IO.File]::WriteAllText($script:DocumentMutation.Document, 'Concurrent replacement: 焦棚子(jiaopengzi).')
                        $script:DocumentMutation.Applied = $true
                    }
                }
            } $mutation
            $drifted = New-Publish ('root-drift-' + $name)
            Assert-Fails { Export-PbiLicenseBundle -RepositoryRoot $repository -PublishRoot $drifted -Scope Core } 'Distribution document changed during generation'
            Assert $mutation.Applied 'Concurrent root document mutation must occur during generation.'
        } finally {
            & $licenseModule { Remove-Item -LiteralPath Function:Copy-Item; Remove-Variable -Name DocumentMutation -Scope Script }
            [IO.File]::WriteAllBytes($documentPath, $documentBytes)
        }
    }

    Set-Content -LiteralPath (Join-Path $package 'example.nuspec') -Value $spec.Replace('type="file">LICENSE.txt', 'type="expression">Unreviewed-99')
    $unknown = New-Publish 'unknown'
    Assert-Fails { Export-PbiLicenseBundle -RepositoryRoot $repository -PublishRoot $unknown -Scope Core } 'Unreviewed or missing NuGet license'
    Assert (!(Test-Path -LiteralPath (Join-Path $unknown 'licenses'))) 'Unknown licenses must fail before output is generated.'
    Set-Content -LiteralPath (Join-Path $package 'example.nuspec') -Value $spec
    Move-Item -LiteralPath (Join-Path $package 'LICENSE.txt') -Destination (Join-Path $package 'original.txt')
    Assert-Fails { Export-PbiLicenseBundle -RepositoryRoot $repository -PublishRoot (New-Publish 'missing') -Scope Core } 'Missing declared NuGet license'
    Move-Item -LiteralPath (Join-Path $package 'original.txt') -Destination (Join-Path $package 'LICENSE.txt')

    # runtimepack 的 MIT 包级元数据不足以覆盖 Windows 专有二进制, 新版本需要对应的已审核许可.
    $windowsRuntime = 'Microsoft.NETCore.App.Runtime.win-x64'
    $windowsRuntimeVersion = '10.0.99'
    $runtimePackage = Join-Path $env:NUGET_PACKAGES "$($windowsRuntime.ToLowerInvariant())/$windowsRuntimeVersion"
    $null = New-Item -ItemType Directory -Path $runtimePackage -Force
    Set-Content -LiteralPath (Join-Path $runtimePackage "$($windowsRuntime.ToLowerInvariant()).nuspec") -Value "<package><metadata><id>$windowsRuntime</id><version>$windowsRuntimeVersion</version><license type='expression'>MIT</license></metadata></package>"
    Set-Content -LiteralPath (Join-Path $runtimePackage 'LICENSE.txt') -Value 'Package-level MIT fixture.'
    $unreviewedRuntime = New-Publish 'unreviewed-windows-runtime'
    $cliDeps = Join-Path $unreviewedRuntime 'pbi-utils.deps.json'
    $runtimeDeps = Get-Content -LiteralPath $cliDeps -Raw | ConvertFrom-Json -AsHashtable
    $runtimeDeps.libraries["runtimepack.$windowsRuntime/$windowsRuntimeVersion"] = @{ type = 'runtimepack' }
    $runtimeDeps.targets['net10.0/win-x64']["runtimepack.$windowsRuntime/$windowsRuntimeVersion"] = @{ runtime = @{ 'CoreLib.dll' = @{} } }
    Write-Json $cliDeps $runtimeDeps
    Assert-Fails { Export-PbiLicenseBundle -RepositoryRoot $repository -PublishRoot $unreviewedRuntime -Scope Core } 'Unreviewed Windows runtime license'
    Assert (!(Test-Path -LiteralPath (Join-Path $unreviewedRuntime 'licenses'))) 'Unreviewed runtime must fail before license output is generated.'

    # RTF 原件随包, 来自同一条款的可读文本进入聚合声明且不产生第二个独立文件.
    $rtfRelative = 'licenses/source/Reviewed.rtf'
    $displayRelative = 'licenses/source/Reviewed.txt'
    $rtfSource = Join-Path $repository $rtfRelative
    $displaySource = Join-Path $repository $displayRelative
    $null = New-Item -ItemType Directory -Path (Split-Path $rtfSource -Parent) -Force
    Set-Content -LiteralPath $rtfSource -Value '{\rtf1 Readable fixture terms.}'
    Set-Content -LiteralPath $displaySource -Value 'Readable fixture terms.'
    $rtfHash = (Get-FileHash -LiteralPath $rtfSource).Hash
    $displayHash = (Get-FileHash -LiteralPath $displaySource).Hash
    $origin = 'https://example.invalid/official/archive'
    Write-Json (Join-Path $repository 'licenses/catalog.json') @{ schemaVersion = 1; packages = @(); resources = @(
        @{ name = 'Reviewed Terms'; version = '1.0.0'; scope = 'Core'; license = 'reviewed'; source = $origin; files = @(
            @{ path = $rtfRelative; source = $origin; sha256 = $rtfHash; archiveEntry = 'Original/Reviewed.rtf' },
            @{ path = $displayRelative; source = $origin; sha256 = $displayHash; archiveEntry = 'Original/Reviewed.rtf'; displayOf = 'Reviewed.rtf' }
        ) }
    ) }
    $displayPublish = New-Publish 'display-copy'
    $reviewed = Export-PbiLicenseBundle $repository $displayPublish Core
    $displayRecord = ($reviewed.components | Where-Object name -CEQ 'Reviewed Terms').files | Where-Object sourceDocument -CEQ 'Reviewed.txt'
    Assert ($displayRecord['displayOf'] -ceq 'Reviewed.rtf' -and !$displayRecord.Contains('path') -and $displayRecord.sha256 -ceq $displayHash -and
        $reviewed.files.sha256 -cnotcontains $displayHash -and $reviewed.files.sha256 -ccontains $rtfHash) 'Reviewed display export must link to an original without distributing its own file.'
    Assert ((Get-Content -LiteralPath (Join-Path $displayPublish 'THIRD-PARTY-NOTICES.txt') -Raw).Contains('Readable fixture terms.')) 'Display-only export must keep all reader text.'
    Assert-PbiLicenseBundle $displayPublish
    $count++

    # 长组件身份和原文名保留在清单, 发布文件通过旧 Windows 文件 API 实际读取, 防止安装器 MAX_PATH 回归.
    $longSourceName = ('ThirdPartyDistributionLicense-' * 3) + '2026.txt'
    $longSourceRelative = 'licenses/source/' + $longSourceName
    $longSource = Join-Path $repository $longSourceRelative
    $null = New-Item -ItemType Directory -Path (Split-Path $longSource -Parent) -Force
    Set-Content -LiteralPath $longSource -Value 'Long identity license must retain its complete original text and attribution.'
    $longHash = (Get-FileHash -LiteralPath $longSource).Hash
    $longName = 'Long source derived component ' * 5
    $longVersion = 'SHA256-' + ('0123456789abcdef' * 4)
    Write-Json (Join-Path $repository 'licenses/catalog.json') @{ schemaVersion = 1; packages = @(); resources = @(@{ name = $longName; version = $longVersion; scope = 'Core'; license = 'MIT'; source = 'https://example.invalid/long'; files = @(@{ path = $longSourceRelative; source = 'https://example.invalid/long'; sha256 = $longHash }) }) }
    $longPublish = New-Publish ('installer-stage-' + ('nested-' * 9))
    $longManifest = Export-PbiLicenseBundle -RepositoryRoot $repository -PublishRoot $longPublish -Scope Core
    $longComponent = $longManifest.components | Where-Object ecosystem -EQ 'resource'
    Assert ($longComponent.name -ceq $longName -and $longComponent.version -ceq $longVersion -and $longComponent.files[0].sourceDocument -ceq $longSourceName) 'Compact paths must preserve full identity and original document name in the manifest.'
    $longDestination = Join-Path $longPublish $longComponent.files[0].path
    Assert ((Get-FileHash -LiteralPath $longDestination).Hash -ceq $longHash) 'Compact distribution must preserve the original license bytes.'
    $reader = Join-Path $sandbox 'read-legacy.ps1'
    Set-Content -LiteralPath $reader -Encoding ascii -Value 'param([string]$Path) $ErrorActionPreference="Stop"; $sha=[Security.Cryptography.SHA256]::Create(); try { [BitConverter]::ToString($sha.ComputeHash([IO.File]::ReadAllBytes($Path))).Replace("-", "") } finally { $sha.Dispose() }'
    $legacyShell = Join-Path $env:SystemRoot 'System32/WindowsPowerShell/v1.0/powershell.exe'
    $legacyHash = & $legacyShell -NoProfile -NonInteractive -ExecutionPolicy Bypass -File $reader -Path $longDestination
    Assert ($LASTEXITCODE -eq 0 -and $legacyHash -ceq $longHash) 'Legacy Windows file access must read the actual staged license without a long-path prefix.'
    Assert-PbiLicenseBundle -PublishRoot $longPublish
    $count++

    Write-Json (Join-Path $repository 'web/package.json') @{ dependencies = @{ app = '1.0.0' }; devDependencies = @{ buildtool = '99.0.0' } }
    $null = New-Npm 'app' 'app' '1.0.0' @{ a = '1.0.0'; b = '1.0.0'; alias = 'npm:actual@1.0.0'; dual = '1.0.0' }
    $null = New-Npm 'app/node_modules/a' 'a' '1.0.0' @{ shared = '1.0.0' }
    $unemitted = New-Npm 'app/node_modules/b' 'b' '1.0.0' @{ shared = '1.0.0' }
    $null = New-Npm 'app/node_modules/alias' 'actual' '1.0.0'
    $null = New-Npm 'app/node_modules/a/node_modules/shared' 'shared' '1.0.0' @{ x = '1.0.0' }
    $null = New-Npm 'app/node_modules/b/node_modules/shared' 'shared' '1.0.0' @{ x = '2.0.0' }
    $null = New-Npm 'app/node_modules/a/node_modules/shared/node_modules/x' 'x' '1.0.0'
    $x2 = New-Npm 'app/node_modules/b/node_modules/shared/node_modules/x' 'x' '2.0.0'
    $null = New-Npm 'buildtool' 'buildtool' '99.0.0'
    $dual = New-Npm 'app/node_modules/dual' 'dual' '1.0.0'
    $dualMetadata = Get-Content -LiteralPath (Join-Path $dual 'package.json') -Raw | ConvertFrom-Json -AsHashtable
    $dualMetadata.license = '(MPL-2.0 OR Apache-2.0)'
    Write-Json (Join-Path $dual 'package.json') $dualMetadata
    $omittedPath = Join-Path $dual 'LICENSE-MPL'
    Set-Content -LiteralPath $omittedPath -Value 'Unselected alternative terms fixture.'
    Set-Content -LiteralPath (Join-Path $dual 'COPYRIGHT') -Value 'Original Cure53 attribution fixture.'
    $lock = "lockfileVersion: '9.0'`npackages:`n" + ((@('app@1.0.0', 'a@1.0.0', 'b@1.0.0', 'actual@1.0.0', 'shared@1.0.0', 'x@1.0.0', 'x@2.0.0', 'buildtool@99.0.0', 'dual@1.0.0') | ForEach-Object { "  '${_}': {}" }) -join "`n")
    Set-Content -LiteralPath (Join-Path $repository 'web/pnpm-lock.yaml') -Value $lock
    $null = New-Item -ItemType Directory -Path (Join-Path $repository 'web/node_modules/.pnpm') -Force
    Set-Content -LiteralPath (Join-Path $repository 'web/node_modules/.pnpm/lock.yaml') -Value $lock
    Remove-Item -LiteralPath (Join-Path $unemitted 'LICENSE')
    $catalogPath = Join-Path $repository 'licenses/catalog.json'
    $catalog = Get-Content -LiteralPath $catalogPath -Raw | ConvertFrom-Json -AsHashtable
    $helperFile = @{ path = $longSourceRelative; source = 'https://example.invalid/helper'; sha256 = $longHash }
    $catalog.resources += @(
        @{ scope = 'All'; name = 'Used helper'; npmPackage = 'buildtool'; version = '99.0.0'; license = 'MIT'; source = $helperFile.source; files = @($helperFile) },
        @{ scope = 'All'; name = 'Unused helper'; npmPackage = 'not-used'; version = '99.0.0'; license = 'MIT'; source = $helperFile.source; files = @($helperFile) }
    )
    $catalog.packages += @{
        ecosystem = 'npm'; name = 'dual'; version = '1.0.0'; declaredLicense = '(MPL-2.0 OR Apache-2.0)'; license = 'Apache-2.0'; files = @()
        omitPackageDocuments = @(@{ path = 'LICENSE-MPL'; sha256 = (Get-FileHash -LiteralPath $omittedPath).Hash })
    }
    Write-Json $catalogPath $catalog
    $all = New-Publish 'all' 'All'
    $allManifest = Export-PbiLicenseBundle -RepositoryRoot $repository -PublishRoot $all -Scope All
    Assert (!(Test-Path -LiteralPath (Join-Path $all 'licenses/inputs'))) 'All must publish license evidence without copying any source inputs.'
    foreach ($relative in @('licenses/catalog.json', 'web/package.json', 'web/pnpm-lock.yaml')) {
        Assert ($allManifest.sourceHashes[$relative] -ceq (Get-FileHash -LiteralPath (Join-Path $repository $relative)).Hash) "The publish manifest must pin the source input: $relative"
    }
    Assert ('Unused helper' -cnotin $allManifest.catalogRequirements.name) 'Inactive resources must be excluded from projected license requirements.'
    $npm = @($allManifest.components | Where-Object ecosystem -EQ 'npm')
    Assert ($npm.Count -eq 7 -and @($npm | Where-Object name -In @('b', 'buildtool')).Count -eq 0) 'Only emitted npm packages may enter the license bundle.'
    $dualComponent = $npm | Where-Object name -CEQ 'dual'
    Assert ($dualComponent.license -ceq 'Apache-2.0' -and (($dualComponent.files.sourceDocument | Sort-Object) -join '|') -ceq 'COPYRIGHT|LICENSE') 'Only the selected package terms and attribution should be published.'
    $unselectedSource = [IO.File]::ReadAllBytes($omittedPath)
    Add-Content -LiteralPath $omittedPath -Value 'Changed alternative bytes.'
    Assert-Fails { Export-PbiLicenseBundle -RepositoryRoot $repository -PublishRoot (New-Publish 'unsupported-license-alternative' 'All') -Scope All } 'Unreviewed omitted npm license document'
    [IO.File]::WriteAllBytes($omittedPath, $unselectedSource)
    $helpers = @($allManifest.components | Where-Object name -In @('Used helper', 'Unused helper'))
    Assert ($helpers.Count -eq 1 -and $helpers[0].name -ceq 'Used helper' -and $helpers[0].ecosystem -ceq 'resource') 'An emitted build helper needs exactly its reviewed resource license.'
    Assert (@($npm | Where-Object name -EQ 'x').Count -eq 2) 'Both peer-context physical instances must contribute their different transitive versions.'
    Assert (@($npm | Where-Object name -EQ 'actual').Count -eq 1) 'npm alias must retain the real package identity.'
    $shared = $npm | Where-Object name -EQ 'shared'
    Assert ($shared.dependencies -contains 'x/1.0.0' -and $shared.dependencies -contains 'x/2.0.0') 'Merged package identity must retain all transitive edges.'
    Assert-PbiLicenseBundle -PublishRoot $all
    $recordPath = Join-Path $all 'web/frontend-licenses.json'
    $evidenceBytes = [IO.File]::ReadAllBytes($recordPath)
    $record = Get-Content -LiteralPath $recordPath -Raw | ConvertFrom-Json -AsHashtable
    $record.packages = @($record.packages | Where-Object name -CNE 'actual')
    Write-Json $recordPath $record
    Assert-Fails { Assert-PbiLicenseBundle -PublishRoot $all } 'Frontend (license evidence|emitted package)'
    [IO.File]::WriteAllBytes($recordPath, $evidenceBytes)
    $chunk = Join-Path $all 'web/static/js/fixture.js'
    $chunkBytes = [IO.File]::ReadAllBytes($chunk)
    Add-Content -LiteralPath $chunk -Value '// changed'
    Assert-Fails { Assert-PbiLicenseBundle -PublishRoot $all } 'Frontend license asset hash mismatch'
    [IO.File]::WriteAllBytes($chunk, $chunkBytes)
    $missingEvidence = New-Publish 'npm-no-evidence' 'All'
    Remove-Item -LiteralPath (Join-Path $missingEvidence 'web/frontend-licenses.json')
    Assert-Fails { Export-PbiLicenseBundle -RepositoryRoot $repository -PublishRoot $missingEvidence -Scope All } 'Frontend license evidence'
    $count++
    Remove-Item -LiteralPath (Join-Path $x2 'LICENSE')
    Assert-Fails { Export-PbiLicenseBundle -RepositoryRoot $repository -PublishRoot (New-Publish 'npm-missing' 'All') -Scope All } 'Missing npm license'
    Set-Content -LiteralPath (Join-Path $x2 'LICENSE') -Value 'MIT fixture restored.'
    Set-Content -LiteralPath (Join-Path $repository 'web/pnpm-lock.yaml') -Value $lock.Replace("  'x@2.0.0': {}", '')
    Assert-PbiLicenseBundle -PublishRoot $all
    Assert-Fails { Export-PbiLicenseBundle -RepositoryRoot $repository -PublishRoot (New-Publish 'npm-drift' 'All') -Scope All } 'Frontend emitted package is absent from the lockfile'
    Set-Content -LiteralPath (Join-Path $repository 'web/pnpm-lock.yaml') -Value $lock

    $external = Join-Path $sandbox 'outside'
    $null = New-Item -ItemType Directory -Path $external
    Set-Content -LiteralPath (Join-Path $external 'sentinel.txt') -Value 'untouched'
    $linked = New-Publish 'linked'
    $junction = Join-Path $linked 'licenses'
    $null = New-Item -ItemType Junction -Path $junction -Target $external
    try {
        Assert-Fails { Export-PbiLicenseBundle -RepositoryRoot $repository -PublishRoot $linked -Scope Core } 'must not contain a link'
        Assert ((Get-Content -LiteralPath (Join-Path $external 'sentinel.txt') -Raw).Trim() -eq 'untouched') 'Refusing a link must preserve its target.'
        # 最下级路径不存在时, 仍须检查其上级目录中的悬空链接.
        [IO.Directory]::Move($external, (Join-Path $sandbox 'outside-moved'))
        Assert-Fails { Assert-PbiLicenseBundle -PublishRoot (Join-Path $junction 'missing') } 'must not contain a link'
    } finally {
        # 显式移除链接本身后才清理自有夹具树, 不递归进入外部目标.
        [IO.Directory]::Delete($junction)
    }

    # 用真实 NuGet 缓存和还原资产验证更新, 仅替换网络及本夹具未安装的 SDK/前端构建工具.
    $catalogModule = Import-Module (Join-Path $root 'scripts/LicenseCatalogUpdate.psm1') -Force -PassThru
    $catalogPath = Join-Path $repository 'licenses/catalog.json'
    $sourcePath = Join-Path $repository 'licenses/source/Example.txt'
    $null = New-Item -ItemType Directory -Path (Split-Path $sourcePath -Parent) -Force
    [IO.File]::WriteAllText($sourcePath, 'Approved MIT license with original copyright.')
    $sourceHash = (Get-FileHash -LiteralPath $sourcePath -Algorithm SHA256).Hash
    $oldCommit = 'a' * 40
    $newCommit = 'b' * 40
    $newSource = "https://raw.githubusercontent.com/Example/Example/$newCommit/LICENSE"
    Write-Json $catalogPath @{
        schemaVersion = 1
        resources = @()
        packages = @(@{
            ecosystem = 'nuget'; name = 'Example'; version = '1.0.0'; license = 'MIT'; declaredLicense = 'MIT'
            files = @(@{ path = 'licenses/source/Example.txt'; sha256 = $sourceHash; source = "https://raw.githubusercontent.com/Example/Example/$oldCommit/LICENSE" })
        })
    }
    $catalogHashBefore = (Get-FileHash -LiteralPath $catalogPath -Algorithm SHA256).Hash
    # 同时移除分发原文和两处清单记录, 剩余包内 LICENSE/NOTICE 仍完好时也必须拒绝.
    $incomplete = New-Publish 'missing-supplement'
    $generated = Export-PbiLicenseBundle $repository $incomplete Core
    $component = $generated.components[0]
    $missing = $component.files | Where-Object sourceDocument -CEQ 'Example.txt'
    Remove-Item -LiteralPath (Join-Path $incomplete $missing.path)
    $component.files = @($component.files | Where-Object path -CNE $missing.path)
    $generated.files = @($generated.files | Where-Object path -CNE $missing.path)
    Write-Json (Join-Path $incomplete 'licenses/manifest.json') $generated
    Assert-Fails { Assert-PbiLicenseBundle $incomplete } 'supplemental documents do not match'
    Assert-Fails { Update-PbiLicenseCatalog -RepositoryRoot $repository } "缺少 .*NuGet 还原资产.*setupC#"
    $package = Join-Path $env:NUGET_PACKAGES 'example/2.0.0'
    $null = New-Item -ItemType Directory -Path $package -Force
    Set-Content -LiteralPath (Join-Path $package 'example.nuspec') -Value @"
<package><metadata><id>Example</id><version>2.0.0</version><license type="expression">MIT</license><repository type="git" url="https://github.com/Example/Example.git" commit="$newCommit" /></metadata></package>
"@
    $restoredHash = [Convert]::ToBase64String([Security.Cryptography.SHA512]::HashData([byte[]]@(1, 2, 3)))
    Write-Json (Join-Path $package '.nupkg.metadata') @{ contentHash = $restoredHash }
    foreach ($project in @('PbiUtils.Cli', 'PbiUtils.Host', 'PbiUtils.Desktop')) {
        Write-Json (Join-Path $repository "src/$project/obj/project.assets.json") @{
            targets = @{ 'net10.0-windows/win-x64' = @{
                'Example/2.0.0' = @{ type = 'package'; runtime = @{ 'lib/Example.dll' = @{} } }
                'BuildOnly/1.0.0' = @{ type = 'package'; build = @{ 'build/BuildOnly.targets' = @{} } }
            } }
            libraries = @{ 'Example/2.0.0' = @{ sha512 = $restoredHash } }
        }
    }
    $fixture = @{ Source = $newSource; Bytes = [Text.Encoding]::UTF8.GetBytes('Changed upstream text.'); Reads = 0 }
    try {
        & $catalogModule {
            param($inputFixture)
            $script:LicenseSyncFixture = $inputFixture
            <# .SYNOPSIS 模拟固定提交下载, 校验地址并提供本轮夹具字节. #>
            function script:Get-PbiLicenseUpdateBytes([uri]$Uri) {
                if ($Uri.AbsoluteUri -cne $script:LicenseSyncFixture.Source) { throw "Unexpected license lookup: $Uri" }
                $script:LicenseSyncFixture.Reads++
                return ,$script:LicenseSyncFixture.Bytes
            }
            <# .SYNOPSIS 本夹具仅验证已还原 NuGet 的同步, 跳过 SDK 发现. #>
            function script:Update-PbiDotNetLicenseCatalog($RepositoryRoot, $Catalog, $Context) { }
            <# .SYNOPSIS 本夹具使用真实 npm 依赖闭包, 跳过构建工具发现. #>
            function script:Update-PbiNpmLicenseCatalog($RepositoryRoot, $Catalog) { }
        } $fixture
        Assert-Fails { Update-PbiLicenseCatalog -RepositoryRoot $repository } '许可原文已变化'
        Assert ((Get-FileHash -LiteralPath $catalogPath -Algorithm SHA256).Hash -ceq $catalogHashBefore) 'A changed upstream license must not rewrite the catalog.'
        $fixture.Bytes = [IO.File]::ReadAllBytes($sourcePath)
        Assert (Update-PbiLicenseCatalog -RepositoryRoot $repository) 'An exact restored upgrade with unchanged license bytes must update the catalog.'
        $updated = Get-Content -LiteralPath $catalogPath -Raw | ConvertFrom-Json
        Assert ($updated.packages.Count -eq 1 -and $updated.packages[0].version -ceq '2.0.0' -and
            $updated.packages[0].files[0].source -ceq $newSource -and $updated.packages[0].files[0].sha256 -ceq $sourceHash) 'Catalog must retain the reviewed stable file while recording new exact provenance.'
        Assert (!(Update-PbiLicenseCatalog -RepositoryRoot $repository) -and $fixture.Reads -eq 2 -and
            (Get-FileHash -LiteralPath $sourcePath -Algorithm SHA256).Hash -ceq $sourceHash) 'A repeat update must reuse the original bytes without fetching again.'
        $count++
    } finally {
        Remove-Module $catalogModule
    }
    Write-Output "License bundle tests passed. $count behavioral checks."
} finally {
    $env:NUGET_PACKAGES = $savedNuget
    $full = [IO.Path]::GetFullPath($sandbox)
    $temp = [IO.Path]::GetFullPath([IO.Path]::GetTempPath())
    if (!$full.StartsWith($temp, [StringComparison]::OrdinalIgnoreCase) -or [IO.Path]::GetFileName($full) -notlike 'pbi-utils-license-*') { throw 'Unsafe license test cleanup target.' }
    if (Test-Path -LiteralPath $full) { Remove-Item -LiteralPath $full -Recurse -Force }
}
