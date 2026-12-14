# 新建、模型配置、日期与 UDF

涉及新建向导、模板、示例组合、模型页配置、日期/期间或 UDF 时读取. 本文件保留现有业务约束, 不新增通用审批步骤; 写入仍走共享模型策略和当前授权范围.

## 新建与模板

- 五步顺序为模板→模拟数据→模板度量值→日期与时间智能→UDF. 共享 `UiSteps` 封装 `el-steps`, 数字、文字和整步边缘可点; 键盘可达且不冒泡到外层页签, 在途/模态阻止切换但允许 Tab 离开.
- 基础项和宿主目录有效后可在任意步骤创建, 不要求看完五步, 不恢复上一步/下一步或仅末步创建限制. 操作栏稳定吸附在内容上方; 错误切到对应步骤/内部页签, 定位真实字段/行并关联 ARIA.
- 往返和关闭可选段保留编辑, 仅校验并提交本次开启的段; 关闭段提交 null. 不把可选步骤关闭、未访问或位置靠前当成业务失败/完成. 模型页复用相同字段、校验和生成器.
- 创建内部串行保存草稿、冻结校验与摘要发布; 网页不恢复整份工程代码/文件预览. CLI 显式 plan/create 与内部冻结仍共用同一业务契约.
- 新建模板步骤与模型页“表格模型 → 辅助表”共用固定目录、多选、全选和只读预览/复制. 四个 M 项为 `Hour24`、`MQHY`、`RefreshTime`、`TypeDetails`. `Unit` 从[示例 PBIP 的唯一 Unit 模板](../../../../src/PbiUtils.Infrastructure/SampleData/Assets/pbip/demo/demo.SemanticModel/definition/tables/Unit.tmdl)生成计算组, 没有 Power Query 分组. 网页提交已选目录 ID、适用的查询分组及 Unit 度量名称的字面匹配标记. 新建和当前模型默认使用 `.单位`, 标记不能为空或全为空白, 预览、复制和写入使用同一设置. Unit 计算项直接返回 `SELECTEDMEASURE ()`, 优先保留原百分比格式及精度, 仅在缺失百分比格式时按 `.%` 补缺, 避免在期间比较前改变金额. 新建的空选择保留原模板; 当前模型配置通过独立 auxiliary 段提交非空选择.
- 默认 `Hour24`/`MQHY`/`RefreshTime` 分组为 `model`, `TypeDetails` 为 `config`; 每项分组独立编辑, 空串表示不分组, 非空名称最多200个UTF-16字符且不能包含控制字符或全为空白, 正常中文和内部空格保留, 不在输入时trim. 选择与覆盖map按桥接会话跨步骤/语言/重挂载保留, 不修改宿主目录或M原文; 只校验并提交选中项, 默认分组也显式进入创建冻结. 非法已选分组沿template步骤字段问题定位真实输入, 关联错误与ARIA. 组map变化使旧计划失效; 操作锁阻止选择、分组编辑及复制.
- `DWMQHY` 是无 Power Query 分组的辅助计算组. 51 个计算项与独立时间智能度量值复用期间公式, 分类、排序和说明为同表计算列. 表和列可搜索, 列表仅包含实际日期型列及具有这类列的表, 可用时默认 `Calendar[Dates]`. `dwmqhyDate` 的 `table` 和 `column` 用于同一份预览、复制和实际生成, 写入时从候选 TOM 核验绑定. `dwmqhyMarkers` 的 `period`、`startDate`、`endDate` 分别默认 `.D`、`.开始日期`、`.结束日期`, 与 Unit 共用度量名称标记规则, 以点开始且没有尾点的标记匹配到下一点或名称结尾, 其余标记按字面子串匹配, 百分比格式也使用 `period`. 三个标记区分大小写, 不得相同或互相包含, 界面提示所有冲突字段. 累计项在没有可见截止日期时返回空白, 不将空白边界传入 DATESBETWEEN 作为开放区间. 计算组列和计算项的覆盖执行统一基线、确认和外部引用检查.
- `calculationGroupPrecedences` 按 `Unit`、`DWMQHY` 目录 ID 接收 `0` 到 `2147483647` 的整数优先级. 写入仅接受所选计算组的键. 完整候选模型先保留未选计算组及本次显式或继承的优先级, 再从 `Unit` 的 `90`、`DWMQHY` 的 `60` 起分配空闲默认值. 优先级冲突在提交前拒绝, 预览、复制与实际写入使用同一配置.
- 固定中文业务列名不随界面语言翻译. 选中的 `Hour24`/`MQHY`/`RefreshTime` 生成具有完整类型列和 Import M 分区的加载表, 分组绑定分区; `TypeDetails` 为 M NamedExpression. 新建保留自定义模板命名冲突保护. 当前模型的同名对象覆盖由 GUI 宿主确认或由 MCP 精确请求指定 `allowAuxiliaryReplacement`. 可兼容结构原位更新, 不兼容的同名表可以按模板整表替换并删除原表成员; 审核原表之外的依赖, 保持精确作用域、完整基线、一次提交和回读.
- 无示例数据时, `RefreshTime` 仅在辅助表选中时加载. 其文本列在实际刷新时由本机 `DateTime.LocalNow()` 生成, 预览和创建共用同一固定M. 启用示例数据时, 基础刷新度量所需的该表仍自动保留; 若辅助表已显式选择, 复用同一表并保留选定分组, 不重复生成或转CSV.
- 新建和模型页的显式模板度量配置均按全模型名称匹配原对象就地覆盖, 不存在时在 `Measure` 表创建; 不以旧生成归属或人工改动阻挡. 完整有效配置在创建准备阶段通过宿主用户目录记忆, 包含增删、禁用条目和空集, 关闭段不清空上次方案. 独占锁和完整内容基线保护其他窗口的新配置; 损坏或未知版本不覆盖.
- 模板度量分类仅接受14种标准值, 不接受 RefreshTime 应用扩展. `LocalTemplateMeasurePreferencesStore` 按当前 schema1 和共享 `TemplateMeasureValidation` 严格读取, 不将旧 RefreshTime 偏好转换为 Uncategorized. 无效分类、损坏或未知版本返回带警告的默认配置及 invalid 基线, 保留原文件并拒绝保存覆盖; 合法读取以完整原始字节计算基线. 不把模型中 Config/TMDL 模式切换的物化逻辑当作偏好迁移规则.
- 桌面目录由系统选择器绑定, 网页不能提交任意路径. 新建仅发布到尚不存在的本机子目录; 模板、参数、目标和基线进入冻结摘要, 计划15分钟有效, 提交前再次回核. 持久计划/回执保护同目标重放, 取消提交前生效、提交后排空并回读真实事实, 未知提交不删回执重做.
- Git 默认关闭, 载入和冻结前检测可用性, 只在最终工程的 `pbip/` 目录初始化. 无论开关状态都在冻结前生成 `pbip/.gitignore`, 包含 `**/.pbi/localSettings.json` 和 `**/.pbi/cache.abf`; 模板已有规则保留并只补缺失项, 不改源文件. 缺 Git 提示并跳过初始化, 不改冻结摘要或吞没已完成的创建事实. 发布清单仅豁免显式请求对应的 `pbip/.git` 普通目录, 部分初始化/恢复回执不重放. 完整完成只反馈一次, 部分保存/待核验保留恢复入口.
- 当前内置来源为 `src/PbiUtils.Infrastructure/Scaffolding/Assets/pbip/blank`. 名称与目录原名一致且不翻译; 用户模板与当前内置重名可见提示并由后端拒绝. 模板、报表/模型占位与许可证不能因 demo 字样删除.
- 用户模板位于 `.pbi-utils/templates/pbip/<独立目录>`, 每目录只含一个完整 PBIP, 入口可位于根目录或直接 `pbip/` 子目录, 报表相对绑定 PBIP 目录内本地模型. 管理界面用 Vue; 固定说明文件首次原子创建且不覆盖已有内容. 发现/预览不执行外部源.
- 保留模板来源快照、清单、原始字节和作者声明. 转换按真实表/列/sourceColumn/dataType/业务角色, 不全局字符串替换或仅删除路径参数. 没有模拟输入的零售业务表保留完整空结构, 不伪造业务数据.
- 新建入口与绑定报表/模型统一为 `pbip/<项目名>.pbip`、同层 `<项目名>.Report`/`<项目名>.SemanticModel`, 按真实绑定映射路径, 不做业务文本替换. 原始11表仅在开启模拟数据时由共享示例生成器写入根 `data/`; 模板适配写 `data/model/`, 页面/权限配置 CSV 写 `data/config/`. 两种模板度量模式均建立根 `pbi-utils/` 目录, Config 写 `pbi-utils/config.json` 的 `MeasureTemplates`, TMDL 不生成该 JSON; 不生成或迁移旧 `config/config.json`. 资产 hash、UDF 精确安装锁与逐包原始许可统一保存在模型注解, 不生成 scaffold/README/配置归属/UDF锁/许可旁文件. 不生成 `data/sample/`; 新建在本轮 staging 内替换同名模拟表及其固定 CSV, 保留源模板字节和已有成员引用, 已有模型仍须完整归属与资产核验. 文件数据源移动后更新指向工程根的 `PbiUtilsProjectRoot`, 离线事务以该层为根核对所选 PBIP 绑定的模型、报表与业务资产, 定义文件清单仍相对 PBIP 父目录.

