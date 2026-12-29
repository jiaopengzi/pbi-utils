# FilePath    : pbi-utils\scripts\CommandRegistry.psm1
# Author      : jiaopengzi
# Blog        : https://jiaopengzi.com
# Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
# Description : 维护动作允许列表, 参数校验, 工具检查与统一执行边界.

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$script:Root = [IO.Path]::GetFullPath((Split-Path $PSScriptRoot -Parent))
$script:ValidatedTools = $null
$script:FrontendValidation = $null
# 并行通道子进程为每行输出添加阶段前缀, 普通入口保持原样.
$script:LinePrefix = ''
. (Join-Path $PSScriptRoot 'NativeCommands.ps1')
. (Join-Path $PSScriptRoot 'VerificationGate.ps1')
$script:CliTestProject = 'tests/PbiUtils.Cli.Tests'
$script:DocumentationReviewProject = 'scripts/DocumentationReview'
$script:Projects = @('src/PbiUtils.Core', 'src/PbiUtils.Application', 'src/PbiUtils.Infrastructure', 'src/PbiUtils.Windows', 'src/PbiUtils.Host', 'src/PbiUtils.Cli', 'tests/PbiUtils.UnitTests', $script:CliTestProject)
$script:WindowsProjects = @('src/PbiUtils.Desktop', 'tests/PbiUtils.Desktop.Tests', $script:DocumentationReviewProject)
# 注册顺序决定菜单展示顺序.
$script:Registry = @(
    @{ Name = 'help'; Parameters = @(); Script = ''; Description = '查看帮助'; Defaults = @{}; Requires = @() }

    @{ Name = 'setupAll'; Parameters = @('Scope'); Script = 'setup.ps1'; Description = '安装 C# 和 Vue 依赖'; Defaults = @{}; Requires = @('dotnet', 'node', 'pnpm') }
    @{ Name = 'setupC#'; Parameters = @('Scope'); Script = 'setup.ps1'; Description = '安装 C# 依赖'; Defaults = @{}; Requires = @('dotnet') }
    @{ Name = 'setupVue'; Parameters = @(); Script = 'setup.ps1'; Description = '安装 Vue 依赖'; Defaults = @{}; Requires = @('node', 'pnpm') }
    @{ Name = 'setupLicense'; Parameters = @(); Script = 'setup.ps1'; Description = '从已准备的依赖更新第三方许可清单'; Defaults = @{}; Requires = @('dotnet', 'node') }
    @{ Name = 'devDesktop'; Parameters = @(); Script = 'dev.ps1'; Description = '启动桌面开发'; Defaults = @{}; Requires = @('dotnet', 'node', 'pnpm') }
    @{ Name = 'devWeb'; Parameters = @(); Script = 'dev.ps1'; Description = '浏览器模拟预览'; Defaults = @{}; Requires = @('node', 'pnpm') }

    @{ Name = 'formatAll'; Parameters = @('Scope'); Script = 'format.ps1'; Description = '格式化 C# 和 Vue'; Defaults = @{}; Requires = @('dotnet', 'node', 'pnpm') }
    @{ Name = 'formatC#'; Parameters = @('Scope'); Script = 'format.ps1'; Description = '格式化 C#'; Defaults = @{}; Requires = @('dotnet') }
    @{ Name = 'formatVue'; Parameters = @(); Script = 'format.ps1'; Description = '格式化 Vue'; Defaults = @{}; Requires = @('node', 'pnpm') }
    @{ Name = 'checkAll'; Parameters = @('Scope'); Script = 'check.ps1'; Description = '只读检查 C# 和 Vue'; Defaults = @{}; Requires = @('dotnet', 'node', 'pnpm') }
    @{ Name = 'checkC#'; Parameters = @('Scope'); Script = 'check.ps1'; Description = '只读检查 C# 格式与分析器'; Defaults = @{}; Requires = @('dotnet') }
    @{ Name = 'checkVue'; Parameters = @(); Script = 'check.ps1'; Description = '只读检查 Vue'; Defaults = @{}; Requires = @('node', 'pnpm') }
    @{ Name = 'testAll'; Parameters = @('Scope', 'Configuration'); Script = 'test.ps1'; Description = '测试 C#、Vue 和开发脚本'; Defaults = @{ Configuration = 'Debug' }; Requires = @('dotnet', 'node', 'pnpm') }
    @{ Name = 'testC#'; Parameters = @('Scope', 'Configuration'); Script = 'test.ps1'; Description = '测试 C# 和开发脚本'; Defaults = @{ Configuration = 'Debug' }; Requires = @('dotnet') }
    @{ Name = 'testVue'; Parameters = @(); Script = 'test.ps1'; Description = '测试 Vue'; Defaults = @{}; Requires = @('node', 'pnpm') }
    @{ Name = 'testScripts'; Parameters = @('Configuration'); Script = 'test.ps1'; Description = '只运行开发、构建和打包脚本的回归测试'; Defaults = @{ Configuration = 'Debug' }; Requires = @('dotnet') }
    @{ Name = 'buildAll'; Parameters = @('Scope', 'Configuration', 'DotNetMode'); Script = 'build.ps1'; Description = '构建 C# 和 Vue'; Defaults = @{ Configuration = 'Debug' }; Requires = @('dotnet', 'node', 'pnpm') }
    @{ Name = 'buildC#'; Parameters = @('Scope', 'Configuration', 'DotNetMode'); Script = 'build.ps1'; Description = '构建 C#'; Defaults = @{ Configuration = 'Debug' }; Requires = @('dotnet') }
    @{ Name = 'buildVue'; Parameters = @(); Script = 'build.ps1'; Description = '构建 Vue'; Defaults = @{}; Requires = @('node', 'pnpm') }
    @{ Name = 'verifyAndBuild'; Parameters = @('Scope', 'Configuration', 'DotNetMode'); Script = ''; Description = '检查、测试并构建 C# 和 Vue'; Defaults = @{ Configuration = 'Debug' }; Requires = @('dotnet', 'node', 'pnpm') }
    @{ Name = 'registerExternalTool'; Parameters = @('Configuration', 'DotNetMode'); Script = ''; Description = '用已有桌面产物注册 Power BI 外部工具 pbi-utils-dev'; Defaults = @{ Configuration = 'Debug' }; Requires = @() }
    @{ Name = 'cleanExternalTool'; Parameters = @(); Script = ''; Description = '清理当前仓库的 Power BI 外部工具 pbi-utils-dev'; Defaults = @{}; Requires = @() }

    @{ Name = 'package'; Parameters = @('DotNetMode'); Script = 'package.ps1'; Description = '用已有 Release/All 产物打包'; Defaults = @{ DotNetMode = 'without-dotnet' }; Requires = @('makensis') }
    @{ Name = 'release'; Parameters = @('DotNetMode'); Script = ''; Description = '检查、测试、构建并打包，默认生成两种安装包'; Defaults = @{}; Requires = @('dotnet', 'node', 'pnpm', 'makensis') }
    @{ Name = 'clean'; Parameters = @('WhatIf'); Script = 'clean.ps1'; Description = '清理白名单内的生成目录'; Defaults = @{ WhatIf = $false }; Requires = @() }
    @{ Name = 'updateSampleManifest'; Parameters = @(); Script = 'update-sample-manifest.ps1'; Description = '同步内嵌示例资源的文件清单'; Defaults = @{}; Requires = @() }
    @{ Name = 'checkDocumentation'; Parameters = @('DiffPath', 'ShowProgress'); Script = ''; Description = '联网检查 DAX 与 M 文档并写入差异'; Defaults = @{ DiffPath = 'catalog.diff.json' }; Requires = @('dotnet') }
    @{ Name = 'prepareDocumentation'; Parameters = @('DiffPath', 'OutputPath', 'ShowProgress'); Script = ''; Description = '离线生成 DAX 与 M 文档差异审阅文件'; Defaults = @{ DiffPath = 'catalog.diff.json' }; Requires = @('dotnet') }
    @{ Name = 'mergeDocumentation'; Parameters = @('DiffPath', 'ReviewPath', 'ShowProgress'); Script = ''; Description = '校验并将已审阅的 DAX 与 M 文档差异合并到随包目录'; Defaults = @{ DiffPath = 'catalog.diff.json' }; Requires = @('dotnet') }
)
# 菜单编号按注册顺序从 0 自动生成.
for ($index = 0; $index -lt $script:Registry.Count; $index++) { $script:Registry[$index].Id = $index }

