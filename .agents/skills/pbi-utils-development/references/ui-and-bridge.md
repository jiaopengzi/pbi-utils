# UI 与桌面桥接

本文件约束应用自有界面、Vue/WebView2 桥接及其验收。它不授予额外的模型写入、磁盘路径、凭据或外部服务权限；业务风险确认、UI 偏好与 MCP 一次写授权仍各自独立，普通模型保存没有额外确认或确认偏好。

## 界面归属与共享组件

- 应用页面、表单、输入校验、消息、进度、确认、授权与关闭提示统一使用 Vue 和 `web/src/ui`。WinForms 只承载主窗口、WebView2、生命周期和受限系统适配；禁止新增 WinForms 业务窗口、业务控件、`MessageBox` 或 `TaskDialog`。
- 系统文件/目录选择器负责绑定真实路径；Windows 标题栏、微软系统浏览器登录、Power BI Desktop 窗口属于系统或外部 UI。不得借系统例外新增任意路径输入、磁盘枚举、shell、通用文件桥接或自建凭据登录。前端初始化前的致命错误走安全日志与非零退出码。
- 安装/卸载向导由 NSIS 和受限维护脚本实现, 不适用桌面业务页面全部 Vue 的要求. 侧栏“网站”固定打开作者主站, 由独立 WebView2 承载, 使用 `WebView2Learning` 数据目录且不提供应用桥接; 不能据此放开主应用的导航、消息来源或任意 URL 能力.
- 同类二级页签复用 `web/src/ui/UiTabs.vue` 和共享 `.tabs` 样式。整组锁定时在真实根元素捕获方向/激活键，保留 Tab 离开焦点，卸载前移除原监听器；不新增只为拦截事件的布局包裹。
- 新建五步复用 `web/src/ui/UiSteps.vue`：模板 → 模拟数据 → 模板度量值 → 日期与时间智能 → UDF。数字、文字、边缘属于同一真实按钮目标；支持方向/Home/End，阻止导航键冒泡到外层页签。可自由往返保留编辑；基础条件有效即可在任意步骤创建，关闭的可选段保留编辑但提交 `null`。业务完成状态不得由步骤位置推断。
- 日期与时间智能内部复用 `UiTabs`；日期代码预览复用 `web/src/features/code/CodeEditor.vue`，显示完整函数定义和调用，保持只读、聚焦、搜索与复制。无效或过期预览立即禁止复制旧代码；不恢复整个工程的文件/代码预览。
- 代码编辑和只读预览共用本地 CodeMirror 语言与主题。TMDL 按 Power BI Desktop 的浅色视图区分对象声明、对象名、属性、枚举、普通值和内嵌表达式；Unit 预览的色号以 Desktop 实际显示为准。DAX、M 和 TMDL 均在本地 C# 中格式化。Unit 目录提供格式化后的文本供预览与复制。样式使用 SCSS、共享品牌变量与本地品牌/字体资源，不增加远程脚本或网络字体。
- 应用模态框复用 `web/src/ui/UiDialog.vue`：相对于内容视口双轴居中，长内容仅滚动正文，操作区保持可达，确认按钮间距 12px。在途消息低于模态遮罩；显式终态反馈沿共享消息组件的递增层级展示，确保表单保持打开时错误仍可见。所有表单持续阻止浏览器默认提交，不能用条件修饰符间接保护。

## 宿主身份、弹窗与秘密

- 宿主弹窗使用 `src/PbiUtils.Infrastructure/Gui/UiDialogBroker.cs` 和 `web/src/app/HostDialog.vue`。宿主产生不可预测的一次性 ID；仅当前弹窗的首次有效回复可被受理。确认、拒绝、取消、超时、导航和关闭结束该身份；重复打开同 ID 不覆盖当前输入，迟到打开/关闭/回复不得作用于新弹窗。
- `ui.dialogRespond` 只提交当前 ID、宿主声明的动作及字符串字段，不能携带新的业务目标、授权令牌或执行指令。Broker 的动作白名单最多 16 项、每项 64 字符；字段白名单最多 32 项、每项 100 字符；输入值最多 8192 字符。拒绝重复、未知、非字符串字段；取消不携带输入值。后端继续复核目标、身份、基线和提交边界。
- SSAS/XMLA 使用宿主签发、绑定当前文档与目标的一次性表单身份，提交时核完整白名单；填写期间不占连接请求或持续 busy 锁。
- 提交、取消、关闭和卸载前同时清空密码响应式状态与真实 DOM；关闭 WebView2 密码自动保存和通用自动填充。新输入不进入网页存储、草稿、历史、日志、错误正文或测试快照；既存凭据、密文和云令牌不回传网页。
- 已保存 SSAS 密码只能由后端按完整服务器/模型/身份匹配后读取，目标或身份变化解除旧密码选择；读取表单元数据不解密密码。XMLA 不接受指定 Windows 凭据。凭据继续使用当前用户 DPAPI，不明文降级。