入口: `src/PbiUtils.Application/Scaffolding/ScaffoldService.cs`, `src/PbiUtils.Application/Scaffolding/ScaffoldInputJson.cs`, `src/PbiUtils.Infrastructure/Scaffolding/ScaffoldWorkspace.cs`, `src/PbiUtils.Infrastructure/Scaffolding/ScaffoldPlanStore.cs`, `src/PbiUtils.Infrastructure/Scaffolding/Assets/README.md`, `web/src/features/scaffold/ScaffoldPanel.vue`.

向新建或模型配置生成的工程追加示例时, 沿 PBIP 报表绑定核实实际 TMDL、`PbiUtilsProjectRoot`、直接样例资产与日期角色. 运行同一文件事务更新事实、目标、已绑定日期范围和 CSV 归属. 自定义间接映射或歧义目标须在改写前明确拒绝. 独立“示例”生成的 `demo.pbip` 通过 `Path` 参数读取 `data` 目录. 验收复制或移动场景时, 核对分区实际读取的目录并从刷新后的模型读取行数. 全量至少保留一家在营门店. 追加区间必须与至少一家门店的营业期相交, 即使零订单也按营业期判断. 客户生日不晚于注册日, 已关联客户须在下单前注册. 全量和追加均包含结束日与关店日. 覆盖区间取下单、入库和目标有效期, 继续追加从已覆盖截止日的次日开始. 验收独立示例农历范围时同时核对实际送货日及错误中的越界日期. 核对独立示例的维表分区绑定、地区逐级引用及按地区汇总, 两种追加均检查历史入库、事实编号和报表货币范围. 独立示例及纯 CSV 的增量、缺失资源处理与发布范围见[示例资源与事务](../../../../src/PbiUtils.Infrastructure/SampleData/README.md).

