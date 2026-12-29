# FilePath    : pbi-utils\scripts\VerificationGate.ps1
# Author      : jiaopengzi
# Blog        : https://jiaopengzi.com
# Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
# Description : 编排验证通道与构建交付, 在所属命令模块内协调失败、取消和排空.

# 门禁阶段的规范顺序; 并行阶段同时失败时按此顺序报告首个失败, 与串行门禁结论一致.
$script:GateStages = @('checkC#', 'testC#', 'buildC#', 'checkVue', 'testVue', 'buildVue', 'package', 'registerExternalTool')
# 并行通道与调度优先级: 关键路径测试与轻量 Vue 检查保持正常优先级; CPU 消耗大且有余量的 C# 格式与分析检查让出 CPU.
$script:GateLanes = [ordered]@{ 'checkC#' = 'BelowNormal'; 'testC#' = 'Normal'; 'checkVue' = 'Normal'; 'testVue' = 'Normal' }
# 仅本机按可用逻辑处理器决定门禁并行度, CI/CD 始终逐个执行.
$script:ParallelGateMinProcessors = 16
# 当前主流程正在执行的门禁; 原生命令据此在失败后不再启动, 并登记在途命令供快速失败终止.
$script:ActiveGate = $null

<#
.SYNOPSIS 返回门禁阶段在规范顺序中的位置, 未登记的动作按 C# 构建阶段排序.
.PARAMETER Action 阶段或动作名称.
.OUTPUTS 用于在多个失败中选择首个阶段的非负整数.
#>
function Get-PbiGateStageOrder([string]$Action) {
    $index = [Array]::IndexOf($script:GateStages, $Action)
    if ($index -lt 0) { return [Array]::IndexOf($script:GateStages, 'buildC#') }
    return $index
}

<#
.SYNOPSIS 严格解析内部并行通道参数; 结果文件必须是本轮门禁私有临时目录中的新文件.
.PARAMETER Arguments lane.ps1 收到的原始参数数组.
.OUTPUTS 含 Lane、Result 及 C# 通道所需 Scope/Configuration 的选项; 参数无效返回 2.
#>
function ConvertTo-PbiLaneOptions([object[]]$Arguments) {
    $options = @{}
    for ($i = 0; $i -lt $Arguments.Count; $i++) {
        $token = [string]$Arguments[$i]
        if ($token -cnotmatch '^-(Lane|Result|Scope|Configuration)$') { Stop-Pbi 2 '内部并行通道参数无效' }
        $key = $Matches[1]
        if ($options.ContainsKey($key)) { Stop-Pbi 2 '参数不可重复' }
        $i++
        if ($i -ge $Arguments.Count -or [string]$Arguments[$i] -match '^-') { Stop-Pbi 2 '参数缺少值' }
        $options[$key] = [string]$Arguments[$i]
    }
    if (!$options.ContainsKey('Lane') -or @($script:GateLanes.Keys) -cnotcontains $options.Lane) { Stop-Pbi 2 '未知或缺少并行通道' }
    $csharp = $options.Lane.EndsWith('C#', [StringComparison]::Ordinal)
    if ($csharp -ne $options.ContainsKey('Scope') -or ($csharp -and $options.Scope -cnotin @('Core', 'All'))) { Stop-Pbi 2 '并行通道范围参数无效' }
    if (($options.Lane -ceq 'testC#') -ne $options.ContainsKey('Configuration') -or ($options.ContainsKey('Configuration') -and $options.Configuration -cnotin @('Debug', 'Release'))) {
        Stop-Pbi 2 '并行通道配置参数无效'
    }
    $result = if ($options.ContainsKey('Result')) { $options.Result } else { '' }
    if (!$result -or ![IO.Path]::IsPathFullyQualified($result)) { Stop-Pbi 2 '并行通道结果路径无效' }
    $full = [IO.Path]::GetFullPath($result)
    $directory = [IO.Path]::GetDirectoryName($full)
    $temporary = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd([IO.Path]::DirectorySeparatorChar)
    if ([IO.Path]::GetFileName($full) -cnotmatch '^[0-9a-f]{32}\.json$' -or [IO.Path]::GetFileName($directory) -cnotmatch '^pbi-utils-gate-[0-9a-f]{32}$' -or
        ![string]::Equals([IO.Path]::GetDirectoryName($directory), $temporary, [StringComparison]::OrdinalIgnoreCase) -or
        ![IO.Directory]::Exists($directory) -or [IO.File]::Exists($full)) { Stop-Pbi 2 '并行通道结果路径无效' }
    $options.Result = $full
    return $options
}

