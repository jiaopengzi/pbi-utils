# 逐项核对时间智能

用 Power BI Desktop 打开 [TimeIntelligence.pbip](../../src/PbiUtils.Infrastructure/SampleData/Assets/pbip/TimeIntelligence/TimeIntelligence.pbip)。两页报表都使用 **1280 × 720** 画布，按“实际大小”显示。核对日固定为 **2026-11-27**。如果 Desktop 提示加载数据，请先刷新模型。

两页按相同顺序列出 51 项，均显示“实际值”“预设值”“判定”“开始日期”和“结束日期”。单日的两列日期相同，累计项给出完整区间，差值和比率的两列日期留空。

- **时间智能核验**按度量值逐行显示。`核验` 计算组切换结果列，在两列日期中，基础度量 `销售额` 从对应期间的筛选范围读取最早和最晚日期。
- **DWMQHY 计算组核验**按计算项逐行显示。每行将计算项应用于 `销售额.D.单位`、`销售额.开始日期` 和 `销售额.结束日期`。例如第一页的 `销售额.03.DOD.%` 对应第二页的 `DOD%`。两页都按未舍入的数值判定。

## 人工复核预设值

日期表和事实表都覆盖 2025-01-01 至 2026-12-31。每天一笔，首日金额为 1，此后每天增加 1。连续期间的累计金额可按 `(首日金额 + 末日金额) × 天数 ÷ 2` 复算，天数含首尾两日。矩阵中的“通过”表示实际值与该日预设相符。复核业务口径时，可逐项查看 `basis` 记录的日期或算式，以及 `numerator`、`denominator` 记录的分子和分母。百分比按底层比率核对。[完整预设清单](expected.json)

| 期间 | 手算依据 | 预设值 |
| --- | --- | ---: |
| AC | 2026-11-27 为第 696 天 | 696 |
| DOD.% | 当天 696，前一天 695 | 1 / 695，约 0.14% |
| WTD | 2026-11-23 至 11-27，金额 692 至 696 | 3,470 |
| PYWTD | 去年相同公历周取整周，2025-11-24 至 11-30，金额 328 至 334 | 2,317 |
| MTD | 2026-11-01 至 11-27，金额 670 至 696 | 18,441 |
| YTD | 2026-01-01 至 11-27，金额 366 至 696 | 175,761 |

## 自动复测

修改期间公式后，可用 [Test-PeriodMatrix.ps1](Test-PeriodMatrix.ps1) 批量复测。在 Desktop 中打开要验证的 PBIP，等待模型加载完成，再从仓库根目录运行以下命令。脚本按工程路径只读连接对应的 Desktop 实例，默认检查产品模板目录中的工程。

```powershell
pwsh -NoProfile -File ./tests/TimeIntelligence/Test-PeriodMatrix.ps1
```

脚本检查两张表的 730 个日期、每日金额和日期筛选关系，随后将两页共 102 行的实际值、预设值、判定和起止日期逐项与预设清单比对。它还核对未筛选时的周累计和年累计、日历首日的周累计，以及互斥筛选和日历外日期下两页的空值与计算组起止日期。次日金额和日历外的空值用于检查两页的“失败”判定。核验失败时命令以非零状态退出。

## 验证新生成的副本

在 pbi-utils 的“时间智能”页展开“生成时间智能”，在页底的“时间智能验证示例”中选择“指定存放目录”，点击“生成验证示例”，再点击“打开存放目录”。也可用以下命令生成。请选择尚无 `TimeIntelligence` 子目录的存放目录。

```powershell
pbi-utils sample generate --verify-time-intelligence --output "D:\PowerBI验证"
```

在 Desktop 中打开生成的 PBIP，再用 `-Project` 指定它的路径。脚本默认从仓库的 `artifacts/build/release/win-x64/without-dotnet` 加载 ADOMD 客户端库。使用已安装的 pbi-utils 时，可用 `-ClientDirectory` 指向含 `Microsoft.AnalysisServices.AdomdClient.dll` 的实际目录。

```powershell
pwsh -NoProfile -File ./tests/TimeIntelligence/Test-PeriodMatrix.ps1 -Project "D:\PowerBI验证\TimeIntelligence\TimeIntelligence.pbip" -ClientDirectory "$env:LOCALAPPDATA\Programs\pbi-utils"
```

## 联合核对 Unit 和 DWMQHY

在验证工程的副本中应用默认标记的 `Unit`，保留 `DWMQHY` 绑定的 `日期[日期]`。用 Desktop 打开该副本，在上述命令末尾加上 `-CheckUnit`。脚本用 MDX 读取未选择单位、常规、万、万亿和 KMB 下的引擎单元格，检查 15 个比率的原值、百分比格式串和显示文本，并用年累计 175,761 核对金额显示。可分别用 Unit 90、DWMQHY 60 和 Unit 0、DWMQHY 2147483647 验证两种优先级顺序。