<# .SYNOPSIS 返回单一动作注册表, 菜单和分发共享此数据. #>
function Get-PbiRegistry { return $script:Registry }

<# .SYNOPSIS 返回选定范围的固定项目清单, All 包括桌面及文档维护工具. #>
function Get-PbiProjects([string]$Scope) {
    $script:Projects
    if ($Scope -eq 'All') { $script:WindowsProjects }
}

<# .SYNOPSIS 按微软公开注册位置只读检测 Evergreen Runtime, 不安装或修改注册表. #>
function Get-PbiWebViewRuntime {
    $client = 'Microsoft/EdgeUpdate/Clients/{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}'
    $machine = if ([Environment]::Is64BitOperatingSystem) { 'HKLM:/SOFTWARE/WOW6432Node/' } else { 'HKLM:/SOFTWARE/' }
    foreach ($path in @(($machine + $client), ('HKCU:/SOFTWARE/' + $client))) {
        $value = Get-ItemProperty -LiteralPath $path -Name pv -ErrorAction SilentlyContinue
        $version = $null
        if ($value -and [Version]::TryParse([string]$value.pv, [ref]$version) -and $version -gt [Version]'0.0.0.0') { return $version.ToString() }
    }
    return 'missing'
}

<# .SYNOPSIS 抛出带稳定退出码的边界错误, 不退出调用 shell. #>
function Stop-Pbi([int]$Code, [string]$Message) {
    $exception = [InvalidOperationException]::new($Message)
    $exception.Data['ExitCode'] = $Code
    throw $exception
}

<# .SYNOPSIS 显示常用命令和注册表中的完整动作目录, 无工具链依赖, 无返回值. #>
function Show-PbiHelp {
    Write-Host 'pbi-utils 开发入口（PowerShell 7）'
    Write-Host '  .\run.ps1                            交互菜单，输入编号或动作名，q 退出'
    Write-Host '  .\run.ps1 -Choice <动作名或编号>     直接执行，可加 -NonInteractive'
    Write-Host '  .\run.ps1 -Help                      查看帮助（也可用 -List）'
    Write-Host ''
    Write-Host '常用命令'
    Write-Host '  .\run.ps1 -Choice setupAll                                                              # 首次安装依赖'
    Write-Host '  .\run.ps1 -Choice setupLicense                                                          # 从已准备的依赖更新许可'
    Write-Host '  .\run.ps1 -Choice updateSampleManifest                                                  # 同步示例资源清单'
    Write-Host '  .\run.ps1 -Choice checkDocumentation -ShowProgress                                      # 联网检查 DAX 和 M 文档并写入差异'
    Write-Host '  .\run.ps1 -Choice prepareDocumentation -OutputPath ./catalog.review.json -ShowProgress  # 离线生成 DAX 和 M 文档差异审阅文件'
    Write-Host '  .\run.ps1 -Choice mergeDocumentation -ReviewPath ./catalog.review.json -ShowProgress    # 校验并合并已审阅 DAX 和 M 文档差异'
    Write-Host '  .\run.ps1 -Choice devDesktop                                                            # 启动桌面开发'
    Write-Host '  .\run.ps1 -Choice devWeb                                                                # 浏览器模拟预览'
    Write-Host '  .\run.ps1 -Choice checkAll                                                              # 只读检查'
    Write-Host '  .\run.ps1 -Choice testAll                                                               # 测试 C#、Vue 和开发脚本'
    Write-Host '  .\run.ps1 -Choice testScripts                                                           # 只运行脚本回归'
    Write-Host '  .\run.ps1 -Choice verifyAndBuild                                                        # 完整验证并构建'
    Write-Host '  .\run.ps1 -Choice buildAll -Configuration Debug                                         # 构建调试版本 F12 打开开发者工具'
    Write-Host '  .\run.ps1 -Choice registerExternalTool                                                  # 用已有桌面产物注册 pbi-utils-dev'
    Write-Host '  .\run.ps1 -Choice cleanExternalTool                                                     # 清理当前仓库的 pbi-utils-dev 登记'
    Write-Host '  日常修改可先开发预览并执行相关检查和测试；需要交付安装包时再执行 release。'
    Write-Host ''
    Write-Host '  文档维护先执行 checkDocumentation。如果 catalog.diff.json 的 changes 为空，到此结束。'
    Write-Host '  有差异时用 prepareDocumentation 生成 catalog.review.json，人工核对 changes、填写待补的 summaryZh 和 summaryEn 后，再用 mergeDocumentation 写入随包 catalog.json。'
    Write-Host ''
    Write-Host '生成安装包'
    Write-Host '  .\run.ps1 -Choice release                              # 检查、测试各一次，串行生成两包。本机并行门禁先生成自带 .NET 版，其他环境先生成轻量版'
    Write-Host '  .\run.ps1 -Choice release -DotNetMode without-dotnet    # 只生成轻量版'
    Write-Host '  .\run.ps1 -Choice release -DotNetMode with-dotnet       # 只生成自带 .NET 版'
    Write-Host '  .\run.ps1 -Choice package -DotNetMode without-dotnet    # 使用已有产物'
    Write-Host '  package 使用已有的同模式 Release/All 构建产物。需要纳入本次源码修改时用 release。'
    Write-Host '  安装包按模式写入 artifacts/release/win-x64/<模式>。'
    Write-Host ''
    Write-Host '动作与可选参数（按开发流程排列）'
    # 根据最长动作名确定列宽, 使所有说明从同一列开始.
    $actionWidth = ($script:Registry.Name | ForEach-Object { $_.Length } | Measure-Object -Maximum).Maximum
    foreach ($item in $script:Registry) {
        $details = if ($item.Parameters.Count) { "  (-$($item.Parameters -join ', -'))" } else { '' }
        Write-Host ("{0,2}  {1}  {2}{3}" -f $item.Id, $item.Name.PadRight($actionWidth), $item.Description, $details)
    }
    Write-Host ''
    Write-Host '  -Scope          All（默认）或 Core'
    Write-Host '  -Configuration  Debug（默认）或 Release'
    Write-Host '  -DotNetMode     release 默认生成两种安装包，指定模式时只生成一种'
    Write-Host '                  Debug 构建默认 with-dotnet，Release 构建和 package 默认 without-dotnet'
    Write-Host '  -WhatIf         预览 clean 将清理的目录'
    Write-Host '  -DiffPath       文档差异文件路径，默认 ./catalog.diff.json'
    Write-Host '  -OutputPath     prepareDocumentation 的必填审阅输出路径，生成成功时替换同名文件'
    Write-Host '  -ReviewPath     mergeDocumentation 的必填已审阅文件路径'
    Write-Host '  -ShowProgress   显示文档维护动作的处理进度及累计耗时'
    Write-Host '  文档维护文件的相对路径以调用目录为准。'
    Write-Host ''
    Write-Host '  verifyAndBuild 在 All 范围交付后注册 Power BI 开发外部工具。注册和清理可能需要管理员权限，完成后请重启 Power BI Desktop。'
    Write-Host '  定向测试与产物路径见 .agents/skills/pbi-utils-development/references/validation-and-delivery.md。'
}