<#
.SYNOPSIS 把并行通道的退出码、失败阶段和原因写入私有结果文件, 供主流程报告首个失败.
.PARAMETER Path 已通过校验的结果文件路径.
.PARAMETER Code 通道最终退出码.
.PARAMETER Action 失败阶段或通道名称.
.PARAMETER Message 失败原因; 成功时为空.
.NOTES 只使用 .NET 写入, 取消后的错误边界中也可执行; 写入失败只写诊断, 主流程按缺失结果判定失败.
#>
function Write-PbiLaneResult([string]$Path, [int]$Code, [string]$Action, [string]$Message) {
    try {
        $json = '{"code":' + $Code + ',"action":"' + [Text.Json.JsonEncodedText]::Encode($Action).ToString() + '","message":"' + [Text.Json.JsonEncodedText]::Encode($Message).ToString() + '"}'
        [IO.File]::WriteAllText($Path, $json, [Text.UTF8Encoding]::new($false))
    }
    catch { [Console]::Error.WriteLine($script:LinePrefix + '并行通道结果写入失败: ' + $_.Exception.Message) }
}

<#
.SYNOPSIS 在当前进程执行一个并行通道的固定阶段, 由 lane.ps1 子进程调用.
.PARAMETER Lane 允许列表中的通道名称.
.PARAMETER Options 子进程入口解析出的 Scope 与 Configuration.
.NOTES 测试通道声明 lint 已由独立的 checkVue 负责, 只运行 Vitest; 失败保留动作退出码.
#>
function Invoke-PbiGateLaneBody([string]$Lane, [hashtable]$Options) {
    switch -CaseSensitive ($Lane) {
        'checkC#' { Invoke-PbiAction 'checkC#' @{ Scope = $Options.Scope } }
        'testC#' { Invoke-PbiAction 'testC#' @{ Scope = $Options.Scope; Configuration = $Options.Configuration } }
        'checkVue' { Invoke-PbiAction 'checkVue' @{} }
        'testVue' {
            $savedFrontend = $script:FrontendValidation
            $script:FrontendValidation = @{ Fingerprint = $null; SeparateLint = $true }
            try { Invoke-PbiAction 'testVue' @{} }
            finally { $script:FrontendValidation = $savedFrontend }
        }
        default { Stop-Pbi 2 '未知并行通道' }
    }
}

<#
.SYNOPSIS 识别 CI 环境, 供门禁、发布、依赖恢复和编译测试共同决定调度方式.
.OUTPUTS CI 或 GITHUB_ACTIONS 任一启用时返回 true. 空白、0 和 false 视为未启用.
#>
function Test-PbiCiEnvironment {
    foreach ($flag in $env:CI, $env:GITHUB_ACTIONS) {
        if (![string]::IsNullOrWhiteSpace($flag) -and $flag.Trim() -notin @('0', 'false')) { return $true }
    }
    return $false
}

<#
.SYNOPSIS 仅在本机按可用逻辑处理器决定门禁是否并行, 包含亲和性与作业限制.
.OUTPUTS 本机达到并行阈值时返回 true. CI/CD 不受运行器核数影响.
#>
function Test-PbiParallelGate {
    return !(Test-PbiCiEnvironment) -and [Environment]::ProcessorCount -ge $script:ParallelGateMinProcessors
}

<#
.SYNOPSIS 创建本轮并行门禁上下文和私有结果目录, 不启动任何通道.
.PARAMETER Options verifyAndBuild 已规范化的 Scope 与 Configuration.
.OUTPUTS 门禁上下文, Parallel 记录本轮是否并行; 临时目录创建失败直接抛出.
.NOTES State 由主流程与看护 runspace 共享: Lanes 为已启动通道进程与结果路径, Trigger 为首个失败来源, Terminated 为被快速失败终止的通道,
       Draining 表示按取消排空, Stopping 通知看护退出; Lock 串行终止与排空的决定. Watchdog 在首个真实通道启动时创建.
