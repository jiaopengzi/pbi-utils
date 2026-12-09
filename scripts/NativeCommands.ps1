# FilePath    : pbi-utils\scripts\NativeCommands.ps1
# Author      : jiaopengzi
# Blog        : https://jiaopengzi.com
# Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
# Description : 运行普通及门禁内的原生命令, 统一处理输出、编码和进程生命周期.

<#
.SYNOPSIS 精确修正 .NET 中文无需重新安装提示, 其他原生文本原样保留.
.PARAMETER File 工具名称, 仅 dotnet 的 restore 动作处理此提示.
.PARAMETER Arguments 原生命令参数数组.
.PARAMETER Line 原始输出行.
.OUTPUTS 修正后的提示或原始文本, 不影响工具退出码.
#>
function ConvertTo-PbiNativeText([string]$File, [string[]]$Arguments, [string]$Line) {
    if ($File -eq 'dotnet' -and $Arguments.Count -gt 0 -and $Arguments[0] -eq 'restore' -and $Line.Trim() -eq '所有项目均是最新的，无法还原。') {
        return '  所有项目依赖均为最新, 无需重新安装.'
    }
    return $Line
}

<#
.SYNOPSIS 读取当前前端包的精确 pnpm 脚本回显, 不将未知 stderr 文本猜测为普通信息.
.PARAMETER File 只有 pnpm 或其同名入口可分类, 其他工具不读取前端配置.
.PARAMETER Arguments 必须明确使用当前仓库的 --dir web, 避免套用其他包的脚本定义.
.OUTPUTS 精确单行回显集合; 配置无法确认时返回 null, 原生命令仍执行并自行报告输入错误和退出码.
.NOTES 此处仅决定显示通道, 不取代 pnpm 的配置验证, 不将读取失败当作命令成功.
#>
function Get-PbiPnpmCommandEchoes([string]$File, [string[]]$Arguments) {
    if ([IO.Path]::GetFileNameWithoutExtension($File) -ine 'pnpm' -or $null -eq $Arguments -or $Arguments.Count -lt 2 -or
        $Arguments[0] -cne '--dir' -or $Arguments[1] -cne 'web') { return $null }
    try {
        $package = Get-Content -LiteralPath (Join-Path $script:Root 'web/package.json') -Raw | ConvertFrom-Json -AsHashtable
        if ($package -isnot [hashtable] -or !$package.ContainsKey('scripts') -or $package.scripts -isnot [hashtable]) { return $null }
        $echoes = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
        foreach ($command in $package.scripts.Values) {
            if ($command -is [string] -and $command.Length -gt 0 -and !$command.Contains("`n") -and !$command.Contains("`r")) {
                $null = $echoes.Add('$ ' + $command)
            }
        }
        return ,$echoes
    } catch {
        if ($_.Exception -is [OperationCanceledException] -or $_.Exception -is [Management.Automation.PipelineStoppedException]) { throw }
        # 无法确认时不改写通道, 让后续 pnpm 原样报告损坏配置, 保留其真实退出码.
        Write-Verbose '无法确认 pnpm 脚本回显, 保留原始输出通道.'
        return $null
    }
}

<#
.SYNOPSIS 按参数数组执行原生命令, 保留输出通道和原始非零退出码.
.PARAMETER File 固定工具名称或测试工具路径.
.PARAMETER Arguments 独立参数数组, 不拼接或执行任意命令字符串.
.NOTES 仅精确改写 .NET 无需重新安装提示及已核验的 pnpm 包脚本回显; 诊断不凭 stderr 或错误字样裁决成功.
       主流程处于门禁中时先检查已有失败, 已失败则不启动; 可执行文件、批处理与 PowerShell 脚本改为持有根进程句柄运行,
       其他阶段失败或取消时只结束本命令自有的进程树. 被结束时抛出带 PbiGateTerminated 标记的异常或取消异常,
       汇总时作为被终止阶段而不是新的失败. 别名先解析到最终目标; 函数、cmdlet 等进程内命令保持原调用方式.
