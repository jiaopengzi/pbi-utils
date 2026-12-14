# FilePath    : pbi-utils\scripts\tests\installer-application-tests.ps1
# Author      : jiaopengzi
# Blog        : https://jiaopengzi.com
# Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
# Description : 在隔离目录和内存系统适配中验证安装升级、降级拒绝、租约与失败回滚, 不修改真实注册表或快捷方式.

<# .SYNOPSIS 默认验证完整安装行为; 测试套件可分别验证原生入口参数和安装事务. #>
param([ValidateSet('All', 'EntryOptions', 'Transactions', 'Maintenance')][string]$Scenario = 'All')

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSScriptRoot '../installer/Installation.psm1') -Force
$sandbox = Join-Path ([IO.Path]::GetTempPath()) ('pbi-utils-installer-' + [Guid]::NewGuid().ToString('N'))
$null = New-Item -ItemType Directory -Path $sandbox
$environment = @{ Shell = 'original'; Fail = $false; Writes = 0; Idle = $true; Leased = $false; DeleteCount = 0; DeleteFailAfter = 0; RegistrationNonInteractive = $false
    ExpectedDeletes = 0; NewPayloadFile = ''; EntryRoot = ''; EntryChecks = 0; CorruptSource = ''; DataRemovalCount = 0; ExpectedDataRemovalDeletes = 0; DataRemovalReady = $false; DataRemovalFail = $false; PendingReceipt = $false }
$adapters = @{
    UserId = 'isolated-test-user'
    AssertIdle = { param($root) if (!$environment.Idle) { throw '请关闭正在运行的 pbi-utils' } }.GetNewClosure()
    CaptureShell = { param($root, $installed, $desktop, $startMenu, $payloadRoot, $nonInteractive) $environment.RegistrationNonInteractive = $nonInteractive; return $environment.Shell }.GetNewClosure()
    ApplyShell = { param($root, $version, $operation)
        if ($environment.ExpectedDeletes -gt 0 -and $environment.DeleteCount -ne $environment.ExpectedDeletes) { throw '旧版全部自有文件必须先移除再登记新版' }
        $environment.Writes++
        if ($operation -eq 'Install') {
            $stream = $null
            try { $stream = [IO.File]::OpenRead((Join-Path $root 'app/PbiUtils.Desktop.exe')) }
            catch [IO.IOException] { $environment.Leased = $true }
            finally { if ($null -ne $stream) { $stream.Dispose() } }
        }
        $environment.Shell = $operation + '/' + $version
        if ($environment.Fail) { throw 'injected shell failure' }
    }.GetNewClosure()
    RestoreShell = { param($snapshot) $environment.Shell = $snapshot }.GetNewClosure()
    DeleteOwnedFile = { param($path)
        $environment.DeleteCount++
        if ($environment.NewPayloadFile -and [IO.File]::Exists($environment.NewPayloadFile)) { throw '旧文件尚未清理完成时不得写入新版载荷' }
        if ($environment.EntryRoot) {
            foreach ($entryName in @('pbi-utils.exe', 'PbiUtils.Host.exe', 'PbiUtils.Desktop.exe')) {
                $entryStream = $null
                try {
                    $entryStream = [IO.File]::OpenRead((Join-Path $environment.EntryRoot $entryName))
                    throw '清理旧文件期间产品入口不得可读或启动'
                } catch [IO.IOException] { $environment.EntryChecks++ }
                finally { if ($null -ne $entryStream) { $entryStream.Dispose() } }
            }
        }
        if ($environment.DeleteFailAfter -gt 0 -and $environment.DeleteCount -eq $environment.DeleteFailAfter) { throw 'injected second deletion failure' }
        [IO.File]::Delete($path)
        if ($environment.CorruptSource -and $environment.DeleteCount -eq $environment.ExpectedDeletes) { [IO.File]::WriteAllText($environment.CorruptSource, 'injected payload corruption after old removal') }
    }.GetNewClosure()
    RemoveUserData = { param($executable)
        $environment.DataRemovalCount++
        $environment.DataRemovalReady = $environment.DeleteCount -eq $environment.ExpectedDataRemovalDeletes -and $environment.Shell -like 'Uninstall/*' -and
            [IO.File]::ReadAllText($executable) -ceq '1.0.0 pbi-utils exe'
        if ($environment.DataRemovalFail) { throw 'injected user data cleanup failure' }
        if ($environment.PendingReceipt) { return 'pendingVerification' }
        return 'removed'
    }.GetNewClosure()
}

