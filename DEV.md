<!--
 * FilePath    : pbi-utils\DEV.md
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 说明本地开发、验证、构建、安装器打包和维护入口.
-->

# pbi-utils 开发者指南

从源码运行、修改或打包 pbi-utils 时使用本指南。安装和业务操作见 [用户指南](README.md)，开发约定与授权边界见 [AGENTS.md](AGENTS.md)。

## 准备开发环境

在 Windows x64 上使用 Git 和 PowerShell 7，在仓库根目录运行下面的命令。开发机需要 [global.json](global.json) 绑定的精确 .NET SDK，以及 [web/package.json](web/package.json) 指定的 Node.js 和 pnpm。桌面预览需要 Microsoft Edge WebView2 Evergreen Runtime，真实模型验收还需要 Power BI Desktop。生成安装器时准备 NSIS，并确保 `makensis` 可用。

Infrastructure 编译时通过 PowerShell 7 将桥接契约和离线文档原文无损压缩到当前 `obj` 中间目录，应用从程序集按需解压。桌面 win-x64 发布只保留应用根目录的 `WebView2Loader.dll`。安装向导在临时目录运行维护脚本，安装目录的 `maintenance` 只写入 `installation-state.json`。

```powershell
pwsh -NoProfile -File ./run.ps1 -List
pwsh -NoProfile -File ./run.ps1 -Choice setupAll -Scope All -NonInteractive
```

也可运行 `.\run.ps1` 打开交互菜单，输入动作名或编号，输入 `q` 退出。首次准备或依赖变更时用 `setupAll`，也可分别执行 `setupC#` 和 `setupVue`。清理生成目录后，先执行 `.\run.ps1 -Choice 'setupC#' -Scope All` 再运行完整门禁。SDK 与配置不匹配时，按脚本报告核对实际版本。

C# 目标框架见 [Directory.Build.props](Directory.Build.props)，NuGet 依赖见 [Directory.Packages.props](Directory.Packages.props) 和各项目锁文件，Vue 依赖见 [pnpm 锁文件](web/pnpm-lock.yaml)。

## 运行与调试

```powershell
.\run.ps1 -Choice devDesktop
```

`devDesktop` 构建 Debug 入口，启动本机 Vite，再打开使用真实 WebView2 和本机业务后台的桌面窗口。可在桌面端按 `F12` 查看开发者工具，或在调试器中打开 [pbi-utils.slnx](pbi-utils.slnx)，附加到需要排查的 Desktop、Host 或 CLI 进程。退出桌面窗口后，脚本会清理由本次启动的 Vite 进程。

```powershell
.\run.ps1 -Choice devWeb
```

只检查页面布局、双语和前端交互时，运行 `devWeb`，在浏览器打开 `http://127.0.0.1:5173`。该模式使用模拟传输。两个预览动作使用相同端口，运行前先关闭自己的另一种预览。

排查已生成应用的运行环境时，可在对应的构建输出目录运行 `.\pbi-utils.exe doctor --json`。排查请求时，从设置页打开日志目录，按时间和进程区分 `desktop-*.clef`、`host-*.clef` 和 `cli-*.clef`。桥接故障可同时排查 WebView2 控制台、消息来源和宿主侧错误。Debug 预览的本地开发来源固定为 `http://127.0.0.1:5173`。参见 [UI 与桥接](.agents/skills/pbi-utils-development/references/ui-and-bridge.md)与[连接、用户数据和日志](.agents/skills/pbi-utils-development/references/connections-and-storage.md)。

## 修改代码的位置

| 位置 | 负责内容 |
| --- | --- |
| `src/PbiUtils.Core` | 共享输入、输出和错误契约 |
| `src/PbiUtils.Application` | 共享用例、验证与策略 |
| `src/PbiUtils.Infrastructure` | 文件、离线模型、外部服务、持久化与日志 |
| `src/PbiUtils.Windows` | Power BI Desktop 发现、在线模型与 Windows 适配 |
| `src/PbiUtils.Host` | 共享业务后台、客户端上下文、模型写入协调 |
| `src/PbiUtils.Desktop`、`web/src` | WinForms/WebView2 外壳、Vue 页面与类型化桥接 |
| `src/PbiUtils.Cli` | 命令行入口和 MCP stdio 启动 |
| `contracts`、`tests/contracts` | 产品桥接 schema、共享规则和契约样例 |
| `tests`、`web/tests`、`scripts/tests` | C#、Vue 和开发脚本回归 |