<# .SYNOPSIS 严格解析参数数组, 未知、缺值和重复参数返回 2. #>
function ConvertTo-PbiOptions([object[]]$Arguments) {
    $options = @{}
    $switches = @('List', 'Help', 'NonInteractive', 'WhatIf', 'ShowProgress')
    $values = @('Choice', 'Scope', 'Configuration', 'DotNetMode', 'DiffPath', 'OutputPath', 'ReviewPath')
    for ($i = 0; $i -lt $Arguments.Count; $i++) {
        $token = [string]$Arguments[$i]
        if ($token -notmatch '^-(\w+)$') { Stop-Pbi 2 '未知参数格式, 请使用 -Help' }
        $key = $Matches[1]
        if ($options.ContainsKey($key)) { Stop-Pbi 2 '参数不可重复' }
        if ($key -in $switches) { $options[$key] = $true; continue }
        if ($key -notin $values) { Stop-Pbi 2 '未知参数, 请使用 -Help' }
        $i++
        if ($i -ge $Arguments.Count -or [string]$Arguments[$i] -match '^-') { Stop-Pbi 2 '参数缺少值' }
        $options[$key] = [string]$Arguments[$i]
    }
    return $options
}

<#
.SYNOPSIS 校验动作参数, 补充默认值并规范构建配置与部署模式大小写.
.PARAMETER Options 已解析的动作参数, 原位补充配置及模式默认值, 保证目录与清单命名一致.
.PARAMETER PromptForDocumentationPath 从交互菜单选择动作时, 允许补充必填的审阅文件路径.
.OUTPUTS 注册表动作; 参数无效返回边界错误 2, 平台不支持返回 3.
#>
function Resolve-PbiAction([hashtable]$Options, [switch]$PromptForDocumentationPath) {
    $item = $script:Registry | Where-Object { $_.Name -eq $Options.Choice -or [string]$_.Id -eq $Options.Choice } | Select-Object -First 1
    if (!$item) { Stop-Pbi 2 '未知或空 Choice, 请使用 -List' }
    foreach ($key in $Options.Keys) {
        if ($key -notin @('Choice', 'NonInteractive') -and $key -notin $item.Parameters) { Stop-Pbi 2 "动作 $($item.Name) 不接受参数 $key" }
    }
    $requiredPath = switch ($item.Name) {
        'prepareDocumentation' { 'OutputPath' }
        'mergeDocumentation' { 'ReviewPath' }
    }
    if ($requiredPath) {
        if ($PromptForDocumentationPath -and !$Options.ContainsKey($requiredPath)) {
            $prompt = if ($requiredPath -eq 'OutputPath') { '审阅文件输出路径' } else { '已审阅文件路径' }
            $Options[$requiredPath] = Read-Host $prompt
        }
        if ([string]::IsNullOrWhiteSpace($Options[$requiredPath])) { Stop-Pbi 2 "$($item.Name) 需要 -$requiredPath" }
    }
    foreach ($key in $item.Defaults.Keys) { if (!$Options.ContainsKey($key)) { $Options[$key] = $item.Defaults[$key] } }
    if ('Scope' -in $item.Parameters -and !$Options.ContainsKey('Scope')) { $Options.Scope = 'All' }
    if ($Options.ContainsKey('Scope') -and $Options.Scope -notin @('Core', 'All')) { Stop-Pbi 2 'Scope 必须为 Core 或 All' }
    if ($Options.ContainsKey('Configuration')) {
        if ($Options.Configuration -notin @('Debug', 'Release')) { Stop-Pbi 2 'Configuration 必须为 Debug 或 Release' }
        $Options.Configuration = if ($Options.Configuration -eq 'Release') { 'Release' } else { 'Debug' }
    }
    # 仅带 Configuration 的动作按构建配置推导模式. package 使用注册表默认值, release 保留省略状态.
    if ('DotNetMode' -in $item.Parameters -and $Options.ContainsKey('Configuration') -and !$Options.ContainsKey('DotNetMode')) {
        $Options.DotNetMode = if ($Options.Configuration -eq 'Debug') { 'with-dotnet' } else { 'without-dotnet' }
    }
    if ($Options.ContainsKey('DotNetMode')) {
        if ($Options.DotNetMode -notin @('with-dotnet', 'without-dotnet')) { Stop-Pbi 2 'DotNetMode 必须为 with-dotnet 或 without-dotnet' }
        $Options.DotNetMode = $Options.DotNetMode.ToLowerInvariant()
    }
    if (!$IsWindows -and $item.Name -ne 'help') { Stop-Pbi 3 'pbi-utils 仅支持 Windows' }
    return $item
}

<#
.SYNOPSIS 按结果类别显示消息, 正常输出与错误输出保持各自通道.
.PARAMETER Message 要显示的开发诊断, 不包含凭据.
.PARAMETER Kind Info、Success、Warning 或 Error, 交互终端分别使用青、绿、黄、红色.
.PARAMETER ErrorStream 是否写 stderr, 默认仅 Error 使用, 原生输出可按来源指定.
.PARAMETER Timestamp 为入口最终状态添加本机日期、时间与 UTC 偏移.
.NOTES 重定向时不添加 ANSI 控制字符, 不改变工具的输出通道; 并行通道内每行带阶段前缀.
#>
function Write-PbiMessage([string]$Message, [string]$Kind = 'Info', [bool]$ErrorStream = ($Kind -eq 'Error'), [switch]$Timestamp) {
    $writer = if ($ErrorStream) { [Console]::Error } else { [Console]::Out }
    $redirected = if ($ErrorStream) { [Console]::IsErrorRedirected } else { [Console]::IsOutputRedirected }
    $color = switch ($Kind) { 'Success' { 32 }; 'Warning' { 33 }; 'Error' { 31 }; default { 36 } }
    if ($Timestamp) {
        $finishedAt = [DateTimeOffset]::Now.ToString('yyyy-MM-dd HH:mm:ss zzz', [Globalization.CultureInfo]::InvariantCulture)
        $Message = "[$finishedAt] $Message"
    }
    if ($script:LinePrefix) { $Message = $script:LinePrefix + [Text.RegularExpressions.Regex]::Replace($Message, '(\r?\n)', '$1' + $script:LinePrefix.Replace('$', '$$')) }
    if (!$redirected -and !$env:NO_COLOR) { $writer.WriteLine("`e[${color}m$Message`e[0m") }
    else { $writer.WriteLine($Message) }
}

