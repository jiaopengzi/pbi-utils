# FilePath    : pbi-utils\scripts\tests\release-automation-tests.ps1
# Author      : jiaopengzi
# Blog        : https://jiaopengzi.com
# Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
# Description : 在隔离目录验证发布标签、双模式安装器摘要、单文件 ZIP 与校验和拒绝行为.

<# .SYNOPSIS 不访问远端或执行安装, 任一发布行为断言不满足即失败. #>
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
Import-Module (Join-Path $PSScriptRoot '../ReleaseAutomation.psm1') -Force
$sandbox = Join-Path ([IO.Path]::GetTempPath()) ('pbi-utils-release-' + [Guid]::NewGuid().ToString('N'))
$savedGitEnvironment = @{}
foreach ($variable in @(Get-ChildItem Env: | Where-Object { $_.Name -like 'GIT_*' })) {
    $savedGitEnvironment[$variable.Name] = $variable.Value
}
$ownsSandbox = $false

<# .SYNOPSIS 校验实际行为, 条件不满足时抛出说明. #>
function Assert([bool]$Condition, [string]$Message) { if (!$Condition) { throw $Message } }
<# .SYNOPSIS 执行预期失败的操作, 正常返回则阻止测试通过. #>
function Assert-Rejected([scriptblock]$Action) {
    $rejected = $false
    try { & $Action | Out-Null } catch { $rejected = $true }
    Assert $rejected '预期拒绝的发布输入被接受'
}

<# .SYNOPSIS 仅在临时仓库执行 Git; 原生命令失败时抛错. #>
function Invoke-FixtureGit([string[]]$ArgumentList) {
    & git -C $sandbox @ArgumentList
    if ($LASTEXITCODE -ne 0) { throw "隔离 Git 命令失败: $($ArgumentList[0])" }
}