从页面出发时，可沿 Vue 的类型化客户端、Desktop 到 Host 的本机通道、Host 的 `BridgeSession` 处理器找到共享用例。更改桥接时同步核对 [C# 方法登记](src/PbiUtils.Host/Bridge/Protocol/BridgeMethods.cs)、[TypeScript 方法](web/src/bridge/methods.ts)、[桥接 schema](contracts/bridge.schema.json)及相关测试样例。改动桌面业务时，一并核对 CLI 和 MCP 的发现、参数与实际结果。

按领域查看 [架构与调用链](.agents/skills/pbi-utils-development/references/architecture.md)、[模型安全](.agents/skills/pbi-utils-development/references/model-safety.md)、[本地 MCP](.agents/skills/pbi-utils-development/references/local-mcp.md)或[脚手架、日历与 UDF](.agents/skills/pbi-utils-development/references/scaffolding-calendar-udf.md)。

### 预览主题颜色度量值

桌面端的 `configuration.themeColors` 与 CLI、MCP 的 `desktop_configuration_themeColors` 共用[报表主题读取器](src/PbiUtils.Infrastructure/TemplateMeasures/ReportThemeReader.cs)。预览只返回模板和来源。调用方核对 `defaulted` 中用产品默认色补齐的名称，将 `measures` 合入当前草稿，再走原有新建或配置写入流程。

- 默认配色可用 `pbi-utils desktop run desktop_configuration_themeColors --request theme.json --json` 读取。请求文件内容为 `{"parameters":{"kind":"defaults"}}`。
- 三种来源均可在 `parameters` 中指定 `namingLanguage`。默认 `zh` 生成“主题”文件夹和 `颜色.1` 等名称，`en` 生成“Theme”文件夹和 `Color.1` 等名称。返回的 `measures` 和 `defaulted` 使用指定命名，`alternateMeasures` 按相同顺序提供另一种命名。界面按位置切换，无需重读文件或模型。
- 跨工程偏好过滤[固定主题度量值名称](src/PbiUtils.Application/TemplateMeasures/ThemeMeasureNames.cs)。`scaffold.preview` 可用 `projectOnlyMeasureIndexes` 标记本次不记忆的行，索引从完整度量值草稿的第 0 行开始。重命名后的主题颜色也通过这组索引排除，当前项目的冻结计划仍包含这些行。读取模型时按实际度量值和显式 Config 条目回填。
- 导入主题时将 `kind` 设为 `json`，在 `parameters.json` 传主题 JSON 字符串，最多 524288 个 UTF-16 代码单元。可指定 `baseTheme` 为 `fluent2`、`classic2026` 或 `classic2018`。
- 当前报表使用 `kind=model`，同时传 `targetId` 和 `baselineId`，取自同一会话 `desktop_configuration_context` 返回的 `targetId` 和 `project.baselineId`。建立连接需要启动写权限。已核验的 PBIX 返回默认配色，PBIP 按已保存的报表资源清单解析。见[示例报表与覆盖测试](tests/PbiUtils.UnitTests/ReportThemeReaderTests.cs)。
- 报表自定义主题覆盖工程中的基础文件。有缺项且报表引用共享基础主题，或导入的 JSON 声明了基础版本时，宿主按资源标识精确读取 `PBIDesktop.exe` 同目录下的 `WebView2Resources/minerva/sharedresources/BaseThemes/<资源标识>.json`。只使用文件名匹配，文件内的显示名可能与版本不同。已连接 Desktop 时定位本会话绑定的进程，离线时复用 [DesktopInstallation](src/PbiUtils.Windows/Desktop/Files/DesktopInstallation.cs) 的安装发现。工具参数不接受安装路径。
- 每次预览按需读文件，不按文件顺序或相近版本替代。安装文件不存在、损坏或只含样式时，读取器继续使用已核实的备用色板和 `defaulted`。报表自身的无效绑定或损坏资源仍会报错。新版本沿用同一资源目录和颜色字段时无需更新备用映射。参见[模拟安装及未来版本测试](tests/PbiUtils.UnitTests/InstalledThemeTests.cs)。

## 检查、测试与构建

| 开发任务 | 在仓库根目录执行 |
| --- | --- |
| 检查 C# 与 Vue | `.\run.ps1 -Choice checkAll` |
| 测试 C#、Vue 和开发脚本 | `.\run.ps1 -Choice testAll` |
| 仅测试开发、构建和打包脚本 | `.\run.ps1 -Choice testScripts` |
| 检查单侧代码 | `.\run.ps1 -Choice 'checkC#'` 或 `.\run.ps1 -Choice checkVue` |
| 构建可运行的调试版 | `.\run.ps1 -Choice buildAll -Configuration Debug` |
| 查看会被清理的生成目录 | `.\run.ps1 -Choice clean -WhatIf` |

`check` 动作只读，`formatAll`、`formatC#` 和 `formatVue` 会写入源码。`-Scope Core` 包含共享业务、Windows 适配、CLI、Host 和对应 C# 测试。默认的 `All` 还包含桌面项目、桌面测试和文档维护工具。独立 Vue 动作无需指定范围。

修改产品源码、契约或发布行为后，执行完整门禁。

```powershell
pwsh -NoProfile -File ./run.ps1 -Choice verifyAndBuild -Scope All -Configuration Release -NonInteractive
```

该命令检查、测试并构建应用。`-Scope All` 交付成功后会更新 Power BI 的 `pbi-utils (开发)` 外部工具登记，可能需要管理员权限。也可用 `registerExternalTool` 从已有桌面产物登记，或用 `cleanExternalTool` 移除当前仓库的开发登记。登记完成后重启 Power BI Desktop。开发外部工具与安装器登记的入口分别维护。

`verifyAndBuild` 和 `release` 在本机可用逻辑处理器不少于 16 个时并行检查、测试和编译，低于 16 个时逐项执行。环境变量 `CI` 和 `GITHUB_ACTIONS` 中任一项去掉首尾空白后非空，且值不是 `0` 或 `false`（忽略大小写），就启用 CI/CD 的分阶段串行策略，无论运行器有多少个处理器。

CI/CD 按 `checkC#`、`testC#`、C# 发布、`checkVue`、`testVue`、`buildVue` 的顺序执行。MSBuild 使用单节点，C# 测试项目逐个运行。每个宿主最多同时运行 4 个独立的 xUnit 集合，同一集合内的用例串行。前端检查中的 oxfmt 和 oxlint 各用一个线程，Vitest 最多使用 3 个 worker 并行运行不同文件，文件内的用例串行。`release` 到打包时才读取所需的 .NET 运行时元数据，不启动后台预取。

CI/CD 中 xUnit 和 Vitest 启用首错停止，已经启动的测试可能继续完成。C# 项目编译或测试失败后，MSBuild 也停止后续项目。未运行的用例不计入通过数。本机保留原有的失败报告方式。

Debug 产物位于 `artifacts/build/debug/win-x64`，Release 产物位于 `artifacts/build/release/win-x64/<模式>`。`verifyAndBuild`、`buildAll` 和 `buildC#` 每次只构建一种模式，Release 默认 `without-dotnet`，Debug 默认 `with-dotnet`。`All` 产物中的 CLI、Host、Desktop 三个 EXE 与 `web/` 同级。

影响发布产物时，可用 [发布 smoke 脚本](scripts/tests/published-smoke.ps1)核对文件清单、运行时及 CLI/MCP 启动。

```powershell
pwsh -NoProfile -File ./scripts/tests/published-smoke.ps1 -DotNetMode without-dotnet
pwsh -NoProfile -File ./scripts/tests/published-smoke.ps1 -DotNetMode with-dotnet
```

实际安装、WebView2 交互、Power BI 模型提交与报表保存、外部 MCP 客户端以及云端连接各自取证。定向测试示例、门禁行为和验收范围见 [验证、发布与交付](.agents/skills/pbi-utils-development/references/validation-and-delivery.md)。

## 打包与发布

```powershell
# 默认依次生成两种安装包，与 CI 使用相同的发布入口
.\run.ps1 -Choice release

# 只需要一种时，选择对应的命令
.\run.ps1 -Choice release -DotNetMode without-dotnet
.\run.ps1 -Choice release -DotNetMode with-dotnet

# 用已有的同模式 Release/All 产物重新打包
.\run.ps1 -Choice package -DotNetMode without-dotnet
```

`release` 默认逐个生成两包。使用本机并行门禁时，先生成 `with-dotnet`，利用其余检查和测试尚未结束的时间压缩自包含包。CI/CD 和低于 16 个可用逻辑处理器的本机先生成 `without-dotnet`。首包交付后才开始第二包。两种模式共用一轮 Release/All 检查和测试，`checkC#`、`testC#`、`checkVue`、`testVue` 各执行一次，Vue 也只构建一次。两个包共用本轮读取的官方 .NET 元数据，分别核验所需的运行时版本。每种模式分别发布 C# 程序、生成第三方许可和文件清单，并用 NSIS 打包。失败或取消时命令停止，保留已交付的产物。

显式指定 `-DotNetMode` 时，`release` 只生成所选模式。`package` 仅重打已有的同模式 Release/All 产物，默认使用 `without-dotnet`。

两种动作均把安装器及校验文件写入 `artifacts/release/win-x64/<模式>`。仅 `without-dotnet` 编入运行环境页和检测脚本，按 [global.json](global.json) 的下限检查 x64 .NET Desktop Runtime 和 Evergreen WebView2，并在安装前复检。`with-dotnet` 随包提供 .NET，许可页后直接进入目录页，交互和静默安装均跳过运行环境检测。两种模式的桌面界面都依赖系统 WebView2。本地打包的交付物是安装器，实际安装及远端分发由独立入口执行。

远端发布前，在 [CHANGELOG.md](CHANGELOG.md) 顶部填写本次变更，运行 `git savetag --prepare` 生成 [version](version)，再审阅两份文件。提交发布准备后，`git savetag --dry-run` 可在干净工作区核对 HEAD 与发布标签。实际执行 `git savetag` 会创建注释标签并推送，随后由 [发布工作流](.github/workflows/build.yaml)构建同一标签的两份 ZIP。发布说明分别列出两个 EXE 的 SHA256。

发布、[代码同步](.github/workflows/sync_gitee.yaml)和 [DAXLib 镜像同步](.github/workflows/daxlib_mirror_gitee.yaml)共用 `pbi-utils-ci-cd` 队列（`queue: max`），三个工作流逐个运行。正常发布时，`gh` 每次上传一个附件，GitHub 发布和公开下载核验成功后才开始 Gitee 发布。重试已有预发布版的 Gitee 分发时，构建任务从 GitHub 下载并校验两份原始 ZIP，跳过重新构建和 GitHub 发布。

两种安装包仍串行构建。Gitee 只准备一次发行版，使用 GitHub Actions 矩阵并行上传缺少的 ZIP，最多同时上传两份。重跑失败任务时先核对远端已有附件。两份都已存在时直接复验。只有两份 ZIP 均通过公开下载比对，发行说明和附件信息回读一致后，才清理旧 v2 的安装 ZIP。任一上传失败或取消都不清理。

Gitee 发行说明会标注容量限制，并提供 [GitHub 历史版本](https://github.com/jiaopengzi/pbi-utils/releases)下载链接。Gitee 保留 v1 全部附件、其他文件、标签和发行记录。GitHub 保留全部历史安装包。维护标签、发布附件和失败后的重试方式见 [安装器、软件更新与远端发布](.agents/skills/pbi-utils-development/references/release-and-updates.md)。

## 更新依赖与随包资源

- 修改第三方依赖、锁文件或资源时，同步维护对应版本的许可、版权声明与清单。先安装受影响的依赖，再运行 `.\run.ps1 -Choice setupLicense`，按 [许可维护说明](licenses/README.md)审阅。
- 保存或更换随包示例后，执行 `.\run.ps1 -Choice updateSampleManifest` 同步资源清单，再执行 `.\run.ps1 -Choice 'testC#'`。参见 [示例资源说明](src/PbiUtils.Infrastructure/SampleData/README.md)。

更新随包 DAX 与 M 函数目录时，先运行第一条命令。检查会合并 Microsoft Learn 的导航目录和分类表，并从英文 DAX 与 Power Query M 站点地图补查独立函数页。M 函数按英文调用签名核名，保留大小写和 `#table` 等构造器。

若 `catalog.diff.json` 中的 `changes` 非空，执行第二条命令并核对审阅文件，填写待补的 `summaryZh` 和 `summaryEn`，再执行第三条命令。增删 DAX 函数时一并核对 [内置函数清单](contracts/dax-builtins.txt)。详见[更新随包 DAX 与 M 简介](.agents/skills/pbi-utils-development/references/release-and-updates.md#更新随包-dax-与-m-简介)。

```powershell
.\run.ps1 -Choice checkDocumentation -ShowProgress
.\run.ps1 -Choice prepareDocumentation -OutputPath ./catalog.review.json -ShowProgress
.\run.ps1 -Choice mergeDocumentation -ReviewPath ./catalog.review.json -ShowProgress
```