<#
.SYNOPSIS 从 package.json 的 engines.node 或 packageManager 读取工具精确版本.
.PARAMETER Tool 工具名称 node 或 pnpm, 仅由固定工具检查调用.
.OUTPUTS 工具的精确版本字符串.
.NOTES 配置缺失, 无法解析或不是精确版本时返回 3.
#>
function Get-PbiFrontendToolVersion([string]$Tool) {
    try { $package = Get-Content (Join-Path $script:Root 'web/package.json') -Raw | ConvertFrom-Json -AsHashtable }
    catch { Stop-Pbi 3 '无法读取 web/package.json 工具链版本配置' }
    if ($package -isnot [hashtable]) { Stop-Pbi 3 'web/package.json 工具链版本配置必须为 JSON 对象' }
    if ($Tool -eq 'pnpm') {
        if (!$package.ContainsKey('packageManager') -or $package.packageManager -isnot [string] -or $package.packageManager -notmatch '^pnpm@(\d+\.\d+\.\d+)$') {
            Stop-Pbi 3 'web/package.json 的 packageManager 必须声明 pnpm@精确版本'
        }
        return $Matches[1]
    }
    if (!$package.ContainsKey('engines') -or $package.engines -isnot [hashtable] -or !$package.engines.ContainsKey($Tool)) {
        Stop-Pbi 3 "web/package.json 的 engines.$Tool 必须声明精确版本"
    }
    $version = $package.engines[$Tool]
    if ($version -isnot [string] -or $version -notmatch '^\d+\.\d+\.\d+$') { Stop-Pbi 3 "web/package.json 的 engines.$Tool 必须声明精确版本" }
    return $version
}

<#
.SYNOPSIS 按仓库 global.json 校验 SDK, 失败时提供版本绑定检查建议.
.NOTES 仅查询当前 dotnet 可见的 SDK; 缺少绑定版本返回 3, 原生查询失败保留退出码. 不安装或改写配置.
#>
function Assert-PbiDotnetSdk {
    $configPath = Join-Path $script:Root 'global.json'
    try { $config = Get-Content -LiteralPath $configPath -Raw | ConvertFrom-Json -AsHashtable }
    catch { Stop-Pbi 3 "无法读取 SDK 配置: $configPath. 请检查 global.json 的 JSON 格式和 sdk.version 绑定." }
    if ($config -isnot [hashtable] -or !$config.ContainsKey('sdk') -or $config.sdk -isnot [hashtable] -or
        !$config.sdk.ContainsKey('version') -or $config.sdk.version -isnot [string] -or $config.sdk.version -notmatch '^\d+\.\d+\.\d+$') {
        Stop-Pbi 3 "SDK 配置无效: $configPath. 请将 global.json 的 sdk.version 绑定到完整的稳定版本号."
    }
    $expected = $config.sdk.version
    $guidance = "请开发者检查版本: 如需保持现有绑定, 安装 SDK $expected 或检查 PATH 是否指向正确的 dotnet; 如计划升级, 请确认是否更新 global.json 的 sdk.version 绑定, 更新后重新安装依赖并运行 verifyAndBuild. 本脚本不会自动安装 SDK 或修改 global.json."
    $command = Get-Command dotnet -ErrorAction SilentlyContinue
    if (!$command) { Stop-Pbi 3 "未找到 dotnet. global.json 绑定 SDK: $expected.`n$guidance" }
    $PSNativeCommandUseErrorActionPreference = $false
    $installedOutput = @(dotnet --list-sdks 2>&1)
    $listCode = $LASTEXITCODE
    $installedText = ($installedOutput | Out-String).Trim()
    if ($listCode -ne 0) { Stop-Pbi $listCode "无法查询已安装的 SDK. global.json 绑定 SDK: $expected.`ndotnet: $($command.Source)`n$installedText`n$guidance" }
    $versions = @($installedOutput | ForEach-Object {
        if ([string]$_ -match '^\s*(\S+)\s+\[') { $Matches[1] }
    })
    if (!$installedText) { $installedText = '(当前 dotnet 未发现任何 SDK)' }
    $details = "global.json 绑定 SDK: $expected.`n配置: $configPath`ndotnet: $($command.Source)`n当前 dotnet 可见的 SDK:`n$installedText"
    if ($expected -notin $versions) { Stop-Pbi 3 "缺少 global.json 绑定的 SDK.`n$details`n$guidance" }
    # 已安装并不等于已选中, 仍让 SDK 在仓库目录解析 global.json 并复核实际版本.
    $actualOutput = @(dotnet --version 2>&1)
    $versionCode = $LASTEXITCODE
    $actual = ($actualOutput | Out-String).Trim()
    if ($versionCode -ne 0) { Stop-Pbi $versionCode "SDK 版本解析失败.`n$details`n原生诊断:`n$actual`n$guidance" }
    if ($actual -ne $expected) { Stop-Pbi 3 "SDK 版本与 global.json 绑定不一致, 实际选中: $actual.`n$details`n$guidance" }
}

<#
.SYNOPSIS 验证 SDK、Node 和 pnpm 的精确版本, 并检查 makensis 可执行及版本输出.
.PARAMETER Tools 当前动作所需工具名称, 不检查其他工具.
.NOTES 一次入口仅检查一次同一工具; 前端与 SDK 绑定不符或 NSIS 版本无效返回 3, 不安装或修改系统设置.
#>
function Assert-PbiTools([string[]]$Tools) {
    $PSNativeCommandUseErrorActionPreference = $false
    foreach ($tool in $Tools) {
        if ($null -ne $script:ValidatedTools -and $script:ValidatedTools.ContainsKey($tool)) { continue }
        if ($tool -eq 'dotnet') {
            Assert-PbiDotnetSdk
            if ($null -ne $script:ValidatedTools) { $script:ValidatedTools[$tool] = $true }
            continue
        }
        if (!(Get-Command $tool -ErrorAction SilentlyContinue)) { Stop-Pbi 3 "缺少 $tool, 请参阅 .docs/toolchain.md" }
        if ($tool -eq 'makensis') {
            $actual = & $tool /VERSION
            $code = $LASTEXITCODE
            if ($code -ne 0) { Stop-Pbi $code '无法读取 makensis 版本' }
            if (($actual | Out-String).Trim() -notmatch '^v?\d+\.\d+(?:\.\d+)?(?:[A-Za-z0-9.+-]*)$') { Stop-Pbi 3 'makensis 版本输出无效, 请检查 NSIS 安装' }
            if ($null -ne $script:ValidatedTools) { $script:ValidatedTools[$tool] = $true }
            continue
        }
        $actual = & $tool --version
        $code = $LASTEXITCODE
        if ($code -ne 0) { Stop-Pbi $code "无法读取 $tool 版本" }
        $expected = switch ($tool) {
            'node' { 'v' + (Get-PbiFrontendToolVersion 'node') }
            'pnpm' { Get-PbiFrontendToolVersion 'pnpm' }
        }
        if (($actual | Out-String).Trim() -ne $expected) { Stop-Pbi 3 "$tool 需要精确版本 $expected, 请参阅 .docs/toolchain.md" }
        if ($null -ne $script:ValidatedTools) { $script:ValidatedTools[$tool] = $true }
    }
}