## 同目标模型配置与生成归属

- 创建前五步配置随创建一次提交; 创建后新建页只保留结果与固定打开/新建入口, 不再读取 created 配置上下文或提供追加配置/重新核验 UI. 后续模拟数据、模板度量、日期/期间和 UDF 在打开连接后的模型页使用共享配置能力, 不为追加配置重新创建工程. 有可信 PBIP 目录才支持文件资产, 远端不开放配置写入; MCP 仅复用同一受限用例.
- 目标绑定宿主模型身份与文件 ID, 当前工程与新建目标是同一文件时同步原保存服务. 复用完整基线、必要事务恢复材料、提交和保存排空; 普通保存直接执行, MCP 精确一次授权及兼容升级等独立风险确认保留, 不创建长期模型历史备份; 连接 Desktop 在原引擎专属 TOM 会话原对象暂存并一次提交, 离线 PBIP 使用文件 staging, 不建立旁路写入通道.
- 生成归属由内容、角色、资产 hash 和完整 SDK 可写定义核验. 当前模型的日期配置可独立确认显式替换; 模板度量支持其独立显式覆盖规则. 过期基线及未确认的未知对象拒绝覆盖. 摘要与候选回核涵盖最终/保留/新增字段映射和函数事实.
- 模板度量 Config 使用宿主已核实的本机 PBIP/PBIX 资产根下 `pbi-utils/config.json` / `MeasureTemplates`. 普通 PBIP/PBIX 以入口父目录为根, 只有 PBIP 位于 `pbip/` 时提升到其父目录; PBIX 不解析内容. 缺目录或文件时返回可创建的 missing 修订并允许 Config, 读取无文件副作用, 首次应用时才创建. 无可信文件绑定不授予文件权限. 此公共 JSON 允许用户编辑, 不以历史生成 hash 拒绝当前有效配置; 从实际文件读取 revision, 冻结、确认和提交逐次复核, 保留其他配置段. 路径类型冲突、链接或 JSON 无效时仅回退 TMDL 展示并保留文件, 不在读取时修改模型. 显式模板度量及其参数对象按当前请求直接创建或覆盖, 不以旧生成归属或人工修改阻止切换; 同名度量原位置更新, 其他对象保留. 切 TMDL 时参数表有引用则保留隐藏内嵌快照, 模式切换中有引用的旧项保留而不阻断; 同模式明确删除仍核对存活引用. 目标/完整基线/必要事务恢复材料/一次提交/回读及文件并发规则保持, 不将对象覆盖例外扩大到日期、样例或 UDF.
- 新生成对象在打 stamp 前固定确定性 lineage 和实际类型注解, 只接受当前 v2 完整归属; 不保留旧 v1 指纹、lineage 补全或磁盘升级例外. 现有对象的覆盖依各用例显式请求及确认执行.
- Desktop 以引擎/文件完整可写定义指纹及官方身份/保存状态证明持久化, 不以表列形状、展示 DTO 或模型总结宣布成功. 三段保存事实分别保留; 继续保存只补未完成阶段, 未知 Invoke/提交不重放.

