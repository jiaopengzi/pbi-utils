<!--
 * FilePath    : pbi-utils\README.md
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 面向使用者介绍下载安装、模型操作、工程创建与 MCP 接入.
-->

# pbi-utils

面向 Windows 的 Power BI 辅助工具，用于查看和编辑模型、管理度量值、创建 PBIP 工程、生成示例数据，以及配置日期表、时间智能和 DAX UDF。提供中文与英文界面，也可通过命令行或本地 MCP 接入支持该协议的 AI 客户端。

[GitHub 下载](https://github.com/jiaopengzi/pbi-utils/releases) · [Gitee 下载](https://gitee.com/jiaopengzi/pbi-utils/releases) · [更新记录](CHANGELOG.md) · [反馈问题](https://github.com/jiaopengzi/pbi-utils/issues)

## 下载与安装

当前分发面向 **Windows x64**。在发布页面选择所需版本并阅读对应发布说明。正式版使用 `vX.Y.Z`，内测版使用 `vX.Y.Z-alphaN`，预览版使用 `vX.Y.Z-betaN`，候选版使用 `vX.Y.Z-rcN`。安装向导显示对应的完整发布标签。

1. 下载发布附件 `pbi-utils-<发布标签>-win-x64-without-dotnet.zip`，解压后运行其中的 `pbi-utils-<发布标签>-win-x64-without-dotnet-setup.exe`。例如，标签 `v2.0.0-rc1` 对应 `pbi-utils-v2.0.0-rc1-win-x64-without-dotnet.zip`。
2. 在向导的许可页阅读项目及第三方许可，勾选“我接受以上许可条款”，然后点击“下一步”。向导会显示运行环境检查进度，检查通过后自动进入“选择安装位置”。默认目录为 `%LOCALAPPDATA%\Programs\pbi-utils`。
3. 安装完成后，从桌面或开始菜单启动 pbi-utils。快捷方式可在安装时选择是否创建。

轻量安装器会检查 **x64 .NET Desktop Runtime** 和 **Microsoft Edge WebView2 Evergreen Runtime** 是否达到该安装包的最低版本。.NET 需要匹配应用的主次版本，接受同系列的更新补丁。组件缺失或版本过低时，向导提供安装或更新入口，并在完成后复检。安装运行环境及注册 Power BI 外部工具时，可能需要 Windows 管理员授权。使用本软件无需安装开发 SDK、Node.js 或 pnpm；连接本地模型需要另行安装 Power BI Desktop。

安装完成后，重启 Power BI Desktop，即可在“外部工具”中使用 **pbi-utils** 打开并连接当前报表的本地模型。也可以直接启动 pbi-utils，在连接页选择目标。

## 主要功能

| 功能 | 可以做什么 |
| --- | --- |
| 模型连接 | 打开本地 PBIP/PBIX，连接已运行的 Power BI Desktop，或只读连接 Power BI Service、SSAS / XMLA |
| 度量值 | 查看、搜索、新增、编辑、删除和批量修改；在本地格式化 DAX |
| 格式 | 无需连接模型，独立编辑和格式化 DAX、Power Query (M) 或 TMDL |
| 文档 | 离线查阅 DAX 与 Power Query M 函数，按分类或首字母浏览、搜索、更新目录和导出网站四页 |
| 表格模型 | 编辑表说明，查看字段、统计、关系和角色，导出 CSV 或 Excel，向当前模型添加辅助表或计算组 |
| 模板度量值 | 管理可复用的度量配置，编辑文本值或 DAX 公式，选择 TMDL 或 Config 模式 |
| 日期与时间智能 | 按需选择日期字段、农历、工作日和期间指标，预览生成的代码 |
| DAX UDF | 浏览与导入函数包、选择精确版本、管理本地函数，检查未使用函数 |
| 新建 PBIP | 从内置空白模板或自定义模板创建工程，组合模拟数据、度量值、日期与 UDF |
| 示例数据 | 生成零售业务示例数据，查看统计并追加新的日期区间 |
| 网站与设置 | 访问 pbi-utils 作者主站，切换界面语言、DAX 格式偏好，管理日志、更新与 MCP 连接 |

## DAX 与 Power Query M 函数文档

打开侧栏“文档”，选择 DAX 或 M 的分类、A–Z 视图。可按名称或简介搜索，函数名会高亮匹配的文字。点击目录项可查看该组函数。安装包自带一份目录，首次打开即可离线阅读。中文和英文原文链接在系统浏览器中打开；有已核实 SQLBI 文档的 DAX 函数还提供 DAX Guide 链接。

安装包内置 pbi-utils 根据官方函数行为独立编写的中英文用途简介，例如输入“构造表”可查找 M 的 `#table`。页脚的更新时间和来源说明来自随包目录。开发者核对并审阅官方变化后，更新的目录随软件新版本交付。

选择“导出 HTML”及本机目录，可将随包目录生成为四份可独立打开的网页：`dax-category.html`、`dax-sort.html`、`m-category.html`、`m-sort.html`。网页支持搜索高亮和返回顶部。目录更新时间按阅读设备的系统时区显示，精确到秒；禁用网页脚本时采用导出机器的时区。已有同名文件时会先询问覆盖，仅这四个名称参与导出。

CLI 和 MCP 使用同一份随包目录。以下 PowerShell 示例分别演示离线查找 `#table` 和导出四页。请将输出位置换成本机目录；覆盖同名文件时在导出参数里加入 `"allowOverwrite":true`。

```powershell
'{"name":"desktop_documentation_query","arguments":{"parameters":{"language":"m","view":"alpha","search":"#table"}}}' | .\pbi-utils.exe desktop session --json
'{"name":"desktop_documentation_export","arguments":{"parameters":{"outputPath":"C:/Reports/doc"}}}' | .\pbi-utils.exe desktop session --allow-write --json
```

## 连接模型并开始使用

如只需排版代码，可直接打开侧栏“格式”。默认显示 DAX，此页的 DAX 使用 Long 样式。切换语言页签或临时离开页面，当前窗口会保留各自的草稿。粘贴代码后点击“格式化”或在编辑器内按 `Ctrl+Enter`，按 `Ctrl+Z` 可撤销。当前页签有代码时，可点击“复制”复制完整原文。内容为空或只有空白时，“复制”和“格式化”均不可用。单次输入和输出各限 16,000 个 UTF-16 代码单元，例如“中”计 1 个，“😀”计 2 个。结果另受传输大小限制。格式化在本机处理文本，不执行代码或写入模型。

粘贴完整 DAX 定义时，格式页保留度量名中的标点和连续空格，并将正文排在 `名称 =` 的下一行。例如，`Net--Gross = 1` 会保留名称 `Net--Gross`。在普通算式中写行尾注释时，可在 `--` 前留一个空格，使它与名称明确区分。单独粘贴 `2024  -  2025 = 1` 会按带连续空格的名称处理；需要比较两个年份的差值时，可写成 `(2024 - 2025) = 1`。

### 本地 Power BI Desktop

在“连接 → Power BI Desktop”中，实例列表会自动更新。每个实例的进程信息下方显示已核验的报表完整路径，便于区分同名报表。卡片上的“报表页面”从 Desktop 报表视图的页面标签读取，包含隐藏页。在数据视图等无法读取标签栏的情况下，卡片显示 0。要查看实际页数，请切回 Desktop 的报表视图，再点击“刷新实例”。选择已打开的实例，或选择 `.pbip` / `.pbix` 文件。文件入口会打开 Power BI Desktop，等待模型就绪后连接；同一文件已经打开时会尝试复用该实例。连接成功后进入模型页。

**在 pbi-utils 应用模型修改后，请到 Power BI Desktop 保存报表文件。** 模型提交成功与 PBIP/PBIX 文件保存是两件事。日期表等数据定义改变后，还需在 Desktop 中刷新相应表；pbi-utils 不自动刷新业务数据源。

每个窗口只有一个当前模型。应用会监听已连接的 Desktop、Power BI Service 和 SSAS / XMLA 模型。通过 pbi-utils 向当前 Desktop 模型提交修改后，顶栏会提醒保存报表。仅打开文件或刷新模型不会触发此提醒。关闭对应的 Desktop 实例，或远端模型持续无法访问时，应用会自动断开并提示。若有尚未提交的编辑草稿，可在提示窗口复制到本地文件保存。可通过顶栏刷新或断开，再到连接页切换目标。取消文件打开的等待不会关闭已经启动的 Power BI Desktop 窗口。

pbi-utils 读取 Desktop 中的在线语义模型，不直接解包或改写 PBIX，也不编辑在线报表的视觉对象布局。仅实时连接云端语义模型、没有本地模型的报表，请改用 Power BI Service 入口连接原语义模型。

### Power BI Service 与 SSAS / XMLA

| 来源 | 连接方式 | 模型权限 |
| --- | --- | --- |
| Power BI Desktop | 已打开实例，或本地 PBIP/PBIX 文件 | 支持本地模型编辑 |
| Power BI Service | 工作或学校账号登录后选择工作区与语义模型；支持全球版和世纪互联 | 只读 |
| SSAS / XMLA | 填写服务器与数据库，按界面选择适用身份 | 只读 |

远端可读取的内容取决于账号权限、服务能力与租户设置；部分模型可能只提供有限的元数据。SSAS 可使用当前 Windows 身份或指定 Windows 账号，保存的密码不会回填到网页。Service 登录通过微软系统浏览器完成。

### 查看、编辑与导出

Power BI Desktop、Power BI Service 和 SSAS / XMLA 的连接卡片依次显示兼容级别、表、关系、角色、度量值和报表页面。关系和角色已知为空时显示 `0`，来源未提供时显示 `-`。例如，部分 Service 工作区只提供有限的架构信息。

在“模型 → 表格模型”中，点击表、关系或角色的标题可展开或收起对应分区。关系列出两端字段、启用状态、基数与交叉筛选方向，基数中的 `*` 表示多端。展开角色可按表查看和复制行级安全 DAX，并查看特殊模型权限及表、列访问限制。修改模型后可点击“刷新模型”查看最新定义。

- 要修改**表说明**，请展开可写模型中的表，在字段清单下方的“编辑信息”中修改或清空说明，点击“应用”。每张表的草稿独立保留，筛选表格不会改变提交目标。连接 Power BI Desktop 时，提交模型后还需在 Desktop 中保存报表。
- **度量值**：单选查看和编辑，多选进行批量属性修改或格式化。多选格式化时，应用在本机自动分批处理，显示已处理数量，并跳过没有 DAX 的度量值。DAX 格式默认 Long，也可切换 Short。检查预览后点击“保存格式化结果”，将修改一次提交。
- **表格模型**：打开页面时自动读取表统计，可点击“刷新统计”重新读取。Power BI Service 查询当前账号可见的实际行数。Desktop 和 SSAS / XMLA 从引擎存储信息获取行数，DirectQuery 等缺少完整存储统计的表显示 `-`。存储大小仅在引擎提供完整存储信息时显示。勾选表后可导出 CSV 或 Excel，默认每表抽样最多 100 行，也可调整上限或选择全部数据。Excel 将多张表写入同一工作簿的不同工作表。
- **模板度量值**：打开模型后，模板按名称匹配已有度量，回填其当前值或公式。在表格的“值类型”列切换“文本”或“DAX”。值、显示文件夹和描述都可直接编辑。点击操作列的铅笔图标，或在这三个字段中按 F2，可打开该行的详细编辑面板。显示文件夹限单行，描述支持多行，可拖动描述框右下角调整大小。两者都可留空，首尾不能有空白。点击“保存”后回填表格，最后点击“写入模板度量值”应用到当前模型。例如，将 `SELECTEDVALUE ( RefreshTime[RefreshTime] )` 设为公式，两种模式都会把它写入度量正文。文本值在 TMDL 模式下保存为字符串，在 Config 模式下从配置表按名称读取。修改工程 `pbi-utils/config.json` 中的文本值后，请在 Desktop 刷新配置表；修改其中的公式后，请在 pbi-utils 重新读取模板配置并应用。
- **删除所选表**：先检查整批表的模型依赖。若保留的对象仍引用所选表，应用列出引用并阻止整批删除。仅有关联关系时，确认后在同一事务中移除相关关系和所选表。自动日期层次结构也可能依赖隐藏表。请另行核查报表视觉对象的引用，提交后在 Desktop 保存报表。

- **辅助表**：在“模型 → 表格模型 → 辅助表”勾选需要的项并应用。`Hour24`、`MQHY` 和 `RefreshTime` 加载为表，`TypeDetails` 保留为 Power Query 查询。这四项可以分别指定查询组。`Unit` 是计算组，提供“常规”“万”“万亿”和“KMB”四种显示方式，默认对名称包含 `.单位` 的度量值应用单位格式，例如 `销售额.单位`。可在 `Unit` 行自定义匹配标记，展开 TMDL 查看带语法高亮的定义，或复制包含当前标记的格式化文本。标记不能为空或全为空白。添加计算组会在模型中启用“禁止隐式度量值”。同名表的结构不兼容时，确认后会按模板整表替换，原列、度量值及计算项可能被移除。请先核对确认框中的名称以及报表视觉对象的引用。提交后请在 Power BI Desktop 刷新并保存报表，再使用新数据和计算项。

在模型页选择一个或多个度量值并点击“删除”，确认窗口会列出每个度量值及其所属表。取消会保留全部度量值。确认后应用检查模型内依赖，发现引用时会拦截删除，并按待删度量值列出查到的引用度量值及其所属表。报表视觉对象中的引用仍需自行核查。只读来源不提供模型写入；统计和导出使用当前账号可见的数据。

## 新建工程与示例数据

在“新建”中选择内置 **blank** 或自定义模板，填写项目名和输出目录，再按需配置模拟数据、模板度量值、日期与时间智能、UDF。可选步骤不必全部启用，基础信息有效后即可创建。

在模板步骤展开“辅助表”可逐项勾选或全选，也可以先预览或复制每项的定义。创建工程后可在模型页继续添加辅助表。

启用模拟数据时，新工程的模型视图使用示例布局，包含“所有表”“产品”“组织”“客户”“日期”“MQHY”和“度量”七个页签。每个页签只保留新模型中存在的对应表；自定义日期表名称或使用编号日期列时，日期关系会绑定实际字段。关闭模拟数据时沿用所选模板的布局。

创建成功后可打开工程目录，或点击“Power BI Desktop 打开”连接新模型。后续度量值、日期与 UDF 配置在“模型”中继续操作。

首次给已有空白 PBIP 配置模拟数据时，应用会同时创建示例表之间的标准关系、基础度量，以及这些度量使用的辅助表。要按日期筛选订单和销售目标，可在同次配置中选择日期表及所需字段；日期关系会绑定对应的实际列。同批显式配置的模板度量会覆盖或隐藏同名基础度量。

自定义模板通过新建页的模板管理入口维护，每个模板应包含一个完整 PBIP 及其本地报表、模型文件。新建工程的 PBIP 位于 `pbip/` 子目录。整体移动工程后，可将 `PbiUtilsProjectRoot` 更新为新的工程根目录，让 Power Query 从新位置刷新数据。含模拟数据的新建工程仅支持在原目录继续追加，手动修改该参数后无法验证生成归属。

“示例”页可独立生成零售业务的 11 张 CSV 表及配套 PBIP，设置产品与门店数量、入库周期和日期范围。全量和追加都在门店本次生成区间内按填写的天数结算入库，期末结算剩余数量。订单只关联下单日前已注册的客户，无符合条件的客户时留空。配套日期表包含农历字段，支持 2000 至 2099 年。复制或移动这类示例后，请在新副本的 Power Query 中将 `Path` 参数改为新位置的 `data` 目录，再刷新报表。

独立示例全量生成和追加时，配套日历都覆盖实际送货日期，包括次年送达的订单。向带报表的独立示例追加前，应用会核对报表的 `Path` 与所选 `data` 目录、检查报表引用的 CSV 是否齐全，并确认入库、订单、订单明细和销售目标分区分别读取本次要更新的文件。若分区改绑同目录的快照，应用会指出分区、实际文件和预期文件，保留工程内所有文件。纯 CSV 示例追加需要保留商品、门店、客户、入库、订单主表和订单明细六张表（T00 至 T05）。销售目标表（T06）可选，已删除的目标表会保持缺失。

追加前按模型的大小写规则核对商品、门店、客户及订单编号和对应引用。例如，`SC_0001` 和 `sc_0001` 作为两条门店记录时，提示会指出两行。带报表的独立示例还会检查每家门店的城市 ID 能否在城市表中找到。商品成本价可以为零，须填写有效数值。历史记录无效时，提示会指出 CSV、行号和字段。

入库件数和销售件数都须为正整数。历史入库可以早于门店开业，用于记录开业前备货；新生成的入库记录落在门店营业期内。每个历史订单须有明细，下单日须在门店营业期间，含开店日和关店日。应用也会校验售价、明细成交额、送货日和门店月目标的有效日期。

从“新建”生成的工程，如果模型直接使用这 11 张 CSV，也可在“示例”页选择包含 `data` 和 `pbip` 的工程根目录追加。跨年追加会同步扩展已绑定的日期表，并更新模型记录的 CSV 摘要，之后仍可继续配置。自定义映射无法核实时，应用会在改写前说明原因。清空会删除固定示例 CSV 及整个配套 `pbip` 目录，包含自行放入该子目录的文件，执行前请核对。生成示例不会自动修改当前连接的模型。

订单明细先确定产品单价和两位小数的成交折扣，再将“产品销售价格 × 折扣比例 × 产品销售数量”四舍五入到分，得到该行的“产品销售金额”。将各行金额相加即可核对门店实绩，销售目标也使用这份实绩。旧示例明细若按 CSV 字段复算不一致，追加会指出差异所在行；可在新目录全量生成。

销售目标 CSV 每家门店每月一行，记录当月目标和有效起止日期。配套报表将目标按有效期内的自然日分摊，金额精确到分，日目标之和等于月目标。截止日在月中时，当月只计截至当天的目标。营业期间没有销售的月份目标为零。

对有销售的月份，以销售额合计除以目标合计计算完成率。整体为 98%–110%，大区和省份为 90%–120%，城市和门店为 70%–140%。季度、年度及全期按同一口径汇总。追加订单后，目标会随实绩重算。使用旧结构的示例可在新目录全量生成，以取得配套的目标 CSV 和报表。

## 日期、时间智能与 UDF

日期配置提供公历、农历、状态和自定义描述等字段。纯公历范围为 1900–2100 年，含农历字段时为 2000–2099 年。带 `Short` 后缀的 8 个日期字段使用两位年份，排在各自的完整字段之后，也可以独立选择。例如 `YearQuarterQ` 显示 `2023Q1`，`YearQuarterQShort` 显示 `23Q1`，数值字段 `YearQuarterShort` 显示 `2301`。缩写值在相隔 100 年时会重复。

新建日期表默认勾选推荐的 15 个字段，“字段加编号”默认关闭。启用编号后，列名前缀按完整字段目录的分组顺序从 `C01` 递增到 `C71`。筛选或部分勾选时，仍使用字段在完整目录中的位置。

连接模型后，“日期表”会显示已核验的 pbi-utils 日期表名称、年份、字段、编号、工作周和逐日覆盖。模型没有可识别的 pbi-utils 日期表时，页面显示默认配置。刷新模型时会更新尚未编辑的日期配置，并保留正在编辑的草稿。

点击“清空”会取消勾选可选日期字段，保留日期键和模型引用的必需字段。

日期状态有工作日、周末、补班、调休和假期五种。默认按所选工作周生成，周六、周日未选中时为周末，其余未选中的日期为调休。可在“自定义覆盖”中指定某天的状态和描述。批量导入支持 CSV 和 TSV，表头为 `date,status,description` 或 `日期,状态,描述`。点击“插入示例”可填入表头和当天日期，修改后解析并确认导入草稿。

可预览和复制生成的 Power Query M 函数及调用代码。要接管已有日期表，在模型页输入原表名并点击“应用日期表”。已有表需要单一 M 导入分区和日期类型的 `dates` 列（名称忽略大小写）。确认覆盖后，保留日期键，其余列按本次所选字段和编号生成。若有关系引用即将移除或改变类型的列，仍可预览；应用时会弹出常驻警告，列出每条关系和两端字段。可复制原始关系的 TMDL 脚本自行备份，从全部日期字段中筛选并选择新字段（会一并加入本次输出），或一键选择解除全部关系。点击“继续应用日期表”并确认覆盖后，关系和日期表一并更新。直接关闭会保留原模型。日历按整日生成，日期键值不带时间。在已连接的 Power BI Desktop 中提交后，按提示刷新该表并保存报表。

更新已有日期表时，如果界面提示将移除旧 `Holiday` 列，请先检查报表视觉对象是否仍引用它。模型内仍有依赖时，应用会阻止此次更新。每个时间智能指标直接使用所选基础度量值和日期列，单独勾选差值或增长率也只生成该项。去年同周沿用日期整表筛选，按周一开始的公历周号取去年整周。

时间智能度量名以基础度量名开头，后接点号分隔的序号和期间代码。生成时自动继承基础度量名中的 `.单位` 或 `.%`，例如 `销售金额.单位` 的 AC 为 `销售金额.00.AC.单位`。百分比模板及带 `.%` 的基础度量生成的名称以单个 `.%` 结尾，例如 `销售金额.03.DOD.%` 和 `毛利率.00.AC.%`。其余名称文字会保留，默认显示文件夹使用去掉这两个标记的基础度量名。

在现有模型中，展开“基础度量值”可以看到可用度量值及各自已生成的期间数量，选中后仍可在已选标签中看到数量。已核验为应用生成的时间智能度量值会从基础度量值选项中排除，提交时也会重新核验。单选时自动勾选已有期间，多选时从空白开始。应用后，每个所选基础度量值只保留本次勾选的期间，例如从 51 项缩减到 3 项。确认窗口会列出本次待移除的度量值。模型仍引用待改名或移除的度量时，应用会中止并提示处理引用。已在报表视觉对象中使用旧名称的，请在 Power BI Desktop 中核对绑定。

生成的时间智能度量值带有对应的期间说明。重新应用时，已有生成项的空白描述会自动补齐。

展开“生成时间智能”后，在页底的“时间智能验证示例”中点击“指定存放目录”，再点击“生成验证示例”。完成后点击“打开存放目录”，进入 `TimeIntelligence` 子目录打开 `TimeIntelligence.pbip`。矩阵以 **2026-11-27** 为核对日，每个期间一行，并排显示实际值、预设值和判定。数据覆盖 2025 和 2026 两个完整公历年，每天一条，金额从 1 递增到 730。当天金额为 696，从当周周一到周五的累计金额为 3,470。可直接打开[随应用分发的手工模板](src/PbiUtils.Infrastructure/SampleData/Assets/pbip/TimeIntelligence/TimeIntelligence.pbip)，或使用命令行生成。

```powershell
pbi-utils sample generate --verify-time-intelligence --output "D:\PowerBI验证"
```

MCP 客户端以 `--allow-write` 启动后，也可调用 `sample_verify_time_intelligence`，通过 `output` 指定存放目录。目标目录下已有 `TimeIntelligence` 时，请选择其他输出目录，以保留已生成或手工修改的工程。

侧栏“UDF”位于“格式”前。无需连接模型，即可搜索函数包、查看精确版本和 TMDL，以及新建、编辑、Fork 或删除本地函数版本。勾选与批量导入在模型配置的 UDF 页面操作，新建工程也可以随工程导入所选函数。

UDF 首次使用时，先选择来源并点击“更新来源”。内置来源为 DAXLib，也支持符合相同布局的 HTTP(S) Git 仓库及本地自定义函数。更新后，搜索、浏览、查看代码和选择版本使用本地缓存。显式更新来源下载函数库，打开函数包详情按需下载该包的文档图片。DAXLib 详情右上角的“访问官方文档”会用系统默认浏览器打开对应函数包的官网页面。包详情和本地函数说明里的 HTTP(S) 链接也在系统默认浏览器中打开，文档内目录链接滚动到对应标题。

点击顶部“新建本地函数”，填写名称和精确版本，在页签中编辑单函数 TMDL、Markdown 说明和包清单。两个编辑器都可以通过图标进入全屏，TMDL 编辑器可在光标处插入函数示例。包清单接受 PNG 图标，默认包内路径为 `/icon.png`。

填写函数名与精确版本后，在“Markdown 说明”内粘贴图片会暂存 PNG 并插入 `![](images/Local.Example-1.0.0/001.png)` 形式的相对链接。保存时，图片集中写入本地函数库下的 `images/<函数名>-<精确版本>/`，编号从该版本已分配的最大值继续递增。Fork 输入有效的新版本号后，草稿里的图片链接随即更新，保存后新版本使用独立的图片目录。取消编辑会回收本次暂存图片，删除版本会回收其已保存图片。详情有后续批次时，点击“加载更多图片”继续读取。旧 `images/001.png` 链接和旧哈希链接仍可读取，编辑保存时会迁移仍被引用的图片并更新链接。

CLI 的 `udf local image-save --request <图片.json>` 和 MCP 的 `udf_local_image_save` 接收同样的 `dataUrl`、`draftId`、`name` 和 `version`。编辑或派生时还需提供来源 `id` 与 `baseline`。在 Markdown 中使用返回的 `path`，保存对应函数定义时将同一个草稿标识传给 `imageDraftId`。继续上传已创建的草稿时可使用 `requireExistingDraft`，过期草稿会明确返回错误。放弃草稿时，可用 `udf local image-discard --request <草稿.json>` 或 `udf_local_image_discard` 提供原 `draftId` 及原上传使用的来源 `id` 与 `baseline`。

用 `udf local show --id <ID>` 或 `udf_local_show` 读取本地函数说明图片。响应有 `readmeImageNextOffset` 时，在同一版本基线下使用 `--image-offset` 或 `imageOffset` 继续读取。准备 Fork 的链接时，`--readme-image-paths` 或 `includeReadmeImagePaths` 可返回已核验的 Markdown 路径与编号文件名映射。

点击函数包卡片或详情里的版本标签，可选择目录中所有精确版本，包括预发行版。有稳定版的包默认显示最新稳定版，仅有预发行版的包也会直接显示。详情切换后会显示该版本的说明和图片，“添加到 Power BI”提供对应的 TMDL 安装脚本。本地函数的编辑、删除和新建图标位于详情右上角。已有版本的版本号只读。同名函数有多个版本时，可以在编辑弹窗切换已保存的版本。点击右上角「Fork」可沿用当前草稿并填写新版本号。保存后会保留原版本。保存本地函数只更新本地库，选中并导入后才会写入当前模型。

搜索优先显示函数名称命中，其次是函数描述，再次是 DAX 正文。也可按包名、包说明、作者或标签查找。在侧栏、模型配置或新建工程打开函数包详情，点击“添加到 Power BI”即可预览并复制当前版本的完整脚本。若在 Power BI Desktop 手动应用脚本，请先添加弹窗所列依赖，再将脚本粘贴到 TMDL 视图的新选项卡，核对后点击“应用”。应用会替换同名函数。升级后若提示更新来源，请重新点击“更新来源”以建立可搜索 DAX 正文的目录。

“管理来源”中的 DAXLib 开关默认选中 Gitee，更新时只从 Gitee 镜像下载函数目录。切到 GitHub 后，下次更新优先尝试 GitHub，遇到连接失败、超时或访问受限时自动改用 Gitee 镜像。GitHub 归档连续 15 秒未收到数据会触发回退。界面会显示当前阶段及实际来源。更新失败时保留上一次可用的缓存。更新来源无需在本机安装 Git。打开 DAXLib 函数包详情时，正文先从本地显示。该包支持的缺失图片随后从 GitHub 的静态资源域名下载并缓存。已有目录可直接打开详情补齐图片。

在模型页选好函数包后，点击“导入所选 UDF”；新建工程时则随工程一并导入。安装函数可能要求提升模型兼容级别，应用会检查目标是否支持并提示确认。函数定义导入成功不等于已经完成实际计算验证。

## 连接 AI 客户端（本地 MCP）

在“设置 → 本地 MCP”复制接入提示词，交给支持 **本地 stdio MCP** 的 AI 客户端。提示词包含当前安装路径、启动配置和验证步骤；复制本身不会修改客户端配置。pbi-utils 不内置聊天，也不管理 AI 密钥。

首次添加或修正配置后，优先使用客户端的 MCP 重载或重连功能。客户端提示信任时，请确认信任 pbi-utils MCP。当前会话看不到工具时，可在支持本地 MCP 的新会话复验。客户端要求重启或这些方式仍无法加载配置时，再重启 AI 客户端。

接入时请注意：

- 设置页推荐配置带有 `--allow-write`，允许客户端连接模型、生成文件和修改本地模型。手工启动 `pbi-utils.exe mcp serve` 时默认只读；省略该参数也会禁用连接切换等操作。
- 每个 MCP 客户端有自己的模型连接与登录状态，初始未连接，不自动沿用桌面窗口的当前模型。桌面和多个客户端可以同时运行。
- 即使启用写权限，Power BI Service 和 SSAS / XMLA 模型仍只读。修改本地模型后，报表文件仍需在 Power BI Desktop 保存。
- 设置页可查看与断开 MCP 连接，或“暂停接入”。暂停状态会保留，需主动恢复后客户端才能重新接入。

MCP 可用于模型读取与编辑、格式化、工程创建、示例数据、日期和 UDF 等业务。本机通信不代表 AI 的后续处理也在本机：第三方客户端可能将工具返回的信息发送给其模型提供方，请按所用客户端的数据规则管理访问。

格式化可在未连接模型的只读会话中使用。按语言调用 `format_m`（Power Query）、`format_dax` 或 `format_tmdl`，参数只有 `text`。例如，向 `format_m` 发送 `{"text":"let Source={1..3} in Source"}`。三个工具都在本机排版，返回 `language`、`text` 和 `executed: false`。输入和输出分别按 UTF-16 计数，上限均为 16,000 个代码单元，序列化结果另有传输上限。Power Query 使用两空格缩进，目标行宽为 100 个字符，保留注释原文、字段名和 `optional` 修饰符。

CLI 可用 `pbi-utils.exe udf catalog search --query PQL --json` 搜索已缓存的函数包，或用 `desktop_udf_catalog` 的 `action: "versions"` 和 `packageId` 列出包的所有精确版本。MCP 提供对应的 `udf_catalog_search` 和 `udf_catalog_versions`。

对已缓存的精确版本，可从 MCP 工具 `udf_catalog_show` 的结构化结果读取 `installTmdl`。使用 CLI 命令 `pbi-utils.exe udf catalog show --package PQL.Assert --version 0.9.1 --json` 时，脚本位于 `data.package.installTmdl`。只需脚本时，CLI 或 MCP 的 `desktop_udf_catalog` 也可通过 `action: "tmdl"`、`packageId` 和 `version` 读取。

MCP 的 `server_info` 和 `desktop_app_info` 返回与安装向导一致的完整发布标签，例如 `v0.1.0-rc1`。

在已连接的 CLI 或 MCP 会话中，调用 `desktop_project_inspect`，将 `read.section` 设为 `relationships` 或 `roles` 可分页查看明细。角色默认只标明是否设置了行筛选，需要原文时传入 `read.includeExpressions: true`。离线读取 PBIP 时，CLI 的 `model inspect` 和 MCP 的 `model_inspect` 会直接返回角色筛选表达式。

在同一可写会话中，可以通过 `desktop_model_edit` 修改表说明。将 `operation` 设为 `table.set`，`property` 设为 `description`，`objectName` 填表名，`table` 留空，`value` 填新的说明。

## 命令行

安装目录的 `app` 子目录中包含 `pbi-utils.exe`。可在该目录打开 PowerShell，执行：

```powershell
.\pbi-utils.exe --help
.\pbi-utils.exe --version
.\pbi-utils.exe doctor --json
.\pbi-utils.exe format_m --text 'let Source={1..3} in Source' --json
.\pbi-utils.exe format_dax --text 'SUM(Sales[Amount])' --json
.\pbi-utils.exe format_tmdl --text (Get-Content -Raw -Encoding utf8 .\Unit.tmdl) --json
.\pbi-utils.exe inspect --project "D:\Reports\Sales.pbip" --json
.\pbi-utils.exe new templates --json
.\pbi-utils.exe updates check --source github --json
.\pbi-utils.exe desktop list --json
.\pbi-utils.exe desktop list desktop_configuration_apply --json
.\pbi-utils.exe desktop run configuration_catalog --json
```

`desktop list` 列出可在命令行执行的业务，加上业务名可查看参数、说明和写权限要求。`desktop run <业务名> --request <参数.json> --json` 执行一次调用。例如，`configuration_catalog` 列出辅助表和计算组；请求文件写入 `{"unitMarker":".amount"}` 可预览能匹配该标记的 Unit 定义。`inspect --project` 可直接读取磁盘上的 PBIP。

三个格式化操作也可经 `desktop run` 或 `desktop session` 调用。例如，执行 `pbi-utils.exe desktop session --json` 后输入一行 `{"name":"format_m","arguments":{"text":"let Source={1..3} in Source"}}`，即可读取格式化结果。单次 CLI 也支持 `format m`、`format dax` 和 `format tmdl` 子命令。

要在同一模型上连续操作，启动 `pbi-utils.exe desktop session --allow-write --json`。每次输入一行 JSON 并回车，会立即收到一行结果。例如，下面两行依次打开指定工程、读取当前模型的配置身份和基线。请替换为自己的文件路径。

```jsonl
{"name":"desktop_project_openPath","arguments":{"parameters":{"path":"D:\\Reports\\Sales.pbip"}}}
{"name":"desktop_configuration_context","arguments":{"parameters":{"target":"current"}}}
```

向当前模型添加 Unit 时，在同一会话调用 `desktop_configuration_apply`，传入上一步返回的 `targetId`、`project.baselineId`（参数名为 `baselineId`）、`section: "auxiliary"` 和 `request: {"templateQueries":["Unit"],"unitMarker":".amount"}`。已有同名对象时，请先核对影响范围，确定覆写后再传 `request.allowAuxiliaryReplacement: true`。连接模型后仍需在 Power BI Desktop 保存报表文件。

在同一 CLI 或 MCP 会话中，调用 `desktop_configuration_context` 时传入 `read: {"section":"periodMeasures"}`，可分页读取基础度量值、期间 ID 和实际生成名称。读取后用 `desktop_configuration_apply` 的 `section: "calendar"` 提交 `request.periods`。每个所选基础度量值的最终期间以 `templates` 为准，多选至少指定一个期间。移除已有期间须显式传入 `request.allowPeriodRemoval: true`。MCP 配置离线 PBIP 时，`project_inspect` 在 `model.periodMeasures` 返回相同数据，`configuration_plan` 和 `configuration_apply` 使用相同的期间规则。

在 MCP 中调用 `desktop_configuration_context` 时，使用 `read.section: "configuration"` 可在 `details.calendarCapabilities[].options` 读取已核验日期表的配置及逐日覆盖数量。使用 `read.section: "calendarOverrides"` 和 `read.table` 可分页读取覆盖明细。后续页需传入同一模型的 `read.projectId` 和 `read.baselineId`。

单次 `run` 各自拥有独立会话。`session` 可连续使用连接、草稿或预览摘要，首次失败即退出。在 Windows 控制台按 Ctrl+Z 后回车结束输入。`run` 和 `session` 默认只读，连接或写入需在启动命令中加入 `--allow-write`。文件导出使用 `desktop_model_exportTables` 的 `outputPath` 指定本地目标；多表 CSV 使用新目录，覆盖已有单文件需显式传入 `allowOverwrite: true`。

`--version` 和 `doctor --json` 使用完整发布标签，可与安装向导和设置中的应用版本核对。

## 软件更新

在“设置 → 软件更新”选择 GitHub 或 Gitee，点击“检查更新”或“打开软件发布页面”。自动检查默认开启，每个来源最多每 24 小时自动检查一次。

更新列表同时识别正式版和预发布版。设置页、CLI 和 MCP 的更新结果都使用完整发布标签。是否提示新版按产品数字版本比较，同一数字版本下的不同预发布轮次可通过完整标签核对。应用不会自动下载、运行安装器或重启。

安装和卸载向导以当前用户权限运行。关闭正在运行的 pbi-utils 任务也使用当前用户权限。只有安装缺失的运行环境或修改受保护的 Power BI 外部工具登记时，Windows 才可能单独请求管理员授权。安装器支持升级和同版本修复，拒绝降级。

运行向导前，请先保存草稿。如果目标安装仍在运行，向导会询问是否关闭它。选择“是”会请求关闭 pbi-utils 桌面窗口，通知这份安装的 CLI 和 MCP 客户端取消当前操作，并等待后台完成在途提交后继续。桌面窗口如有未保存的修改，请处理窗口中的提示。若旧版 CLI 不支持关闭请求，请手动退出对应的 CLI 或断开 MCP 客户端后重试。选择“否”会取消本次操作。静默维护遇到占用会返回失败。

卸载默认保留应用用户数据和共享运行环境。要删除 `%USERPROFILE%\.pbi-utils` 下的用户数据和应用运行协调文件，可在卸载确认页勾选“同时删除当前用户的数据目录”。如果有操作结果待核验，卸载向导仍会移除程序，并明确提示整个数据目录已保留。需要彻底清理时，建议先核验并登记结果，再勾选清理。若程序已经卸载，可使用同一 Windows 账户重新安装后处理。

## 常见问题与本地数据

**找不到当前报表模型？** 等待 Desktop 完成加载后刷新实例列表；如果报表仅实时连接 Service 且没有本地模型，请使用 Service 入口。无法连接的实例可查看具体原因。

**模型修改成功，为什么文件没有变化？** 请在 Power BI Desktop 保存。若提示执行结果待核验，应先检查实际模型状态并按提示重新读取，避免重复执行同一修改。

**如何处理“待核验”？** 如果原模型仍连接，点击“重新读取模型”，对照本次修改逐项检查。重启工具后，可在连接页重新连接仍在运行的原 Desktop 实例，也可打开日志目录。核验期间暂停新写入和数据重置。重新读取不会再次提交，也不会自动核销未决回执。若原 Desktop 已关闭，仅凭磁盘文件无法判断当时是否已提交到 Desktop 内存。

在安装目录的 `app` 下运行 `.\pbi-utils.exe mcp executions --json` 查看回执。桌面操作也使用这份账本。确认操作已经完成或确认未生效后，将核验依据保存为文件，按 `.\pbi-utils.exe --help` 中的 `mcp resolve` 用法登记结果，再重新读取模型。结果不明确或仅部分生效时，保留回执，不要重复提交。若明确提示事务已回滚，可检查对象依赖和模型约束后再编辑。

**UDF 列表为空？** 首次使用需要手动“更新来源”；后续更新失败时会保留原缓存。

**UDF 更新遇到问题？** 在“设置 → 常规 → 业务日志”将级别切换为 Debug，重新执行“更新来源”，再打开日志目录查看对应时间的 `host-*.clef`。

**MCP 无法接入？** 先核对 AI 客户端实际读取的 MCP 配置。保存配置后，按该客户端支持的方式使配置生效，再在支持本地 stdio MCP 的会话中执行提示词里的工具验证。若提示握手中断，查看本次启动的错误输出。出现 `MCP_CONNECTIONS_PAUSED` 时，可在 pbi-utils 的“设置 → 本地 MCP”选择“恢复接入”，再重试。

设置、最近记录、自定义模板、本地 UDF、缓存和日志位于 `%USERPROFILE%\.pbi-utils`。其中 `runtime` 保存桌面端、CLI 和本地 MCP 共用的后台协调文件，用于识别后台进程、管理会话、在维护期间阻止新连接，以及记录 MCP 接入暂停状态。

从使用独立 `.pbi-utils-runtime` 目录的旧版更新时，新目录会自动创建，旧目录留在原处。如旧版已暂停接入，升级后可在“设置 → 本地 MCP”重新暂停。

设置页可打开日志目录、查看运行环境，或重置全部本地数据。**重置会删除自定义模板和本地函数等内容**，执行前请保留需要的文件。应用内重置保留 `runtime`，范围限于应用数据，不撤销已经提交的模型修改。

报告问题时，请附上应用版本、复现步骤和界面错误信息；提交模型或报表前请移除不宜公开的数据。

## 致谢

感谢为 pbi-utils 提供实现和验证参考的项目，见 [致谢](ACKNOWLEDGMENTS.md)。

## 许可与参与开发

项目自有代码采用 [MIT License](LICENSE)。第三方库、字体、图标与资源保留各自许可，见 [第三方来源说明](THIRD-PARTY-NOTICES.md)。安装包附带完整第三方声明及许可原文，可在安装目录的 `app` 子目录离线查看。

从源码开发或生成安装包时，可先查阅 [开发命令速查](.agents/skills/pbi-utils-development/references/validation-and-delivery.md#开发命令速查)。开发约定和模块说明分别见 [AGENTS.md](AGENTS.md) 与 [项目开发指南](.agents/skills/pbi-utils-development/SKILL.md)。