<#
.SYNOPSIS 检查所选 C# 项目的依赖资产, 缺失时给出显式安装依赖命令, 不调用工具或联网.
.PARAMETER Scope 当前动作需要的 Core 或 All 项目范围.
.PARAMETER IncludeTests 是否检查测试项目, 构建应用时不要求测试项目资产.
.PARAMETER TestProject 指定时只检查该测试项目和范围内的产品项目, 用于定向测试.
.NOTES clean 会删除 obj 中的资产; 缺少文件返回 3, 不隐式安装依赖或改变锁文件.
#>
function Assert-PbiDependencyAssets([string]$Scope, [bool]$IncludeTests = $true, [string]$TestProject = '') {
    foreach ($project in (Get-PbiProjects $Scope)) {
        if ($project.StartsWith('tests/') -and (!$IncludeTests -or ($TestProject -and $project -ne $TestProject))) { continue }
        if (!(Test-Path -LiteralPath (Join-Path $script:Root "$project/obj/project.assets.json") -PathType Leaf)) {
            Stop-Pbi 3 "C# 依赖资产缺失 (首次使用或 clean 后需重新安装依赖). 请先运行 .\run.ps1 -Choice 'setupC#' -Scope $Scope, 再重试当前动作."
        }
    }
}

<#
.SYNOPSIS 读取本轮前端源码内容与已安装依赖元数据的稳定指纹, 不创建跨运行缓存.
.OUTPUTS 可完整核对时返回 SHA256 字符串; 外部链接等无法确认时返回 null, 后续使用完整包脚本.
.NOTES 快照工具失败保留原生退出码; JSON 输出损坏返回 4, 不把失败视为已检查.
#>
function Get-PbiFrontendInputFingerprint {
    $PSNativeCommandUseErrorActionPreference = $false
    $output = @(& node (Join-Path $script:Root 'web/scripts/frontend-inputs.ts') 2>&1)
    $code = $LASTEXITCODE
    if ($code -ne 0) { Stop-Pbi $code ('无法核对本轮前端检查输入: ' + ($output -join "`n")) }
    try {
        $snapshot = ($output -join "`n") | ConvertFrom-Json -AsHashtable -ErrorAction Stop
        if ($snapshot -isnot [hashtable] -or $snapshot.reusable -isnot [bool] -or $snapshot.fingerprint -isnot [string] -or $snapshot.fingerprint -notmatch '^[0-9a-f]{64}$') { throw '快照输出无效' }
    } catch { Stop-Pbi 4 '前端输入快照输出无效, 未复用检查结果' }
    if ($snapshot.reusable) { return $snapshot.fingerprint }
    return $null
}

<#
.SYNOPSIS 判断前端包脚本是否仍为可拆分复用的固定定义, 且没有对应的生命周期脚本.
.PARAMETER Command test 或 build; 其他命令不读取包配置并返回 false.
.OUTPUTS 定义与预期完全一致时返回 true; 包配置读取或解析失败直接抛出, 不视为可复用.
#>
function Test-PbiFrontendScriptReusable([string]$Command) {
    $expectedScript = switch ($Command) { 'test' { 'pnpm lint && vitest run' }; 'build' { 'pnpm lint && vite build' }; default { '' } }
    if (!$expectedScript) { return $false }
    $package = Get-Content -LiteralPath (Join-Path $script:Root 'web/package.json') -Raw | ConvertFrom-Json -AsHashtable
    $hasLifecycle = $package.scripts.ContainsKey('pre' + $Command) -or $package.scripts.ContainsKey('post' + $Command)
    return (!$hasLifecycle -and $package.scripts[$Command] -ceq $expectedScript)
}

<#
.SYNOPSIS 独立动作完整自检, 仅同一轮验证构建内且输入一致时复用已通过的 Vue 静态检查.
.PARAMETER Action 固定的 checkVue、testVue 或 buildVue, 不接受通用命令字符串.
.NOTES 源码按内容、依赖按实际文件元数据核对; 包脚本变化或存在生命周期脚本时执行完整包脚本, 失败不保留本轮凭据.
       门禁的测试通道只运行 Vitest, 完整 lint 由独立检查通道执行, 构建前由主流程核对输入指纹.
#>
function Invoke-PbiFrontendCommand([string]$Action) {
    $command = switch ($Action) { 'checkVue' { 'lint' }; 'testVue' { 'test' }; 'buildVue' { 'build' }; default { Stop-Pbi 2 '未知前端检查动作' } }
    if ($null -eq $script:FrontendValidation) {
        Invoke-PbiNative pnpm @('--dir', 'web', $command)
        return
    }
    if ($command -eq 'test' -and $script:FrontendValidation.ContainsKey('SeparateLint') -and $script:FrontendValidation.SeparateLint) {
        if (Test-PbiFrontendScriptReusable 'test') {
            Write-PbiMessage 'Vue 静态检查由 checkVue 执行, 本通道只运行 Vitest.'
            Invoke-PbiNative pnpm @('--dir', 'web', 'exec', 'vitest', 'run')
        } else { Invoke-PbiNative pnpm @('--dir', 'web', 'test') }
        return
    }
    $before = Get-PbiFrontendInputFingerprint
    $alreadyChecked = $before -and $script:FrontendValidation.Fingerprint -ceq $before
    $isExpectedScript = Test-PbiFrontendScriptReusable $command
    # 调用前先清旧凭据, 原生失败或取消时不能留下可复用成功.
    $script:FrontendValidation.Fingerprint = $null
    if ($alreadyChecked -and $isExpectedScript) {
        Write-PbiMessage '复用本轮已通过且输入一致的 Vue 静态检查.'
        $toolArguments = if ($command -eq 'test') { @('vitest', 'run') } else { @('vite', 'build') }
        Invoke-PbiNative pnpm (@('--dir', 'web', 'exec') + $toolArguments)
        # 下一阶段重新取快照, 测试中发生的编辑不会沿用此凭据.
        $script:FrontendValidation.Fingerprint = $before
        return
    }
    Invoke-PbiNative pnpm @('--dir', 'web', $command)
    $after = Get-PbiFrontendInputFingerprint
    if ($before -and $before -ceq $after -and ($alreadyChecked -or $command -eq 'lint' -or $isExpectedScript)) {
        $script:FrontendValidation.Fingerprint = $after
    }
}

<#
.SYNOPSIS 把动作异常映射为入口退出码: 取消 130, 已登记的退出码原样, 其他异常 4.
.PARAMETER Exception 动作、原生边界或并行通道抛出的异常.
.OUTPUTS 整数退出码.
#>
function Get-PbiExitCode([Exception]$Exception) {
    if ($Exception -is [Management.Automation.PipelineStoppedException] -or $Exception -is [OperationCanceledException]) { return 130 }
    if ($Exception.Data.Contains('ExitCode')) { return [int]$Exception.Data['ExitCode'] }
    return 4
}

<# .SYNOPSIS 根据入口选项和终端状态判断是否允许交互式授权, 返回布尔值. #>
function Test-PbiNonInteractive([hashtable]$Options) {
    return ($Options.ContainsKey('NonInteractive') -and $Options.NonInteractive) -or [bool]$env:CI -or [Console]::IsInputRedirected
}