#>
function New-PbiVerificationGate([hashtable]$Options) {
    $parallel = Test-PbiParallelGate
    $directory = Join-Path ([IO.Path]::GetTempPath()) ('pbi-utils-gate-' + [Guid]::NewGuid().ToString('N'))
    $null = [IO.Directory]::CreateDirectory($directory)
    $state = [hashtable]::Synchronized(@{
            Lanes      = [Collections.Concurrent.ConcurrentQueue[object]]::new()
            Terminated = [Collections.Concurrent.ConcurrentDictionary[string, bool]]::new([StringComparer]::Ordinal)
            Lock       = [object]::new()
            Trigger    = $null
            Draining   = $false
            Stopping   = $false
        })
    return [pscustomobject]@{ Options = $Options; Directory = $directory; Lanes = [Collections.Generic.List[object]]::new(); FrontendFingerprint = $null; Parallel = $parallel; State = $state; Watchdog = $null }
}

<#
.SYNOPSIS 启动继承当前控制台的并行通道子进程; 子进程每行输出带阶段前缀, 结果写入门禁私有目录.
.PARAMETER Gate 当前并行门禁上下文.
.PARAMETER Name 允许列表中的通道名称.
.OUTPUTS 已加入门禁的通道记录; 进程无法启动时抛出带阶段名的错误.
.NOTES 进程启动后登记到看护状态; 首个真实通道启动时加载看护模块并启动看护 runspace, 进程内同步替身不启动看护.
#>
function Start-PbiGateLane([pscustomobject]$Gate, [string]$Name) {
    # 看护模块先于首个通道进程加载, 任何真实通道启动后终止函数均已可用.
    if ($Gate.State.Lanes.IsEmpty) { Import-Module (Join-Path $PSScriptRoot 'GateWatchdog.psm1') -Force }
    $result = Join-Path $Gate.Directory ([Guid]::NewGuid().ToString('N') + '.json')
    $start = [Diagnostics.ProcessStartInfo]::new((Join-Path $PSHOME 'pwsh.exe'))
    $start.UseShellExecute = $false
    $start.WorkingDirectory = $script:Root
    foreach ($argument in @('-NoProfile', '-NonInteractive', '-File', (Join-Path $PSScriptRoot 'lane.ps1'), '-Lane', $Name, '-Result', $result)) { $start.ArgumentList.Add($argument) }
    if ($Name.EndsWith('C#', [StringComparison]::Ordinal)) { $start.ArgumentList.Add('-Scope'); $start.ArgumentList.Add($Gate.Options.Scope) }
    if ($Name -ceq 'testC#') { $start.ArgumentList.Add('-Configuration'); $start.ArgumentList.Add($Gate.Options.Configuration) }
    try { $process = [Diagnostics.Process]::Start($start) }
    catch {
        $_.Exception.Data['Action'] = $Name
        throw
    }
    $lane = [pscustomobject]@{ Name = $Name; Process = $process; Result = $result; Completed = $false; Terminated = $false; ExitCode = $null; Action = $Name; Message = ''; Elapsed = [TimeSpan]::Zero }
    $Gate.Lanes.Add($lane)
    $Gate.State.Lanes.Enqueue([pscustomobject]@{ Name = $Name; Process = $process; Result = $result })
    # 串行时主流程同步等待当前通道, 没有需要后台看护的其他在途阶段.
    if ($Gate.Parallel -and $null -eq $Gate.Watchdog) { $Gate.Watchdog = Start-PbiGateWatchdog $Gate.State }
    return $lane
}

<#
.SYNOPSIS 收集已退出通道的退出码、耗时与结果记录, 不阻塞运行中的通道.
.PARAMETER Gate 当前并行门禁上下文.
.NOTES 退出码 0 但缺少有效结果时按执行失败 4 处理, 不把未知状态当作通过.
       被快速失败终止且没有写回结果的通道标记为 Terminated, 不作为失败候选; 终止前已写回结果的通道仍按真实结果汇总.
#>
function Update-PbiGateLanes([pscustomobject]$Gate) {
    foreach ($lane in $Gate.Lanes) {
        if ($lane.Completed -or !$lane.Process.HasExited) { continue }
        $lane.Process.WaitForExit()
        $lane.ExitCode = $lane.Process.ExitCode
        $lane.Elapsed = $lane.Process.ExitTime - $lane.Process.StartTime
        $lane.Completed = $true
        $record = Read-PbiLaneResult $lane.Result
        $terminated = $Gate.State.Terminated.ContainsKey($lane.Name)
        if ($null -ne $record -and ($record.Code -eq $lane.ExitCode -or $terminated)) {
            # 终止只改变进程退出码; 已完整写回的结果仍是该阶段的真实结论.
            $lane.ExitCode = $record.Code
            if ($record.Action) { $lane.Action = $record.Action }
            $lane.Message = $record.Message
        } elseif ($terminated) {
            $lane.Terminated = $true
            $lane.Message = "并行阶段 $($lane.Name) 已在首个失败后终止"
        } elseif ($lane.ExitCode -eq 0) {
            $lane.ExitCode = 4
            $lane.Message = "并行阶段 $($lane.Name) 已退出但没有写入有效结果"
        } else {
            $lane.Message = "并行阶段 $($lane.Name) 异常退出 (退出码 $($lane.ExitCode))"
        }
    }
}

