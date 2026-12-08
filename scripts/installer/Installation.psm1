# FilePath    : pbi-utils\scripts\installer\Installation.psm1
# Author      : jiaopengzi
# Blog        : https://jiaopengzi.com
# Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
# Description : Windows PowerShell 5.1 用户级安装文件事务、租约及失败恢复, 按卸载选择请求清理用户数据.

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSScriptRoot 'InstallationPayload.psm1') -Force
Import-Module (Join-Path $PSScriptRoot 'InstallationShell.psm1') -Force

<# .SYNOPSIS 返回同用户同安装目录的互斥锁名称, 参数为规范目录和用户标识, 不创建锁. #>
function Get-PbiInstallationMutexName([string]$Root, [string]$UserId) {
    $algorithm = [Security.Cryptography.SHA256]::Create()
    try { $hash = [BitConverter]::ToString($algorithm.ComputeHash([Text.Encoding]::UTF8.GetBytes($UserId + '|' + $Root.ToUpperInvariant()))).Replace('-', '') }
    finally { $algorithm.Dispose() }
    return 'Local\pbi-utils-install-' + $hash
}

<# .SYNOPSIS 判断是否为必须最后释放的产品入口, 参数为清单相对路径, 返回布尔值. #>
function Test-PbiInstallEntry([string]$Path) { return $Path -iin @('app/pbi-utils.exe', 'app/PbiUtils.Host.exe', 'app/PbiUtils.Desktop.exe') }

<# .SYNOPSIS 通过独占租约计算内容哈希并复位流位置, 参数为文件流, 返回 SHA256 字符串. #>
function Get-PbiLeaseHash([IO.FileStream]$Stream) {
    $Stream.Position = 0
    $algorithm = [Security.Cryptography.SHA256]::Create()
    try { return [BitConverter]::ToString($algorithm.ComputeHash($Stream)).Replace('-', '') }
    finally { $algorithm.Dispose(); $Stream.Position = 0 }
}

<# .SYNOPSIS 通过持有的独占流原位替换内容, 参数为目标流和来源文件, 保持启动阻止租约; I/O 失败抛错. #>
function Write-PbiLeasedFile([IO.FileStream]$Stream, [string]$Source) {
    $inputStream = [IO.File]::Open($Source, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::Read)
    try { $Stream.Position = 0; $inputStream.CopyTo($Stream); $Stream.SetLength($inputStream.Length); $Stream.Flush($true); $Stream.Position = 0 }
    finally { $inputStream.Dispose() }
}