<#
.SYNOPSIS 校验本轮开发产物后注册 Power BI 外部工具, 不修改构建清单或安装版登记.
.PARAMETER Options 已通过入口校验的配置、模式与非交互选择.
.OUTPUTS 无; 产物不匹配、权限不足、取消或文件冲突直接失败, 保留已完成的构建结果.
#>
function Invoke-PbiDevelopmentRegistration([hashtable]$Options) {
    $configuration = $Options.Configuration
    $mode = if ($Options.ContainsKey('DotNetMode')) { $Options.DotNetMode } elseif ($configuration -eq 'Release') { 'without-dotnet' } else { 'with-dotnet' }
    $relative = if ($configuration -eq 'Release') { "artifacts/build/release/win-x64/$mode" } else { 'artifacts/build/debug/win-x64' }
    $destination = [IO.Path]::GetFullPath((Join-Path $script:Root $relative))
    Import-Module (Join-Path $PSScriptRoot 'PublishArtifacts.psm1') -Force
    $manifest = Assert-PbiPublishedArtifacts $destination
    $deployment = if ($mode -eq 'with-dotnet') { 'self-contained' } else { 'framework-dependent' }
    if ($manifest.scope -cne 'All' -or $manifest.configuration -cne $configuration -or $manifest.deploymentMode -cne $deployment) {
        Stop-Pbi 3 '开发外部工具注册前发现产物范围、配置或部署模式不匹配, 未修改登记'
    }
    Import-Module (Join-Path $PSScriptRoot 'installer/ExternalToolRegistration.psm1') -Force
    Write-PbiMessage '开始注册 Power BI 外部工具 pbi-utils (开发).'
    $registration = Register-PbiDevelopmentExternalTool -PublishRoot $destination -Version $manifest.version -NonInteractive:(Test-PbiNonInteractive $Options)
    Write-PbiMessage ('开发外部工具已注册; 重启 Power BI Desktop 后可从外部工具打开并连接当前模型: ' + $registration.Path) 'Success'
}

<# .SYNOPSIS 清理当前仓库的开发版登记, 参数为入口选项, 无返回值; 归属、权限或文件操作失败时抛错. #>
function Invoke-PbiDevelopmentCleanup([hashtable]$Options) {
    Import-Module (Join-Path $PSScriptRoot 'installer/ExternalToolRegistration.psm1') -Force
    $result = Unregister-PbiDevelopmentExternalTool -RepositoryRoot $script:Root -NonInteractive:(Test-PbiNonInteractive $Options)
    if ($result.Removed) {
        Write-PbiMessage ('开发外部工具登记已清理; 请重启 Power BI Desktop: ' + $result.Path) 'Success'
    } else {
        Write-PbiMessage '开发外部工具登记不存在。'
    }
}

<#
.SYNOPSIS 在 package 动作边界内执行 release 的安装包预先生成、延后交付或丢弃, 复用同一打包脚本与事务.
.PARAMETER Options 只含 DotNetMode 的打包选项.
.PARAMETER Context release 内部打包上下文, 含 Source、DeferDelivery、Pending、Discard、MetadataPrefetch 与可选的 MetadataCache.
.NOTES release 入口已检查 makensis; 失败记录 package 阶段并保留原退出码, 只有交付完成才打印完成.
#>
function Invoke-PbiInstallerStep([hashtable]$Options, [hashtable]$Context) {
    $stepOptions = @{ Choice = 'package'; DotNetMode = $Options.DotNetMode }
    $item = Resolve-PbiAction $stepOptions
    $discard = $Context.ContainsKey('Discard') -and $Context.Discard
    $prepare = !$discard -and ($null -eq $Context.Pending)
    if ($prepare) { Write-PbiMessage "开始 package (DotNetMode=$($stepOptions.DotNetMode); 从本轮 staging 生成)" }
    $PbiInvocation = @{ Options = $stepOptions; Action = $item.Name; PackageContext = $Context }
    try { . (Join-Path $PSScriptRoot $item.Script) }
    catch {
        if (!$_.Exception.Data.Contains('Action')) { $_.Exception.Data['Action'] = 'package' }
        throw
    }
    if (!$discard -and !$Context.DeferDelivery) { Write-PbiMessage ("完成 package ({0:N1}s)" -f $Context.Pending.Stopwatch.Elapsed.TotalSeconds) 'Success' }
}

<#
.SYNOPSIS 共用一次 Release/All 检查、测试与 Vue 构建, 按部署模式分别发布 C#、生成并交付安装包.
.PARAMETER Options 已规范化的发布选项. 省略 DotNetMode 时串行生成两包.
.NOTES 本机并行门禁先压缩自包含版, 利用其余通道仍在执行的时间. 串行门禁先交付轻量版.
       只有全部通道通过且首包交付成功后才启动下一模式.
       失败或取消时释放本轮资源, 保留原始退出码和已交付产物. 不跨入口复用验证结果.
#>
function Invoke-PbiRelease([hashtable]$Options) {
    Import-Module (Join-Path $PSScriptRoot 'InstallerMetadata.psm1') -Force
    [string[]]$releaseModes = if ($Options.ContainsKey('DotNetMode')) { $Options.DotNetMode }
    elseif (Test-PbiParallelGate) { 'with-dotnet', 'without-dotnet' }
    else { 'without-dotnet', 'with-dotnet' }
    $releaseShared = if ($releaseModes.Count -gt 1) {
        @{ Inputs = Get-PbiReleaseInputFingerprint; Frontend = $null; Metadata = @{} }
    }
    # CI 在打包步骤同步获取运行时元数据, 不与任何检查、测试或编译重叠.
    $releasePrefetch = if (!(Test-PbiCiEnvironment)) { Start-PbiReleaseMetadataPrefetch $script:Root }
    try {
        foreach ($releaseMode in $releaseModes) {
            Write-PbiMessage "开始 release (DotNetMode=$releaseMode)"
            $releaseBuildOptions = @{ Scope = 'All'; Configuration = 'Release'; DotNetMode = $releaseMode }
            $releasePackageOptions = @{ DotNetMode = $releaseMode }
            $releasePackageContext = @{ DeferDelivery = $true; Pending = $null; MetadataPrefetch = $releasePrefetch }
            if ($releaseShared) { $releasePackageContext.MetadataCache = $releaseShared.Metadata }
            $prepareInstaller = {
                param([string]$Staging)
                if ($releaseShared) {
                    $identity = Get-PbiReleaseFrontendIdentity $Staging
                    if ($null -eq $releaseShared.Frontend) { $releaseShared.Frontend = $identity }
                    elseif ($releaseShared.Frontend -cne $identity) { Stop-Pbi 3 '两份发布产物的版本、SDK 或前端文件不一致, 请重新运行 release' }
                }
                $releasePackageContext.Source = $Staging
                Invoke-PbiInstallerStep $releasePackageOptions $releasePackageContext
            }
            try {
                if ($releaseMode -ceq $releaseModes[0]) {
                    Invoke-PbiVerifyAndBuild $releaseBuildOptions -RegisterExternalTool $false -BeforeDelivery $prepareInstaller
                } else {
                    # 仍走 build.ps1 的前端装入回调, 避免 SDK 自行收集 web/dist. 第二份清单须与首包逐文件一致.
                    Invoke-PbiAction 'buildC#' $releaseBuildOptions -AfterCompile {
                        if ((Get-PbiReleaseInputFingerprint) -cne $releaseShared.Inputs) {
                            Stop-Pbi 3 '双包构建期间发布输入已改变, 请重新运行 release'
                        }
                        Write-PbiMessage '复用本轮已通过的检查、测试和 Vue 构建产物.'
                    } -BeforeDelivery $prepareInstaller
                }
                $releasePackageContext.DeferDelivery = $false
                Invoke-PbiInstallerStep $releasePackageOptions $releasePackageContext
            }
            finally {
                if ($null -ne $releasePackageContext.Pending -and !$releasePackageContext.Pending.Closed) {
                    $releasePackageContext.Discard = $true
                    try { Invoke-PbiInstallerStep $releasePackageOptions $releasePackageContext }
                    catch { [Console]::Error.WriteLine('未交付安装包的临时文件清理失败: ' + $_.Exception.Message) }
                }
            }
        }
    }
    finally {
        if ($null -ne $releasePrefetch) { Stop-PbiReleaseMetadataPrefetch $releasePrefetch }
    }
}