## 来源、协议与大小边界

- 桌面页面以 `await bridge.request("format_m", { text }).promise` 格式化独立源码。DAX 和 TMDL 分别调用 `format_dax` 和 `format_tmdl`。三个只读方法与 CLI、MCP 共用 `CodeFormatting` 目录，返回语言、正文和 `executed: false`。度量值编辑器继续通过 `dax.format` 指定样式和度量值上下文。
- 页面只经 `web/src/bridge/client.ts` 的类型化客户端调用宿主能力；业务用例不依赖 WebView2、窗口句柄或进程启动类型。生产缺少宿主时明确报错，禁止自动转为 mock 成功。
- 生产来源由 `src/PbiUtils.Infrastructure/Gui/OriginPolicy.cs` 固定为 `https://app.pbi-utils.local` 并映射发布静态资源。开发来源仅允许 Debug 显式启用精确的 `http://127.0.0.1:5173`；Release 拒绝开发 URL。按真实消息/导航 URI 的 scheme、host、port 和凭据核验，不信 JSON 自报 origin，不用前缀或通配匹配。
- `src/PbiUtils.Desktop/Shell/MainForm.cs` 的 WebMessage 回调只复制真实来源和 JSON，回调返回后经 UI 队列处理；执行前重验窗口、句柄、桥接和当前文档来源。阻止未允许导航、子框架导航、新窗口、下载和非必要权限。真实用户从可信页面激活外部文档链接时，桌面端按固定地址或当前文档代际中后台已交付的目录、UDF 说明地址进行核验，再交给系统默认浏览器。UDF 的 Markdown 标题锚点在当前文档内滚动。
- `web/vite.config.ts` 管理 CSP：生产脚本仅本地、禁止远程连接与 `unsafe-eval`；编辑器样式使用构建 nonce，现有属性样式例外不扩展到脚本。HMR 的回环 WebSocket 例外只用于开发。UDF 文档复用 `web/src/features/markdown/` 的 Marked 与 DOMPurify 白名单管线, 禁原始 HTML、远程媒体和危险协议; 不直接注入未净化内容, 不恢复内嵌助手输出通道.
- 请求使用 `protocolVersion/id/method/params`，响应使用匹配 ID 的 `result` 或 `error`，事件保留 `requestId/sequence/type`。仅固定方法白名单与严格 DTO 可调用；拒绝未知协议/方法、重复在途 ID、畸形输入、未知字段和越界值。禁止任意 shell、eval、反射、文件读写能力。
- 更改桥接方法时同时核对四处：C# 的 `BridgeMethods.cs` 名称与处理领域及 `BridgeSession` 领域处理器；TypeScript `web/src/bridge/methods.ts` 的 `Methods` 与 DTO；显式模拟传输及相关 mock；`contracts/bridge.schema.json`、`tests/contracts/bridge.json` 和双端契约测试。以仓库契约为准，`.docs` 私有副本不充当机器契约。
- 普通请求按完整 JSON 信封的 UTF-8 字节数限制为 64 KiB, 应用桥接请求绝对上限 4 MiB. `calendar.preview` 的 `calendar`、`scaffold.updateDraft` 和 `configuration.apply` 的日历段、`calendar.parseWorkdays` 的 `text`、`configuration.themeColors` 在 `kind=json` 时的 `json` (最多 524,288 个 UTF-16 代码单元)、`udf.localSave` 的 `definition.metadata.iconDataUrl` 及 `udf.localImageSave` 的 `dataUrl` 可使用大消息预算. 剔除对应字段值后, 其余信封仍须不超过 64 KiB. 日历原文最多 2 MiB, 最终覆盖集合最多 10000 日且 512 KiB, 重复或错误整批拒绝. 本地 UDF 的 Markdown 图片字段接受最多 2 MiB 的静态 PNG, 包图标和说明图片均走各自的内容校验. `calendarBudget.ts` 与 `CalendarBridgeBudget.cs` 保持一致, 不恢复聊天图片容量例外.
- 默认请求超时 30 秒；连接、生成、确认和提交使用现有方法/阶段的有界预算，不以任意阶段事件扩大超时。取消请求有独立 ID 和确认，接受取消后仍等待原请求唯一终态；未知或已终结目标返回 `accepted=false`。提交后不可取消，未知提交不重放；关闭先停止接收并排空，再释放监听器、任务与资源。

## 双语与展示事实

