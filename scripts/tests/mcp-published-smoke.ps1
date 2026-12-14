# FilePath    : pbi-utils\scripts\tests\mcp-published-smoke.ps1
# Author      : jiaopengzi
# Blog        : https://jiaopengzi.com
# Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
# Description : 用无开发工具 PATH 的正式发布进程验证运行时来源、MCP 发现、业务调用、只读权限与 EOF 退出.

<#
.SYNOPSIS 验证本地 MCP 的正式发布入口; 不修改模型、客户端配置或系统设置.
.PARAMETER PublishRoot 正式发布目录, 以 schemaVersion=3 清单决定运行时验收模式.
.PARAMETER EvidenceRoot 调用方提供的本轮证据目录; 省略时创建唯一目录.
.OUTPUTS PASS 与证据路径; 清单、启动、协议、权限或排空失败时抛出错误.
#>
param(
    [string]$PublishRoot = (Join-Path (Split-Path (Split-Path $PSScriptRoot -Parent) -Parent) 'artifacts/build/release/win-x64/without-dotnet'),
    [string]$EvidenceRoot
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'AcceptanceUserDataLease.ps1')
$acceptanceLease = Enter-AcceptanceUserDataLease
try {
$root = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
Import-Module (Join-Path $root 'scripts/PublishArtifacts.psm1') -Force
. (Join-Path $PSScriptRoot 'PublishedRuntimeSmoke.ps1')
$PublishRoot = [IO.Path]::GetFullPath($PublishRoot)
$manifest = Assert-PbiPublishedArtifacts $PublishRoot
$releaseTag = $manifest['releaseTag']
if ([string]::IsNullOrWhiteSpace($releaseTag)) { throw '发布清单缺少完整发布标签' }
$modeDirectory = if ($manifest.deploymentMode -ceq 'self-contained') { 'with-dotnet' } else { 'without-dotnet' }
$evidence = if ($EvidenceRoot) { [IO.Path]::GetFullPath($EvidenceRoot) } else { Join-Path $root ('artifacts/evidence/mcp-published-' + $modeDirectory + '-' + [DateTime]::UtcNow.ToString('yyyyMMddTHHmmssfffZ') + '-' + [Guid]::NewGuid().ToString('N')) }
$null = New-Item -ItemType Directory -Path $evidence -Force
$executable = Join-Path $PublishRoot 'pbi-utils.exe'
if (!(Test-Path -LiteralPath (Join-Path $PublishRoot 'ModelContextProtocol.Core.dll') -PathType Leaf)) { throw '发布包缺少 MCP SDK' }
foreach ($removed in @('PbiUtils.Agent.dll', 'Microsoft.Agents.AI.dll', 'Microsoft.Extensions.AI.OpenAI.dll', 'OpenAI.dll')) {
    if (Test-Path -LiteralPath (Join-Path $PublishRoot $removed)) { throw "发布包残留内嵌 AI 运行库: $removed" }
}
$start = [Diagnostics.ProcessStartInfo]::new($executable)
$start.WorkingDirectory = $root
$start.UseShellExecute = $false
$start.CreateNoWindow = $true
$start.RedirectStandardInput = $true
$start.RedirectStandardOutput = $true
$start.RedirectStandardError = $true
$start.StandardInputEncoding = [Text.UTF8Encoding]::new($false)
$start.StandardOutputEncoding = [Text.UTF8Encoding]::new($false)
$start.StandardErrorEncoding = [Text.UTF8Encoding]::new($false)
$tracePath = Join-Path $evidence 'mcp-published-host-trace.txt'
Set-PbiSmokeRuntimeEnvironment $start $manifest.deploymentMode $tracePath
$start.ArgumentList.Add('mcp')
$start.ArgumentList.Add('serve')
$process = [Diagnostics.Process]::Start($start)
$errors = $process.StandardError.ReadToEndAsync()
$script:McpSequence = 0
$script:McpMethod = ''
$operationFailure = $null

<#
.SYNOPSIS 发送完整 JSON-RPC 帧并读取同身份终态, 通知不冒充结果.
.PARAMETER Method 官方 MCP 方法.
.PARAMETER Parameters 结构化参数, 仅本验收的只读操作.
.PARAMETER ExpectedProtocolError 负向协议用例的精确错误码, 为空时任何协议错误均失败.
.PARAMETER Handshake 当前进程使用 initialize 协商入口, 结果不要求新版逐请求附加字段.
.OUTPUTS 精确请求的结果; JSON污染、EOF、超时或协议错误抛出失败.
#>
function Invoke-McpSmoke([string]$Method, [hashtable]$Parameters, [Nullable[int]]$ExpectedProtocolError = $null, [switch]$Handshake) {
    $script:McpSequence++
    $script:McpMethod = $Method
    $id = $script:McpSequence
    $request = @{ jsonrpc = '2.0'; id = $id; method = $Method; params = $Parameters } | ConvertTo-Json -Depth 12 -Compress
    $process.StandardInput.WriteLine($request)
    $process.StandardInput.Flush()
    $deadline = [DateTime]::UtcNow.AddSeconds(30)
    while ([DateTime]::UtcNow -lt $deadline) {
        $line = $process.StandardOutput.ReadLineAsync()
        if (!$line.Wait([TimeSpan]::FromSeconds(30))) { throw 'MCP 发布进程响应超时' }
        $text = $line.GetAwaiter().GetResult()
        if ($null -eq $text) { throw 'MCP 发布进程提前退出' }
        $response = $text | ConvertFrom-Json -AsHashtable
        if ($response.jsonrpc -ne '2.0') { throw 'MCP stdout 包含非协议内容' }
        if ($response.ContainsKey('id') -and $response.id -eq $id) {
            if ($null -ne $ExpectedProtocolError) {
                if (!$response.ContainsKey('error') -or $response.error.code -ne $ExpectedProtocolError) { throw "MCP 未返回预期协议错误: $Method" }
                return $response.error
            }
            if ($response.ContainsKey('error')) { throw "MCP 协议错误: $($response.error.code)" }
            if (!$Handshake) {
                $serverInfo = $response.result._meta.'io.modelcontextprotocol/serverInfo'
                if ($response.result.resultType -cne 'complete' -or $serverInfo.name -cne 'pbi-utils' -or $serverInfo.version -cne $releaseTag) { throw 'MCP 新版完成结果或服务身份不符' }
            }
            return $response.result
        }
    }
    throw 'MCP 发布进程没有返回当前请求终态'
}

try {
    $meta = @{
        'io.modelcontextprotocol/protocolVersion' = '2026-07-28'
        'io.modelcontextprotocol/clientInfo' = @{ name = 'pbi-utils-published-smoke'; version = '1' }
        'io.modelcontextprotocol/clientCapabilities' = @{}
    }
    $discovery = Invoke-McpSmoke 'server/discover' @{ _meta = $meta }
    if (@($discovery.supportedVersions).Count -ne 1 -or $discovery.supportedVersions[0] -cne '2026-07-28') { throw 'MCP 发布包没有广告支持的逐请求协议版本' }
    if (!$discovery.capabilities.ContainsKey('tools') -or $discovery.capabilities.ContainsKey('resources') -or $discovery.capabilities.ContainsKey('prompts')) { throw 'MCP 发布包能力声明不符合实际工具服务' }
    $unsupportedMeta = $meta.Clone()
    $unsupportedMeta['io.modelcontextprotocol/protocolVersion'] = '2099-01-01'
    $unsupported = Invoke-McpSmoke 'tools/list' @{ _meta = $unsupportedMeta } -ExpectedProtocolError -32022
    if ($unsupported.data.requested -cne '2099-01-01' -or @($unsupported.data.supported).Count -ne 1 -or $unsupported.data.supported[0] -cne '2026-07-28') { throw 'MCP 版本拒绝缺少准确的支持版本信息' }
    $tools = Invoke-McpSmoke 'tools/list' @{ _meta = $meta }
    if (!$tools.ContainsKey('ttlMs') -or $tools.ttlMs -ne 0 -or $tools.cacheScope -cne 'private') { throw 'MCP 工具列表缺少安全缓存提示' }
    $names = @($tools.tools | ForEach-Object name)
    foreach ($method in @('resources/list', 'resources/templates/list', 'prompts/list', 'tasks/list', 'roots/list', 'ping')) {
        $null = Invoke-McpSmoke $method @{ _meta = $meta } -ExpectedProtocolError -32601
    }
    foreach ($required in @('server_info', 'updates_check', 'format_dax', 'format_m', 'format_tmdl', 'scaffold_templates', 'scaffold_plan', 'scaffold_create', 'configuration_plan', 'configuration_apply', 'calendar_preview', 'sample_generate', 'sample_verify_time_intelligence', 'desktop_sample_verifyTimeIntelligence', 'desktop_sessions', 'desktop_model_edit', 'desktop_model_exportTables', 'desktop_documentation_query', 'desktop_documentation_export', 'desktop_configuration_apply', 'desktop_configuration_themeColors')) {
        if ($names -notcontains $required) { throw "MCP 发布包缺少业务工具: $required" }
    }
    foreach ($markerToolName in @('desktop_configuration_apply', 'desktop_scaffold_updateDraft')) {
        $markerTool = @($tools.tools | Where-Object name -CEQ $markerToolName)[0]
        if (($markerTool.inputSchema.'$defs'.dwmqhyMarkers.required -join ',') -cne 'period,startDate,endDate' -or
            ($markerTool.inputSchema.'$defs'.dwmqhyDate.required -join ',') -cne 'table,column') {
            throw "MCP 参数契约缺少 DWMQHY 标记或日期定义: $markerToolName"
        }
        $precedenceSchema = $markerTool.inputSchema.'$defs'.calculationGroupPrecedences
        if (!$precedenceSchema -or $precedenceSchema.additionalProperties -ne $false -or
            $precedenceSchema.properties.Unit.minimum -ne 0 -or
            $precedenceSchema.properties.DWMQHY.minimum -ne 0 -or
            $precedenceSchema.properties.DWMQHY.maximum -ne [int]::MaxValue) {
            throw "MCP 桌面参数契约缺少计算组优先级定义: $markerToolName"
        }
    }
    foreach ($coreToolName in @('configuration_catalog', 'configuration_plan', 'scaffold_plan', 'scaffold_create')) {
        $coreProperties = @($tools.tools | Where-Object name -CEQ $coreToolName)[0].inputSchema.properties
        if ($coreToolName -cne 'configuration_catalog') { $coreProperties = $coreProperties.request.properties }
        $precedenceSchema = $coreProperties.calculationGroupPrecedences
        if (!$precedenceSchema -or $precedenceSchema.additionalProperties -ne $false -or
            ($precedenceSchema.properties.Keys -join ',') -cne 'Unit,DWMQHY' -or
            $precedenceSchema.properties.Unit.type -cne 'integer' -or $precedenceSchema.properties.DWMQHY.type -cne 'integer' -or
            $precedenceSchema.properties.Unit.minimum -ne 0 -or $precedenceSchema.properties.DWMQHY.minimum -ne 0) {
            throw "MCP 业务参数契约缺少计算组优先级定义: $coreToolName"
        }
    }
    if ($names -contains 'desktop_documentation_refresh') { throw 'MCP 发布包仍公开已移除的文档在线更新工具' }
    $edit = @($tools.tools | Where-Object name -CEQ 'desktop_model_edit')[0]
    $editFields = $edit.inputSchema.properties.parameters.properties
    $inspect = @($tools.tools | Where-Object name -CEQ 'desktop_project_inspect')[0]
    $sections = $inspect.inputSchema.properties.read.properties.section.enum
    if ($edit.annotations.readOnlyHint -or $editFields.operation.enum -cnotcontains 'table.deleteBatch' -or
        $editFields.operation.enum -cnotcontains 'table.set' -or $editFields.confirm.type -cne 'boolean' -or
        $sections -cnotcontains 'relationships' -or $sections -cnotcontains 'roles') {
        throw 'MCP 发布包缺少表说明、删表确认或关系与角色读取入口'
    }
    $null = Invoke-McpSmoke 'tools/call' @{ _meta = $meta; name = 'desktop_documentation_refresh'; arguments = @{} } -ExpectedProtocolError -32602
    # 隔离只读发现与设置写授权, 不依赖真实外网或打开浏览器.
    $docPage = Invoke-McpSmoke 'tools/call' @{ _meta = $meta; name = 'desktop_documentation_query'; arguments = @{ parameters = @{ language = 'm'; view = 'alpha'; group = '#'; limit = 1 } } }
    if ($docPage.isError -or @($docPage.structuredContent.rows).Count -ne 1 -or !$docPage.structuredContent.rows[0].name.StartsWith('#') -or
        [string]::IsNullOrWhiteSpace($docPage.structuredContent.version) -or [string]::IsNullOrWhiteSpace($docPage.structuredContent.attribution)) {
        throw 'MCP 发布包未能读取随包 M 目录及其更新时间和来源说明'
    }
    $docDenied = Invoke-McpSmoke 'tools/call' @{ _meta = $meta; name = 'desktop_documentation_export'; arguments = @{ parameters = @{} } }
    if (!$docDenied.isError -or $docDenied.structuredContent.error.code -cne 'MCP_WRITE_DISABLED') { throw '只读 MCP 未拒绝文档导出' }
    $updateTool = @($tools.tools | Where-Object name -CEQ 'updates_check')[0]
    if (!$updateTool.annotations.readOnlyHint -or $names -contains 'desktop_updates_open' -or $names -contains 'updates_install') { throw 'MCP 软件更新权限不符合约定' }
    $updateState = Invoke-McpSmoke 'tools/call' @{ _meta = $meta; name = 'desktop_updates_status'; arguments = @{ parameters = @{} } }
    if ($updateState.isError -or $updateState.structuredContent.settings.source -cnotin @('github', 'gitee')) { throw 'MCP 无法读取当前更新设置' }
    $releasePage = Invoke-McpSmoke 'tools/call' @{ _meta = $meta; name = 'updates_release_page'; arguments = @{} }
    if ($releasePage.isError -or $releasePage.structuredContent.url -cne "https://$($updateState.structuredContent.settings.source).com/jiaopengzi/pbi-utils/releases") { throw 'MCP 固定发布页与所选来源不符' }
    $deniedPreference = Invoke-McpSmoke 'tools/call' @{ _meta = $meta; name = 'desktop_updates_save'; arguments = @{ parameters = @{ automaticCheck = $false } } }
    if (!$deniedPreference.isError -or $deniedPreference.structuredContent.error.code -cne 'MCP_WRITE_DISABLED') { throw '只读 MCP 未拒绝更新设置写入' }
    $invalidUpdate = Invoke-McpSmoke 'tools/call' @{ _meta = $meta; name = 'updates_check'; arguments = @{ source = 'https://example.invalid' } }
    if (!$invalidUpdate.isError -or $invalidUpdate.structuredContent.error.code -cne 'INVALID_UPDATE_SOURCE') { throw 'MCP 更新工具没有拒绝任意来源' }
    $format = Invoke-McpSmoke 'tools/call' @{ _meta = $meta; name = 'format_dax'; arguments = @{ text = 'SUM(Sales[Amount])' } }
    $mSource = 'let Source={1..3} in Source'
    $expectedM = "let`n  Source = {1 .. 3}`nin`n  Source"
    $formattedM = Invoke-McpSmoke 'tools/call' @{ _meta = $meta; name = 'format_m'; arguments = @{ text = $mSource } }
    if ($formattedM.isError -or $formattedM.structuredContent.language -cne 'm' -or $formattedM.structuredContent.executed -ne $false -or $formattedM.structuredContent.text -cne $expectedM) {
        throw 'MCP 发布包 Power Query M 格式化结果不符'
    }
    $catalog = Invoke-McpSmoke 'tools/call' @{ _meta = $meta; name = 'configuration_catalog'; arguments = @{} }
    $unit = @($catalog.structuredContent.templateQueries | Where-Object id -CEQ 'Unit')
    if ($catalog.isError -or $unit.Count -ne 1 -or $unit[0].kind -cne 'calculationGroup' -or $unit[0].expression -notmatch 'calculationItem KMB' -or
        $unit[0].precedence -ne 90 -or $unit[0].expression -notmatch '(?m)^\t\tprecedence: 90\r?$' -or
        $unit[0].expression.Split('FIND ( ".单位" & ".", MeasureName & ".", 1, 0 )', [StringSplitOptions]::None).Count -ne 4) {
        throw 'MCP 发布目录缺少默认使用 .单位 的计算组模板'
    }
    # 51 个计算项和 15 个动态格式均使用大小写敏感的 FIND. 默认 .D 必须匹配完整分段.
    $dwmqhy = @($catalog.structuredContent.templateQueries | Where-Object id -CEQ 'DWMQHY')
    if ($dwmqhy.Count -ne 1 -or $dwmqhy[0].kind -cne 'calculationGroup' -or $dwmqhy[0].queryGroup -cne '' -or
        $dwmqhy[0].precedence -ne 60 -or $dwmqhy[0].expression -notmatch '(?m)^\t\tprecedence: 60\r?$' -or
        [regex]::Matches($dwmqhy[0].expression, '(?m)^\t\tcalculationItem ').Count -ne 51 -or
        $dwmqhy[0].expression -notmatch [regex]::Escape("'Calendar'[Dates]") -or
        $dwmqhy[0].expression.Split('FIND ( ".D" & ".", MeasureName & ".", 1, 0 )', [StringSplitOptions]::None).Count -ne 52 -or
        $dwmqhy[0].expression.Split('FIND ( ".D" & ".", SELECTEDMEASURENAME () & ".", 1, 0 )', [StringSplitOptions]::None).Count -ne 16 -or
        $dwmqhy[0].expression.Split('FIND ( ".开始日期" & ".", MeasureName & ".", 1, 0 )', [StringSplitOptions]::None).Count -ne 52 -or
        $dwmqhy[0].expression.Split('FIND ( ".结束日期" & ".", MeasureName & ".", 1, 0 )', [StringSplitOptions]::None).Count -ne 52) {
        throw 'MCP 发布目录缺少完整的 DWMQHY 单表计算组预览'
    }
    $formattedUnit = Invoke-McpSmoke 'tools/call' @{ _meta = $meta; name = 'format_tmdl'; arguments = @{ text = $unit[0].expression } }
    if ($formattedUnit.isError -or $formattedUnit.structuredContent.executed -ne $false -or $formattedUnit.structuredContent.text -cne $unit[0].expression) {
        throw '只读 MCP 的 TMDL 格式化与辅助表 Unit 目录不一致'
    }
    $customCatalog = Invoke-McpSmoke 'tools/call' @{
        _meta = $meta
        name = 'configuration_catalog'
        arguments = @{
            unitMarker = '金额*?'
            dwmqhyMarkers = @{ period = '.数*?~"值.'; startDate = '.起*'; endDate = '.止?' }
            dwmqhyDate = @{ table = "财务'日期"; column = '日期键' }
            calculationGroupPrecedences = @{ Unit = 18; DWMQHY = 72 }
        }
    }
    $customUnit = @($customCatalog.structuredContent.templateQueries | Where-Object id -CEQ 'Unit')
    # 四个单位计算项均保留原值, 仅三个动态格式使用自定义标记. FIND 中 * 和 ? 按字面匹配.
    if ($customCatalog.isError -or $customUnit.Count -ne 1 -or $customUnit[0].expression.Split('FIND ( "金额*?", MeasureName, 1, 0 )', [StringSplitOptions]::None).Count -ne 4 -or
        [regex]::Matches($customUnit[0].expression, '(?m)^\t\tcalculationItem \S+ = SELECTEDMEASURE \(\)\r?$').Count -ne 4 -or
        $customUnit[0].precedence -ne 18 -or $customUnit[0].expression -notmatch '(?m)^\t\tprecedence: 18\r?$') {
        throw 'MCP 发布目录未按字面标记和优先级预览 Unit'
    }
    $customDwmqhy = @($customCatalog.structuredContent.templateQueries | Where-Object id -CEQ 'DWMQHY')
    if ($customDwmqhy.Count -ne 1 -or
        $customDwmqhy[0].precedence -ne 72 -or $customDwmqhy[0].expression -notmatch '(?m)^\t\tprecedence: 72\r?$' -or
        $customDwmqhy[0].expression.Split('FIND ( ".数*?~""值.", MeasureName, 1, 0 )', [StringSplitOptions]::None).Count -ne 52 -or
        $customDwmqhy[0].expression.Split('FIND ( ".数*?~""值.", SELECTEDMEASURENAME (), 1, 0 )', [StringSplitOptions]::None).Count -ne 16 -or
        $customDwmqhy[0].expression.Split('FIND ( ".起*" & ".", MeasureName & ".", 1, 0 )', [StringSplitOptions]::None).Count -ne 52 -or
        $customDwmqhy[0].expression.Split('FIND ( ".止?" & ".", MeasureName & ".", 1, 0 )', [StringSplitOptions]::None).Count -ne 52 -or
        !$customDwmqhy[0].expression.Contains("'财务''日期'[日期键]", [StringComparison]::Ordinal) -or
        $customDwmqhy[0].expression.Contains("'Calendar'[Dates]", [StringComparison]::Ordinal)) {
        throw 'MCP 发布目录未按所选日期列、标记和优先级预览 DWMQHY'
    }
    $overlap = Invoke-McpSmoke 'tools/call' @{
        _meta = $meta
        name = 'configuration_catalog'
        arguments = @{ dwmqhyMarkers = @{ period = '.D.'; startDate = '.日期'; endDate = '.日期结束' } }
    }
    if (!$overlap.isError -or $overlap.structuredContent.error.code -cne 'INVALID_SCAFFOLD_REQUEST') {
        throw 'MCP 发布包未拒绝互相包含的 DWMQHY 名称标记'
    }
    $invalidPrecedences = @(
        @{ label = '含字母的文本'; value = '90test'; code = 'INVALID_ARGUMENT' }
        @{ label = '数字字符串'; value = '90'; code = 'INVALID_ARGUMENT' }
        @{ label = '小数'; value = 90.5; code = 'INVALID_ARGUMENT' }
        @{ label = '超出整数范围'; value = 2147483648L; code = 'INVALID_ARGUMENT' }
        @{ label = '负整数'; value = -1; code = 'INVALID_SCAFFOLD_REQUEST' }
    )
    foreach ($invalid in $invalidPrecedences) {
        $rejectedPrecedence = Invoke-McpSmoke 'tools/call' @{
            _meta = $meta
            name = 'configuration_catalog'
            arguments = @{ calculationGroupPrecedences = @{ Unit = $invalid.value } }
        }
        if (!$rejectedPrecedence.isError -or $rejectedPrecedence.structuredContent.error.code -cne $invalid.code) {
            throw "MCP 发布包未拒绝非法计算组优先级: $($invalid.label)"
        }
    }
    if ($format.isError -or $format.structuredContent.text -cne 'SUM ( Sales[Amount] )') { throw 'MCP 正式业务调用失败' }
    $server = Invoke-McpSmoke 'tools/call' @{ _meta = $meta; name = 'server_info'; arguments = @{} }
    if ($server.isError -or $server.structuredContent.version -cne $releaseTag) { throw 'MCP 服务信息的发布标签与清单不一致' }
    $hostInfo = Invoke-McpSmoke 'tools/call' @{ _meta = $meta; name = 'desktop_app_info'; arguments = @{ parameters = @{} } }
    if ($hostInfo.isError -or $hostInfo.structuredContent.version -cne $releaseTag) { throw 'MCP 共享后台的发布标签与清单不一致' }
    $denied = Invoke-McpSmoke 'tools/call' @{ _meta = $meta; name = 'configuration_apply'; arguments = @{ planId = 'unapproved'; approve = 'unapproved' } }
    if (!$denied.isError -or $denied.structuredContent.error.code -cne 'MCP_WRITE_DISABLED') { throw 'MCP 默认只读未强制执行' }
    $desktopDenied = Invoke-McpSmoke 'tools/call' @{ _meta = $meta; name = 'desktop_model_edit'; arguments = @{ parameters = @{} } }
    if (!$desktopDenied.isError -or $desktopDenied.structuredContent.error.code -cne 'MCP_WRITE_DISABLED') { throw 'MCP 桌面模型写入未强制校验启动权限' }
    $process.StandardInput.Close()
    if (!$process.WaitForExit(30000)) { throw 'MCP EOF 后未及时排空退出' }
    if ($process.ExitCode -ne 0) { throw 'MCP 正常关闭返回非零退出码' }
    $stderr = $errors.GetAwaiter().GetResult()
    Set-Content -LiteralPath (Join-Path $evidence 'mcp-published-smoke.stderr.txt') -Value $stderr -Encoding utf8
    $runtimeResolution = Assert-PbiSmokeRuntimeResolution $tracePath $PublishRoot $manifest.deploymentMode
    $process.Dispose()
    $process = $null
    # 独立进程验证当前 Codex 使用的握手入口, 不在同一连接混用两种协议状态.
    $handshakeTracePath = Join-Path $evidence 'mcp-published-handshake-host-trace.txt'
    Set-PbiSmokeRuntimeEnvironment $start $manifest.deploymentMode $handshakeTracePath
    $process = [Diagnostics.Process]::Start($start)
    $errors = $process.StandardError.ReadToEndAsync()
    $initialized = Invoke-McpSmoke 'initialize' @{ protocolVersion = '2025-11-25'; capabilities = @{}; clientInfo = @{ name = 'pbi-utils-handshake-smoke'; version = '1' } } -Handshake
    if ($initialized.protocolVersion -cne '2025-11-25' -or $initialized.serverInfo.name -cne 'pbi-utils' -or $initialized.serverInfo.version -cne $releaseTag) { throw 'MCP initialize 协商或服务身份错误' }
    $process.StandardInput.WriteLine('{"jsonrpc":"2.0","method":"notifications/initialized","params":{}}')
    $process.StandardInput.Flush()
    $handshakeTools = Invoke-McpSmoke 'tools/list' @{} -Handshake
    if (@($handshakeTools.tools).Count -ne $names.Count -or (Compare-Object $names @($handshakeTools.tools.name) -CaseSensitive)) { throw 'MCP 两种入口工具集合不一致' }
    $handshakeFormat = Invoke-McpSmoke 'tools/call' @{ name = 'format_m'; arguments = @{ text = $mSource } } -Handshake
    if ($handshakeFormat.isError -or $handshakeFormat.structuredContent.text -cne $expectedM) { throw 'MCP 握手入口 Power Query M 格式化结果不符' }
    $handshakeDenied = Invoke-McpSmoke 'tools/call' @{ name = 'desktop_model_edit'; arguments = @{ parameters = @{} } } -Handshake
    if (!$handshakeDenied.isError -or $handshakeDenied.structuredContent.error.code -cne 'MCP_WRITE_DISABLED') { throw 'MCP 握手入口绕过默认只读' }
    $process.StandardInput.Close()
    if (!$process.WaitForExit(30000) -or $process.ExitCode -ne 0) { throw 'MCP 握手入口 EOF 未正常退出' }
    $errors.GetAwaiter().GetResult() | Set-Content -LiteralPath (Join-Path $evidence 'mcp-published-handshake-smoke.stderr.txt') -Encoding utf8
    $handshakeRuntimeResolution = Assert-PbiSmokeRuntimeResolution $handshakeTracePath $PublishRoot $manifest.deploymentMode
    @{ status = 'PASS'; package = $modeDirectory; deploymentMode = $manifest.deploymentMode; runtimeResolution = $runtimeResolution; handshakeRuntimeResolution = $handshakeRuntimeResolution; realHostIpc = $true; exitCode = $process.ExitCode; protocol = '2026-07-28'; handshakeProtocol = $initialized.protocolVersion; handshake = 'PASS'; supportedVersions = $discovery.supportedVersions; protocolVersionEnforced = $true; resultMetadata = $true; cacheHints = $true; toolCount = $names.Count; tools = $names; developmentToolsRemovedFromPath = $true; sdkBundled = $true; embeddedAiRemoved = $true; discovery = $true; realFormatter = $true; readOnlyEnforced = $true; eofDrained = $true; thirdPartyAiClient = 'UNRUN'; physicalCleanMachine = 'UNRUN' } |
        ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $evidence 'mcp-published-smoke.json') -Encoding utf8
    Set-Content -LiteralPath (Join-Path $evidence 'mcp-published-smoke.stderr.txt') -Value $stderr -Encoding utf8
    Write-Output "PASS $modeDirectory MCP 逐请求/握手发现、共享后台 IPC、真实格式化、运行时来源、只读拒绝与 EOF 排空."
}
catch {
    $operationFailure = $_
    throw
}
finally {
    if ($null -ne $process) {
        try {
            if (!$process.HasExited) {
                # 先用本客户端 EOF 排空, 超时也只结束该只读 CLI, 共享 Host 不属于进程树清理范围.
                try { $process.StandardInput.Close() }
                catch { [Console]::Error.WriteLine('MCP 标准输入关闭失败, 继续等待本客户端退出: ' + $_.Exception.Message) }
                if (!$process.WaitForExit(30000)) {
                    $process.Kill()
                    if (!$process.WaitForExit(10000)) { throw '只读 MCP 客户端清理超时; 未结束共享后台' }
                }
            }
        }
        catch {
            if ($null -eq $operationFailure) { throw }
            [Console]::Error.WriteLine('MCP 客户端清理失败, 保留原验收错误: ' + $_.Exception.Message)
        }
        finally {
            # 失败也保存本次只读客户端的安全诊断与精确请求阶段, 避免提前退出丢失定位证据.
            if ($null -ne $operationFailure -and $process.HasExited) {
                $errors.GetAwaiter().GetResult() | Set-Content -LiteralPath (Join-Path $evidence 'mcp-published-failure.stderr.txt') -Encoding utf8
                @{ exitCode = $process.ExitCode; requestSequence = $script:McpSequence; method = $script:McpMethod } |
                    ConvertTo-Json | Set-Content -LiteralPath (Join-Path $evidence 'mcp-published-failure.json') -Encoding utf8
            }
            $process.Dispose(); $process = $null
        }
    }
}

}
finally { $acceptanceLease.Dispose() }