入口: `src/PbiUtils.Application/Models/Configuration/ModelConfiguration.cs`, `src/PbiUtils.Infrastructure/Models/Configuration/ModelConfigurationCompiler.cs`, `src/PbiUtils.Infrastructure/Models/Configuration/ModelConfigurationOwnership.cs`, `src/PbiUtils.Infrastructure/Models/Configuration/ModelConfigurationReadback.cs`, `src/PbiUtils.Host/Bridge/Configuration/ModelConfigurationBridge.cs`, `web/src/features/configuration/`.

## 日期函数、字段和预览

- 新建/模型页共用日期表与时间智能两个内部 `UiTabs`, 日期字段分7组共71项, 默认推荐15项且关闭编号. 当前模型核验为 pbi-utils 生成日期表时, 回填表名、年份、字段、编号、工作周及逐日覆盖; 其他模型显示默认配置. 启用字段编号时, 按完整目录中分组及字段顺序连续计算 01–71, 筛选和部分勾选不改变目录编号. 字段 ID 独立于编号. 明确应用日期配置时, 编号控制已核验的标准生成列名和 SourceColumn, 保留原列对象、类型、业务别名和可核实引用. DAX 仅改写真实列 token; 歧义和未知 M 下游依赖拒绝整批. 同批期间绑定通过原日期列对象同步最终名称.
- 当前模型中, 已明确选中的非托管或归属失效日期表可替换数据来源. 首次接管核实单一 M 导入分区及日期类型的 `dates` 键 (忽略大小写), 保留日期键, 按本次字段及编号重建非键列. 有关系端点会消失或改变类型时, 预览返回冲突, 应用时用 `calendarRelationships` 为每条冲突选择解除或重绑, 并将选择的新字段加入输出. 独立复核固定函数的完整归属、原表调用和其他查询的引用后方可重用. GUI 在写入前确认, MCP 在精确日期配置请求中传 `allowCalendarReplacement: true`; 代码预览只读取模型, 复用同一替换映射. 隐式样例扩展和模板创建继续走各自归属规则.
- 字段选择、M 输出和生成表显示顺序将每个 `Short` 字段紧跟其完整字段, `Description` 紧跟 `Status`, 状态与描述组在农历组之前. 数值缩写保持整数类型并补齐显示宽度; 缩写标签可绑定对应的缩写排序键. 已有表用 TOM 显示序号排位并保持原列身份. 按最终实际映射求字段依赖闭包. 日期由独立 M `NamedExpression` 函数承载, 分区仅调用, 函数和表同一候选提交; 不恢复内嵌整段分区或日期 CSV 生成.
- 日期函数固定名 `PbiUtilsCalendar`, 切换字段/编号/年份/语言不增生函数. 只管理当前固定名及完整归属有效的函数; 旧哈希名称不自动迁移. 未知同名对象和第二张独立日期表拒绝, 不按前缀清理、不恢复 inline 旁路.
- schema3 同时核表/函数双归属、唯一绑定、`Kind=M`、Function 类型注解、生成/资源版本、locale、定义 hash 和调用 hash. 摘要、预览、候选及权威回读包含函数事实, 公共查询名称冲突须拒绝.
- 函数使用完整 `Value.ReplaceType` 包装四个显式参数的实际类型, 归入 `functions` 查询组. 类型元数据只保留调用页实际展示的 `Documentation.Name`、纯文本 `Documentation.Description` 及年份参数的 `FieldCaption`/`AllowedValues`; 参数约束、有效 M 调用示例和作者只写在 Description. 列表参数在调用页只显示原名且无法输入, 不附加元数据; 不输出不展示或重复的 `LongDescription`、`Examples`、`Author`、`WhoAskedTheRightQuestion` 及下拉参数的 `FieldDescription`/`SampleValues`. 当前仅保留 v5 生成和验证, 以显式最终步骤直接返回类型包装函数; 不保留 v2 内嵌生成器或 v3/v4 重建/迁移, 不以版本名或重打 stamp 证明可覆盖.
- 纯公历支持1900–2100年; 含农历字段覆盖公历2000–2099年, 仅需要时携带315字节固定年规则. 结果由生成配置、实际映射、工作周与覆盖决定, 不读网络、文件、系统日期、区域设置或 .NET 农历 API, 不调用百度 API. 状态使用工作日、周末、补班、调休、假期, 自定义覆盖的状态原样输出, `Description` 取用户输入.
- 日历底部使用可聚焦、搜索、选择、复制的只读 CodeEditor 分别展示完整函数/调用. 生成代码关键注释和参数说明按当前界面语言; 用户原始 DAX/M/TMDL 内容不翻译. 源码注释规则与生成代码语言分别处理.
- 无效、过期、目标/基线/语言改变时立即禁用旧代码复制. 自动预览使用独立只读队列, 从私有完整 TOM 快照核目标/基线, 不长期占用模型写门闩. 覆盖文本解析走只读队列, 关闭统一取消/排空.
- M/DAX 格式化全在本地 C#, 保留词元、名称、字符串、注释、大小写和运算符内容. 不依赖在线格式化、生产 JS 引擎或 Desktop 私有分发文件, 不把排版当语义执行.
- CSV/TSV `date,status,description` 或 `日期,状态,描述` 自定义覆盖先预览后合并, 默认保留草稿. 导入示例按当前分隔格式使用本地当天日期. 原文最多2 MiB, 最终最多10000个唯一日期且规范化 UTF-8 JSON最多512 KiB; 专用桥接信封绝对上限4 MiB, 不放宽其他请求预算. 重复、错误或超限整批拒绝.
- 日期只接受当前 schema3/function-m/v5, 不读取或迁移 v1/v2、旧 CSV 或 inline 归属. 读取本次字段调整前同版生成的日期表时, 先核验原表、函数、分区指纹和旧列真实映射. `Holiday` 保留原语义用于依赖检查, 仅在用户显式应用日期配置且没有模型依赖时移除; 不因扩展示例日期而移除, 也不把旧引用改绑到 `Description`. 当前无文件模型无需引入旧资产证明. 测试 Fixtures 的逐日资源不恢复生产嵌入, 315字节规则与来源许可保留.
- 时间智能的51项期间各自内联完整计算, 仅生成勾选项, 依赖所选基础度量值和日期列; PWTD 和关联比较项允许上周一起点早于日历首日, 但上周同日必须存在. 去年公历同周保留日期整表筛选, 不将生成文本/解析成功当作引擎数值验证.
- 基础度量值选项排除已核验的时间智能生成项. 当前模型使用完整期间清单, 新建工程检查模板的生成归属, 共享模型操作在生成前按权威定义重新核验. 普通度量值按实际身份保留, 不使用命名模式推断归属.
- 时间智能沿用基础度量名中的 `.单位` 或 `.%`, 将标记移至期间代码之后. 百分比模板使用单个末尾 `.%`. 基础度量含 `.%` 或模板为百分比时, 使用百分比精度, 包括比例基础度量的差值. 只改变显示格式, 不缩放计算结果. 其余名称文字保留. 辅助表的 Unit 计算组可自定义要匹配的度量名称子串, 由辅助表配置独立传入.