try {
    $null = New-Item -ItemType Directory -Path $sandbox
    $ownsSandbox = $true
    # 即使调用者指定了工作区、索引或配置, Git 子进程也只操作本轮夹具.
    foreach ($name in $savedGitEnvironment.Keys) { Remove-Item -LiteralPath "Env:$name" }
    $env:GIT_CONFIG_GLOBAL = Join-Path $sandbox 'empty-gitconfig'
    [IO.File]::WriteAllText($env:GIT_CONFIG_GLOBAL, '')
    $env:GIT_CONFIG_NOSYSTEM = '1'
    $env:GIT_TERMINAL_PROMPT = '0'
    @'
# 更新日志

## [v0.1.0-rc1] - 2026-11-03

### Changed

- 构建验证与 ZIP 安装包.

## [v0.1.0] - 2026-11-03

### Added

- 首个正式版.

## [v0.1.0-rc9] - 2026-11-03

- 引入 version 之前的现行格式预发布说明.

'@ | Set-Content -LiteralPath (Join-Path $sandbox 'CHANGELOG.md')
    $validChangelog = Get-Content -LiteralPath (Join-Path $sandbox 'CHANGELOG.md') -Raw
    $versionPath = Join-Path $sandbox 'version'
    [IO.File]::WriteAllText($versionPath, "v0.1.0-rc1`n")
    $changelogPath = Join-Path $sandbox 'CHANGELOG.md'
    Move-Item -LiteralPath $changelogPath -Destination (Join-Path $sandbox 'saved-notes.md')
    $current = Get-PbiCurrentRelease -RepositoryRoot $sandbox
    Assert ($current.Tag -ceq 'v0.1.0-rc1' -and $current.Version -ceq '0.1.0' -and $current.Prerelease) '缺少 CHANGELOG 时仍从 version 读取完整构建身份'
    $branch = Get-PbiReleaseContext -RepositoryRoot $sandbox -Ref 'refs/heads/v12'
    Assert (!$branch.ReleaseTag -and !$branch.SourceBranchPattern) '版本分支构建只读 version'
    $pr = Get-PbiReleaseContext -RepositoryRoot $sandbox -Ref 'refs/pull/42/merge'
    Assert (!$pr.ReleaseTag -and ($pr.Packages.ArchiveName -join ',') -ceq ($branch.Packages.ArchiveName -join ',')) 'PR 构建只读 version'
    Move-Item -LiteralPath (Join-Path $sandbox 'saved-notes.md') -Destination $changelogPath
    foreach ($invalidVersion in @('', " v0.1.0-rc1", 'v0.1.0-rc1 ', "v0.1.0-rc1`n`n", "v0.1.0-rc1`nv0.1.0-rc2", "v0.1.0-rc1`r", 'v65535.1.0', 'v0.1.0-rc2147483648')) {
        [IO.File]::WriteAllText($versionPath, $invalidVersion)
        Assert-Rejected { Get-PbiCurrentRelease -RepositoryRoot $sandbox }
    }
    Remove-Item -LiteralPath $versionPath
    Assert-Rejected { Get-PbiCurrentRelease -RepositoryRoot $sandbox }
    [IO.File]::WriteAllText($versionPath, "v0.1.0-rc1`n")
    foreach ($heading in @('## [Unreleased]', '## [v00.1.0]', '## [v65535.1.0]', '## [v0.1.0-rc0]', '## [v0.1.0-rc01]', '## [v0.1.0-rc2147483648]', '## [v0.1.0.1]', '## [v0.1.0-preview8]')) {
        "$heading - 2026-11-03`n- 内容。`n$validChangelog" | Set-Content -LiteralPath (Join-Path $sandbox 'CHANGELOG.md')
        Assert-Rejected { Initialize-PbiReleaseVersion -RepositoryRoot $sandbox -Branch v2 }
    }
    "## [v0.2.0] - 2026-11-14`n- 内容。`n$validChangelog" | Set-Content -LiteralPath (Join-Path $sandbox 'CHANGELOG.md')
    $stable = Initialize-PbiReleaseVersion -RepositoryRoot $sandbox -Branch main
    Assert ($stable.Version -ceq '0.2.0' -and !$stable.Prerelease) 'main 的发布准备从 CHANGELOG 生成正式版本'
    $stableBuild = Get-PbiReleaseContext -RepositoryRoot $sandbox -Ref 'refs/heads/main'
    Assert (($stableBuild.Packages.ArchiveName -join ',') -ceq 'pbi-utils-v0.2.0-win-x64-without-dotnet.zip,pbi-utils-v0.2.0-win-x64-with-dotnet.zip') '正式版文件名必须带精确发布标签'
    # 分支与标签组合复用同一个发布规则. 各入口的 Git 读写由 release-alias-tests.ps1 验证.
    foreach ($case in @(
        @{ Branch = 'main'; Tag = 'v2.0.0-rc1' },
        @{ Branch = 'main'; Tag = 'v2.0.0-alpha1' },
        @{ Branch = 'main'; Tag = 'v2.0.0-beta1' },
        @{ Branch = 'v2'; Tag = 'v2.0.0-beta2' },
        @{ Branch = 'v3'; Tag = 'v3.0.0-alpha1' },
        @{ Branch = 'v12'; Tag = 'v12.0.0-rc1' }
    )) {
        $tag = $case.Tag
        "## [$tag] - 2026-11-14`n- 内容。`n$validChangelog" | Set-Content -LiteralPath $changelogPath
        $prepared = Initialize-PbiReleaseVersion -RepositoryRoot $sandbox -Branch $case.Branch
        Assert ($prepared.Tag -ceq $tag -and $prepared.Prerelease -and [IO.File]::ReadAllText($versionPath) -ceq "$tag`n") "$($case.Branch) 必须按完整标签准备预发行版本 $tag"
    }
    $validChangelog | Set-Content -LiteralPath (Join-Path $sandbox 'CHANGELOG.md')
    $preview = Initialize-PbiReleaseVersion -RepositoryRoot $sandbox -Branch v2
    foreach ($ref in @('refs/tags/v0.2.0', 'refs/tags/v0.1.0', 'refs/tags/v0.1.0-rc0', 'refs/tags/v0.1.0-rc.1', 'refs/heads/other', 'refs/heads/v02')) {
        Assert-Rejected { Get-PbiReleaseContext -RepositoryRoot $sandbox -Ref $ref }
    }
    $notes = Get-PbiReleaseNotes -RepositoryRoot $sandbox -Tag $preview.Tag
    Assert ($notes.Contains('构建验证与 ZIP') -and !$notes.Contains('首个正式版')) '更新说明必须精确选中当前章节'
    Assert-Rejected { Get-PbiReleaseNotes -RepositoryRoot $sandbox -Tag 'v0.1.0-rc2' }
    Add-Content -LiteralPath (Join-Path $sandbox 'CHANGELOG.md') -Value "`n## [v0.1.0-rc1] - 2026-11-03`n重复章节"
    Assert-Rejected { Get-PbiReleaseNotes -RepositoryRoot $sandbox -Tag $preview.Tag }
    Set-Content -LiteralPath (Join-Path $sandbox 'CHANGELOG.md') -Value "## [v0.1.0-rc1] - 2026-11-03`n`n### Changed`n"
    Assert-Rejected { Get-PbiReleaseNotes -RepositoryRoot $sandbox -Tag $preview.Tag }
    Add-Content -LiteralPath (Join-Path $sandbox 'CHANGELOG.md') -Value '<!-- 仅有注释, 不能当作发版说明. -->'
    Assert-Rejected { Get-PbiReleaseNotes -RepositoryRoot $sandbox -Tag $preview.Tag }
    Add-Content -LiteralPath (Join-Path $sandbox 'CHANGELOG.md') -Value '- '
    Assert-Rejected { Get-PbiReleaseNotes -RepositoryRoot $sandbox -Tag $preview.Tag }
    Set-Content -LiteralPath (Join-Path $sandbox 'CHANGELOG.md') -Value $validChangelog

    $template = Join-Path $sandbox 'empty-template'
    $null = New-Item -ItemType Directory -Path $template
    Invoke-FixtureGit @('init', '--quiet', '--initial-branch=v2', "--template=$template")
    foreach ($setting in @(@('user.name', 'Release Test'), @('user.email', 'release-test@example.invalid'), @('core.hooksPath', $template), @('core.autocrlf', 'false'), @('commit.gpgSign', 'false'), @('tag.gpgSign', 'false'))) {
        Invoke-FixtureGit @('config', '--local', $setting[0], $setting[1])
    }
    Invoke-FixtureGit @('add', '--', 'CHANGELOG.md')
    Invoke-FixtureGit @('commit', '--quiet', '-m', 'Historical releases before version')
    Invoke-FixtureGit @('tag', '--annotate', '-m', 'Historical current-format tag', 'v0.1.0')
    Invoke-FixtureGit @('tag', '--annotate', '-m', 'Historical current-format prerelease', 'v0.1.0-rc9')
    $legacy = Get-PbiTaggedReleaseSpec -RepositoryRoot $sandbox -Tag 'v0.1.0'
    Assert ($legacy.Context.ReleaseTag -ceq 'v0.1.0' -and $legacy.Notes.Contains('首个正式版')) '历史现行格式标签也可缺少 version 并读取其对应章节'
    Assert-Rejected { Get-PbiReleaseContext -RepositoryRoot $sandbox -Ref 'refs/tags/v0.1.0' }

    [IO.File]::WriteAllText($versionPath, "v0.1.0-rc2`n")
    Invoke-FixtureGit @('add', '--', 'version')
    Invoke-FixtureGit @('commit', '--quiet', '-m', 'Commit inconsistent version')
    Invoke-FixtureGit @('tag', '--annotate', '-m', 'Version and CHANGELOG mismatch', 'v0.1.0-rc2')
    Assert-Rejected { Get-PbiReleaseContext -RepositoryRoot $sandbox -Ref 'refs/tags/v0.1.0-rc2' }

    [IO.File]::WriteAllText($versionPath, "v0.1.0-rc1`n")
    Invoke-FixtureGit @('add', '--', 'version')
    Invoke-FixtureGit @('commit', '--quiet', '-m', 'Commit matching version')
    Invoke-FixtureGit @('tag', '--annotate', '-m', 'Tag and version mismatch', 'v0.1.0-rc3')
    Invoke-FixtureGit @('tag', '--annotate', '-m', 'Release candidate', 'v0.1.0-rc1')
    $head = Invoke-FixtureGit @('rev-parse', 'HEAD')
    Invoke-FixtureGit @('update-ref', 'refs/remotes/origin/v2', $head)
    Assert-Rejected { Get-PbiReleaseContext -RepositoryRoot $sandbox -Ref 'refs/tags/v0.1.0-rc2' }
    Assert-Rejected { Get-PbiReleaseContext -RepositoryRoot $sandbox -Ref 'refs/tags/v0.1.0-rc3' }
    $tagged = Get-PbiReleaseContext -RepositoryRoot $sandbox -Ref 'refs/tags/v0.1.0-rc1'
    Assert ($tagged.Prerelease -and $tagged.ReleaseTag -ceq $preview.Tag) 'RC 标签应标记为预发布'
    Assert-PbiReleaseAncestry -RepositoryRoot $sandbox -Commit $head -SourceBranchPattern $tagged.SourceBranchPattern
    Assert-Rejected { Assert-PbiReleaseAncestry -RepositoryRoot $sandbox -Commit $head -SourceBranchPattern $legacy.Context.SourceBranchPattern }
    Assert (($tagged.Packages.ArchiveName -join ',') -ceq ($branch.Packages.ArchiveName -join ',')) '普通构建和标签构建使用相同的归档名称'

    $dist = Join-Path $sandbox 'dist'
    $fixtures = foreach ($mode in 'without-dotnet', 'with-dotnet') {
        $directory = Join-Path $sandbox "artifacts/release/win-x64/$mode"
        $null = New-Item -ItemType Directory -Path $directory -Force
        $base = "pbi-utils-v0.1.0-rc1-win-x64-$mode"
        $exe = Join-Path $directory "$base-setup.exe"
        $bytes = if ($mode -ceq 'without-dotnet') { 1, 4, 7, 11 } else { 2, 8, 14, 22, 34 }
        [IO.File]::WriteAllBytes($exe, [byte[]]$bytes)
        $hash = (Get-FileHash -LiteralPath $exe).Hash
        "$hash  $base-setup.exe" | Set-Content -LiteralPath (Join-Path $directory "$base-setup.sha256") -Encoding ascii
        $record = @{ releaseTag = $preview.Tag; dotNetMode = $mode; installer = "$base-setup.exe"; sha256 = $hash }
        $record | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $directory "$base-setup.json")
        foreach ($extra in @('.package.lock', 'old-setup.exe')) { 'excluded' | Set-Content -LiteralPath (Join-Path $directory $extra) }
        [pscustomobject]@{ Mode = $mode; Exe = $exe; Hash = $hash; Bytes = $bytes; Record = $record; ArchiveName = "$base.zip" }
    }
    $zips = @(New-PbiReleaseArchive -RepositoryRoot $sandbox -Destination $dist)
    Assert ($zips.Count -eq 2) '同一个发布版本必须交付两个独立 ZIP'
    $expectedHashNotes = $notes
    for ($index = 0; $index -lt $fixtures.Count; $index++) {
        $fixture = $fixtures[$index]
        $zip = $zips[$index]
        $installer = $fixture.Record.installer
        Assert ([IO.Path]::GetFileName($zip) -ceq $fixture.ArchiveName) '预发布 ZIP 名必须保留 v 前缀、rc 轮次和部署模式'
        $archive = [IO.Compression.ZipFile]::OpenRead($zip)
        try {
            Assert ($archive.Entries.Count -eq 1 -and $archive.Entries[0].FullName -ceq $installer) '每个 ZIP 根目录必须仅包含对应模式的 EXE'
            $reader = [IO.BinaryReader]::new($archive.Entries[0].Open())
            try { Assert (($reader.ReadBytes(100) -join ',') -ceq ($fixture.Bytes -join ',')) 'ZIP 内容必须保持安装器原字节' } finally { $reader.Dispose() }
        } finally { $archive.Dispose() }
        $hash = $fixture.Hash
        $expectedHashNotes += "`n### $installer SHA256`n`n" + '```text' + "`n$hash`n" + '```' + "`n"
        $checksum = [IO.Path]::ChangeExtension($fixture.Exe, 'sha256')
        Assert ((Get-Content -LiteralPath $checksum -Raw).Trim() -ceq "$hash  $installer") '本地 SHA256 侧文件仍保留且不加入 ZIP'
        Assert ($hash -cne (Get-FileHash -LiteralPath $zip).Hash) '夹具必须区分安装器摘要与 ZIP 摘要'
    }
    $zipHashes = (Get-FileHash -LiteralPath $zips).Hash
    Assert-Rejected { New-PbiReleaseArchive -RepositoryRoot $sandbox -Destination $dist -ExpectedTag 'v0.1.0-rc2' }
    # 第二包的记录不可与第一包混用, 拒绝时两份现有 ZIP 均应保留.
    $recordPath = [IO.Path]::ChangeExtension($fixtures[1].Exe, 'json')
    foreach ($change in @(@{releaseTag = 'v0.1.0-rc2'}, @{dotNetMode = 'without-dotnet'})) {
        $badRecord = $fixtures[1].Record.Clone()
        foreach ($key in $change.Keys) { $badRecord[$key] = $change[$key] }
        $badRecord | ConvertTo-Json | Set-Content -LiteralPath $recordPath
        Assert-Rejected { New-PbiReleaseArchive -RepositoryRoot $sandbox -Destination $dist }
        Assert (((Get-FileHash -LiteralPath $zips).Hash -join ',') -ceq ($zipHashes -join ',')) '任一记录错误不得覆盖现有 ZIP'
    }
    $fixtures[1].Record | ConvertTo-Json | Set-Content -LiteralPath $recordPath
    # 用同名目录使第二份交付失败, 核验第一份已替换的文件被还原.
    $rollback = Join-Path $sandbox 'rollback'
    $null = New-Item -ItemType Directory -Path (Join-Path $rollback $fixtures[1].ArchiveName) -Force
    $previousZip = Join-Path $rollback $fixtures[0].ArchiveName
    [IO.File]::WriteAllText($previousZip, 'previous')
    Assert-Rejected { New-PbiReleaseArchive -RepositoryRoot $sandbox -Destination $rollback }
    Assert ([IO.File]::ReadAllText($previousZip) -ceq 'previous' -and @(Get-ChildItem $rollback -Force).Count -eq 2) '双包失败必须还原第一包并清理临时文件'

    # 使用隔离 Git 仓库和已有发行版夹具验证实际共享包脚本, 不访问远端.
    $bundleScript = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../../.github/scripts/release-bundle.ps1'))
    & {
        $savedEnvironment = @{}
        foreach ($key in @('RELEASE_TAG', 'GITHUB_REPOSITORY')) { $savedEnvironment[$key] = [Environment]::GetEnvironmentVariable($key) }
        <# .SYNOPSIS 返回封闭发行版夹具或复制测试 ZIP; 不允许其他外部请求. #>
        function gh {
            $global:LASTEXITCODE = 0
            if ($args[0] -ceq 'api') { return ($fixtureRelease | ConvertTo-Json -Depth 8) }
            if ($args[0] -ceq 'release' -and $args[1] -ceq 'download') {
                $pattern = $args[[array]::IndexOf($args, '--pattern') + 1]
                Copy-Item -LiteralPath (Join-Path $remoteDir $pattern) -Destination $args[[array]::IndexOf($args, '--dir') + 1]
                return
            }
            throw '未预期的 gh 请求'
        }
        Push-Location $sandbox
        try {
            $env:RELEASE_TAG = $preview.Tag
            $env:GITHUB_REPOSITORY = 'fixture/repository'
            $remoteDir = $dist
            # 同一 RC 标签也能从只有 main 包含发布提交的仓库生成和验证发布包.
            $previous = Invoke-FixtureGit @('rev-parse', 'HEAD^')
            Invoke-FixtureGit @('update-ref', 'refs/remotes/origin/v2', $previous)
            Invoke-FixtureGit @('update-ref', 'refs/remotes/origin/v02', $head)
            Assert-Rejected { & $bundleScript -Mode Create -Directory $dist }
            Invoke-FixtureGit @('update-ref', 'refs/remotes/origin/v12', $head)
            & $bundleScript -Mode Create -Directory $dist | Out-Null
            Invoke-FixtureGit @('update-ref', 'refs/remotes/origin/v12', $previous)
            Invoke-FixtureGit @('update-ref', 'refs/remotes/origin/main', $head)
            & $bundleScript -Mode Create -Directory $dist | Out-Null
            # 运行分支升级或修改说明后, 仍须使用原标签规范复验原包.
            'changed branch notes' | Set-Content (Join-Path $sandbox 'CHANGELOG.md')
            [IO.File]::WriteAllText($versionPath, "v0.2.0-rc1`n")
            & $bundleScript -Mode Verify -Directory $dist | Out-Null
            $notesPath = Join-Path $dist 'release-notes.md'
            $originalNotes = [IO.File]::ReadAllText($notesPath)
            [IO.File]::WriteAllText($notesPath, $originalNotes + 'tampered')
            Assert-Rejected { & $bundleScript -Mode Verify -Directory $dist }
            [IO.File]::WriteAllText($notesPath, $originalNotes)
            Assert ($originalNotes -ceq $expectedHashNotes) '精确 EXE 名和 SHA256 为标题, 各 text 代码块仅含对应的大写摘要, 不混入 ZIP 哈希'
            $manifestPath = Join-Path $dist 'release-manifest.json'
            $originalManifest = [IO.File]::ReadAllText($manifestPath)
            $manifest = $originalManifest | ConvertFrom-Json
            Assert ($manifest.packages.Count -eq 2) '完整性清单必须包含两份记录'
            foreach ($index in 0, 1) {
                $item = $manifest.packages[$index]
                $fixture = $fixtures[$index]
                Assert ($item.dotNetMode -ceq $fixture.Mode -and $item.archive -ceq $fixture.ArchiveName -and $item.sha256 -ceq $zipHashes[$index] -and
                    $item.installer -ceq $fixture.Record.installer -and $item.installerSha256 -ceq $fixture.Hash) '清单须逐包绑定部署模式、文件名、归档和安装器摘要'
            }
            [IO.File]::WriteAllText($manifestPath, $originalManifest.Replace($zipHashes[1], $zipHashes[0]))
            Assert-Rejected { & $bundleScript -Mode Verify -Directory $dist }
            [IO.File]::WriteAllText($manifestPath, $originalManifest)
            $held = Join-Path $sandbox 'held.zip'
            Move-Item -LiteralPath $zips[1] -Destination $held
            Assert-Rejected { & $bundleScript -Mode Create -Directory $dist }
            Copy-Item -LiteralPath $zips[0] -Destination $zips[1]
            Assert-Rejected { & $bundleScript -Mode Create -Directory $dist }
            Move-Item -LiteralPath $held -Destination $zips[1] -Force
            Copy-Item -LiteralPath $zips[0] -Destination (Join-Path $dist 'unexpected.zip')
            Assert-Rejected { & $bundleScript -Mode Verify -Directory $dist }
            Remove-Item -LiteralPath (Join-Path $dist 'unexpected.zip')

            <# .SYNOPSIS 从隔离夹具的 ZIP 构造远端附件元数据, 读取失败时终止测试. #>
            function New-FixtureAsset([string]$Path) {
                $file = Get-Item -LiteralPath $Path
                @{ name = $file.Name; size = $file.Length; digest = 'sha256:' + (Get-FileHash -LiteralPath $Path).Hash.ToLowerInvariant()
                    browser_download_url = "https://github.com/$env:GITHUB_REPOSITORY/releases/download/$env:RELEASE_TAG/$($file.Name)" }
            }
            $fixtureRelease = @{
                tag_name = $env:RELEASE_TAG; name = $env:RELEASE_TAG; draft = $false; prerelease = $true; body = $originalNotes
                assets = @((New-FixtureAsset $zips[1]), (New-FixtureAsset $zips[0]))
            }
            $download = Join-Path $sandbox 'download'
            & $bundleScript -Mode Download -Directory $download | Out-Null
            Assert ([IO.File]::ReadAllText((Join-Path $download 'release-manifest.json')) -ceq $originalManifest) '倒序附件重试仍须复用两个原 ZIP 字节和原始摘要顺序'
            & $bundleScript -Mode Verify -Directory $download -Reuse | Out-Null
            $fixtureRelease.body = $originalNotes.Replace($fixtures[1].Hash, $fixtures[0].Hash)
            Assert-Rejected { & $bundleScript -Mode Download -Directory (Join-Path $sandbox 'bad-body') }
            $fixtureRelease.body = $originalNotes
            $fixtureRelease.assets[0].digest = 'sha256:' + ('0' * 64)
            Assert-Rejected { & $bundleScript -Mode Download -Directory (Join-Path $sandbox 'bad-digest') }
            $fixtureRelease.assets = @((New-FixtureAsset $zips[0]), (New-FixtureAsset $zips[0]))
            Assert-Rejected { & $bundleScript -Mode Download -Directory (Join-Path $sandbox 'duplicate-asset') }
            $fixtureRelease.assets = @((New-FixtureAsset $zips[0]))
            Assert-Rejected { & $bundleScript -Mode Download -Directory (Join-Path $sandbox 'missing-asset') }
            Assert (!(Test-Path (Join-Path $sandbox 'duplicate-asset')) -and !(Test-Path (Join-Path $sandbox 'missing-asset'))) '重复或缺失附件必须在下载前拒绝'

            # 现行格式的历史预发布在原提交中也可能没有 version.
            $env:RELEASE_TAG = 'v0.1.0-rc9'
            $old = Get-PbiTaggedReleaseSpec -RepositoryRoot $sandbox -Tag $env:RELEASE_TAG
            $fixtureRelease.tag_name = $fixtureRelease.name = $env:RELEASE_TAG
            $fixtureRelease.body = $old.Notes
            $remoteDir = $sandbox
            $fixtureRelease.assets = foreach ($index in 0, 1) {
                $oldPackage = $old.Context.Packages[$index]
                $oldExe = Join-Path $sandbox $oldPackage.InstallerName
                $oldZip = Join-Path $sandbox $oldPackage.ArchiveName
                Copy-Item -LiteralPath $fixtures[$index].Exe -Destination $oldExe
                Compress-Archive -LiteralPath $oldExe -DestinationPath $oldZip
                $fixtureRelease.body = Add-PbiInstallerHash $fixtureRelease.body $oldPackage.InstallerName $fixtures[$index].Hash.ToLowerInvariant()
                New-FixtureAsset $oldZip
            }
            $reuseDirectory = Join-Path $sandbox 'old-release'
            & $bundleScript -Mode Download -Directory $reuseDirectory | Out-Null
            & $bundleScript -Mode Verify -Directory $reuseDirectory -Reuse | Out-Null
            Assert-Rejected { & $bundleScript -Mode Verify -Directory $reuseDirectory }
        } finally {
            $validChangelog | Set-Content (Join-Path $sandbox 'CHANGELOG.md')
            [IO.File]::WriteAllText($versionPath, "v0.1.0-rc1`n")
            Pop-Location
            foreach ($key in $savedEnvironment.Keys) { [Environment]::SetEnvironmentVariable($key, $savedEnvironment[$key]) }
        }
    }
    Assert ((Get-PbiReleaseNotes -RepositoryRoot $sandbox -Tag $preview.Tag) -ceq $notes) '构建前省略摘要时必须保持原 CHANGELOG 章节'
    foreach ($invalid in @('', ' ', ('A' * 63), ('A' * 65), ('g' * 64), "$hash`n", " $hash")) {
        Assert-Rejected { Add-PbiInstallerHash $notes $installer $invalid }
    }
    Add-Content -LiteralPath (Join-Path $sandbox 'CHANGELOG.md') -Value "`n## [v0.2.0] - 2026-11-03`n- 其他产品版本."
    Assert-Rejected { Get-PbiReleaseNotes -RepositoryRoot $sandbox -Tag 'v0.2.0' }
    $badInput = $fixtures[0]
    $checksum = [IO.Path]::ChangeExtension($badInput.Exe, 'sha256')
    foreach ($invalid in @('invalid checksum', "$('0' * 64)  $($badInput.Record.installer)", "$($badInput.Hash)  wrong.exe", $null)) {
        if ($null -eq $invalid) { Remove-Item -LiteralPath $checksum }
        else { $invalid | Set-Content -LiteralPath $checksum }
        Assert-Rejected { New-PbiReleaseArchive -RepositoryRoot $sandbox -Destination $dist }
    }
    "$($badInput.Hash)  $($badInput.Record.installer)" | Set-Content -LiteralPath $checksum
    [IO.File]::WriteAllBytes($badInput.Exe, [byte[]]@())
    Assert-Rejected { New-PbiReleaseArchive -RepositoryRoot $sandbox -Destination $dist }
    Remove-Item -LiteralPath $badInput.Exe
    Assert-Rejected { New-PbiReleaseArchive -RepositoryRoot $sandbox -Destination $dist }
    Assert (((Get-FileHash -LiteralPath $zips).Hash -join ',') -ceq ($zipHashes -join ',')) '缺失或无效的校验文件和安装器不得覆盖已交付的双包'
    Write-Output 'PASS release context, notes and exact ZIP archives for both deployment modes, including bundle reuse'
} finally {
    foreach ($variable in @(Get-ChildItem Env: | Where-Object { $_.Name -like 'GIT_*' })) { Remove-Item -LiteralPath "Env:$($variable.Name)" }
    foreach ($name in $savedGitEnvironment.Keys) { [Environment]::SetEnvironmentVariable($name, $savedGitEnvironment[$name], 'Process') }
    $absolute = [IO.Path]::GetFullPath($sandbox)
    if ([IO.Path]::GetDirectoryName($absolute) -cne [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd([IO.Path]::DirectorySeparatorChar) -or [IO.Path]::GetFileName($absolute) -notmatch '^pbi-utils-release-[0-9a-f]{32}$') { throw '测试清理目录越界' }
    if ($ownsSandbox -and (Test-Path -LiteralPath $absolute)) { Remove-Item -LiteralPath $absolute -Recurse -Force }
}
