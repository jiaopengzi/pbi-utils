#!/usr/bin/env pwsh
# FilePath    : pbi-utils\run.ps1
# Author      : jiaopengzi
# Blog        : https://jiaopengzi.com
# Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
# Description : 提供 C#/Vue/All 开发命令菜单与单次执行入口, 返回统一退出码.

<#
.SYNOPSIS
显示声明式菜单或一次执行指定动作, 返回产品约定退出码.
.DESCRIPTION
使用 -List 或 -Help 查看动作与参数. Debug 构建默认 with-dotnet, Release 构建和 package 默认 without-dotnet.
release 默认逐个生成两种安装包, 本机并行门禁先生成 with-dotnet, CI/CD 与低核本机先生成 without-dotnet.
两种模式共用一轮 Release/All 检查与测试和一次 Vue 构建.
每种模式分别发布 C# 程序、生成许可和清单并用 NSIS 打包. 显式指定 -DotNetMode 时只生成所选模式.
package 仅使用已验证的同模式 Release/All 产物重新打包.
维护随包文档时, 先检查差异. 有差异时再生成审阅文件, 人工确认变动并补齐双语简介后合并.
.EXAMPLE
.\run.ps1 -Choice release

生成轻量版和自带 .NET 版安装包. 任一模式失败或取消时停止, 保留已交付产物.
.EXAMPLE
.\run.ps1 -Choice checkDocumentation -ShowProgress

联网检查 DAX 与 M 文档, 默认写入调用目录下的 catalog.diff.json. 如果 changes 为空, 检查到此结束.
.EXAMPLE
.\run.ps1 -Choice prepareDocumentation -OutputPath ./catalog.review.json -ShowProgress

根据差异离线生成 catalog.review.json. 核对 changes, 再填写 summaries 中待补的 summaryZh 和 summaryEn.
.EXAMPLE
.\run.ps1 -Choice mergeDocumentation -ReviewPath ./catalog.review.json -ShowProgress

离线校验审阅文件与差异, 将已审阅的变动合并到随包 catalog.json.
#>
Import-Module (Join-Path $PSScriptRoot 'scripts/CommandRegistry.psm1') -Force
# 真实 Ctrl+C 会中止赋值并跳过 catch: 预设的取消码 130 由本脚本 finally 退出, 模块只返回退出码而不调用 exit.
$pbiExitCode = 130
try { $pbiExitCode = Invoke-PbiEntry -Arguments $args }
catch { $pbiExitCode = 4; [Console]::Error.WriteLine($_.ToString()) }
finally { exit $pbiExitCode }