入口: `src/PbiUtils.Application/Calendar/ScaffoldCalendarFields.cs`, `src/PbiUtils.Application/Calendar/ScaffoldCalendarProgramCompiler.cs`, `src/PbiUtils.Application/Calendar/ScaffoldCalendar.cs`, `src/PbiUtils.Application/Calendar/WorkdayImport.cs`, `src/PbiUtils.Infrastructure/Calendar/ScaffoldCalendarFunction.cs`, `src/PbiUtils.Infrastructure/Calendar/CalendarProgramPlanner.cs`, `src/PbiUtils.Host/Bridge/Calendar/CalendarCodePreview.cs`, `src/PbiUtils.Host/Bridge/Calendar/CalendarBridgeBudget.cs`, `web/src/features/scaffold/CalendarCodePreview.vue`.

## UDF 来源、版本与许可

- 侧栏 UDF 无需模型连接, 与新建和模型配置共用来源、目录、版本、“添加到 Power BI”脚本预览及本地函数管理. 三个入口的详情均只读取精确版本脚本并展示手动应用步骤. 已选草稿、全页/全来源选择、过期选择核验及提交插槽由有导入草稿的入口启用.

- UI 按 source/package/tag 组织, 主列表按完整 package 轻量分页、搜索与选择, 精确详情展示完整 Markdown, 文档前的“添加到 Power BI”按需读取整包 TMDL, 复制不改变选择或当前模型. 搜索按函数名称、描述、DAX 正文和包元数据命中在全目录排序后分页, 同包只计一次. 本地同名函数作为一个包显示不同 tag, 内部 GUID/基线仍用于安全读写和依赖核验. 全部有效 tag 可查看, 有稳定版时默认最新稳定版, 仅有预发行版本时展示最新可用版本. 单选和多选均可固定同源同库的一个精确 tag; 加入其他远端或本地函数不得清空已有版本/hash或静默升级. 精确选择的预发行包及声明的预发行依赖自动按固定版本解析并核验许可. 当前页选择与全来源选择范围必须明确, 跨页/搜索保留已选项; 已选及全来源预览中的函数使用逐项编号列表, 保留包级来源/精确版本与移除动作.
- 第三方来源使用宿主稳定 ID、配置基线和严格原子存储, 支持符合 DAXLib packages 布局的 HTTP(S) Git 仓库, 包括 Gitee、GitLab、多层项目和无需登录的内网仓库. 官方固定 daxlib/daxlib, ID 为 daxlib, 注册和默认提供者共用 UdfSourceDefaults, 页面默认选择官方源并即时列出新增源. 协议仅 git, Git ref 最多256字符并纳入实际配置身份, kind 表示所有权; 保存不联网、不保存凭据. GitHub 保留 HTTPS 固定提交/完整树/归档验证; 其他地址使用托管 Git smart HTTP 并验证 PACK 与 commit/tree/blob, 不依赖系统 Git、不 checkout/执行脚本/子模块或继承凭据. 允许私网但拒绝回环、链路本地、特殊保留地址和重定向, URL 不带凭据/查询/片段. 保持包体/路径/解压/内容预算及失败取消保旧. 配置未知或损坏严格保留. PBIP 可选 Git 初始化仍独立检测系统 Git. 来源间依赖/许可锁隔离, 冻结/创建前核验全部来源.
- 所有来源日期仅来自 Git 仓库, 不使用 DAXLib 目录 API 或托管平台日期接口. 版本更新日期为该精确版本目录最后修改提交的 committer 时间, UTC 缓存并按本机时区显示, 不代表正式发布日期. 标准 smart HTTP 历史固定快照 commit 并有界获取; 沿首个目录内容相同的父提交追溯, 所有父目录不同才算当前修改, 不按时间戳最大值或 tagger 时间猜测. 浅边界无法证明则 null 显示 -, 不拿 HEAD/获取时间/文件时间补造. 历史请求错误和取消保持原缓存, 版本列表和普通读取使用本地缓存.
- 内置 DAXLib 的函数目录默认从预设的公网 Gitee 镜像 main 分支更新. 选择 GitHub 时优先尝试 GitHub, 连接、超时或 HTTP 访问失败时改用该镜像. 仓库内容、容量、缓存校验及用户取消不触发切换. 偏好与来源登记使用同一配置锁原子保存并在显式更新开始时固定; 发布前在配置锁内复核偏好. 缓存仍绑定 daxlib, `usedMirror` 和仓库追溯记录实际来源, `fellBackToMirror` 仅记录本次更新是否由 GitHub 自动回退, 第三方来源各自独立.
- 内置 DAXLib 的 GitHub 归档从请求开始等待数据, 每收到一块数据重置 15 秒空闲时限; 连续无数据超时可按内置镜像策略回退, 单请求、单仓库和整次更新的总时限继续生效. GitHub 归档有 `Content-Length` 时按有界字节进度分段报告, 各来源的下载、仓库校验、包解析、历史和缓存阶段分别显示. 宿主按阶段变化记录固定日志字段, 不记录仓库 URL 或远端正文.
- 显式更新复用 `Udf.CatalogRefresh` 业务关联和宿主日志. Debug 记录固定策略、实际尝试、回退错误码、校验和缓存阶段. 每个 HTTP 请求记录固定阶段、数字状态、声明及实收字节、耗时和终态; 归档停传独立记录时间与已收字节, 不逐块写日志. 日志仅用安全分类及数字, 不保存来源地址、分支、提交内容、正文或原始异常.
- 生产目录浏览、普通包读取、依赖与冻结验证只读完整本地快照. 显式 catalog refresh 下载函数目录. 打开精确包详情并请求图片时, 宿主只为该包从固定 raw.githubusercontent.com 获取受支持的静态 PNG, 成功图片单独缓存. 正文、安装和模型业务不依赖图片网络结果, 图片缓存不参与目录基线. 首次无完整目录需引导手动更新; 历史零散请求缓存不作为初始化证明. 更新完整取得全部支持版本和许可后原子切换, 失败/取消保留旧目录与时间; 来源漂移、损坏、未知版本/超限拒绝部分发布. 读者绑定不可变代, 更新不占模型/草稿门闩, 发布后排空. 多函数选择/冻结锁绑定 catalogBaseline, 来源更新改变解析事实后须显式重新核验, 不静默改最新版本.
- 具体包摘要在有界本地索引分页查询, 列表版本标签只展示精确版本号. 防抖查询期间搜索框保持可编辑, 输入法组合不发中间查询; 旧请求排空后执行最新查询, 来源/目录/查询漂移丢弃迟到结果. 本地包使用同款卡片并纳入搜索, 管理集中在详情. 普通编辑锁定版本号. 显式派生以源条目 ID 和基线核验当前草稿, 写入不同的精确版本及独立 ID, 保留原版本、基线和已选项. 不在主列表传整库 README/全部正文或重复图标; 详情按需验证精确包. 当前目录必须有完整来源/ref/固定commit追溯, 缺失或损坏拒绝. 图标仅受限包内PNG或本地默认. 详情 Markdown 通过独立 Marked 和显式白名单 DOMPurify, 禁止任意原始 HTML、远端媒体直连和危险协议, 仅渲染宿主核验的本包静态 PNG, 不放宽 CSP 或增加通用 openURL 桥接. 时间仅显示层本机时区格式化.
- 缓存只登记最新完整快照, 每个快照保留全部支持包版本, 不提供 history/rollback CLI、桥接或界面. 已发布指针只接受当前schema3且仅登记current; 不读取或迁移旧schema2历史指针, 当前 manifest 索引仅 schema5, 精确版本 Git 提交时间为 committedAt; 不读取或迁移旧 schema2/3/4 索引, 必须显式更新整体重建. Revision仍绑定完整指针字节, 新发布身份防ABA; 刷新绑定开始时revision并持同源配置/发布锁. 提交前失败/取消保旧, 提交后回读失败只读核验且不重放. 成功回读后才退休旧指针可证明的代, reader持有可释放只读lease, 取得manifest独占权限后才能删除已退休代; 占用代延至后续成功刷新清理. 不扫描删除未知代或用户函数, 不触已安装模型/安装回执. 所有固定快照调用方必须释放reader.
- 新建与模型共用平铺库/单一搜索/已选区; 高亮只用文本插值, 筛选不清隐含选择. 全来源选择先完整预览再一次修改草稿, 不受搜索范围影响, 与模型最终导入动作分开. 模型导入位于已选区末尾并复用原提交通道; 新建随创建导入, 关闭可选段仍提交 null.
- 精确版本切换覆盖该包全部已装子集并回核依赖/许可. 既有 local 函数必须同批重新解析, 不用旧锁复活用户已删除函数. 保留逐包原始许可、版本和内容指纹.
- 本地 Markdown PNG 以草稿标识暂存, 上传提交目标函数名和精确 tag, 已保存来源同时绑定稳定 ID 与基线. 关闭或切换编辑目标回收精确草稿; 后续粘贴可回收七天未更新且归属可核验的草稿. 续传可要求原草稿仍存在. 保存将实际引用的图片发布到 `images/<函数名>-<精确 tag>`, 序号最大值随定义保存. 目录归属由宿主稳定 ID 核对. 改名时先迁移图片并发布定义, 再回收旧图; 无法安全迁移时保留原定义和图片. Fork 输入有效的新 tag 后同步更新草稿链接, 保存复制当前引用的源图. 详情按精确基线和偏移量分批读取 PNG, 普通列表不带图片. 旧目录按对应版本保存迁入, 旧共享摘要图仅在可完整核查无其他引用后回收.
- 继续使用包体预算、路径/内容/媒体安全限制. 仓库唯一字节与全部包解析逻辑字节分别受总预算约束, 祖先许可按每个包/版本的复制计入, 完整预检后才解析包; 包内文件与祖先许可的内部路径冲突明确拒绝, 不覆盖许可. 官方 PNG 的通用二进制 MIME 兼容只在签名实际为 PNG 时允许, 不推广到任意二进制.
- 新工程安装 UDF 时兼容级别至少1702. Desktop 先核实际模型级别, 已达1702直接通过, 不读产品版本或支持集合; 低模型才读取已绑定原进程的真实 ProductVersion, 核实至少June2026 GA, 再通过原连接证明本次升级支持. Store版本资源的Product数值字段可能全0, 必须严格解析可信产品版本文本的四段前缀, 不用网页版本、默认安装或查询成功猜测. 已有低级别 PBIP 和已核实 Desktop 走独立升级确认; Desktop 保存时按原模型级别再次核实环境和精确配置, 将兼容级别与完整模型放在同一服务器事务, 完整基线、必要事务恢复材料及权威回读不放宽. 不由网页布尔值或包声明授权升级. Service/SSAS 保持只读. 元数据解析/保存不等于真实 Desktop 执行或文件持久化成功.

入口: `src/PbiUtils.Application/Udf/UdfDependencyResolver.cs`, `src/PbiUtils.Application/Udf/UdfValidation.cs`, `src/PbiUtils.Infrastructure/Udf/`, `src/PbiUtils.Infrastructure/Udf/Model/ModelConfigurationUdfLocks.cs`, `src/PbiUtils.Infrastructure/Scaffolding/ScaffoldModelWriter.cs`, `web/src/features/scaffold/UdfStep.vue`.