<#
.SYNOPSIS 为失败的通道创建带退出码与阶段的异常; 通道取消映射为取消异常.
.PARAMETER Lane 已完成且退出码非零的通道记录.
.PARAMETER Checkpoint 是否由主流程等待点抛出; 等待点异常不作为额外失败重复汇总.
.OUTPUTS 可直接抛出的异常.
#>
function New-PbiGateLaneException([pscustomobject]$Lane, [bool]$Checkpoint) {
    $message = if ($Lane.Message) { $Lane.Message } else { "并行阶段 $($Lane.Name) 失败 (退出码 $($Lane.ExitCode))" }
    $exception = if ($Lane.ExitCode -eq 130) { [OperationCanceledException]::new($message) } else { [InvalidOperationException]::new($message) }
    $exception.Data['ExitCode'] = $Lane.ExitCode
    $exception.Data['Action'] = $Lane.Action
    if ($Checkpoint) { $exception.Data['PbiGateCheckpoint'] = $true }
    return $exception
}

<#
.SYNOPSIS 不抛出地判断门禁是否应结束主流程在途原生命令, 供其轮询.
.PARAMETER Gate 当前并行门禁上下文.
.OUTPUTS 有通道以 130 结束时返回 cancelled (取消优先); 已记录失败来源或有未被终止的失败通道时返回 failed; 否则返回 null.
.NOTES 主流程自身轮询通道结果, 看护未运行时原生命令仍能在其他阶段失败后及时结束; 取消返回 cancelled, 使门禁按取消排空而不是终止通道.
#>
function Get-PbiGateStopReason([pscustomobject]$Gate) {
    Update-PbiGateLanes $Gate
    $reason = if ($null -ne $Gate.State.Trigger) { 'failed' } else { $null }
    foreach ($lane in $Gate.Lanes) {
        if (!$lane.Completed -or $lane.Terminated -or $lane.ExitCode -eq 0) { continue }
        if ($lane.ExitCode -eq 130) { return 'cancelled' }
        $reason = 'failed'
    }
    return $reason
}

<#
.SYNOPSIS 检查门禁是否已有阶段失败; 有则立即抛出, 调用方不再开始新的阶段或原生命令.
.PARAMETER Gate 当前并行门禁上下文.
.NOTES 已结束的通道中任一以 130 取消即按取消抛出 (取消优先, 使门禁按取消排空); 否则按规范阶段顺序选择首个失败, 被快速失败终止的通道不计入.
       看护已记录失败来源但通道尚无结论时按该来源停止. 这些异常带 PbiGateCheckpoint 标记, 汇总时只代表已记录的结果.
       看护异步调用已结束时无法保证快速失败, 作为门禁自身失败抛出.
#>
function Assert-PbiGateRunning([pscustomobject]$Gate) {
    Update-PbiGateLanes $Gate
    $failed = $null
    foreach ($lane in $Gate.Lanes) {
        if (!$lane.Completed -or $lane.Terminated -or $lane.ExitCode -eq 0) { continue }
        if ($lane.ExitCode -eq 130) { throw (New-PbiGateLaneException $lane $true) }
        if ($null -eq $failed -or (Get-PbiGateStageOrder $lane.Action) -lt (Get-PbiGateStageOrder $failed.Action)) { $failed = $lane }
    }
    if ($null -ne $failed) { throw (New-PbiGateLaneException $failed $true) }
    $trigger = $Gate.State.Trigger
    if ($null -ne $trigger) {
        $stopped = [InvalidOperationException]::new("并行门禁已因 [$trigger] 失败停止")
        $stopped.Data['ExitCode'] = 4
        $stopped.Data['Action'] = $trigger
        $stopped.Data['PbiGateCheckpoint'] = $true
        throw $stopped
    }
    # PowerShell 批处理在加载模块与运行看护之间会短暂进入 Completed, 异步句柄才表示整个调用是否结束.
    if ($null -ne $Gate.Watchdog -and $Gate.Watchdog.Handle.IsCompleted) {
        $invocation = $Gate.Watchdog.PowerShell.InvocationStateInfo
        $detail = if ($null -ne $invocation.Reason) { $invocation.Reason.Message } elseif ($Gate.Watchdog.PowerShell.Streams.Error.Count) { $Gate.Watchdog.PowerShell.Streams.Error[0].ToString() } else { $invocation.State.ToString() }
        Stop-Pbi 4 "并行门禁看护未运行, 无法保证首个失败立即终止其余阶段: $detail"
    }
}

