# 离线许可来源

## 来源与归属

| 位置 | 维护内容 |
| --- | --- |
| [项目许可](../LICENSE) | pbi-utils 自有代码的 MIT 原文。 |
| [第三方来源说明](../THIRD-PARTY-NOTICES.md) | 随项目发布的组件、资源与改编来源。 |
| [catalog.json](catalog.json) | 用精确身份、来源和 SHA-256 绑定必需的补充文件。 |
| [source/](source/) | 来自精确上游版本或提交的许可、NOTICE 和可离线阅读的补充文本，包括代码字体、编辑器配色、图标的许可原文及图标来源说明。文件名按组件和用途固定，精确版本、来源和 SHA-256 由清单记录。 |
| 资源目录 | 日期字段目录的许可随资源维护，由清单直接引用。 |

仅供实现或验证参考的仓库见 [致谢](../ACKNOWLEDGMENTS.md)。随包复用的内容按实际来源保留许可。测试夹具的来源与许可随夹具维护。

核对每种组件时优先使用对应精确版本包内的 LICENSE、NOTICE、COPYING 和版权文件。CodeMirror、Lezer、Element Plus、Marked 和 DOMPurify 的随包许可原文直接来自 npm 包。

- Analysis Services 的 Microsoft 英文与中文官方 RTF 原件随包保留。由同一归档条款转换的 TXT 在仓库维护，完整文本直接展示在聚合声明中。转换来源见清单。WebView2 SDK 的 Microsoft 条款和声明来自对应 NuGet 包。
- ModelContextProtocol.Core 的上游 LICENSE 包含现行 Apache 条款、既有 MIT 条款及适用范围说明。
- 两种 .NET 模式的可执行入口均内嵌 Windows x64 apphost。维护清单时以实际选用的 `AppHostPack` 为准，收录对应 .NET Runtime 源的 MIT 许可和第三方声明。
- 自包含版的 Windows Desktop runtime 包补充对应 `dotnet/dotnet` 固定提交的 WPF 和 WinForms NOTICE。`coreclr.dll`、`Microsoft.DiaSymReader.Native.amd64.dll`、`PresentationNative_cor3.dll`、`vcruntime140_cor3.dll` 和 `wpfgfx_cor3.dll` 适用 .NET Library 条款，`D3DCompiler_47_cor3.dll` 适用 Windows SDK 条款。完整条款按实际随包的 runtimepack 收录。适用文件见 [Microsoft 的 Windows 文件级说明](https://github.com/dotnet/core/blob/main/license-information-windows.md)。
- Microsoft.Identity.Client.NativeInterop 的补充文件记录发行方提供的版权信息及标准 MIT 全文。
- DOMPurify 3.5.1 按已选择的 Apache-2.0 分发完整条款及 Cure53 署名。未选择的备选许可文件按精确包版本、文件名和 SHA-256 审核后省去。
- NSIS 的 COPYING 保留固定版本原文。打包时按实际编译器版本核验。变更编译器版本时同步更新第三方来源说明中的 LZMA 源码下载地址。
- Vite 的预加载代码、`@vitejs/plugin-vue` 的导出辅助代码和 Rolldown 的运行时辅助代码进入前端产物。All 范围按锁定版本收录相应原文。Rolldown 保留其 LICENSE 引用的 THIRD-PARTY-LICENSE。
- 开发期样式检查用的 `vscode-css-languageservice` 与 `vscode-languageserver-textdocument` 均为 MIT，精确版本见 [前端锁文件](../web/pnpm-lock.yaml)。它们供 [样式检查脚本](../web/scripts/check-styles.ts) 使用。

## 生成与核验

`scripts/ThirdPartyLicenses.psm1` 的 `Export-PbiLicenseBundle` 离线读取本地输入。

1. 从合并后的发布 `*.deps.json` 的活动目标读取包含运行时、原生或资源文件的 NuGet 包和 runtimepack，核验 nuspec 的身份与恢复时的内容标识。
2. All 范围读取本轮 Vite 输出的 `web/frontend-licenses.json`，核验代码及资产的 SHA-256 和包的锁定版本。按记录中的精确名称和版本收录真正打入前端的 npm 包、样式和注入辅助代码。包内许可以实际安装的生产依赖或已审阅的辅助代码来源为依据。只在锁文件或类型声明中的依赖不形成分发条目。
3. 收录包内原文、清单列出的离线补充及适用于当前范围的随包资源。生成后按来源清单复核实际 NuGet、runtimepack、npm 包的补充许可及每份原文的名称、来源和 SHA-256。缺失全文、未知许可、依赖缺失和身份或 SHA-256 漂移会使构建失败。

输出包括根目录的 `LICENSE`、UTF-8 BOM 的聚合 `THIRD-PARTY-NOTICES.txt` 和 `licenses/manifest.json`。清单保存本轮适用的审核记录与生成输入的 SHA-256，仓库原始目录、前端包声明和锁文件留在构建环境。原文存于 `licenses/documents/` 的短路径，字节完全相同的原件共用一个文件。发布文件和清单校验通过后，清理生成许可目录中的空子目录。

聚合声明使用一张对应表关联组件、版本、署名和正文编号。只在既有显示规则下得到完全相同全文的正文共用编号，原件的不同字节、出处及名称仍由清单分别记录。

独立执行 `package` 时先核验已验证的发布目录，再以当前来源刷新私有打包副本的许可与清单。依赖集合或内嵌资源身份变化时须重新构建。安装器编译和交付时都会复核所用许可输入。门禁等待期间来源变化时，重新打包才能交付。

NSIS 许可页和安装后的 `app/THIRD-PARTY-NOTICES.txt` 使用同一份全文。聚合文本使用 Windows 换行，章节标题与正文、相邻段落之间各留一个空行。单独分发的原文保留来源文件的字节和 SHA-256。

两种安装包均用“我接受以上许可条款”确认本页所列条款。静默安装使用 `/ACCEPTMICROSOFTTERMS=1` 确认随包 Microsoft 条款，轻量包包含 AMO/ADOMD，自包含包还包含适用于所附 Windows 原生运行时的 .NET Library 和 Windows SDK 条款。

## 变更验证

更新依赖声明、锁文件或 SDK 绑定后，若本地依赖尚未安装或已过期，先按需运行 `.\run.ps1 -Choice setupAll`、`.\run.ps1 -Choice 'setupC#'` 或 `.\run.ps1 -Choice setupVue`。依赖准备好后，在仓库根运行许可同步命令。

```powershell
.\run.ps1 -Choice setupLicense
```

该动作读取依赖资产中记录的 win-x64 目标、两种部署方式选用的 apphost 和运行时包，以及已安装的锁定前端构建工具，核对上游原文和已有 SHA-256。前端实际所用 npm 包的许可在构建时校验。已知 NuGet 补充来源的固定提交变化时会读取新版原文。SDK 或 apphost 来源变化时会下载官方 Windows x64 SDK ZIP，核验 SHA-512、根目录许可及 apphost 模板。原文相同则更新清单中的版本和来源。

审阅清单差异并与依赖变更一起提交。遇到原文、许可证声明或来源变化时，按诊断核对完整条款和版权，更新对应补充文件及清单后再运行命令。AMO/ADOMD 自定义条款、NSIS 和复制到仓库的资源，按实际分发版本维护。移除组件时核对直接依赖、传递依赖、内嵌资源及安装器的实际使用，共用许可仍有引用时继续保留。

运行许可来源、许可包生成与校验测试，并按 [仓库约定](../AGENTS.md) 核验两种 .NET 模式的分发内容。