#>
function Invoke-PbiNative([string]$File, [string[]]$Arguments) {
    $command = Get-Command $File -ErrorAction SilentlyContinue | Select-Object -First 1
    if (!$command) { Stop-Pbi 3 "缺少工具 $File, 请参阅 .docs/toolchain.md 官方安装来源" }
    # 别名可能指向可执行文件或脚本, 按最终目标决定启动方式; 循环别名保持原调用方式, 由 PowerShell 报告.
    for ($depth = 0; $depth -lt 8 -and $command -is [Management.Automation.AliasInfo] -and $null -ne $command.ResolvedCommand; $depth++) { $command = $command.ResolvedCommand }
    $commandEchoes = Get-PbiPnpmCommandEchoes $File $Arguments
    $gate = $script:ActiveGate
    if ($null -ne $gate) {
        Assert-PbiGateRunning $gate
        $start = New-PbiGateNativeStart $command $Arguments
        if ($null -ne $start) {
            $nativeCode = Invoke-PbiGateNative $gate $start $File $Arguments $commandEchoes
            if ($nativeCode -ne 0) { Stop-Pbi $nativeCode "命令 $File 返回 $nativeCode" }
            return
        }
    }
    # 原生命令的退出码在输出全部读完后裁决, 不受调用 shell 的原生错误偏好影响.
    $PSNativeCommandUseErrorActionPreference = $false
    & $File @Arguments 2>&1 | ForEach-Object { Write-PbiNativeLine $File $Arguments ([string]$_) ($_ -is [Management.Automation.ErrorRecord]) $commandEchoes }
    $nativeCode = $LASTEXITCODE
    if ($nativeCode -ne 0) { Stop-Pbi $nativeCode "命令 $File 返回 $nativeCode" }
}

<#
.SYNOPSIS 为门禁中的原生命令创建持有句柄的启动信息, 使本轮拥有其根进程.
.PARAMETER Command Invoke-PbiNative 解析出的命令.
.PARAMETER Arguments 独立参数数组, 按标准 Windows 规则逐项传递.
.OUTPUTS 可执行文件直接启动; 批处理由 CreateProcess 经 cmd.exe 执行; PowerShell 脚本经当前版本 pwsh -File 执行;
         其他命令类型 (函数、cmdlet 及无法解析的别名等进程内命令) 返回 null, 仍按原方式调用.
.NOTES 使用当前位置、继承环境与标准输入, 两路输出按控制台编码解码, 与 PowerShell 调用原生命令一致. 参数为固定字面量, 不拼接命令字符串.
#>
function New-PbiGateNativeStart([Management.Automation.CommandInfo]$Command, [string[]]$Arguments) {
    if ($Command.CommandType -eq [Management.Automation.CommandTypes]::Application) {
        $start = [Diagnostics.ProcessStartInfo]::new($Command.Source)
        foreach ($argument in $Arguments) { $start.ArgumentList.Add($argument) }
    }
    elseif ($Command.CommandType -eq [Management.Automation.CommandTypes]::ExternalScript) {
        $start = [Diagnostics.ProcessStartInfo]::new((Join-Path $PSHOME 'pwsh.exe'))
        foreach ($argument in @('-NoProfile', '-NonInteractive', '-File', $Command.Source)) { $start.ArgumentList.Add($argument) }
        foreach ($argument in $Arguments) { $start.ArgumentList.Add($argument) }
    }
    else { return $null }
    $start.UseShellExecute = $false
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    $start.StandardOutputEncoding = [Console]::OutputEncoding
    $start.StandardErrorEncoding = [Console]::OutputEncoding
    $start.WorkingDirectory = (Get-Location -PSProvider FileSystem).ProviderPath
    return $start
}

<#
.SYNOPSIS 按原生命令输出的来源与内容选择显示通道和颜色, 写出一行.
.PARAMETER File 工具名称, 用于精确改写已知提示.
.PARAMETER Arguments 原生命令参数数组.
.PARAMETER Text 原始输出行.
.PARAMETER ErrorStream 该行是否来自 stderr.
.PARAMETER CommandEchoes 已核验的 pnpm 包脚本回显集合, 无法确认时为 null.
.NOTES 不改变工具退出码; 并行通道内每行带阶段前缀.
#>
function Write-PbiNativeLine([string]$File, [string[]]$Arguments, [string]$Text, [bool]$ErrorStream, $CommandEchoes) {
    $line = ConvertTo-PbiNativeText $File $Arguments $Text
    if ($null -ne $CommandEchoes -and $CommandEchoes.Contains($line)) {
        # pnpm 将包脚本命令回显写 stderr; 只将精确已知的回显作为普通信息, 避免外层 PowerShell 误染红.
        [Console]::Out.WriteLine($script:LinePrefix + $line)
    } elseif ($line -match '^\s*(已成功生成[。.]|Build succeeded\.|0 个(警告|错误)\b|0 (Warning|Error)\(s\)|所有项目依赖均为最新|All projects are up-to-date for restore\.)') {
        Write-PbiMessage $line 'Success' $ErrorStream
    } elseif ($line -match '(?i)(\berror\s+[A-Z]+\d+\s*:|:\s*error\b|已失败生成|生成失败|Build FAILED|^\s*[1-9]\d* 个错误)') {
        Write-PbiMessage $line 'Error' $ErrorStream
    } elseif ($ErrorStream) {
        # 有些工具把正常进度或警告写 stderr, 保留原始诊断但不冒充失败.
        if (![Console]::IsErrorRedirected -and !$env:NO_COLOR) { [Console]::Error.WriteLine("`e[33m$($script:LinePrefix)$line`e[0m") }
        else { [Console]::Error.WriteLine($script:LinePrefix + $line) }
    } elseif ($line -match '(?i)(\bwarning\b|警告|^\(!\))' -and $line -notmatch '^\s*0\s') {
        Write-PbiMessage $line 'Warning' $ErrorStream
    } else { [Console]::Out.WriteLine($script:LinePrefix + $line) }
}