<#
.SYNOPSIS 主流程处于门禁中时检查已有失败, 供构建脚本在阶段之间调用; 不在门禁中时不做任何事.
.NOTES 失败后不开始新的构建阶段, 抛出的检查点异常由门禁汇总为已记录的首个失败.
#>
function Assert-PbiActiveGate {
    if ($null -ne $script:ActiveGate) { Assert-PbiGateRunning $script:ActiveGate }
}

<#
.SYNOPSIS 等待指定通道完成; 任一已结束通道失败时立即抛出, 主流程不再开始后续阶段.
.PARAMETER Gate 当前并行门禁上下文.
.PARAMETER Names 需要等待的通道; 为空时等待全部已启动通道.
.NOTES 每次最多阻塞 200 毫秒, 取消可在下一条语句生效; 同时失败时按规范阶段顺序选择.
#>
function Wait-PbiGateLanes([pscustomobject]$Gate, [string[]]$Names = @()) {
    while ($true) {
        Assert-PbiGateRunning $Gate
        $pending = $null
        foreach ($lane in $Gate.Lanes) {
            if (!$lane.Completed -and ($Names.Count -eq 0 -or $Names -ccontains $lane.Name)) { $pending = $lane; break }
        }
        if ($null -eq $pending) { return }
        $null = $pending.Process.WaitForExit(200)
    }
}

<#
.SYNOPSIS 结束门禁: 失败时立即终止在途通道, 取消时排空在途通道; 输出各通道耗时并清理看护与私有结果目录.
.PARAMETER Gate 当前并行门禁上下文.
.PARAMETER Terminate 主流程以非取消失败结束时为 $true, 立即终止仍在运行的通道进程树而不等待其完成.
.NOTES 真实 Ctrl+C 同时到达全部通道, 取消时等待它们自行结束; 成功路径中全部通道已完成.
       等待只使用 .NET 调用, 失败或取消后的 finally 中仍会执行; 目录清理失败写诊断并保留目录.
#>
function Stop-PbiVerificationGate([pscustomobject]$Gate, [bool]$Terminate = $false) {
    try {
        if ($Terminate) {
            if (!$Gate.State.Lanes.IsEmpty) { $null = Invoke-PbiGateAbort $Gate.State 'main' }
        }
        else {
            # 排空与看护终止在同一把锁中决定先后: 排空开始后看护不再终止通道.
            [Threading.Monitor]::Enter($Gate.State.Lock)
            try { $Gate.State.Draining = $true }
            finally { [Threading.Monitor]::Exit($Gate.State.Lock) }
        }
        $announced = $false
        foreach ($lane in $Gate.Lanes) {
            if ($null -eq $lane.Process) { continue }
            while (!$lane.Process.WaitForExit(250)) {
                if (!$announced) {
                    $waiting = if ($Terminate) { '等待已终止的并行阶段退出.' } else { '等待在途并行阶段响应取消并退出.' }
                    [Console]::Error.WriteLine($waiting)
                    $announced = $true
                }
            }
        }
        Update-PbiGateLanes $Gate
        $label = if ($Gate.Parallel) { '并行计时' } else { '通道计时' }
        foreach ($lane in $Gate.Lanes) {
            $state = if ($lane.Terminated) { '已终止' } elseif ($lane.ExitCode -eq 0) { '通过' } else { "退出码 $($lane.ExitCode)" }
            [Console]::Out.WriteLine($label + ' [' + $lane.Name + '] ' + $lane.Elapsed.TotalSeconds.ToString('F3', [Globalization.CultureInfo]::InvariantCulture) + 's ' + $state)
        }
    }
    finally {
        if ($null -ne $Gate.Watchdog) { Stop-PbiGateWatchdog $Gate.Watchdog $Gate.State }
        foreach ($lane in $Gate.Lanes) { if ($null -ne $lane.Process) { $lane.Process.Dispose() } }
        try { if ([IO.Directory]::Exists($Gate.Directory)) { [IO.Directory]::Delete($Gate.Directory, $true) } }
        catch { [Console]::Error.WriteLine('并行门禁结果目录清理失败, 保留于: ' + $Gate.Directory + '. 原因: ' + $_.Exception.Message) }
    }
}