<#
.SYNOPSIS 合并动作先执行 C#, 后执行 Vue; 构建延后交付以包含新前端.
.PARAMETER Family setup、build、test、format 或 check 动作组.
.PARAMETER Action 注册表中的动作名, 单语言返回 false.
.PARAMETER Options C# 的范围、可选配置及构建模式, 不传给 Vue 或测试动作.
.OUTPUTS 合并动作执行后返回 true, 首错保留原退出码.
#>
function Invoke-PbiGroup([string]$Family, [string]$Action, [hashtable]$Options) {
    if ($Action -ne ($Family + 'All')) { return $false }
    if ($Family -eq 'build') {
        $buildOptions = @{ Scope = $Options.Scope; Configuration = $Options.Configuration }
        if ($Options.ContainsKey('DotNetMode')) { $buildOptions.DotNetMode = $Options.DotNetMode }
        Invoke-PbiAction 'buildC#' $buildOptions -AfterCompile {
            Invoke-PbiAction 'buildVue' @{}
        }
        return $true
    }
    $targets = @('C#', 'Vue')
    foreach ($target in $targets) {
        $child = @{}
        if ($target -eq 'C#') {
            $child.Scope = $Options.Scope
            if ($Options.ContainsKey('Configuration')) { $child.Configuration = $Options.Configuration }
        }
        Invoke-PbiAction ($Family + $target) $child
    }
    return $true
}

<# .SYNOPSIS 完整范围使用解决方案, Core 返回 CLI 与无 UI 业务后台的依赖闭包, 用于 C# 格式工具. #>
function Get-PbiFormatTargets([string]$Scope) {
    if ($Scope -eq 'All') { return 'pbi-utils.slnx' }
    foreach ($project in (Get-PbiProjects 'Core')) { "$project/$($project.Split('/')[-1]).csproj" }
}

<#
.SYNOPSIS 在仓库根调用文档审阅工具的检查、生成审阅或合并动作.
.PARAMETER Options 已校验的动作、差异与审阅文件的绝对路径及可选进度开关.
.NOTES 缺少审阅工具的依赖资产返回 3, 审阅工具的诊断及退出码按原生命令传递.
#>
function Invoke-PbiDocumentationReview([hashtable]$Options) {
    $project = $script:DocumentationReviewProject
    if (!(Test-Path -LiteralPath (Join-Path $script:Root "$project/obj/project.assets.json") -PathType Leaf)) {
        Stop-Pbi 3 "文档维护工具的依赖资产缺失. 请先运行 .\run.ps1 -Choice 'setupC#' -Scope All."
    }
    $arguments = @('run', '--project', "$project/DocumentationReview.csproj", '--no-restore', '--')
    switch ($Options.Choice) {
        'checkDocumentation' { $arguments += @('--check', $Options.DiffPath) }
        'prepareDocumentation' { $arguments += @('--prepare', $Options.DiffPath, $Options.OutputPath) }
        'mergeDocumentation' { $arguments += @('--merge', $Options.DiffPath, $Options.ReviewPath) }
    }
    if ($Options.ContainsKey('ShowProgress')) { $arguments += '--progress' }
    Invoke-PbiNative dotnet $arguments
}

<#
.SYNOPSIS 从维护注册表调用限定 handler, 检查必要的依赖资产, 禁止任意字符串执行.
.PARAMETER Name 注册表中的动作名称.
.PARAMETER Options 当前动作参数, 解析时补充范围及配置默认值.
.PARAMETER AfterCompile 内部构建回调, C# 编译后执行, 不接受为 CLI 参数.
.PARAMETER BeforeDelivery 内部构建回调, staging 完成清单后、交付前执行, 参数为 staging 路径, 不接受为 CLI 参数.
.PARAMETER EntryAction 由命令入口直接执行, 完成时输出带时间戳的结果, 包括组合动作.
.NOTES 工具或依赖资产缺失返回 3; 动作失败保留原退出码, 不隐式安装依赖.
       verifyAndBuild 与 release 在启动任何并行通道、预取或编译前核验工具及含测试项目的依赖资产, 前置不足时不启动子进程.
#>
function Invoke-PbiAction([string]$Name, [hashtable]$Options, [scriptblock]$AfterCompile, [scriptblock]$BeforeDelivery, [switch]$EntryAction) {
    $Options.Choice = $Name
    $item = Resolve-PbiAction $Options
    Assert-PbiTools $item.Requires
    if ($item.Name -eq 'release') {
        Assert-PbiDependencyAssets 'All'
        Invoke-PbiRelease $Options
        return
    }
    if ($item.Name -in @('verifyAndBuild', 'buildC#', 'testC#', 'checkC#', 'formatC#')) {
        Assert-PbiDependencyAssets $Options.Scope ($item.Name -ne 'buildC#')
    }
    if ($item.Name -eq 'testScripts') { Assert-PbiDependencyAssets 'Core' -TestProject $script:CliTestProject }
    if ($item.Name -eq 'help') { Show-PbiHelp; return }
    if ($item.Name -eq 'verifyAndBuild') { Invoke-PbiVerifyAndBuild $Options; return }
    $PbiInvocation = @{ Options = $Options; Action = $item.Name; AfterCompile = $AfterCompile; BeforeDelivery = $BeforeDelivery }
    $leaf = !$item.Name.EndsWith('All')
    $timer = [Diagnostics.Stopwatch]::StartNew()
    if ($leaf) {
        $details = @()
        if ($Options.ContainsKey('Scope')) { $details += "Scope=$($Options.Scope)" }
        if ($Options.ContainsKey('Configuration')) { $details += "Configuration=$($Options.Configuration)" }
        if ($Options.ContainsKey('DotNetMode')) { $details += "DotNetMode=$($Options.DotNetMode)" }
        Write-PbiMessage ("开始 $Name" + $(if ($details.Count) { ' (' + ($details -join ', ') + ')' } else { '' }))
    }
    try {
        if ($item.Name -eq 'registerExternalTool') { Invoke-PbiDevelopmentRegistration $Options }
        elseif ($item.Name -eq 'cleanExternalTool') { Invoke-PbiDevelopmentCleanup $Options }
        elseif ($item.Name -in @('checkDocumentation', 'prepareDocumentation', 'mergeDocumentation')) { Invoke-PbiDocumentationReview $Options }
        else { . (Join-Path $PSScriptRoot $item.Script) }
        if ($leaf -or $EntryAction) {
            $completion = if ($Name -eq 'buildC#' -and $AfterCompile) { '构建与打包' } else { $Name }
            Write-PbiMessage ("完成 $completion ({0:N1}s)" -f $timer.Elapsed.TotalSeconds) 'Success' -Timestamp:$EntryAction
        }
    } catch {
        # 保留工具退出码与具体脚本诊断, 嵌套阶段以最先失败的动作为准.
        if (!$_.Exception.Data.Contains('Action')) { $_.Exception.Data['Action'] = $Name }
        throw
    }
}