<# .SYNOPSIS 仅删除自有文件曾使用且现为空的目录, 参数为根目录及自有相对路径, 未知内容一律保留. #>
function Remove-PbiEmptyInstallationDirectories([string]$Root, [string[]]$Files) {
    $directories = @{}
    foreach ($relative in $Files) {
        $parent = [IO.Path]::GetDirectoryName((Join-PbiOwnedInstallPath $Root $relative))
        while ($parent -and $parent.StartsWith($Root + '\', [StringComparison]::OrdinalIgnoreCase)) { $directories[$parent] = $true; $parent = [IO.Path]::GetDirectoryName($parent) }
    }
    $directories[$Root] = $true
    foreach ($directory in @($directories.Keys | Sort-Object Length -Descending)) {
        if ([IO.Directory]::Exists($directory)) {
            $null = Resolve-PbiInstallPath $directory
            if (@(Get-ChildItem -LiteralPath $directory -Force -ErrorAction Stop).Count -eq 0) { [IO.Directory]::Delete($directory, $false) }
        }
    }
}

<# .SYNOPSIS 对照卸载器内嵌清单验证备份应用目录的精确文件集合与内容, 不信任用户可写的安装身份; 不一致抛错. #>
function Assert-PbiCleanupApplication([string]$App, [string]$Manifest) {
    $published = (Get-Content -LiteralPath $manifest -Raw -Encoding UTF8 | ConvertFrom-Json).files
    $expected = @{ 'manifest.json' = (Get-PbiInstallHash $manifest) }
    foreach ($file in $published) { $expected.Add($file.file, $file.sha256) }
    $actual = @(Get-PbiInstallFiles $app)
    if ($actual.Count -ne $expected.Count) { throw '清理程序的依赖与卸载器内嵌清单不一致' }
    foreach ($file in $actual) {
        $relative = $file.FullName.Substring($app.Length + 1).Replace('\', '/')
        if (!$expected.ContainsKey($relative) -or (Get-PbiInstallHash $file.FullName) -ine $expected[$relative]) {
            throw '清理程序文件未通过卸载器内嵌清单校验'
        }
    }
}

<# .SYNOPSIS 以当前用户运行已验证的事务备份入口, 返回 removed 或首次删除前的 pendingVerification; 无运行时、占用或清理失败时抛错. #>
function Remove-PbiInstallationUserData([string]$Executable) {
    Assert-PbiCleanupApplication ([IO.Path]::GetDirectoryName($Executable)) (Join-Path $PSScriptRoot 'cleanup-manifest.json')
    $start = New-Object Diagnostics.ProcessStartInfo
    $start.FileName = $Executable
    $start.Arguments = '--uninstall-remove-user-data'
    $start.WorkingDirectory = [IO.Path]::GetDirectoryName($Executable)
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.RedirectStandardError = $true
    $start.StandardErrorEncoding = [Text.Encoding]::UTF8
    $process = [Diagnostics.Process]::Start($start)
    try {
        $detail = $process.StandardError.ReadToEnd().Trim()
        $process.WaitForExit()
        if ($process.ExitCode -eq 0) { return 'removed' }
        if ($process.ExitCode -eq 11 -and $detail -ceq 'EXECUTION_NEEDS_VERIFICATION') { return 'pendingVerification' }
        $failure = [InvalidOperationException]::new(('未能清理用户数据。请查看详情，或取消勾选后仅卸载程序。 ' + $detail).TrimEnd())
        if ($process.ExitCode -in @(3, 4, 130)) { $failure.Data['ExitCode'] = $process.ExitCode }
        throw $failure
    } finally { $process.Dispose() }
}

<#
.SYNOPSIS 安装、同版修复或升级时先备份并移除旧自有文件再写新包; 卸载仅清理自有文件, 普通失败恢复程序和系统适配.
.PARAMETER Operation Install 或 Uninstall.
.PARAMETER InstallRoot 只属于本产品且路径稳定的安装根目录.
.PARAMETER PayloadRoot Install 时由 NSIS 解包的载荷根, Uninstall 不使用.
.PARAMETER CreateDesktopShortcut Install 时创建桌面入口, 默认 true; false 只移除本安装拥有的入口, Uninstall 忽略此选择.
.PARAMETER CreateStartMenuShortcut Install 时创建开始菜单入口, 默认 true; Uninstall 始终核验并清理两处自有入口.
.PARAMETER RegistrationNonInteractive true 时外部工具登记不得申请 UAC, 权限不足返回前置错误.
.PARAMETER RemoveUserData 仅在交互式卸载明确选择后清理当前用户数据根, 未决回执保留全部数据并继续卸载, 其他清理失败时恢复程序和入口.
.PARAMETER CloseRunning 用户确认后关闭此安装的客户端并等待后台排空.
.PARAMETER Adapters 测试可注入身份、进程和系统适配; ApplyShell 接收捕获快照限定修改范围, 安装时接收载荷验证过的发布标签, 正式 CLI 不暴露此参数.
.OUTPUTS 动作和数字版本, 请求清理时另含 userData 结果, 安装身份文件记录完整发布标签; 并发、占用、身份错误、降级或事务失败时抛错. 不承诺断电原子性或用户数据回滚.
#>
function Invoke-PbiApplicationInstallation {
    [CmdletBinding()]
    param([ValidateSet('Install', 'Uninstall')][string]$Operation, [string]$InstallRoot, [string]$PayloadRoot, [hashtable]$Adapters,
        [bool]$CreateDesktopShortcut = $true, [bool]$CreateStartMenuShortcut = $true, [bool]$RegistrationNonInteractive = $false, [bool]$RemoveUserData = $false,
        [bool]$CloseRunning = $false)
    if ($CloseRunning -and $RegistrationNonInteractive) { throw '静默维护不能关闭运行中的客户端' }
    if ($RemoveUserData -and ($Operation -cne 'Uninstall' -or $RegistrationNonInteractive)) { throw '只能在交互式卸载中选择删除用户数据' }
    $backupParent = [IO.Path]::GetTempPath().TrimEnd('\')
    if ($null -eq $Adapters) {
        # 提升后执行清理程序时, 备份只从管理员可写的目录加载.
        $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
        try {
            $principal = [Security.Principal.WindowsPrincipal]::new($identity)
            if ($principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
                $backupParent = [Environment]::GetFolderPath('ProgramFiles')
            }
        } finally { $identity.Dispose() }
        $Adapters = Get-PbiInstallationAdapters
        $Adapters.RemoveUserData = ${function:Remove-PbiInstallationUserData}
    }
    foreach ($field in @('UserId', 'AssertIdle', 'CaptureShell', 'ApplyShell', 'RestoreShell', 'DeleteOwnedFile')) { if (!$Adapters.ContainsKey($field)) { throw '安装系统适配缺失' } }
    if ($RemoveUserData -and !$Adapters.ContainsKey('RemoveUserData')) { throw '卸载数据适配缺失' }
    $root = Resolve-PbiInstallPath $InstallRoot
    foreach ($special in @('UserProfile', 'DesktopDirectory', 'MyDocuments', 'LocalApplicationData', 'ApplicationData', 'ProgramFiles', 'ProgramFilesX86', 'Windows', 'System')) {
        $protected = [Environment]::GetFolderPath($special)
        if ($protected -and [string]::Equals($root, $protected.TrimEnd('\'), [StringComparison]::OrdinalIgnoreCase)) { throw '安装路径不能使用用户或系统根目录' }
    }
    $dataRoot = Join-Path ([Environment]::GetFolderPath('UserProfile')) '.pbi-utils'
    if ($root -ieq $dataRoot -or $root.StartsWith($dataRoot + '\', [StringComparison]::OrdinalIgnoreCase)) { throw '安装路径不能位于产品用户数据或协调目录' }
    $mutex = New-Object Threading.Mutex($false, (Get-PbiInstallationMutexName $root $Adapters.UserId))
    $acquired = $false; $leases = @{}; $backups = @{}; $newFiles = @{}; $deleted = @{}
    $backupRoot = $null; $keepBackup = $false; $mutationStarted = $false; $shellStarted = $false; $shellSnapshot = $null; $firstFailure = $null
    $owned = @{}; $desired = @{}; $allFiles = @{}
    try {
        try { $acquired = $mutex.WaitOne(0) } catch [Threading.AbandonedMutexException] { $acquired = $true }
        if (!$acquired) { throw '同目录的另一安装或卸载正在执行, 请稍后重试' }
        $payload = $null
        if ($Operation -ceq 'Install') { $payload = Read-PbiInstallPayload $PayloadRoot }
        $repairVersion = if ($null -ne $payload) { $payload.Version } else { $null }
        $state = Read-PbiInstallationState $root $Adapters.UserId $repairVersion
        if ($null -ne $state) { $owned = $state.Files }
        if ($Operation -ceq 'Uninstall' -and $null -eq $state) { throw '缺少当前产品安装身份, 拒绝卸载陌生目录' }
        if ($Operation -ceq 'Install') {
            if ($payload.Root.StartsWith($root + '\', [StringComparison]::OrdinalIgnoreCase) -or $root.StartsWith($payload.Root + '\', [StringComparison]::OrdinalIgnoreCase) -or $root -ieq $payload.Root) { throw '安装载荷与目标路径不能重叠' }
            if ($null -ne $state -and [Version]$payload.Version -lt [Version]$state.Version) { throw '拒绝降级安装, 当前版本高于安装包版本' }
            $desired = $payload.Files
        }
        foreach ($relative in @($owned.Keys) + @($desired.Keys) + @('maintenance/installation-state.json')) {
            $path = Join-PbiOwnedInstallPath $root $relative
            if (!$owned.ContainsKey($relative) -and ([IO.File]::Exists($path) -or [IO.Directory]::Exists($path))) { throw "新版本路径与未知文件冲突, 未覆盖: $relative" }
            # 保留文件/目录类型冲突的拒绝边界, 不在清旧后把旧文件路径变成目录而破坏失败恢复.
            $parent = [IO.Path]::GetDirectoryName($path)
            while ($parent -and $parent.StartsWith($root + '\', [StringComparison]::OrdinalIgnoreCase)) {
                if ([IO.File]::Exists($parent)) { throw "新版本目录与现有文件冲突, 未修改: $relative" }
                $parent = [IO.Path]::GetDirectoryName($parent)
            }
            $allFiles[$relative] = $path
        }
        & $Adapters.AssertIdle $root ($CloseRunning -and $null -ne $state) (!$RegistrationNonInteractive -and $null -ne $state)
        $sourceRoot = if ($null -ne $payload) { $payload.Root } else { '' }
        $shellSnapshot = & $Adapters.CaptureShell $root ($null -ne $state) $CreateDesktopShortcut $CreateStartMenuShortcut $sourceRoot $RegistrationNonInteractive
        # 入口先锁, 其他自有文件随后锁. 即使进程在首次检查后启动, 写租约也会明确失败.
        foreach ($relative in @($owned.Keys | Sort-Object @{ Expression = { if (Test-PbiInstallEntry $_) { 0 } else { 1 } } }, { $_ })) {
            $path = $allFiles[$relative]
            try { $leases[$relative] = [IO.File]::Open($path, [IO.FileMode]::Open, [IO.FileAccess]::ReadWrite, [IO.FileShare]::Delete) }
            catch { throw "安装文件被占用或无法锁定, 请关闭本软件后重试: $relative" }
            if ((Get-PbiLeaseHash $leases[$relative]) -cne $owned[$relative]) { throw "安装文件在预检后发生改变: $relative" }
        }
        & $Adapters.AssertIdle $root $false $false
        $backupRoot = Join-Path $backupParent ('pbi-utils-install-transaction-' + [Guid]::NewGuid().ToString('N'))
        $null = [IO.Directory]::CreateDirectory($backupRoot)
        foreach ($relative in $owned.Keys) {
            $backup = Join-PbiOwnedInstallPath $backupRoot $relative
            $null = [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($backup))
            $output = [IO.File]::Open($backup, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write, [IO.FileShare]::None)
            try { $leases[$relative].Position = 0; $leases[$relative].CopyTo($output); $output.Flush($true); $leases[$relative].Position = 0 }
            finally { $output.Dispose() }
            $backups[$relative] = $backup
        }
        $mutationStarted = $true
        if ($Operation -ceq 'Install') {
            # 完整备份后先移除全部旧自有文件, 包括同名文件及安装身份, 避免覆盖安装残留.
            # 旧入口优先移除; 移除期间入口只会处于独占锁定或不存在状态, 不开放半更新程序.
            foreach ($relative in @($owned.Keys | Sort-Object @{ Expression = { if (Test-PbiInstallEntry $_) { 0 } else { 1 } } }, { $_ })) {
                $null = Resolve-PbiInstallPath $allFiles[$relative]
                & $Adapters.DeleteOwnedFile $allFiles[$relative]
                $deleted[$relative] = $true
                # Windows 删除等待最后一个句柄关闭. 立即关闭旧租约, 后续只用 CreateNew 获取新文件身份.
                $leases[$relative].Dispose()
                $leases.Remove($relative)
            }
            $stateRelative = 'maintenance/installation-state.json'
            foreach ($relative in @(@($desired.Keys) + @($stateRelative) | Sort-Object @{ Expression = { if (Test-PbiInstallEntry $_) { 0 } else { 1 } } }, { $_ })) {
                if (!$leases.ContainsKey($relative)) {
                    $path = $allFiles[$relative]
                    $null = Resolve-PbiInstallPath $path
                    $null = [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($path))
                    $leases[$relative] = [IO.File]::Open($path, [IO.FileMode]::CreateNew, [IO.FileAccess]::ReadWrite, [IO.FileShare]::Delete)
                    if (!$owned.ContainsKey($relative)) { $newFiles[$relative] = $true }
                }
            }
            foreach ($relative in $desired.Keys) {
                Write-PbiLeasedFile $leases[$relative] (Join-PbiOwnedInstallPath $payload.Root $relative)
                if ((Get-PbiLeaseHash $leases[$relative]) -cne $desired[$relative]) { throw "安装写入后哈希不一致: $relative" }
            }
            $newState = @{ schemaVersion = 1; productId = 'pbi-utils-desktop'; userId = $Adapters.UserId; installRoot = $root; version = $payload.ReleaseTag; files = @($desired.Keys | Sort-Object | ForEach-Object { @{ file = $_; sha256 = $desired[$_] } }) }
            $stateSource = Join-Path $backupRoot 'new-state.json'
            [IO.File]::WriteAllText($stateSource, ($newState | ConvertTo-Json -Depth 8), (New-Object Text.UTF8Encoding($true)))
            Write-PbiLeasedFile $leases[$stateRelative] $stateSource
            $version = $payload.Version
        } else { $version = $state.Version }
        $shellStarted = $true
        $releaseTag = if ($null -ne $payload) { $payload.ReleaseTag } else { '' }
        & $Adapters.ApplyShell $root $version $Operation $shellSnapshot $releaseTag
        # 卸载仅删除有本次可靠备份的自有文件; 安装已在新载荷写入前完成旧文件移除.
        foreach ($relative in $owned.Keys) {
            if ($Operation -ceq 'Install') { continue }
            $null = Resolve-PbiInstallPath $allFiles[$relative]
            & $Adapters.DeleteOwnedFile $allFiles[$relative]
            $deleted[$relative] = $true
        }
        $result = @{ operation = $Operation; version = $version; installRoot = $root }
        if ($RemoveUserData) {
            # 最后执行不可逆的数据清理. 原入口仍锁定, 子进程从本轮同用户安装备份加载依赖.
            $cleanupEntry = Resolve-PbiInstallPath $backups['app/pbi-utils.exe']
            if ((Get-PbiInstallHash $cleanupEntry) -cne $owned['app/pbi-utils.exe']) { throw '数据清理程序备份校验失败' }
            $status = & $Adapters.RemoveUserData $cleanupEntry
            if ($status -isnot [string] -or $status -cnotin @('removed', 'pendingVerification')) { throw '卸载数据清理结果无效' }
            $result.userData = $status
        }
        return $result
    } catch {
        $primaryException = $_.Exception
        $primary = $_.Exception.Message
        $firstFailure = $primary
        $recoveryErrors = New-Object 'Collections.Generic.List[string]'
        if ($mutationStarted) {
            # 先重建并锁住缺失的旧入口, 再恢复其他文件; 所有入口租约仍保持到整个恢复结束.
            foreach ($relative in @($owned.Keys | Sort-Object @{ Expression = { if (Test-PbiInstallEntry $_) { 0 } else { 1 } } }, { $_ })) {
                try {
                    if ($Operation -ceq 'Uninstall' -and $deleted.ContainsKey($relative)) {
                        $leases[$relative].Dispose()
                        $leases.Remove($relative)
                    }
                    if (!$leases.ContainsKey($relative)) {
                        $null = Resolve-PbiInstallPath $allFiles[$relative]
                        $leases[$relative] = [IO.File]::Open($allFiles[$relative], [IO.FileMode]::CreateNew, [IO.FileAccess]::ReadWrite, [IO.FileShare]::Delete)
                    }
                    Write-PbiLeasedFile $leases[$relative] $backups[$relative]
                    if ((Get-PbiLeaseHash $leases[$relative]) -cne $owned[$relative]) { throw '恢复内容核验失败' }
                } catch { $recoveryErrors.Add("恢复文件失败 $relative : $($_.Exception.Message)") }
            }
            foreach ($relative in $newFiles.Keys) {
                try { [IO.File]::Delete($allFiles[$relative]) } catch { $recoveryErrors.Add("移除本轮文件失败 $relative : $($_.Exception.Message)") }
            }
            if ($shellStarted) { try { & $Adapters.RestoreShell $shellSnapshot } catch { $recoveryErrors.Add("恢复安装登记失败: $($_.Exception.Message)") } }
        }
        if ($recoveryErrors.Count) { $keepBackup = $true; throw ($primary + '; 恢复未完成, 备份保留于 ' + $backupRoot + '; ' + ($recoveryErrors -join '; ')) }
        throw $primaryException
    } finally {
        $cleanupErrors = New-Object 'Collections.Generic.List[string]'
        # 非入口先释放, 三个入口最后释放, 避免半更新的产品被启动.
        foreach ($relative in @($leases.Keys | Sort-Object @{ Expression = { if (Test-PbiInstallEntry $_) { 1 } else { 0 } } }, { $_ })) {
            try { $leases[$relative].Dispose() } catch { $cleanupErrors.Add("释放文件租约失败 $relative : $($_.Exception.Message)") }
        }
        try {
            if ($mutationStarted) { Remove-PbiEmptyInstallationDirectories $root @($allFiles.Keys) }
            if ($backupRoot -and !$keepBackup) {
                $absoluteBackup = Resolve-PbiInstallPath $backupRoot
                if ([IO.Path]::GetDirectoryName($absoluteBackup) -ine $backupParent -or [IO.Path]::GetFileName($absoluteBackup) -notmatch '^pbi-utils-install-transaction-[0-9a-f]{32}$') { throw '安装临时备份清理路径越界' }
                $null = @(Get-PbiInstallFiles $absoluteBackup)
                Remove-Item -LiteralPath $absoluteBackup -Recurse -Force -ErrorAction Stop
            }
        } catch {
            $cleanupErrors.Add('安装临时材料清理未完成: ' + $_.Exception.Message)
        } finally {
            try { if ($acquired) { $mutex.ReleaseMutex() } } catch { $cleanupErrors.Add('释放安装互斥锁失败: ' + $_.Exception.Message) }
            $mutex.Dispose()
        }
        if ($cleanupErrors.Count) {
            $cleanupError = $cleanupErrors -join '; '
            if ($null -ne $firstFailure) { [Console]::Error.WriteLine($cleanupError) }
            else { throw ('程序安装事务已完成, 但' + $cleanupError) }
        }
    }
}

Export-ModuleMember -Function Invoke-PbiApplicationInstallation, Get-PbiInstallationMutexName