<#
.SYNOPSIS 汇总主流程与全部通道失败, 按规范阶段顺序返回首个失败, 其余失败写入诊断.
.PARAMETER Gate 已结束的门禁上下文.
.PARAMETER MainFailure 主流程捕获的错误记录; 等待点错误只代表已记录的通道失败.
.OUTPUTS 需要抛出的错误记录或异常; 全部通过返回 null. 取消优先于其他失败.
.NOTES 被快速失败终止的通道与主流程在途命令不是失败候选, 统一列为已终止阶段.
#>
function Resolve-PbiGateFailure([pscustomobject]$Gate, $MainFailure) {
    $mainIsCheckpoint = $null -ne $MainFailure -and $MainFailure.Exception.Data.Contains('PbiGateCheckpoint')
    $mainIsTerminated = $null -ne $MainFailure -and $MainFailure.Exception.Data.Contains('PbiGateTerminated')
    if ($null -ne $MainFailure -and !$mainIsCheckpoint -and !$mainIsTerminated -and (Get-PbiExitCode $MainFailure.Exception) -eq 130) { return $MainFailure }
    $candidates = [Collections.Generic.List[object]]::new()
    $terminated = [Collections.Generic.List[string]]::new()
    foreach ($lane in $Gate.Lanes) {
        if ($lane.Terminated) { $terminated.Add($lane.Name); continue }
        if (!$lane.Completed -or $lane.ExitCode -eq 0) { continue }
        # 任一通道被取消视为本轮取消, 不再以其他通道的连带失败替代.
        if ($lane.ExitCode -eq 130) { return (New-PbiGateLaneException $lane $false) }
        $candidates.Add([pscustomobject]@{ Order = Get-PbiGateStageOrder $lane.Action; Action = $lane.Action; Code = $lane.ExitCode; Lane = $lane; Failure = $null })
    }
    $mainAction = if ($null -ne $MainFailure -and $MainFailure.Exception.Data.Contains('Action')) { [string]$MainFailure.Exception.Data['Action'] } else { 'buildC#' }
    if ($mainIsTerminated) { $terminated.Add($mainAction) }
    elseif ($null -ne $MainFailure -and !$mainIsCheckpoint) {
        $candidates.Add([pscustomobject]@{ Order = Get-PbiGateStageOrder $mainAction; Action = $mainAction; Code = Get-PbiExitCode $MainFailure.Exception; Lane = $null; Failure = $MainFailure })
    }
    if ($terminated.Count) { Write-PbiMessage ('首个失败后已立即终止在途阶段: ' + ($terminated -join '、')) 'Warning' $true }
    if (!$candidates.Count) { return $MainFailure }
    $first = $candidates[0]
    foreach ($candidate in $candidates) { if ($candidate.Order -lt $first.Order) { $first = $candidate } }
    foreach ($candidate in $candidates) {
        if (![object]::ReferenceEquals($candidate, $first)) { Write-PbiMessage "其他失败阶段 [$($candidate.Action)] (退出码 $($candidate.Code))" 'Warning' $true }
    }
    if ($null -ne $first.Failure) { return $first.Failure }
    return (New-PbiGateLaneException $first.Lane $false)
}