<#
.SYNOPSIS 门禁中持有句柄运行原生命令, 逐行转发两路输出, 其他阶段失败或取消时只结束本命令自有的进程树.
.PARAMETER Gate 当前门禁上下文.
.PARAMETER Start New-PbiGateNativeStart 创建的启动信息.
.PARAMETER File 调用方给出的工具名称, 用于输出分类与诊断.
.PARAMETER Arguments 原生命令参数数组, 用于输出分类.
.PARAMETER CommandEchoes 已核验的 pnpm 包脚本回显集合或 null.
.OUTPUTS 原生命令退出码; 因其他阶段失败被结束时抛出带 PbiGateTerminated 标记的异常, 因通道取消被结束时抛出取消异常.
.NOTES 读到两路输出结束后继续限时等待进程退出, 整个运行期间每 100 毫秒检查门禁. 根进程已退出但后代仍持有输出管道时,
       持有的句柄仍能定位并结束这些后代. 仅当结束时根进程仍在运行且退出码为 TerminateProcess 写入的 -1 时判定为被结束;
       此前已自行结束的命令按真实退出码汇总. 管道被停止 (Ctrl+C) 时与 PowerShell 原生命令一致结束本命令进程树.
#>
function Invoke-PbiGateNative([pscustomobject]$Gate, [Diagnostics.ProcessStartInfo]$Start, [string]$File, [string[]]$Arguments, $CommandEchoes) {
    $process = [Diagnostics.Process]::Start($Start)
    $finished = $false
    $stopReason = $null
    $rootStopped = $false
    try {
        $outputRead = $process.StandardOutput.ReadLineAsync()
        $errorRead = $process.StandardError.ReadLineAsync()
        # 两路输出结束后仍限时等待进程退出, 关闭输出后继续运行的命令也能在其他阶段失败后被结束.
        while ($true) {
            if ($null -ne $outputRead -or $null -ne $errorRead) {
                $pending = [Collections.Generic.List[Threading.Tasks.Task]]::new()
                if ($null -ne $outputRead) { $pending.Add($outputRead) }
                if ($null -ne $errorRead) { $pending.Add($errorRead) }
                $null = [Threading.Tasks.Task]::WaitAny($pending.ToArray(), 100)
                while ($null -ne $outputRead -and $outputRead.IsCompleted) {
                    $line = $outputRead.GetAwaiter().GetResult()
                    if ($null -eq $line) { $outputRead = $null; break }
                    Write-PbiNativeLine $File $Arguments $line $false $CommandEchoes
                    $outputRead = $process.StandardOutput.ReadLineAsync()
                }
                while ($null -ne $errorRead -and $errorRead.IsCompleted) {
                    $line = $errorRead.GetAwaiter().GetResult()
                    if ($null -eq $line) { $errorRead = $null; break }
                    Write-PbiNativeLine $File $Arguments $line $true $CommandEchoes
                    $errorRead = $process.StandardError.ReadLineAsync()
                }
            }
            elseif ($process.WaitForExit(100)) { break }
            if ($null -eq $stopReason) {
                $stopReason = Get-PbiGateStopReason $Gate
                if ($null -ne $stopReason) {
                    $rootStopped = !$process.HasExited
                    try { $process.Kill($true) }
                    catch { [Console]::Error.WriteLine("并行门禁未能完全结束命令 $File`: " + $_.Exception.Message) }
                }
            }
        }
        $nativeCode = $process.ExitCode
        $finished = $true
    }
    finally {
        # 管道被停止或读取异常时与 PowerShell 原生命令一致, 不遗留本命令的进程树.
        if (!$finished) { try { $process.Kill($true) } catch { [Console]::Error.WriteLine("命令 $File 的进程树清理失败: " + $_.Exception.Message) } }
        $process.Dispose()
    }
    if ($rootStopped -and $nativeCode -eq -1) {
        if ($stopReason -eq 'cancelled') {
            $cancelled = [OperationCanceledException]::new("并行阶段已取消, 已结束在途命令 $File")
            $cancelled.Data['ExitCode'] = 130
            throw $cancelled
        }
        $terminated = [InvalidOperationException]::new("其他门禁阶段失败, 已终止在途命令 $File")
        $terminated.Data['PbiGateTerminated'] = $true
        throw $terminated
    }
    return $nativeCode
}
