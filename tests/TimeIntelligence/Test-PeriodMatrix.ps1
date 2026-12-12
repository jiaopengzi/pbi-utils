# FilePath    : pbi-utils\tests\TimeIntelligence\Test-PeriodMatrix.ps1
# Author      : jiaopengzi
# Blog        : https://jiaopengzi.com
# Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
# Description : 只读连接指定验证 PBIP 所在的真实 Desktop, 核对固定事实和两页期间矩阵.

<#
.SYNOPSIS
核对已在 Power BI Desktop 打开的时间智能验证工程. 不一致或无法核验时以异常结束.
.PARAMETER Project
已打开的 TimeIntelligence.pbip 绝对或相对路径. 默认取产品资源目录中的手工模板.
.PARAMETER ClientDirectory
包含 Microsoft.AnalysisServices.AdomdClient.dll 的 pbi-utils 发布目录.
.PARAMETER CheckUnit
对已额外配置默认 Unit 的验证副本, 读取引擎单元格并核对切换单位前后的数值和格式.
.OUTPUTS
两页每个期间的实际值、预设值、判定和日期范围. 任一不一致均在输出明细后报告失败.
#>
[CmdletBinding()]
param(
    [string]$Project = (Join-Path $PSScriptRoot '../../src/PbiUtils.Infrastructure/SampleData/Assets/pbip/TimeIntelligence/TimeIntelligence.pbip'),
    [string]$ClientDirectory = (Join-Path $PSScriptRoot '../../artifacts/build/release/win-x64/without-dotnet'),
    [switch]$CheckUnit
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

# 逐行返回指定 DAX 查询的原始字段数组, 保留空值, 查询异常向上传播.
function Read-ModelRows([string]$Query) {
    $command = $connection.CreateCommand()
    try {
        $command.CommandTimeout = 60
        $command.CommandText = $Query
        $reader = $command.ExecuteReader()
        try {
            while ($reader.Read()) {
                $values = [object[]]::new($reader.FieldCount)
                [void]$reader.GetValues($values)
                ,$values
            }
        } finally { $reader.Dispose() }
    } finally { $command.Dispose() }
}

# 读取单行 DAX 查询的字段数组, 行数不符时拒绝核验.
function Read-ModelRow([string]$Query) {
    $rows = @(Read-ModelRows $Query)
    if ($rows.Count -ne 1) { throw "DAX 应返回一行, 实际返回 $($rows.Count) 行." }
    return ,$rows[0]
}

# 只接受非空数值, 整数精确比较, 比率允许双精度浮点舍入.
function Test-ExpectedNumber($Value, [double]$Expected, [bool]$IsRate) {
    if ($null -eq $Value -or $Value -is [DBNull] -or $Value -is [string]) { return $false }
    if ($IsRate) { return [Math]::Abs([double]$Value - $Expected) -le 1e-12 }
    return [double]$Value -eq $Expected
}

# 按独立预设构造 MDX 列表. 只读校验每个比率和跨万的年累计, 缺项或格式变化均报错.
function Assert-UnitCells($Oracle) {
    $items = @($Oracle | Where-Object { $_.id.EndsWith('.%') -or $_.id -eq 'YTD' })
    $members = $items | ForEach-Object { '[DWMQHY].[DWMQHY].&[' + $_.id.Replace('.%', '%') + ']' }
    $command = $connection.CreateCommand()
    try {
        $command.CommandTimeout = 60
        $command.CommandText = @"
SELECT {[Measures].[销售额.D.单位]} ON 0,
    {[Unit].[Unit].[All], [Unit].[Unit].&[常规], [Unit].[Unit].&[万], [Unit].[Unit].&[万亿], [Unit].[Unit].&[KMB]}
    * { $($members -join ', ') } ON 1
FROM [Model]
WHERE ([日期].[日期].&[2026-11-27T00:00:00])
CELL PROPERTIES VALUE, FORMATTED_VALUE, FORMAT_STRING
"@
        $cells = $command.ExecuteCellSet().Cells
        $amounts = '175,761.00', '175,761.00', '17.6万', '17.6万', '175.8K'
        if ($cells.Count -ne $amounts.Count * $items.Count) { throw 'Unit 核验返回的单元格数量异常.' }
        for ($i = 0; $i -lt $cells.Count; $i++) {
            $cell = $cells[$i]
            $entry = $items[$i % $items.Count]
            $isRate = $entry.id.EndsWith('.%')
            $expected = [double]$entry.numerator / $entry.denominator
            $display = if ($isRate) { $expected.ToString('0.0%', [Globalization.CultureInfo]::InvariantCulture) } else { $amounts[[Math]::Floor($i / $items.Count)] }
            $format = $cell.CellProperties['FORMAT_STRING'].Value
            if (!(Test-ExpectedNumber $cell.Value $expected $isRate) -or $cell.FormattedValue -cne $display -or ($isRate -and $format -cne '0.0%')) {
                throw "Unit 单元格 $i ($($entry.id)) 异常: $($cell.Value), $format, $($cell.FormattedValue), 预期 $expected, $display"
            }
        }
    } finally { $command.Dispose() }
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
    if ($CheckUnit) { Assert-UnitCells $oracle }
    $fields = for ($i = 0; $i -lt $oracle.Count; $i++) {
        $period = $oracle[$i].id
        $unitMarker = if ($period.EndsWith('.%', [StringComparison]::Ordinal)) { '' } else { '.单位' }
        '"m{0}", [销售额.{0:D2}.{1}{2}]' -f $i, $period.Replace(']', ']]'), $unitMarker
    }
    $matrixRow = 'ROW (' + ($fields -join ', ') + ')'
    # 未筛选时按日历末日累计, 日历首周缺少周一时仍须计入首日.
    $bounds = Read-ModelRow @'
EVALUATE ROW (
    "Week", [销售额.10.WTD.单位],
    "Year", [销售额.47.YTD.单位],
    "FirstDay", CALCULATE ( [销售额.10.WTD.单位], '日期'[日期] = DATE ( 2025, 1, 1 ) )
)
'@
    if ($bounds[0] -ne 2914 -or $bounds[1] -ne 200020 -or $bounds[2] -ne 1) {
        throw "未筛选或日历首周累计值异常: $($bounds -join ', ')"
    }
    # 互斥筛选和日历之外的日期都应产生空集. 保留每一行以区分空值和漏测.
    foreach ($emptyFilter in @(
        "'日期'[日期] = DATE ( 2027, 1, 1 )"
        "KEEPFILTERS ( '日期'[日期] = DATE ( 2026, 11, 27 ) ), KEEPFILTERS ( '日期'[日期] = DATE ( 2026, 11, 28 ) )"
    )) {
        $values = Read-ModelRow "EVALUATE CALCULATETABLE ( $matrixRow, $emptyFilter )"
        $groups = @(Read-ModelRows @"
EVALUATE CALCULATETABLE (
    ADDCOLUMNS (
        VALUES ( '计算组核验'[计算项] ),
        "Actual", [实际值],
        "Start", [开始日期],
        "End", [结束日期]
    ),
    $emptyFilter
)
"@)
        if ($groups.Count -ne $oracle.Count) { throw "空集核验缺少计算项: $emptyFilter" }
        for ($i = 0; $i -lt $oracle.Count; $i++) {
            if ($null -ne $values[$i] -and $values[$i] -isnot [DBNull]) {
                throw "空集下度量值 $($oracle[$i].id) 应为空: $emptyFilter"
            }
        }
        foreach ($group in $groups) {
            if (($null -ne $group[1] -and $group[1] -isnot [DBNull]) -or [string]$group[2] -or [string]$group[3]) {
                throw "空集下计算项 $($group[0]) 的值及起止日期应为空: $emptyFilter"
            }
        }
    }
    $slices = @{}
    foreach ($item in '', '实际值', '预设值', '判定', '开始日期', '结束日期') {
        $filter = "'日期'[日期] = DATE ( 2026, 11, 27 )"
        if ($item) { $filter += ", '核验'[核验列] = `"$item`"" }
        $slices[$item] = Read-ModelRow "EVALUATE CALCULATETABLE ( $matrixRow, $filter )"
    }
    $groupRows = @(Read-ModelRows @'
EVALUATE
SUMMARIZECOLUMNS (
    '计算组核验'[序号],
    '计算组核验'[计算项],
    TREATAS ( { DATE ( 2026, 11, 27 ) }, '日期'[日期] ),
    "Actual", [实际值],
    "Preset", [预设值],
    "Verdict", [判定],
    "Start", [开始日期],
    "End", [结束日期]
)
ORDER BY '计算组核验'[序号]
'@)
    if ($groupRows.Count -ne $oracle.Count) { throw "计算组矩阵行数异常: $($groupRows.Count)" }
    # 固定的预设为 696. 改查下一天(697)和日历之外的日期(空白), 验证两类差异都会显示失败.
    foreach ($otherDate in 'DATE ( 2026, 11, 28 )', 'DATE ( 2027, 1, 1 )') {
        $negative = Read-ModelRow @"
EVALUATE CALCULATETABLE (
    ROW (
        "Actual", CALCULATE ( [销售额.00.AC.单位], '核验'[核验列] = "实际值" ),
        "Preset", CALCULATE ( [销售额.00.AC.单位], '核验'[核验列] = "预设值" ),
        "Verdict", CALCULATE ( [销售额.00.AC.单位], '核验'[核验列] = "判定" ),
        "GroupActual", [实际值],
        "GroupPreset", [预设值],
        "GroupVerdict", [判定]
    ),
    '计算组核验'[计算项] = "AC",
    '日期'[日期] = $otherDate
)
"@
        foreach ($offset in 0, 3) {
            $actual = $negative[$offset]
            $isExpectedActual = if ($otherDate -eq 'DATE ( 2026, 11, 28 )') { $actual -eq 697 } else { $null -eq $actual -or $actual -is [DBNull] }
            if (!$isExpectedActual -or $negative[$offset + 1] -ne 696 -or $negative[$offset + 2] -cne '失败') {
                throw "矩阵未识别核对日期反例: $otherDate, 列偏移 $offset"
            }
        }
    }
    $failures = 0
    for ($i = 0; $i -lt $oracle.Count; $i++) {
        $entry = $oracle[$i]
        $expected = [double]$entry.numerator / $entry.denominator
        $isRate = $entry.id.EndsWith('%')
        # 清单中单日和连续区间以日期起头, 其余算式不应显示单一日期范围.
        $dates = [regex]::Matches($entry.basis, '\d{4}-\d{2}-\d{2}')
        $start = if ($dates.Count) { $dates[0].Value } else { '' }
        $end = if ($dates.Count) { $dates[-1].Value } else { '' }
        $group = $groupRows[$i]
        if ($group[0] -ne $i -or $group[1] -cne $entry.id.Replace('.%', '%')) { throw "计算项名称或排序异常: $($entry.id)" }
        $rows = [ordered]@{
            '度量值' = @($slices['实际值'][$i], $slices['预设值'][$i], $slices['判定'][$i], $slices['开始日期'][$i], $slices['结束日期'][$i])
            'DWMQHY' = $group[2..6]
        }
        foreach ($page in $rows.Keys) {
            $row = $rows[$page]
            $ok = (Test-ExpectedNumber $row[0] $expected $isRate) -and (Test-ExpectedNumber $row[1] $expected $isRate) -and
                $row[2] -ceq '通过' -and [string]$row[3] -ceq $start -and [string]$row[4] -ceq $end
            if ($page -eq '度量值') { $ok = $ok -and (Test-ExpectedNumber $slices[''][$i] $expected $isRate) }
            if (!$ok) { $failures++ }
            [pscustomobject]@{
                Page = $page; Period = $entry.id; Actual = $row[0]; Preset = $row[1]; Expected = $expected
                Verdict = $row[2]; Start = $row[3]; End = $row[4]; Pass = $ok
            }
        }
    }
    if ($failures) { throw "$failures / 102 项与独立预设不一致." }
} finally { $connection.Dispose() }