<#
.SYNOPSIS 计算双包共用门禁的本轮输入摘要, 包含未提交的源码、测试、项目资产与打包输入.
.OUTPUTS 按相对路径和内容生成的 SHA-256. 读取失败或遇到链接直接终止, 不跨命令缓存.
.NOTES 生成目录在两次编译间必然变化. Vue 的实际依赖由前端门禁核对, 复用的产物另按清单逐文件比对.
#>
function Get-PbiReleaseInputFingerprint {
    $paths = [Collections.Generic.List[string]]::new()
    $directories = [Collections.Generic.Stack[string]]::new()
    foreach ($name in 'src', 'tests', 'scripts', 'contracts', 'licenses', 'web') { $directories.Push($name) }
    while ($directories.Count) {
        $relative = $directories.Pop()
        $directory = [IO.DirectoryInfo]::new((Join-Path $script:Root $relative))
        if ($directory.Attributes -band [IO.FileAttributes]::ReparsePoint) { Stop-Pbi 3 "无法核对双包发布输入目录: $relative" }
        foreach ($item in $directory.EnumerateFileSystemInfos()) {
            $path = "$relative/$($item.Name)"
            if ($item -is [IO.DirectoryInfo]) {
                if ($item.Name -in @('bin', 'obj', 'TestResults') -or $path -in @('web/dist', 'web/coverage', 'web/node_modules')) { continue }
                $directories.Push($path)
            } else { $paths.Add($path) }
        }
    }
    foreach ($project in Get-PbiProjects 'All') { $paths.Add("$project/obj/project.assets.json") }
    foreach ($name in 'version', 'global.json', 'Directory.Build.props', 'Directory.Build.targets', 'Directory.Packages.props',
        'pbi-utils.slnx', 'NuGet.config', '.editorconfig', '.gitignore', 'run.ps1', 'LICENSE', 'THIRD-PARTY-NOTICES.md') {
        $paths.Add($name)
    }
    $paths.Sort([StringComparer]::Ordinal)
    $records = [Text.StringBuilder]::new()
    foreach ($path in $paths) {
        $file = [IO.Path]::Combine($script:Root, $path)
        if ([IO.File]::GetAttributes($file) -band [IO.FileAttributes]::ReparsePoint) { Stop-Pbi 3 "无法核对双包发布输入文件: $path" }
        $stream = [IO.File]::OpenRead($file)
        try { $hash = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($stream)) }
        finally { $stream.Dispose() }
        $null = $records.Append($hash).Append(' ').AppendLine($path)
    }
    return [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($records.ToString())))
}

<#
.SYNOPSIS 从本轮已写入的发布清单提取双包须完全相同的版本、SDK 和前端文件内容标识.
.PARAMETER Staging 当前模式的私有发布目录, 每个文件的实际摘要仍由发布与打包事务核验.
.OUTPUTS 可精确比较的有序文本. 清单缺失或缺少前端入口时失败.
#>
function Get-PbiReleaseFrontendIdentity([string]$Staging) {
    $manifest = Get-Content -LiteralPath (Join-Path $Staging 'manifest.json') -Raw | ConvertFrom-Json
    $frontend = @($manifest.files | Where-Object file -CLike 'web/*' | Sort-Object file)
    if (!$frontend.Count -or $frontend.file -cnotcontains 'web/index.html') { Stop-Pbi 3 '双包发布清单缺少前端入口' }
    $entries = foreach ($file in $frontend) { "$($file.sha256) $($file.file)" }
    return (@($manifest.releaseTag, $manifest.sdkVersion) + $entries) -join "`n"
}

<#
.SYNOPSIS 等待 Vue 检查与测试通道通过, 以同轮输入指纹决定复用 lint 或执行完整构建脚本.
.PARAMETER Gate 当前并行门禁上下文, 含通道启动前取得的前端输入指纹.
.NOTES 等待期间任一通道失败立即停止, 不构建前端; 外层 Vue 检查上下文在 finally 恢复.
#>
function Complete-PbiFrontendGate([pscustomobject]$Gate) {
    Wait-PbiGateLanes $Gate @('checkVue', 'testVue')
    $savedFrontend = $script:FrontendValidation
    $script:FrontendValidation = @{ Fingerprint = $Gate.FrontendFingerprint }
    try { Invoke-PbiAction 'buildVue' @{} }
    finally { $script:FrontendValidation = $savedFrontend }
}

<#
.SYNOPSIS 确认门禁没有已记录的失败后启动通道, 失败后不再开始新阶段.
.PARAMETER Gate 当前并行门禁上下文.
.PARAMETER Name 允许列表中的通道名称.
.OUTPUTS 已加入门禁的通道记录; 已有失败时抛出检查点异常.
#>
function Start-PbiGateStage([pscustomobject]$Gate, [string]$Name) {
    Assert-PbiGateRunning $Gate
    return (Start-PbiGateLane $Gate $Name)
}

<#
.SYNOPSIS 运行 C#/Vue 检查与测试通道并编译 C#; 全部通过后交付, 再按需注册开发外部工具.
.PARAMETER Options 同一 Scope 与 Configuration, DotNetMode 只传给构建, check 不接 Configuration.
.PARAMETER RegisterExternalTool 是否在完整桌面交付后注册开发入口; release 内部调用关闭此步骤.
.PARAMETER BeforeDelivery 可选内部回调, 在 staging 完成清单后、等待全部通道前执行, 参数为 staging 路径.
.NOTES checkC#、testC#、checkVue、testVue 为独立子进程; Vue 构建等待 Vue 检查与测试通过并核对同轮输入指纹.
       本机逻辑处理器充足时四个通道与 C# 编译同时执行; CI/CD 和低核本机按 checkC#、testC#、C# 编译、checkVue、testVue 逐个执行.
       任一阶段失败后立即终止其余在途通道与主流程在途原生命令, 不再开始新阶段, 按规范阶段顺序报告首个真实失败;
       取消时排空在途通道. 失败不替换旧产物, 注册失败保留已交付产物.
