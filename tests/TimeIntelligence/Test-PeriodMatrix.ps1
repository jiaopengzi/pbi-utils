# FilePath    : pbi-utils\tests\TimeIntelligence\Test-PeriodMatrix.ps1
# Author      : jiaopengzi
# Blog        : https://jiaopengzi.com
# Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
# Description : 只读连接指定验证 PBIP 所在的真实 Desktop, 独立核对固定事实和 51 行矩阵.

<#
.SYNOPSIS
核对已在 Power BI Desktop 打开的时间智能验证工程. 不一致或无法核验时以异常结束.
.PARAMETER Project
已打开的 TimeIntelligence.pbip 绝对或相对路径. 默认取产品资源目录中的手工模板.
.PARAMETER ClientDirectory
包含 Microsoft.AnalysisServices.AdomdClient.dll 的 pbi-utils 发布目录.
.OUTPUTS
每个期间的实际值、预设值及结果. 任一不一致均在输出明细后报告失败.
#>
[CmdletBinding()]
param(
    [string]$Project = (Join-Path $PSScriptRoot '../../src/PbiUtils.Infrastructure/SampleData/Assets/pbip/TimeIntelligence/TimeIntelligence.pbip'),
    [string]$ClientDirectory = (Join-Path $PSScriptRoot '../../artifacts/build/release/win-x64/without-dotnet')
)
$ErrorActionPreference = 'Stop'
$projectPath = (Resolve-Path -LiteralPath $Project).Path
$projectArgument = '(?:^|\s)(?:"' + [regex]::Escape($projectPath) + '"|' + [regex]::Escape($projectPath) + ')(?=\s|$)'
$instances = @(Get-CimInstance Win32_Process -Filter "Name = 'PBIDesktop.exe'" | Where-Object {
    $_.CommandLine -and $_.CommandLine -match $projectArgument
})
if ($instances.Count -ne 1) { throw "请在 Power BI Desktop 中单独打开此 PBIP, 等待载入后重试: $projectPath" }
$engines = @(Get-CimInstance Win32_Process -Filter "ParentProcessId = $($instances[0].ProcessId) AND Name = 'msmdsrv.exe'")
if ($engines.Count -ne 1) { throw '该 Desktop 没有唯一的模型引擎.' }
$ports = @(Get-NetTCPConnection -State Listen -OwningProcess $engines[0].ProcessId | Select-Object -ExpandProperty LocalPort -Unique)
if ($ports.Count -ne 1) { throw '无法确认模型端口.' }

$library = Join-Path $ClientDirectory 'Microsoft.AnalysisServices.AdomdClient.dll'
[void][Reflection.Assembly]::LoadFrom((Resolve-Path -LiteralPath $library).Path)
$connection = [Microsoft.AnalysisServices.AdomdClient.AdomdConnection]::new("Data Source=localhost:$($ports[0]);Connect Timeout=10")

# 对指定查询严格读取一行, 保留数值、文本和空值的原始类型, 错误由调用方报告.
function Read-ModelRow([string]$Query) {
    $command = $connection.CreateCommand()
    try {
        $command.CommandTimeout = 60
        $command.CommandText = $Query
        $reader = $command.ExecuteReader()
        try {
            if (!$reader.Read()) { throw 'DAX 未返回预期行.' }
            $values = [object[]]::new($reader.FieldCount)
            [void]$reader.GetValues($values)
            if ($reader.Read()) { throw 'DAX 返回多于一行.' }
            return ,$values
        } finally { $reader.Dispose() }
    } finally { $command.Dispose() }
}

# 只接受非空数值, 整数精确比较, 比率允许双精度浮点舍入.
function Test-ExpectedNumber($Value, [double]$Expected, [bool]$IsRate) {
    if ($null -eq $Value -or $Value -is [DBNull] -or $Value -is [string]) { return $false }
    if ($IsRate) { return [Math]::Abs([double]$Value - $Expected) -le 1e-12 }
    return [double]$Value -eq $Expected
}

