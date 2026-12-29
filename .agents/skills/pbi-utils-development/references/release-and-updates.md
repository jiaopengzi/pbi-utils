# 安装器、软件更新与远端发布

修改安装维护、软件更新、发布标签或 GitHub/Gitee 分发时读取. 本文说明现有流程, 不授予安装、系统登记、提交、推送或创建 Release 的权限. 完整构建与真实验收分层见 [validation-and-delivery.md](validation-and-delivery.md).

## 权威入口

| 事项 | 当前源码/契约 |
| --- | --- |
| 开发动作和参数 | `scripts/CommandRegistry.psm1`, `run.ps1 -List/-Help` |
| NSIS 打包 | `scripts/package.ps1`, `scripts/installer/installer.nsi` |
| 前置运行时 | `scripts/installer/Prerequisites.psm1`, `scripts/installer/Ensure-Prerequisites.ps1` |
| 安装归属、文件替换、回滚 | `scripts/installer/Installation.psm1`, `scripts/installer/InstallationPayload.psm1`, `scripts/installer/InstallationShell.psm1` |
| Power BI 外部工具 | `scripts/installer/ExternalToolRegistration.psm1`, `scripts/installer/ExternalToolDescriptor.psm1` |
| 更新查询与排序 | `src/PbiUtils.Application/Updates/`, `src/PbiUtils.Infrastructure/Updates/` |
| 更新 UI、CLI、MCP | `web/src/app/SoftwareUpdatePanel.vue`, `src/PbiUtils.Infrastructure/Commands/ProductUpdateCommands.cs`, `src/PbiUtils.Infrastructure/Mcp/McpBusinessRuntime.Core.cs` |
| 版本、标签、说明及归档 | `version`, `CHANGELOG.md`, `scripts/ReleaseAutomation.psm1`, `.gitalias/savetag.sh` |
| 远端构建与发布 | `.github/workflows/build.yaml`, `.github/actions/push-github/action.yml`, `.github/actions/push-gitee/action.yml` |

## 更新随包 DAX 与 M 简介

首次使用或 `clean` 后，先从仓库根执行 `.\run.ps1 -Choice 'setupC#' -Scope All` 安装文档审阅工具所需的依赖。Microsoft Learn 核对和简介维护在开发机本地完成。GitHub 发布构建使用目标提交中的随包目录，重试分发已有归档时继续复用原产物。

1. 执行 `.\run.ps1 -Choice checkDocumentation -ShowProgress`，复用产品的 C# 采集器核对 Microsoft Learn 的中英文目录、分类与详情用途指纹。检查完成后返回退出码 0，并在调用目录写入 `catalog.diff.json`。零差异时文件内为 `"changes": []`。来源读取失败时返回非零并保留已有差异文件。
2. 执行 `.\run.ps1 -Choice prepareDocumentation -OutputPath ./catalog.review.json -ShowProgress`，离线读取差异文件并在已有目录中生成审阅 JSON。差异更新后可以复用同一个 `-OutputPath`。重新生成成功时会替换已有审阅文件及其中已填写的简介，失败时保留原文件。文件只列本轮变动及待填的 `summaries`。每个新增或官方用途来源发生变化的函数只填写一次，根据 Microsoft Learn 核实的函数行为独立撰写 `summaryEn` 和 `summaryZh`，使读者能按用途阅读和搜索。保留工具生成的元数据与 `changes`。
3. 执行 `.\run.ps1 -Choice mergeDocumentation -ReviewPath ./catalog.review.json -ShowProgress`，离线核验差异文件、审阅内容和当前基线，再把已审阅的变动原子合并到 `src/PbiUtils.Infrastructure/Documentation/catalog.json`。零差异时跳过目录写入。

三项命令均可用 `-DiffPath` 指定差异文件，相对路径以调用目录为准。零差异时检查即可结束。有差异时，从准备到合并使用同一份差异文件。重新检查会刷新差异，随后应根据新的差异重新生成审阅文件。配合 `-ShowProgress` 可查看处理阶段及累计耗时（`HH:mm:ss`）。在线检查还会显示实际采集进度与限流等待。