- 全前端支持 `zh-cn`、`en-us`；唯一 UI 偏好由共享服务保存到用户目录 `.pbi-utils/ui-settings.json`。启动语言加载前锁住依赖语言的业务入口，保存成功后才切换显示，失败或提交前取消保留原语言；不另建 localStorage、系统区域推断或示例语言来源。
- 文案集中 `web/src/i18n`，按钮、校验、placeholder、ARIA 名称、加载/失败/取消/模拟提示与弹窗均提供双语键和具名参数。不能在模块初始化时缓存翻译标签；Element Plus locale 共享，CodeMirror phrases 热更新现有视图，保留输入法、原文、历史、选区和搜索。
- 业务名称、DAX/M/TMDL、路径、格式、邮箱及第三方函数文档保持原文；模板名称保持目录原名。固定宿主提示使用稳定键或精确 `hostText`，未知第三方诊断保留原文，不猜测或抹去部分保存事实。
- 未知值统一显示 `-`。未提供报表页数的 UI 例外显示 `0`，后台继续保留 `null`/未读取，不用引擎或 SDK 版本猜兼容级别。连接/凭据真实成功用成功态、真实失败用错误态，未测试、取消和模拟用中性态。
- 切语言保留业务参数、日期、草稿和选择；不重放请求、生成或保存，不改已有产物。英文长文案、两种语言及窄/低/宽窗口均需保持滚动和操作可达。

## 反馈、临时锁与刷新稳定性

- `web/src/composables/ui/useFeedback.ts` 的普通完成、错误、警告和信息统一通过 `web/src/ui/message.ts` 浮动反馈；`useOperationMessage` 在正文之外持续原位更新阶段/进度/取消。部分保存、待核验和配置恢复仍保留真实业务状态、操作入口及禁用守卫，不另建页内提示组件。挂载、语言切换、历史回放不重放终态消息，卸载后的迟到结果不更新 UI，并行通道不互相关闭。
- 在途消息不被 Escape 或计时自动消失，只随所属操作终态/作用域卸载关闭。loading 按钮保持固定文案与尺寸，不另插正文提示或取消行。示例生成仅权威发布成功、真实统计回读并渲染后到 100%，先关进度再显示一次最终纯文本；失败/取消不能显示 100% 或成功。
- 连接页首次扫描、来源页签触发的账号/目录/实例核验、文件连接后的自动补扫保持静默；静默只控制消息，真实请求、busy、错误与旧快照保护仍生效，不因激活/挂载重复请求。用户主动扫描、登录、目录刷新、文件选择与连接保留原阶段和取消入口。
- 临时 `operationLocked` 沿 busy 链传到具体旁观控件，复用 `web/src/ui/_operation-lock.scss`，仅原本可用的节点使用 `operation-lock`。真实业务不可用原因（待保存/待核验、无权限、缺目标、歧义实例、失败旧快照）继续呈现 disabled；保留原生禁用、键盘拦截和请求 guards，不能以恢复点击来稳色。
- 刷新保留旧卡片和同身份的相等数据分支，成功才替换事实；在途/失败旧快照不可操作。顶栏当前模型刷新不顺带重读最近列表，不按同名模型复用身份；搜索、选区、编辑器与未提交草稿保持，真实变更/删除/null 必须生效。
- 抖动分别验证几何、节点替换、文档导航、白底闪现、文字颜色与祖先 opacity。覆盖顶栏、搜索、侧栏、页签、最近记录、卡片及 Service 表单，检查普通/hover/active/focus-visible/disabled/loading；固定鼠标并等待旧过渡结束后逐帧取样。不能以 0px 位移推断无变色，不能以隐藏内部输入坐标替代可见布局测量，也不能用全页 opacity/filter/GPU 合成掩盖未证实原因。
- ResizeObserver 等尺寸回调使用可取消的下一帧合并，保留首次测量并卸载清理，避免同帧布局回写；不能只依赖 console/pageerror 证明没有原生运行时错误。

## 验收分层与收尾

- 分别记录静态/单元测试、浏览器 mock、生产静态资源模拟、真实发布 WebView2、真实 Windows 可见交互、原生选择、真实 Desktop/模型提交、保存重开、真实登录/远端服务、异机/物理断网的证据。上一层结果不代替下一层；隐藏窗口、人工协助、真实选择或提交未发生均须明示。使用 `PASS/FAIL/UNRUN`，保留失败和未确认事实，不继承历史结论。
- 发布 WebView2 从文档开始采集 `window.error`、`unhandledrejection`，同时采集 console/pageerror；区分产品错误和验收 harness 错误。模态框检查双轴中心、长文案、标题/按钮可达；布局至少覆盖两语言、1422×800 的侧栏展开/折叠及较宽尺寸。
- 纯显示修复使用只读操作与隔离目标验证，不为证明 UI 稳定而重放真实模型写入或云登录。真实模型成功须用目标身份、完整定义/持久化回读证明，不能用窗口启动、按钮响应、表列数量或模拟回执代替。
- 交付 review 前正常关闭本任务窗口并排空，停止任务自建服务/watch/宿主/自动化会话，核端口和发布文件句柄。按启动记录、PID、命令行及路径核归属；不按进程名批杀，不关闭用户应用或归属不明进程，不把改用其他发布目录当作原目录已释放的证明。