#>
function Invoke-PbiVerifyAndBuild([hashtable]$Options, [bool]$RegisterExternalTool = $true, [scriptblock]$BeforeDelivery = $null) {
    $verificationGate = New-PbiVerificationGate $Options
    $deliveryCallback = $BeforeDelivery
    $mainFailure = $null
    $savedGate = $script:ActiveGate
    $script:ActiveGate = $verificationGate
    try {
        if ($verificationGate.Parallel) { Write-PbiMessage '开始并行门禁: checkC#、testC#、checkVue、testVue 与 C# 编译同时执行; 任一阶段失败立即终止其余阶段.' }
        else {
            $reason = if (Test-PbiCiEnvironment) { 'CI/CD 强制串行' } else { "本机逻辑处理器 $([Environment]::ProcessorCount) 个, 少于并行门禁所需的 $script:ParallelGateMinProcessors 个" }
            Write-PbiMessage "$reason, 按 checkC#、testC#、C# 编译、checkVue、testVue 顺序逐个执行."
        }
        $null = Start-PbiGateStage $verificationGate 'checkC#'
        if (!$verificationGate.Parallel) { Wait-PbiGateLanes $verificationGate @('checkC#') }
        $null = Start-PbiGateStage $verificationGate 'testC#'
        if (!$verificationGate.Parallel) { Wait-PbiGateLanes $verificationGate @('testC#') }
        # 指纹早于 Vue 通道取得, 构建前一致才可证明 lint 覆盖本轮构建输入.
        try { $verificationGate.FrontendFingerprint = Get-PbiFrontendInputFingerprint }
        catch {
            if (!$_.Exception.Data.Contains('Action')) { $_.Exception.Data['Action'] = 'checkVue' }
            throw
        }
        if ($verificationGate.Parallel) {
            $null = Start-PbiGateStage $verificationGate 'checkVue'
            $null = Start-PbiGateStage $verificationGate 'testVue'
        }
        $buildOptions = @{ Scope = $Options.Scope; Configuration = $Options.Configuration }
        if ($Options.ContainsKey('DotNetMode')) { $buildOptions.DotNetMode = $Options.DotNetMode }
        Assert-PbiGateRunning $verificationGate
        Invoke-PbiAction 'buildC#' $buildOptions -AfterCompile {
            if (!$verificationGate.Parallel) {
                $null = Start-PbiGateStage $verificationGate 'checkVue'
                Wait-PbiGateLanes $verificationGate @('checkVue')
                $null = Start-PbiGateStage $verificationGate 'testVue'
            }
            Complete-PbiFrontendGate $verificationGate
        } -BeforeDelivery {
            param([string]$Staging)
            Assert-PbiGateRunning $verificationGate
            if ($deliveryCallback) { & $deliveryCallback $Staging }
            Wait-PbiGateLanes $verificationGate
        }
    }
    catch { $mainFailure = $_ }
    finally {
        $script:ActiveGate = $savedGate
        # 非取消失败立即终止在途通道; 主流程或任一通道已表明取消时 (真实 Ctrl+C 跳过 catch, 子进程收到同一取消) 按取消排空.
        $terminateLanes = $false
        if ($null -ne $mainFailure -and (Get-PbiExitCode $mainFailure.Exception) -ne 130) {
            $terminateLanes = $true
            try { if ((Get-PbiGateStopReason $verificationGate) -ceq 'cancelled') { $terminateLanes = $false } }
            catch { [Console]::Error.WriteLine('并行门禁通道状态读取失败, 按失败终止在途通道: ' + $_.Exception.Message) }
        }
        Stop-PbiVerificationGate $verificationGate $terminateLanes
    }
    $failure = Resolve-PbiGateFailure $verificationGate $mainFailure
    if ($null -ne $failure) { throw $failure }
    if ($RegisterExternalTool -and $Options.Scope -eq 'All') {
        try { Invoke-PbiDevelopmentRegistration $Options }
        catch {
            if (!$_.Exception.Data.Contains('Action')) { $_.Exception.Data['Action'] = 'registerExternalTool' }
            throw
        }
    }
}