<# .SYNOPSIS 断言行为结果, 参数为条件和说明, 不成立时抛错. #>
function Assert([bool]$Condition, [string]$Message) { if (!$Condition) { throw $Message } }
<# .SYNOPSIS 用系统 PowerShell 5.1 执行真实维护入口副本, 参数为入口路径、固定测试选项及操作, 返回退出码和输出; 仅使用隔离业务替身, 超时抛错. #>
function Invoke-EntryOptions([string]$Entry, [string]$Options, [string]$Operation = 'Install') {
    $start = New-Object Diagnostics.ProcessStartInfo
    $start.FileName = Join-Path $env:SystemRoot 'System32/WindowsPowerShell/v1.0/powershell.exe'
    $start.Arguments = '-NoProfile -NonInteractive -ExecutionPolicy Bypass -File "' + $Entry + '" -Operation ' + $Operation + ' -InstallRoot "' + $sandbox + '" ' + $Options
    $start.UseShellExecute = $false; $start.CreateNoWindow = $true
    $start.RedirectStandardOutput = $true; $start.RedirectStandardError = $true
    $start.EnvironmentVariables.Remove('PSModulePath')
    $process = [Diagnostics.Process]::Start($start)
    try {
        $output = $process.StandardOutput.ReadToEndAsync(); $errors = $process.StandardError.ReadToEndAsync()
        if (!$process.WaitForExit(20000)) { throw '隔离维护入口未及时结束' }
        return @{ ExitCode = $process.ExitCode; Output = $output.GetAwaiter().GetResult(); Error = $errors.GetAwaiter().GetResult() }
    } finally { $process.Dispose() }
}
<# .SYNOPSIS 创建带完整 hash 清单的隔离产品载荷, 参数为名称、数字版本、额外文件、部署模式、可选缺失许可路径及发布标签, 返回根目录, I/O 失败抛错. #>
function New-Payload([string]$Name, [string]$Version, [string]$Extra = 'old.dll', [string]$DeploymentMode = 'framework-dependent', [string]$OmitLicense = '', [string]$ReleaseTag = "v$Version") {
    $directory = Join-Path $sandbox $Name
    $null = New-Item -ItemType Directory -Path (Join-Path $directory 'app/web/branding') -Force
    [IO.File]::WriteAllText((Join-Path $directory 'app/web/branding/logo.svg'), '<svg xmlns="http://www.w3.org/2000/svg"></svg>')
    foreach ($name in @('pbi-utils', 'PbiUtils.Host', 'PbiUtils.Desktop')) {
        foreach ($suffix in @('exe', 'dll', 'deps.json', 'runtimeconfig.json')) { [IO.File]::WriteAllText((Join-Path $directory "app/$name.$suffix"), "$Version $name $suffix") }
    }
    [IO.File]::WriteAllText((Join-Path $directory 'app/web/index.html'), $Version)
    $null = [IO.Directory]::CreateDirectory((Join-Path $directory 'app/licenses'))
    foreach ($license in @('LICENSE', 'THIRD-PARTY-NOTICES.txt', 'licenses/manifest.json')) {
        if ($license -cne $OmitLicense) { [IO.File]::WriteAllText((Join-Path $directory "app/$license"), "$Version license fixture $license") }
    }
    $extraPath = Join-Path $directory "app/$Extra"
    $null = [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($extraPath))
    [IO.File]::WriteAllText($extraPath, $Version)
    [IO.File]::WriteAllText((Join-Path $directory 'uninstall.exe'), $Version)
    $files = @(Get-ChildItem -LiteralPath (Join-Path $directory 'app') -Recurse -File | ForEach-Object {
        @{ file = $_.FullName.Substring((Join-Path $directory 'app').Length + 1).Replace('\', '/'); sha256 = (Get-FileHash -LiteralPath $_.FullName).Hash }
    })
    @{ schemaVersion = 3; layout = 'shared'; runtime = 'win-x64'; scope = 'All'; configuration = 'Release'; deploymentMode = $DeploymentMode; version = $Version; releaseTag = $ReleaseTag; files = $files } |
        ConvertTo-Json -Depth 8 | Set-Content -LiteralPath (Join-Path $directory 'app/manifest.json') -Encoding UTF8
    return $directory
}
<# .SYNOPSIS 返回测试目录的相对路径及哈希快照, 参数为根目录, 枚举失败抛错. #>
function Snapshot([string]$Directory) {
    return (@(Get-ChildItem -LiteralPath $Directory -Recurse -File | Sort-Object FullName | ForEach-Object { $_.FullName.Substring($Directory.Length) + ':' + (Get-FileHash -LiteralPath $_.FullName).Hash }) -join '|')
}
<# .SYNOPSIS 确认动作拒绝并保留首因, 参数为操作和错误模式; 未抛错或原因不符时失败. #>
function Reject([scriptblock]$Action, [string]$Pattern) {
    $failure = $null
    try { & $Action } catch { $failure = $_ }
    Assert ($null -ne $failure -and $failure.Exception.Message -match $Pattern) "未按预期拒绝: $Pattern; $failure"
}

<# .SYNOPSIS 对系统 Windows PowerShell 原生 -File 调用验证安装参数的默认值、合法组合及拒绝行为; 断言失败时抛错. #>
function Test-EntryOptions {
    # 保留真实入口的 -File 参数绑定和转发, 只替换业务模块, 不访问任何产品注册表或快捷方式.
    $entryDirectory = Join-Path $sandbox 'entry-options'
    $null = [IO.Directory]::CreateDirectory($entryDirectory)
    $entry = Join-Path $entryDirectory 'Install-Application.ps1'
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot '../installer/Install-Application.ps1') -Destination $entry
    @'
# FilePath    : isolated/Installation.psm1
# Author      : jiaopengzi
# Blog        : https://jiaopengzi.com
# Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
# Description : 隔离维护入口测试替身, 只返回真实调用参数, 不执行安装.
<# .SYNOPSIS 返回入口传递的布尔选择, 参数与生产安装事务一致, 不修改系统或文件. #>
function Invoke-PbiApplicationInstallation {
    param($Operation, $InstallRoot, $PayloadRoot, [bool]$CreateDesktopShortcut = $true, [bool]$CreateStartMenuShortcut = $true, [bool]$RegistrationNonInteractive = $false, [bool]$RemoveUserData = $false, [bool]$CloseRunning = $false)
    if ($Operation -eq 'Uninstall' -and $RemoveUserData) { return @{ userData = 'pendingVerification' } }
    return @{ desktop = $CreateDesktopShortcut; startMenu = $CreateStartMenuShortcut; registrationNonInteractive = $RegistrationNonInteractive; removeUserData = $RemoveUserData; closeRunning = $CloseRunning }
}
Export-ModuleMember -Function Invoke-PbiApplicationInstallation
'@ | Set-Content -LiteralPath (Join-Path $entryDirectory 'Installation.psm1') -Encoding UTF8
    $entryResult = Invoke-EntryOptions $entry ''
    Assert ($entryResult.ExitCode -eq 0 -and !$entryResult.Error) 'Windows PowerShell 5.1 维护入口的默认参数必须成功'
    $choices = $entryResult.Output | ConvertFrom-Json
    Assert ($choices.desktop -eq $true -and $choices.startMenu -eq $true) '维护入口省略选项时必须默认选择两处入口'
    Assert ($choices.removeUserData -eq $false) '维护入口省略数据清理选项时必须默认保留数据'
    $pending = Invoke-EntryOptions $entry '-RemoveUserData 1' 'Uninstall'
    Assert ($pending.ExitCode -eq 11 -and ($pending.Output | ConvertFrom-Json).userData -ceq 'pendingVerification') '待核验时维护入口必须向向导区分仅卸载程序和数据清理成功'
    foreach ($desktop in @(0, 1)) {
        foreach ($startMenu in @(0, 1)) {
            $entryResult = Invoke-EntryOptions $entry ('-CreateDesktopShortcut ' + $desktop + ' -CreateStartMenuShortcut ' + $startMenu)
            Assert ($entryResult.ExitCode -eq 0 -and !$entryResult.Error) 'Windows PowerShell 5.1 原生入口必须接受四种 0/1 选项组合'
            $choices = $entryResult.Output | ConvertFrom-Json
            Assert ($choices.desktop -is [bool] -and $choices.startMenu -is [bool] -and $choices.desktop -eq [bool]$desktop -and $choices.startMenu -eq [bool]$startMenu) '维护入口必须将两个独立选项准确转换为布尔参数'
        }
    }
    foreach ($nonInteractive in @(0, 1)) {
        $entryResult = Invoke-EntryOptions $entry ('-RegistrationNonInteractive ' + $nonInteractive)
        Assert ($entryResult.ExitCode -eq 0 -and !$entryResult.Error) '登记静默选项必须跨 Windows PowerShell 原生参数边界传递'
        $choices = $entryResult.Output | ConvertFrom-Json
        Assert ($choices.registrationNonInteractive -is [bool] -and $choices.registrationNonInteractive -eq [bool]$nonInteractive) '登记静默标志必须保持真实布尔值'
    }
    foreach ($optionValue in @(0, 1)) {
        $entryResult = Invoke-EntryOptions $entry ('-RemoveUserData ' + $optionValue)
        Assert ($entryResult.ExitCode -eq 0 -and !$entryResult.Error) '数据清理选项必须跨 Windows PowerShell 原生参数边界传递'
        $choices = $entryResult.Output | ConvertFrom-Json
        Assert ($choices.removeUserData -is [bool] -and $choices.removeUserData -eq [bool]$optionValue) '数据清理选项必须保持真实布尔值'
    }
    $choices = (Invoke-EntryOptions $entry '-CloseRunning 1').Output | ConvertFrom-Json
    Assert ($choices.closeRunning -eq $true) '关闭确认须跨真实维护入口传递'
    foreach ($option in @('CreateDesktopShortcut', 'CreateStartMenuShortcut', 'RegistrationNonInteractive', 'RemoveUserData', 'CloseRunning')) {
        $entryResult = Invoke-EntryOptions $entry ('-' + $option + ' 2')
        Assert ($entryResult.ExitCode -ne 0 -and !$entryResult.Output -and $entryResult.Error) '非法创建选项必须在执行业务模块前被拒绝'
    }
    Write-Output 'PASS installer Windows PowerShell entry options'
}

<# .SYNOPSIS 编译指定路径的测试客户端供进程占用与安装互斥测试共用, 检查同名副本隔离和协作关闭, 失败抛错. #>
function Test-RunningClients([string]$Fixture) {
    $module = Get-Module -All InstallationShell | Select-Object -First 1
    $children = New-Object 'Collections.Generic.List[Diagnostics.Process]'
    $target = Join-Path $sandbox 'process-test'
    try {
        # 夹具仅在收到本进程的协作关闭事件后返回 73, 区分正常退出和被强制终止.
        $source = Join-Path $sandbox 'MaintenanceClient.cs'
        @'
using System;
using System.Diagnostics;
using System.Threading;
internal static class MaintenanceClient {
    // 参数为安装互斥锁名称时, 由独立进程持锁直到收到释放事件. 超时或抢锁失败均返回非零.
    private static int Main(string[] args) {
        if (args.Length == 1) {
            using (var mutex = new Mutex(false, args[0]))
            using (var release = EventWaitHandle.OpenExisting(args[0] + "-release")) {
                if (!mutex.WaitOne(0)) return 2;
                try {
                    Console.WriteLine("ready");
                    return release.WaitOne(TimeSpan.FromSeconds(20)) ? 0 : 1;
                } finally { mutex.ReleaseMutex(); }
            }
        }
        using (var close = new EventWaitHandle(false, EventResetMode.AutoReset,
            @"Global\pbi-utils-close-" + Process.GetCurrentProcess().Id)) {
            Console.WriteLine("ready");
            return close.WaitOne(TimeSpan.FromMinutes(1)) ? 73 : 1;
        }
    }
}
'@ | Set-Content -LiteralPath $source -Encoding UTF8
        $compiler = Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
        & $compiler /nologo /target:exe "/out:$fixture" $source
        Assert ($LASTEXITCODE -eq 0) '协作关闭测试程序编译失败'
        foreach ($root in @($target, ($target + '-other'))) {
            $app = [IO.Directory]::CreateDirectory((Join-Path $root 'app')).FullName
            $exe = Join-Path $app 'pbi-utils.exe'
            [IO.File]::Copy($fixture, $exe)
            $start = [Diagnostics.ProcessStartInfo]::new($exe)
            $start.CreateNoWindow = $true
            $start.UseShellExecute = $false
            $start.RedirectStandardInput = $true
            $start.RedirectStandardOutput = $true
            $child = [Diagnostics.Process]::Start($start)
            $children.Add($child)
            $ready = $child.StandardOutput.ReadLineAsync()
            Assert ($ready.Wait(10000) -and $ready.Result -ceq 'ready') '测试进程未开始监听维护关闭请求'
        }
        foreach ($prompt in @($false, $true)) {
            $code = 0
            try { & $module { param($root, $prompt) Assert-PbiInstallationIdle $root $false $prompt } $target $prompt }
            catch { $code = $_.Exception.Data['ExitCode'] }
            $expected = if ($prompt) { 10 } else { 3 }
            Assert ($code -eq $expected -and !$children[0].HasExited) '未确认或静默时应报告占用并保留进程'
        }
        & $module { param($root) Assert-PbiInstallationIdle $root $true $false } $target
        Assert ($children[0].HasExited -and $children[0].ExitCode -eq 73 -and !$children[1].HasExited) '确认后只能正常关闭本次安装的客户端'
        & $module { param($root) Assert-PbiInstallationIdle $root $false $false } $target
    } finally {
        foreach ($child in $children) {
            if (!$child.HasExited) { $child.StandardInput.Close(); if (!$child.WaitForExit(3000)) { $child.Kill(); $child.WaitForExit() } }
            $child.Dispose()
        }
    }
}

try {
    # 原生入口总由同一个系统解释器执行, 无需随两个安装事务宿主重复.
    if ($Scenario -in @('All', 'EntryOptions')) { Test-EntryOptions }
    if ($Scenario -eq 'EntryOptions') { return }
    $fixture = Join-Path $sandbox 'MaintenanceClient.exe'
    Test-RunningClients $fixture
    Write-Output 'PASS installer close confirmation and process ownership'
    $bundled = New-Payload 'payload-bundled' '1.0.0' -DeploymentMode 'self-contained'
    $manifest = Join-Path $sandbox 'cleanup-manifest.json'
    $app = Join-Path $bundled 'app'
    Copy-Item -LiteralPath (Join-Path $app 'manifest.json') -Destination $manifest
    $verifyCleanup = { & (Get-Module Installation) { param($app, $manifest) Assert-PbiCleanupApplication $app $manifest } $app $manifest }
    & $verifyCleanup
    $extra = Join-Path $app 'unexpected.dll'
    [IO.File]::WriteAllText($extra, 'test')
    Reject $verifyCleanup '内嵌清单'
    [IO.File]::Delete($extra)
    $entry = Join-Path $app 'pbi-utils.exe'
    $original = [IO.File]::ReadAllBytes($entry)
    [IO.File]::WriteAllText($entry, 'changed')
    Reject $verifyCleanup '内嵌清单'
    [IO.File]::WriteAllBytes($entry, $original)
    Write-Output 'PASS installer embedded cleanup manifest'
    if ($Scenario -eq 'Maintenance') { return }
    $bundledRoot = Join-Path $sandbox 'installed-bundled'
    $null = Invoke-PbiApplicationInstallation -Operation Install -PayloadRoot $bundled -InstallRoot $bundledRoot -Adapters $adapters -RegistrationNonInteractive $true
    Assert ($environment.RegistrationNonInteractive -eq $true) '静默安装必须将无 UAC 约束传入权威 Shell 快照'
    Assert ((Get-Content -LiteralPath (Join-Path $bundledRoot 'app/manifest.json') -Raw | ConvertFrom-Json).deploymentMode -ceq 'self-contained') '包含 .NET 的安装包必须能够安装实际载荷'
    $null = Invoke-PbiApplicationInstallation -Operation Uninstall -InstallRoot $bundledRoot -Adapters $adapters -RegistrationNonInteractive $true
    Assert ($environment.RegistrationNonInteractive -eq $true) '静默卸载必须将无 UAC 约束传入权威 Shell 快照'
    Assert ($environment.DataRemovalCount -eq 0) '静默卸载不能调用用户数据清理'
    Assert (!(Test-Path -LiteralPath $bundledRoot)) '包含 .NET 的安装包必须按自有清单完整卸载'

    Reject { Invoke-PbiApplicationInstallation -Operation Install -PayloadRoot $bundled -InstallRoot $bundledRoot -Adapters $adapters -RemoveUserData $true } '只能在交互式卸载'
    $null = Invoke-PbiApplicationInstallation -Operation Install -PayloadRoot $bundled -InstallRoot $bundledRoot -Adapters $adapters
    Reject { Invoke-PbiApplicationInstallation -Operation Uninstall -InstallRoot $bundledRoot -Adapters $adapters -RemoveUserData $true -RegistrationNonInteractive $true } '只能在交互式卸载'
    $bundledState = Get-Content -LiteralPath (Join-Path $bundledRoot 'maintenance/installation-state.json') -Raw | ConvertFrom-Json
    Assert ($bundledState.version -ceq 'v1.0.0') '正式安装身份必须完整记录 v 前缀'
    $before = Snapshot $bundledRoot
    $shellBefore = $environment.Shell
    $environment.ExpectedDataRemovalDeletes = @($bundledState.files).Count + 1
    $environment.DeleteCount = 0
    $environment.DeleteFailAfter = 2
    Reject { Invoke-PbiApplicationInstallation -Operation Uninstall -InstallRoot $bundledRoot -Adapters $adapters -RemoveUserData $true } 'injected second deletion failure'
    Assert ($environment.DataRemovalCount -eq 0) '程序文件清理失败时不得调用不可逆的数据删除'
    $environment.DeleteFailAfter = 0
    $environment.DeleteCount = 0
    $environment.DataRemovalFail = $true
    Reject { Invoke-PbiApplicationInstallation -Operation Uninstall -InstallRoot $bundledRoot -Adapters $adapters -RemoveUserData $true } 'injected user data cleanup failure'
    Assert ((Snapshot $bundledRoot) -ceq $before -and $environment.Shell -ceq $shellBefore) '数据清理失败必须完整恢复安装文件和系统适配'
    $environment.DataRemovalFail = $false
    $environment.DeleteCount = 0
    $clean = Invoke-PbiApplicationInstallation -Operation Uninstall -InstallRoot $bundledRoot -Adapters $adapters -RemoveUserData $true
    Assert ($clean.userData -ceq 'removed') '清理成功必须与待核验保留数据区分'
    Assert ($environment.DataRemovalCount -eq 2 -and $environment.DataRemovalReady -and !(Test-Path -LiteralPath $bundledRoot)) '明确同意后只能在程序文件和入口完成清理时调用已核验的备份入口'
    $null = Invoke-PbiApplicationInstallation -Operation Install -PayloadRoot $bundled -InstallRoot $bundledRoot -Adapters $adapters
    $environment.PendingReceipt = $true
    $environment.DeleteCount = 0
    $partial = Invoke-PbiApplicationInstallation -Operation Uninstall -InstallRoot $bundledRoot -Adapters $adapters -RemoveUserData $true
    Assert ($partial.userData -ceq 'pendingVerification' -and $environment.DataRemovalReady) '未决回执必须报告仅保留数据的结果'
    Assert (!(Test-Path -LiteralPath $bundledRoot) -and $environment.Shell -like 'Uninstall/*') '待核验不能恢复已卸载的程序和系统入口'
    $environment.PendingReceipt = $false
    $invalidMode = New-Payload 'payload-invalid-mode' '1.0.0' -DeploymentMode 'unknown'
    Reject { Invoke-PbiApplicationInstallation -Operation Install -PayloadRoot $invalidMode -InstallRoot $bundledRoot -Adapters $adapters } '发布清单'
    Assert (!(Test-Path -LiteralPath $bundledRoot)) '未知部署模式必须在修改文件前拒绝'
    $badRelease = New-Payload 'payload-invalid-release' '1.0.0'
    $badReleaseManifest = Join-Path $badRelease 'app/manifest.json'
    $writesBefore = $environment.Writes
    foreach ($tag in @('v1.0.1-rc3', 'v1.0.0-rc0', 'v1.0.0-rc2147483648', $null)) {
        $badManifest = Get-Content -LiteralPath $badReleaseManifest -Raw | ConvertFrom-Json
        if ($null -eq $tag) { $badManifest.PSObject.Properties.Remove('releaseTag') } else { $badManifest.releaseTag = $tag }
        $badManifest | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $badReleaseManifest -Encoding UTF8
        Reject { Invoke-PbiApplicationInstallation -Operation Install -PayloadRoot $badRelease -InstallRoot $bundledRoot -Adapters $adapters } '发布标签无效'
        Assert (!(Test-Path -LiteralPath $bundledRoot) -and $environment.Writes -eq $writesBefore) '非法或缺失的发布标签须在安装文件和系统入口写入前拒绝'
    }
    foreach ($license in @('LICENSE', 'THIRD-PARTY-NOTICES.txt', 'licenses/manifest.json')) {
        $missing = New-Payload ('payload-missing-' + $license.Replace('/', '-')) '1.0.0' -OmitLicense $license
        $writesBefore = $environment.Writes
        Reject { Invoke-PbiApplicationInstallation -Operation Install -PayloadRoot $missing -InstallRoot $bundledRoot -Adapters $adapters } ('必需文件缺失: app/' + [Regex]::Escape($license))
        Assert (!(Test-Path -LiteralPath $bundledRoot) -and $environment.Writes -eq $writesBefore) '许可未列入有效文件清单时须在安装文件和系统入口写入前拒绝'
    }
    $first = New-Payload 'payload-one' '1.0.0'
    $next = New-Payload 'payload-two' '1.1.0' 'new.dll' -ReleaseTag 'v1.1.0-rc3'
    $destination = Join-Path $sandbox 'installed'
    $null = Invoke-PbiApplicationInstallation -Operation Install -PayloadRoot $first -InstallRoot $destination -Adapters $adapters
    Assert $environment.Leased '注册与快捷方式更新前, 产品入口必须始终被禁止打开'
    $statePath = Join-Path $destination 'maintenance/installation-state.json'
    $state = Get-Content -LiteralPath $statePath -Raw | ConvertFrom-Json
    Assert (@(Get-ChildItem -LiteralPath (Join-Path $destination 'maintenance') -Force).Count -eq 1 -and
        !@($state.files | Where-Object { $_.file -like 'maintenance/*' }).Count) '仅保留安装身份, 不登记临时维护文件'
    Assert ($state.productId -ceq 'pbi-utils-desktop' -and $state.version -ceq 'v1.0.0') '必须记录当前安装身份及完整正式版标签'
    foreach ($license in @('LICENSE', 'THIRD-PARTY-NOTICES.txt', 'licenses/manifest.json')) {
        Assert ([IO.File]::ReadAllText((Join-Path $destination "app/$license")) -ceq "1.0.0 license fixture $license") '安装后许可原文必须可从应用目录读取'
        Assert (@($state.files | Where-Object { $_.file -ceq "app/$license" }).Count -eq 1) '安装身份必须记录许可文件以覆盖修复、回滚和卸载'
    }
    [IO.File]::WriteAllText((Join-Path $destination 'personal.txt'), 'preserve unknown user file')
    # 模拟已经分发的安装身份, 后续升级应读取原数字版本并写入新包的完整标签.
    $state.version = '1.0.0'
    # 只有旧清单登记的脚本可移除, 相邻用户文件必须保留.
    $priorScript = Join-Path $destination 'maintenance/Installation.psm1'
    $personal = Join-Path $destination 'maintenance/personal.ps1'
    [IO.File]::WriteAllText($priorScript, 'owned')
    [IO.File]::WriteAllText($personal, 'private')
    $state.files += @{ file = 'maintenance/Installation.psm1'; sha256 = (Get-FileHash -LiteralPath $priorScript).Hash }
    $state | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $statePath -Encoding UTF8
    $environment.DeleteCount = 0; $environment.ExpectedDeletes = @($state.files).Count + 1
    $environment.NewPayloadFile = Join-Path $destination 'app/new.dll'
    $environment.EntryRoot = Join-Path $destination 'app'
    $null = Invoke-PbiApplicationInstallation -Operation Install -PayloadRoot $next -InstallRoot $destination -Adapters $adapters
    Assert ($environment.DeleteCount -eq $environment.ExpectedDeletes) '升级必须在写新版前移除所有旧自有文件, 包括同名文件和安装状态'
    Assert ($environment.EntryChecks -eq 3 * $environment.ExpectedDeletes) '整个旧文件移除阶段的三个产品入口必须锁定或不存在'
    $state = Get-Content -LiteralPath $statePath -Raw | ConvertFrom-Json
    Assert (![IO.File]::Exists($priorScript) -and [IO.File]::ReadAllText($personal) -ceq 'private') '升级只应移除已登记的维护脚本'
    Assert ($state.version -ceq 'v1.1.0-rc3') '升级后安装身份必须精确记录预发布标签及轮次'
    $environment.ExpectedDeletes = 0; $environment.NewPayloadFile = ''; $environment.EntryRoot = ''
    [IO.File]::WriteAllText((Join-Path $destination 'app/PbiUtils.Host.dll'), 'damaged own product file')
    [IO.File]::Delete((Join-Path $destination 'app/new.dll'))
    $null = Invoke-PbiApplicationInstallation -Operation Install -PayloadRoot $next -InstallRoot $destination -Adapters $adapters
    Assert ((Get-Content -LiteralPath (Join-Path $destination 'app/PbiUtils.Host.dll') -Raw) -eq '1.1.0 PbiUtils.Host dll' -and (Test-Path -LiteralPath (Join-Path $destination 'app/new.dll'))) '同版修复必须恢复已损坏或缺失的自有程序文件'
    Assert ((Get-Content -LiteralPath $statePath -Raw | ConvertFrom-Json).version -ceq 'v1.1.0-rc3') '同版修复后必须保留完整预发布标签'
    Assert (!(Test-Path -LiteralPath (Join-Path $destination 'app/old.dll')) -and (Test-Path -LiteralPath (Join-Path $destination 'app/new.dll'))) '升级只删除旧版自有过期文件'
    Assert ((Get-Content -LiteralPath (Join-Path $destination 'personal.txt') -Raw) -eq 'preserve unknown user file') '升级应保留未知文件'
    $before = Snapshot $destination
    Reject { Invoke-PbiApplicationInstallation -Operation Install -PayloadRoot $first -InstallRoot $destination -Adapters $adapters } '降级'
    Assert ((Snapshot $destination) -ceq $before) '降级拒绝不得修改文件'
    $null = Invoke-PbiApplicationInstallation -Operation Install -PayloadRoot $next -InstallRoot $destination -Adapters $adapters

    $third = New-Payload 'payload-three' '1.2.0' 'third.dll'
    $before = Snapshot $destination
    $shellBefore = $environment.Shell
    $writesBefore = $environment.Writes
    $typeConflict = New-Payload 'payload-file-directory-conflict' '1.2.0' 'new.dll/child.dll'
    $deletesBefore = $environment.DeleteCount
    Reject { Invoke-PbiApplicationInstallation -Operation Install -PayloadRoot $typeConflict -InstallRoot $destination -Adapters $adapters } '目录与现有文件冲突'
    Assert ((Snapshot $destination) -ceq $before -and $environment.DeleteCount -eq $deletesBefore) '旧文件变目录的类型冲突必须在移除旧包之前拒绝'
    $environment.DeleteCount = 0; $environment.DeleteFailAfter = 2
    Reject { Invoke-PbiApplicationInstallation -Operation Install -PayloadRoot $third -InstallRoot $destination -Adapters $adapters } 'injected second deletion failure'
    $environment.DeleteFailAfter = 0
    Assert ((Snapshot $destination) -ceq $before -and $environment.Writes -eq $writesBefore) '升级部分移除旧文件后失败必须完整恢复旧包, 不得写入系统登记'

    $currentState = Get-Content -LiteralPath (Join-Path $destination 'maintenance/installation-state.json') -Raw | ConvertFrom-Json
    $environment.DeleteCount = 0; $environment.ExpectedDeletes = @($currentState.files).Count + 1
    $environment.CorruptSource = Join-Path $third 'app/third.dll'
    $sourceBytes = [IO.File]::ReadAllBytes($environment.CorruptSource)
    try { Reject { Invoke-PbiApplicationInstallation -Operation Install -PayloadRoot $third -InstallRoot $destination -Adapters $adapters } '安装写入后哈希不一致' }
    finally {
        [IO.File]::WriteAllBytes($environment.CorruptSource, $sourceBytes)
        $environment.CorruptSource = ''; $environment.ExpectedDeletes = 0
    }
    Assert ((Snapshot $destination) -ceq $before -and $environment.Writes -eq $writesBefore -and $environment.Shell -ceq $shellBefore) '旧包全清后新版写入失败必须恢复旧版及状态并移除本轮新增文件'

    $environment.Fail = $true
    Reject { Invoke-PbiApplicationInstallation -Operation Install -PayloadRoot $third -InstallRoot $destination -Adapters $adapters } 'injected shell failure'
    $environment.Fail = $false
    Assert ((Snapshot $destination) -ceq $before -and $environment.Shell -ceq $shellBefore) '失败必须恢复程序、维护状态与系统适配'

    $lease = [IO.File]::Open((Join-Path $destination 'app/PbiUtils.Host.dll'), 'Open', 'Read', 'Read')
    try { Reject { Invoke-PbiApplicationInstallation -Operation Install -PayloadRoot $third -InstallRoot $destination -Adapters $adapters } '占用|关闭|锁定' }
    finally { $lease.Dispose() }
    Assert ((Snapshot $destination) -ceq $before) '文件占用拒绝必须保留原产物'
    $environment.Idle = $false
    Reject { Invoke-PbiApplicationInstallation -Operation Uninstall -InstallRoot $destination -Adapters $adapters } '关闭'
    $environment.Idle = $true

    $unknown = Join-Path $sandbox 'unknown'
    $null = New-Item -ItemType Directory -Path $unknown
    [IO.File]::WriteAllText((Join-Path $unknown 'keep.txt'), 'unknown')
    Reject { Invoke-PbiApplicationInstallation -Operation Install -PayloadRoot $first -InstallRoot $unknown -Adapters $adapters } '陌生|身份'
    Assert ((Get-Content -LiteralPath (Join-Path $unknown 'keep.txt') -Raw) -eq 'unknown') '不能清空陌生目录'

    $bad = New-Payload 'payload-traversal' '2.0.0'
    $manifestPath = Join-Path $bad 'app/manifest.json'
    $manifest = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json
    $manifest.files[0].file = '../outside.dll'
    $manifest | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $manifestPath -Encoding UTF8
    Reject { Invoke-PbiApplicationInstallation -Operation Install -PayloadRoot $bad -InstallRoot $destination -Adapters $adapters } '路径'

    [IO.File]::WriteAllText((Join-Path $destination 'app/third.dll'), 'unknown file must survive')
    Reject { Invoke-PbiApplicationInstallation -Operation Install -PayloadRoot $third -InstallRoot $destination -Adapters $adapters } '未知文件冲突'
    [IO.File]::Delete((Join-Path $destination 'app/third.dll'))
    $stateBytes = [IO.File]::ReadAllBytes($statePath)
    $foreign = Get-Content -LiteralPath $statePath -Raw -Encoding UTF8 | ConvertFrom-Json
    $foreign.userId = 'another-user'
    $foreign | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $statePath -Encoding UTF8
    try { Reject { Invoke-PbiApplicationInstallation -Operation Uninstall -InstallRoot $destination -Adapters $adapters } '安装身份无效' }
    finally { [IO.File]::WriteAllBytes($statePath, $stateBytes) }

    $linked = New-Payload 'payload-link' '2.0.0'
    $null = [IO.Directory]::CreateDirectory((Join-Path $linked 'maintenance'))
    $stray = Join-Path $linked 'maintenance/Installation.psm1'
    [IO.File]::WriteAllText($stray, 'not part of the app')
    Reject { Invoke-PbiApplicationInstallation -Operation Install -PayloadRoot $linked -InstallRoot $destination -Adapters $adapters } '范围外文件'
    [IO.File]::Delete($stray)
    $link = Join-Path $linked 'maintenance/link'
    $null = New-Item -ItemType Junction -Path $link -Target $unknown
    try { Reject { Invoke-PbiApplicationInstallation -Operation Install -PayloadRoot $linked -InstallRoot $destination -Adapters $adapters } '链接|重解析' }
    finally { [IO.Directory]::Delete($link) }

    $danglingTarget = Join-Path $sandbox 'dangling-target'
    $danglingRoot = Join-Path $sandbox 'dangling-root'
    $null = [IO.Directory]::CreateDirectory($danglingTarget)
    $null = New-Item -ItemType Junction -Path $danglingRoot -Target $danglingTarget
    [IO.Directory]::Delete($danglingTarget)
    try { Reject { Invoke-PbiApplicationInstallation -Operation Install -PayloadRoot $first -InstallRoot $danglingRoot -Adapters $adapters } '链接|重解析' }
    finally { [IO.Directory]::Delete($danglingRoot) }

    $mutexName = Get-PbiInstallationMutexName $destination $adapters.UserId
    # 直接复用已编译的隔离进程, 在持有真实互斥锁后才发就绪信号, 不依赖第二个脚本宿主启动或文件轮询.
    $start = [Diagnostics.ProcessStartInfo]::new($fixture, $mutexName)
    $start.CreateNoWindow = $true
    $start.UseShellExecute = $false
    $start.RedirectStandardOutput = $true
    $release = [Threading.EventWaitHandle]::new($false, [Threading.EventResetMode]::AutoReset, "$mutexName-release")
    try {
        $child = [Diagnostics.Process]::Start($start)
        try {
            $ready = $child.StandardOutput.ReadLineAsync()
            Assert ($ready.Wait(5000) -and $ready.Result -ceq 'ready') '隔离进程必须成功持有安装互斥锁'
            Reject { Invoke-PbiApplicationInstallation -Operation Install -PayloadRoot $third -InstallRoot $destination -Adapters $adapters } '另一安装|稍后重试'
        } finally {
            $null = $release.Set()
            try { Assert ($child.WaitForExit(5000) -and $child.ExitCode -eq 0) '隔离互斥锁进程未正常排空' }
            finally { $child.Dispose() }
        }
    } finally { $release.Dispose() }

    $environment.Fail = $true
    Reject { Invoke-PbiApplicationInstallation -Operation Uninstall -InstallRoot $destination -Adapters $adapters } 'injected shell failure'
    $environment.Fail = $false
    Assert ((Snapshot $destination) -ceq $before) '卸载失败必须保留完整旧安装'
    $shellBefore = $environment.Shell
    $environment.DeleteCount = 0; $environment.DeleteFailAfter = 2
    Reject { Invoke-PbiApplicationInstallation -Operation Uninstall -InstallRoot $destination -Adapters $adapters } 'injected second deletion failure'
    $environment.DeleteFailAfter = 0
    Assert ((Snapshot $destination) -ceq $before -and $environment.Shell -ceq $shellBefore) '已删除部分旧文件后的失败必须重建文件并恢复系统适配'
    $null = Invoke-PbiApplicationInstallation -Operation Uninstall -InstallRoot $destination -Adapters $adapters
    Assert (@(Get-ChildItem -LiteralPath $destination -Recurse -File).Count -eq 2 -and [IO.File]::ReadAllText($personal) -ceq 'private' -and (Test-Path -LiteralPath (Join-Path $destination 'personal.txt'))) '卸载只移除自有文件并保留未知文件'
    Assert ($environment.DataRemovalCount -eq 3) '默认交互式卸载不能调用用户数据清理'
    Write-Output 'PASS installer application transactions, upgrades, rollback, ownership and leases'
}
finally {
    $absolute = [IO.Path]::GetFullPath($sandbox)
    $temporary = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\') + '\'
    if (!$absolute.StartsWith($temporary, [StringComparison]::OrdinalIgnoreCase) -or [IO.Path]::GetFileName($absolute) -notmatch '^pbi-utils-installer-[0-9a-f]{32}$') { throw '安装测试清理路径越界' }
    if ([IO.Directory]::Exists($absolute)) { Remove-Item -LiteralPath $absolute -Recurse -Force }
}
