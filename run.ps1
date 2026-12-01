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
使用 -List 或 -Help 查看动作与参数. 构建通过 -DotNetMode 选择一种部署模式, Debug 默认 with-dotnet, Release 默认 without-dotnet. package 从已有 Release 产物生成安装包, release 完整验证后打包; 不安装工具或执行任意字符串.
维护随包文档时, 先检查差异. 有差异时再生成审阅文件, 人工确认变动并补齐双语简介后合并.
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
