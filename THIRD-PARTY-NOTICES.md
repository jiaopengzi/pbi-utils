# 第三方来源与许可

## 组件说明

- **Microsoft Analysis Services**。模型操作使用 Microsoft.AnalysisServices（AMO/TOM）和 Microsoft.AnalysisServices.AdomdClient。两者的英文及 Microsoft 提供的中文条款完整显示在许可文本中，官方 RTF 原件随包提供。再分发这些组件时，分发者和外部最终用户须同意对组件及 Microsoft 的保护至少与原条款相当的条款，详见各自许可第 2 条。
- **身份认证、日志与本地 MCP**。MSAL 用于 Power BI Service 认证，ProtectedData 用于 Windows 当前用户的数据保护，Serilog 用于业务日志。本地 MCP 使用官方 C# SDK，其完整 LICENSE 保留 Apache-2.0 和既有 MIT 贡献的条款。SDK 的 Microsoft.Extensions.AI.Abstractions 随依赖提供。
- **Windows 桌面**。两个版本均包含 .NET apphost 启动代码及 WebView2 SDK。自包含版另附 .NET 与 Windows Desktop 运行时，并提供随包 Windows 原生 DLL 适用的 .NET Library 和 Windows SDK 条款。单独安装的 .NET Desktop Runtime、WebView2 Runtime 和 Power BI Desktop 各自适用其条款。详见 [Microsoft 的 Windows 文件级许可说明](https://github.com/dotnet/core/blob/main/license-information-windows.md)。
- **前端**。界面使用 Vue 和 Element Plus，编辑器使用 CodeMirror 6 与 Lezer，包括 Markdown 编辑支持。UDF 文档用 Marked 渲染，并用 DOMPurify 净化。DOMPurify 采用双许可中的 Apache-2.0 选项。许可包也收录 Vite、Vue 插件与 Rolldown 注入的前端辅助代码的许可。
- **安装器**。Windows 安装与卸载程序包含 NSIS 的安装器代码和 LZMA 压缩模块。随包提供 COPYING 原文及 LZMA 链接例外。所用模块的完整源代码可从 [NSIS 3.13 官方源码包](https://sourceforge.net/projects/nsis/files/NSIS%203/3.13/nsis-3.13-src.tar.bz2/download) 获取。

## 内嵌资源与改编来源

| 用途 | 来源与许可 |
| --- | --- |
| 日期表生成 | 沿用原 `fxCalendar.m` 的日期字段目录。生成器输出可独立运行的 Power Query M，农历计算使用随包内嵌的历法数据。保留原有 [MIT 许可](src/PbiUtils.Application/Calendar/Resources/calendar-LICENSE.txt)。 |
| 零售示例 | 业务规则、地理及姓名数据和示例 PBIP 资源最初迁入自 [Power-BI-custom-sample-data 固定提交](https://github.com/jiaopengzi/Power-BI-custom-sample-data/tree/197aaf4b6c3fac28990814851640c21796d49263)，保留上游 MIT 原文。当前报表随附 Microsoft `Fluent2-CY26SU11` 基础主题和自定义报表资源，见 [示例资源说明](src/PbiUtils.Infrastructure/SampleData/README.md)。 |
| 新建工程的 `blank` 模板 | 用户提供的 PBIP 素材，保留 Microsoft `Fluent2-CY26SU09` 主题及原有报表内容。素材暂无单独的许可文件，来源见 [新建资源说明](src/PbiUtils.Infrastructure/Scaffolding/Assets/README.md)。 |
| DAX、Power Query M 配色 | 改编自 `highlightjs-dax` 1.1.0 和 `highlightjs-m` 1.0.0 的主题，两个来源共用同一份 MIT 许可。[仓库原文](licenses/source/highlightjs-themes-MIT.txt) |
| 代码字体 | JetBrains Mono Medium，采用 [SIL Open Font License 1.1](licenses/source/JetBrainsMono-OFL.txt)。字节来自 blog-client 提交 `4df1e327`。 |
| 界面图标 | 本地图标保留 Lucide（ISC 和 Feather 的 MIT）、GitHub Octicons 的派生图标（MIT）及 VSCode Icons 中 Power BI 图标（MIT）的许可和署名。许可全文随包提供，图标对应出处见 [图标来源与署名](licenses/source/Local-icon-provenance.txt)。 |
| 侧边栏 UDF 图标 | 改编自 [DAX Lib 官网标志](https://daxlib.org/logo.svg) 的左侧图形，原图归 SQLBI Corp. 所有。随包提供 [DAX Lib 服务 MIT 许可全文](licenses/source/DaxLib-Service-MIT.txt) 和图标来源。 |
| 产品标识与安装向导竖图 | [品牌资源](BRANDING.md)由 jiaopengzi 创作并保留所有权利，品牌许可原文随包提供。 |