<#
.SYNOPSIS 根入口统一错误边界, 临时使用 UTF-8, 返回退出码并恢复目录、编码和环境变量.
.PARAMETER Arguments 原始参数数组.
.PARAMETER Action 下层脚本固定动作; 根入口为空.
.PARAMETER Lane 内部并行通道模式, 仅由 lane.ps1 使用; 只执行允许列表中的单个阶段并写回结果记录.
.OUTPUTS 产品约定退出码; 管道被停止时没有返回值.
.NOTES 真实 Ctrl+C 停止管道时 PowerShell 跳过 catch, 只执行 finally; 此时恢复现场, 通道模式补写取消结果并输出取消提示.
       模块不调用 exit: 入口脚本预设 130, 并在自身 finally 中以该值或本函数返回的退出码结束.
#>
function Invoke-PbiEntry([object[]]$Arguments, [string]$Action = '', [switch]$Lane) {
    $timer = [Diagnostics.Stopwatch]::StartNew()
    $savedTools = $script:ValidatedTools
    $savedPrefix = $script:LinePrefix
    $script:ValidatedTools = @{}
    $saved = Get-Location
    $callerFileSystem = $ExecutionContext.SessionState.Path.CurrentFileSystemLocation.ProviderPath
    $savedInputEncoding = [Console]::InputEncoding
    $savedOutputEncoding = [Console]::OutputEncoding
    $savedPipeEncoding = $OutputEncoding
    $environment = @{}
    foreach ($key in @('DOTNET_CLI_TELEMETRY_OPTOUT', 'DOTNET_SKIP_FIRST_TIME_EXPERIENCE', 'DOTNET_GENERATE_ASPNET_CERTIFICATE', 'PNPM_DISABLE_SELF_UPDATE_CHECK')) { $environment[$key] = [Environment]::GetEnvironmentVariable($key, 'Process') }
    $options = @{}
    $laneResult = ''
    $laneName = ''
    # 只有正常返回或进入 catch 才置位; finally 中仍为 false 表示管道被真实 Ctrl+C 停止.
    $settled = $false
    try {
        # 原生命令输出经 PowerShell 管道解码, 必须与 .NET/Node 的 UTF-8 输出一致.
        $utf8 = [Text.UTF8Encoding]::new($false)
        [Console]::InputEncoding = $utf8
        [Console]::OutputEncoding = $utf8
        $OutputEncoding = $utf8
        Set-Location -LiteralPath $script:Root
        $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
        $env:DOTNET_SKIP_FIRST_TIME_EXPERIENCE = '1'
        $env:DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
        $env:PNPM_DISABLE_SELF_UPDATE_CHECK = '1'
        if ($Lane) {
            $laneOptions = ConvertTo-PbiLaneOptions @($Arguments)
            $laneName = $laneOptions.Lane
            $laneResult = $laneOptions.Result
            $script:LinePrefix = "[$laneName] "
            $priority = $script:GateLanes[$laneName]
            # Core 范围逐项目执行格式检查, 该通道自身最长, 不再让出 CPU; 逐个执行时各通道独占本机, 也保持正常优先级.
            if (($laneName -ceq 'checkC#' -and $laneOptions.Scope -ceq 'Core') -or !(Test-PbiParallelGate)) { $priority = 'Normal' }
            if ($priority -ne 'Normal') {
                # 有余量的通道降低自身优先级, 之后启动的原生子进程继承该优先级, 让出关键路径 CPU.
                [Diagnostics.Process]::GetCurrentProcess().PriorityClass = [Diagnostics.ProcessPriorityClass]$priority
            }
            Invoke-PbiGateLaneBody $laneName $laneOptions
            Write-PbiLaneResult $laneResult 0 $laneName ''
            $settled = $true
            return 0
        }
        $options = ConvertTo-PbiOptions @($Arguments)
        if ($Action) {
            if ($options.ContainsKey('Choice')) { Stop-Pbi 2 '下层脚本不接受 Choice' }
            $options.Choice = $Action
        }
        $selectors = @('List', 'Help', 'Choice') | Where-Object { $options.ContainsKey($_) }
        if (@($selectors).Count -gt 1) { Stop-Pbi 2 'List/Help/Choice 互斥' }
        if ($options.ContainsKey('List') -or $options.ContainsKey('Help')) {
            if (@($options.Keys | Where-Object { $_ -notin @('List', 'Help', 'NonInteractive') }).Count) { Stop-Pbi 2 '元命令不接受动作参数' }
            Show-PbiHelp; $settled = $true; return 0
        }
        $fromMenu = !$options.ContainsKey('Choice')
        if ($fromMenu) {
            if ($options.ContainsKey('NonInteractive') -or $env:CI -or [Console]::IsInputRedirected) { Stop-Pbi 2 '非交互调用必须指定 -Choice, 或使用 -Help' }
            Show-PbiHelp
            $choice = Read-Host '选择动作 (q 退出)'
            if ($choice -eq 'q') { $settled = $true; return 0 }
            $options.Choice = $choice
        }
        $item = Resolve-PbiAction $options -PromptForDocumentationPath:$fromMenu
        foreach ($parameter in @('DiffPath', 'OutputPath', 'ReviewPath')) {
            if (!$options.ContainsKey($parameter)) { continue }
            if ([string]::IsNullOrWhiteSpace($options[$parameter])) { Stop-Pbi 2 "$parameter 必须为有效的文件路径" }
            try { $options[$parameter] = [IO.Path]::GetFullPath($options[$parameter], $callerFileSystem) }
            catch [ArgumentException], [NotSupportedException], [IO.PathTooLongException] {
                Stop-Pbi 2 "$parameter 必须为有效的文件路径"
            }
        }
        Invoke-PbiAction $item.Name $options -EntryAction
        if ($item.Name -in @('verifyAndBuild', 'release')) {
            Write-PbiMessage ("$($item.Name) 全部通过 ({0:N1}s)" -f $timer.Elapsed.TotalSeconds) 'Success' -Timestamp
        }
        $settled = $true
        return 0
    }
    catch {
        $settled = $true
        $code = Get-PbiExitCode $_.Exception
        $failedAction = if ($_.Exception.Data.Contains('Action')) { " [$($_.Exception.Data['Action'])]" } else { '' }
        if ($laneResult) {
            $resultAction = if ($_.Exception.Data.Contains('Action')) { [string]$_.Exception.Data['Action'] } else { $laneName }
            Write-PbiLaneResult $laneResult $code $resultAction $_.Exception.Message
        }
        if ($code -eq 130) { Write-PbiMessage "已取消$failedAction (退出码 130)." 'Info' $true -Timestamp:(!$Lane) }
        else { Write-PbiMessage ("执行失败$failedAction (退出码 $code): " + $_.Exception.Message) 'Error' -Timestamp:(!$Lane) }
        return $code
    }
    finally {
        try {
            if (!$settled) {
                if ($laneResult) { Write-PbiLaneResult $laneResult 130 $laneName '已取消' }
                Write-PbiMessage '已取消 (退出码 130).' 'Info' $true -Timestamp:(!$Lane)
            }
        }
        finally {
            $script:ValidatedTools = $savedTools
            $script:LinePrefix = $savedPrefix
            [Console]::InputEncoding = $savedInputEncoding
            [Console]::OutputEncoding = $savedOutputEncoding
            $OutputEncoding = $savedPipeEncoding
            Set-Location -LiteralPath $saved.Path
            foreach ($key in $environment.Keys) {
                if ($null -eq $environment[$key]) { Remove-Item -LiteralPath "Env:$key" -ErrorAction SilentlyContinue }
                else { [Environment]::SetEnvironmentVariable($key, $environment[$key], 'Process') }
            }
        }
    }
}

Export-ModuleMember -Function *-Pbi*