try {
    $connection.Open()
    $facts = Read-ModelRow @'
EVALUATE ROW (
    "Dates", COUNTROWS ( '日期' ),
    "Keys", DISTINCTCOUNT ( '日期'[日期] ),
    "Facts", COUNTROWS ( '事实' ),
    "FactKeys", DISTINCTCOUNT ( '事实'[日期] ),
    "FirstDay", MIN ( '日期'[日期] ),
    "LastDay", MAX ( '日期'[日期] ),
    "BadAmounts", COALESCE ( COUNTROWS ( FILTER ( '事实', '事实'[金额] <> DATEDIFF ( DATE ( 2025, 1, 1 ), '事实'[日期], DAY ) + 1 ) ), 0 ),
    "MatchedRows", CALCULATE ( COUNTROWS ( '事实' ), '日期'[日期] = DATE ( 2026, 11, 27 ) ),
    "FirstFact", MIN ( '事实'[日期] ),
    "LastFact", MAX ( '事实'[日期] )
)
'@
    if (($facts[0..3] -ne 730).Count -or ([datetime]$facts[4]) -ne [datetime]'2025-01-01' -or
        ([datetime]$facts[5]) -ne [datetime]'2026-12-31' -or $facts[6] -ne 0 -or $facts[7] -ne 1 -or
        $facts[8] -ne $facts[4] -or $facts[9] -ne $facts[5]) {
        throw "两年事实、日期或活动关系不符合夹具: $($facts -join ', ')"
    }

    $oracle = Get-Content -Raw -LiteralPath (Join-Path $PSScriptRoot 'expected.json') | ConvertFrom-Json
    if ($oracle.Count -ne 51 -or @($oracle.id | Sort-Object -Unique).Count -ne 51) { throw '独立预设必须覆盖 51 个不同的期间.' }
    if ($oracle.Count -ne 51 -or @($oracle.id | Sort-Object -Unique).Count -ne 51) { throw '预设清单应包含 51 个不同的期间.' }
    $fields = for ($i = 0; $i -lt $oracle.Count; $i++) {
        $period = $oracle[$i].id
        $unitMarker = if ($period.EndsWith('.%', [StringComparison]::Ordinal)) { '' } else { '.单位' }
        '"m{0}", [销售额.{0:D2}.{1}{2}]' -f $i, $period.Replace(']', ']]'), $unitMarker
    }
    $matrixRow = 'ROW (' + ($fields -join ', ') + ')'
    $slices = @{}
    foreach ($item in '', '实际值', '预设值', '判定') {
        $filter = "'日期'[日期] = DATE ( 2026, 11, 27 )"
        if ($item) { $filter += ", '核验'[核验列] = `"$item`"" }
        $slices[$item] = Read-ModelRow "EVALUATE CALCULATETABLE ( $matrixRow, $filter )"
    }
    # 固定的预设为 696. 改查下一天(697)和日历之外的日期(空白), 验证两类差异都会显示失败.
    foreach ($otherDate in 'DATE ( 2026, 11, 28 )', 'DATE ( 2027, 1, 1 )') {
        $negative = Read-ModelRow @"
EVALUATE CALCULATETABLE (
    ROW (
        "Actual", CALCULATE ( [销售额.00.AC.单位], '核验'[核验列] = "实际值" ),
        "Preset", CALCULATE ( [销售额.00.AC.单位], '核验'[核验列] = "预设值" ),
        "Verdict", CALCULATE ( [销售额.00.AC.单位], '核验'[核验列] = "判定" )
    ),
    '日期'[日期] = $otherDate
)
"@
        $isExpectedActual = if ($otherDate -eq 'DATE ( 2026, 11, 28 )') { $negative[0] -eq 697 } else { $null -eq $negative[0] -or $negative[0] -is [DBNull] }
        if (!$isExpectedActual -or $negative[1] -ne 696 -or $negative[2] -cne '失败') { throw "矩阵未识别核对日期反例: $otherDate" }
    }
    $failures = 0
    for ($i = 0; $i -lt $oracle.Count; $i++) {
        $entry = $oracle[$i]
        $expected = [double]$entry.numerator / $entry.denominator
        $ok = $slices['判定'][$i] -ceq '通过'
        foreach ($item in '', '实际值', '预设值') {
            $ok = (Test-ExpectedNumber $slices[$item][$i] $expected $entry.id.EndsWith('%')) -and $ok
        }
        if (!$ok) { $failures++ }
        [pscustomobject]@{ Period = $entry.id; Actual = $slices['实际值'][$i]; Expected = $expected; Verdict = $slices['判定'][$i]; Pass = $ok }
    }
    if ($failures) { throw "$failures / 51 项与独立预设不一致." }
} finally { $connection.Dispose() }