检查从 [Microsoft Learn 站点地图索引](https://learn.microsoft.com/_sitemaps/sitemapindex.xml) 读取全部英文 DAX 与 Power Query M 分片，按规范路径合并导航目录、分类表和独立详情。官方归类优先。独立函数按用途或命名空间归入现有分类，未归类的新函数先进入“其他函数”。必要分片缺失、解析失败或函数签名与标题冲突时停止检查，保留已有差异文件。附加的 DAX Guide 链接仍允许暂时无法核验。

- DAX 取 `*-function-dax` 详情，目录外的函数按英文标题和语法核名。保留 DISTINCT 的列和表两页。
- M 页面没有统一的函数后缀。检查会逐页核对英文标题与 `Syntax` 的调用名，保留大小写、点号和 `#` 前缀。站点地图中没有调用语法的常量、动态值、枚举和语言说明不纳入函数目录。不要按 `-type` 后缀排除页面，[Value.Type](https://learn.microsoft.com/en-us/powerquery-m/value-type) 是可调用函数。已列入函数分类的页面若丢失语法则检查失败。

审阅新增或删除的 DAX 页面时，同步核对 `contracts/dax-builtins.txt` 中的实际调用名。离线测试会双向核对随包文档和内置函数。DISTINCT 在清单中只记一个调用名。表构造器使用花括号，IN 属于运算符。

采集器向 Microsoft Learn 发出的并行请求最多为 6 个，每个请求最多尝试 3 次（含首次）。收到 HTTP 429 时，同一轮 Microsoft Learn 请求共享冷却时间，优先使用 `Retry-After`，缺少有效值时按约 15 秒、30 秒退避。重试后仍被限流时，命令报告 HTTP 429。在线采集完整后才会比对并写入差异文件。

合并后执行 `git diff -- src/PbiUtils.Infrastructure/Documentation/catalog.json` 核对结果。差异文件和审阅文件是本地维护输入，将核对后的随包目录变更纳入提交。若只修订自编简介，继续保留相应的官方来源指纹。产品查询和 HTML 导出读取随包目录的 `version` 及双语 `attribution`，分别用于页脚更新时间和来源说明。

## 安装与更新职责

- `release` 默认串行生成两包. 本机并行门禁先生成 `with-dotnet`, CI/CD 与低核本机先生成 `without-dotnet`. 首包交付后才启动另一模式. 两种模式共用一轮 Release/All 门禁, `checkC#`、`testC#`、`checkVue`、`testVue` 和 `buildVue` 各执行一次. 指定 `-DotNetMode` 时仅执行所选模式.
- CI/CD 按阶段串行运行门禁, 首包打包时按需同步读取 .NET 运行时元数据. 本机保留后台预取和按可用逻辑处理器数决定的门禁并行策略. 同轮两包共用同一官方地址的响应, 分别验证运行时基线和 SDK 对应的补丁. 判定条件和各阶段顺序见 [门禁编排](gate-performance.md#当前编排).
- 每种模式分别执行 C# 发布、许可生成和清单校验, 从对应的私有 staging 预先生成 NSIS 安装包. 全部通道通过且该模式发布目录交付后, 再交付对应安装包. 失败或取消时停止后续步骤, 丢弃未交付的安装包并保留已交付的产物.
- `package` 只使用同版本已验证 Release/All 产物, 默认 `without-dotnet`, 可选择 `with-dotnet`. 两种本地动作均不签名、运行安装器或上传. 输出位于 `artifacts/release/win-x64/<模式>`.
- package 在独立副本中按当前许可来源重新生成许可与清单, 保持原构建目录不变. `release` 的本轮 staging 中根许可文档、来源清单及清单原文与仓库一致时沿用同轮生成的许可, 否则同样完整刷新. 向导在同一许可页展示项目及第三方许可全文. 实际依赖或资源身份变化需重新构建; 不用旧许可掩盖缺失或 hash 不一致. 许可维护入口为 `licenses/README.md`.
- 安装器面向当前用户, 默认 `%LOCALAPPDATA%\Programs\pbi-utils`, 通过 HKCU 安装登记回填已有目录, 并提供目录选择页. 路径必须通过本机绝对路径、链接、目录占用和安装身份校验; 默认目录不是唯一允许目录. 程序在安装根的 `app/`, 安装身份仅写入 `maintenance/installation-state.json`. 维护脚本和轻量版独有的前置检测脚本分别释放至 NSIS 临时目录, 卸载器自带维护脚本和清理清单. 旧安装中已登记的维护文件仍由原清单核验和清理.
- 安装/升级/同版本修复先核验归属、占用及完整备份, 再移除旧清单全部自有文件并写入新文件; 拒绝降级, 失败恢复本轮更改. 未知文件、用户修改的同名快捷方式/外部工具登记不能覆盖. 不强杀产品、MCP、Host 或 Power BI 进程.
- 卸载核对两处快捷方式归属并保留共享运行时, 默认保留应用用户数据. 交互式卸载可明确勾选删除当前 Windows 用户的 `.pbi-utils` 整个目录, 包括 `runtime`. 清理期间以同用户内核互斥锁阻止新应用会话打开运行协调文件, 核验已有租约占用、回执、文件和链接后按原句柄删除. 首次删除前发现待核验回执时保留整个数据根, 继续卸载程序, 向导单独说明结果并以 11 退出. 其他清理失败仍按维护事务恢复程序并报告错误. 安装目录选择与应用用户数据根独立, 静默卸载保留用户数据.
- `with-dotnet` 许可页后直接进入目录页, 不编入运行环境页、后台任务、检测脚本或安装前复检.
- `without-dotnet` 许可页后显示运行环境页, 在后台检查 x64 .NET Desktop Runtime 和 Evergreen WebView2. 首次检查通过时自动进入目录页, 缺失或检测失败时留在运行环境页. 从目录页后退直接返回许可页, 完整载荷解压前独立复检. 缺失时可显式安装、复检或打开固定微软页面; 实际签名、hash、版本和退出状态须核验. 微软安装程序启动后等待退出和复检, 不强行中断.
- 静默安装先要求 `/ACCEPTMICROSOFTTERMS=1`, 仅 `without-dotnet` 检查已有运行时, 缺失返回前置条件错误, 不隐式下载. 系统目录登记无权限时非交互明确失败. 不将静默安装当作绕过许可或系统授权的入口.
- 开发外部工具 `pbi-utils-dev.pbitool.json` 与安装入口 `pbi-utils.pbitool.json` 独立. `verifyAndBuild -Scope All` 成功交付后更新开发登记, `registerExternalTool` 可从已有桌面产物独立登记, `cleanExternalTool` 仅移除当前仓库拥有的开发登记. 安装器事务维护安装登记, 仅登记 helper 按需提权. 外部工具传入 `--server`/`--database`, GUI 必须核实本机会话、回环引擎及数据库后连接, 不因参数存在自动修改模型.

### 维护轻量包的运行时基线

- 在准备发版时核对开发验收机的运行时. 用 x64 `dotnet --list-runtimes` 确认目标系列的 `Microsoft.NETCore.App` 和 `Microsoft.WindowsDesktop.App`, 用 Evergreen WebView2 的 EdgeUpdate 客户端登记 `pv` 确认 WebView2 Runtime 版本.
- 审阅并提交根目录 `global.json` 中 `pbiUtils.installerRuntimeVersions` 的两项最低版本. 同一提交在本地和 CI 上使用相同下限. `sdk` 字段独立管理构建 SDK. 文件支持行与块注释, 生成给 NSIS 的清单仍为标准 JSON.
- .NET 基线必须与应用框架系列相同且达到发布产物要求. 打包从微软官方发布元数据查找该 x64 Desktop Runtime 的下载地址及 SHA-512. 用户已有同系列且达到下限的共享框架时直接通过.
- WebView2 使用微软 Evergreen 安装程序, 安装后用同一下限复检. 如果 Evergreen 更新受组织策略控制, 由管理员部署满足基线的版本. 两种模式的桌面界面均依赖系统 WebView2, `with-dotnet` 不检测或补装 WebView2.

## 软件更新

- 产品更新在设置页, 安装器只负责前置环境与安装维护. 自动检查默认开启, 默认 GitHub, 可切换 Gitee; 各来源最多每 24 小时自动检查一次, 手动可重查. 持久化由 `LocalProductUpdateStore` 负责, 不与 UI 偏好另建相互矛盾的来源.
- 固定仓库为 jiaopengzi/pbi-utils. 排除草稿, 按数字版本降序排列. 同版本依次排序为正式版、rc、beta、alpha, 同阶段按轮次数字降序.
- `available` 仅由最新发布数字版本大于当前版本判定; 同一数字版本的预发布轮次可通过完整标签核对. 当前、最新及列表内的发布版本字段均返回精确标签. 已存检查结果含不再支持的标签时重新检查, 更新偏好继续生效.
- 设置页软件更新的当前版本和运行环境的应用版本使用程序集内嵌的完整发布标签, 最新发布版本使用所选来源返回的精确标签. 同时显示状态和本地检查时间. 发布页按钮不依赖检查成功, 始终打开所选来源的 releases 根页. 无发布、网络失败与已经最新分别呈现; 不自动下载、执行安装器或重启.
- CLI `pbi-utils updates check --source github|gitee --json` 和只读 MCP `updates_check` 复用共享查询, 返回有界发布列表及说明截断标记. CLI/MCP 通过 desktop_updates_status、desktop_updates_save 读取与保存更新偏好, updates_release_page 获取固定发布页链接, 系统浏览器打开由用户控制. 两来源分别查询, 不跨源拼接结果或静默切源; 分页/响应预算超限明确失败.

## 标签、归档与工作流

- 根目录 `version` 跟踪当前源码的完整构建标签, 文件只含一行. 普通构建和打包从该文件派生产品数字版本. `main` 和 `vN` 版本分支均支持预发布标签 `vX.Y.Z-alphaN`、`vX.Y.Z-betaN`、`vX.Y.Z-rcN`. 正式标签 `vX.Y.Z` 从 `main` 发布. 分支编号和预发布轮次均为无前导零的正整数.
- 准备发布时, 在 `CHANGELOG.md` 顶部填写 `## [<精确标签>] - YYYY-MM-DD` 及实际变更说明, 确保对应章节唯一、日期有效且正文非空. 在发布分支运行 `git savetag --prepare`, 脚本校验工作区的最新章节和分支, 只生成 `version`, 不访问远端、不暂存也不提交. 审阅并提交这两个文件后再发版.
- `git savetag --dry-run` 校验干净分支和 HEAD, 从该提交读取 `version` 与 `CHANGELOG.md`, 核对两者及拟发布标签一致并预览发布. 无参数运行会创建注释标签并原子推送精确分支与标签. `git savetag` 使用显式配置的本地别名, 也可直接以 Git Bash 运行 `bash ./.gitalias/savetag.sh` 并传入相同参数. 推送失败保留已建标签, 核实远端状态后再处理. 已有标签不可覆盖或重用.
- 同一发布标签分发两份 `pbi-utils-<发布标签>-win-x64-<模式>.zip`, 模式分别为 `without-dotnet` 和 `with-dotnet`. 每个 ZIP 根仅包含对应的 `pbi-utils-<发布标签>-win-x64-<模式>-setup.exe`. 本地 JSON、SHA256 侧文件、锁与中间产物不入包. 归档前后核验真实 EXE 字节, 发布说明依次列出两份 EXE 的 SHA256.
- `build.yaml` 按标签格式单独匹配标签推送, 核验标签与目标提交中的 `version` 和 CHANGELOG 最新章节一致, 并核验目标提交属于该标签允许的来源分支. 面向 `main` 或版本分支的 PR 和未指定标签的手动运行执行构建验证. 分支和路径筛选适用于普通分支推送. `main` 或版本分支修改 `.github/**` 的提交可通过精确 `[release-retry: <预发布标签>]` 标记触发附件复验.
- `build.yaml`、`sync_gitee.yaml` 和 `daxlib_mirror_gitee.yaml` 共用仓库并发组 `pbi-utils-ci-cd`, 均配置 `queue: max`. 标签发布、手动重试、代码同步和 DAXLib 镜像同步在同一队列中逐个运行.
- 正常标签发布按 `test-distribution`、`build`、`push-github`、`prepare-gitee`、`upload-gitee`、`push-gitee` 顺序执行. 两端 Bash 离线回归通过后, Windows 构建任务调用一次 `release`, 省略 `-DotNetMode` 生成双包, 再依次运行两种模式的 CLI/MCP smoke, 全部通过才归档. 两端复用同一组 ZIP、原始发布说明和完整性清单. Gitee 单独追加容量限制和 GitHub 历史版本下载链接, 不回写共享说明或旧发行记录. 产物上传、远端公开附件回读与本地构建成功分开记录.
- GitHub 每次 `gh` 调用只上传一个附件. 新建时 `gh release create` 先带上轻量版 ZIP, 回读并核验后用 `gh release upload` 上传自包含版. 已有发行版先核对已有附件, 再逐个补传缺包并公开下载核验. 正常发布须等 GitHub 成功才启动 Gitee, 失败或取消时停止.
- 在 `main` 或版本分支手动指定已有预发布 `release_tag` 可重试 Gitee 发布. 此时 `build` 从原标签读取精确发行章节, 按名称分别下载并校验 GitHub 已有的两份 ZIP 和 EXE 摘要. 缺少任一模式时停止, 不重建旧版本. 仅当 `build` 成功且按重试流程跳过 `push-github` 时, 才复用安装包执行 Gitee 复验和发布.
- `prepare-gitee` 只准备一次标签和发行版, 输出发行版 ID 及缺少的 ZIP 文件名数组. 仅 `upload-gitee` 使用矩阵, `max-parallel: 2`, `fail-fast: false`. 每项先核对当前发行版和自身附件, 单独重跑也不盲目补传. 所有必需上传成功后由 `push-gitee` 统一验收. 明确无缺包时跳过矩阵并继续验收, 有更新版本、失败或取消时不清理. 各任务独立复验共享归档和标签提交.
- GitHub 保留所有版本安装包. Gitee 发布跨标签排队, 按数字版本、正式版、rc、beta、alpha 和轮次判断新旧. 已有更新版本时跳过旧任务的上传和清理. 当期两份 ZIP 都通过公开下载比对且发布信息、附件身份回读无误后, 仅移除更低 v2 版本中精确匹配所属标签、两种模式文件名及同源下载地址的 ZIP. 逐个删除后回读, 保留 v1 全部附件、其他文件、标签和发行记录.
- Gitee 只读查询和公开下载可对暂时性网络故障有限重试. 创建、修改、上传和删除不自动重试, 超时后先核对远端事实. 已有相同附件校验后复用, 缺哪份补哪份, 冲突明确失败. 不用令牌探测或无限网络重试替代实际发布证据.
- `.github/workflows/sync_gitee.yaml` 仅从 main 同步代码分支, 不负责标签或 Release. 非 main 手动运行跳过, 不使用同步密钥. 工作流网页手动入口可见性取决于默认分支登记, 本地 YAML 存在不代表网页已经可用.

文档修订只核对以上入口与引用; 修改安装、更新或发布代码时运行相应行为测试与完整门禁. 编译安装器、隔离事务测试、真实安装/升级/卸载和异机环境分别报告, 不从一次 package 成功推定全部通过.
