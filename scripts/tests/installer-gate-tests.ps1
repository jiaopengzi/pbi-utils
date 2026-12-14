# FilePath    : pbi-utils\scripts\tests\installer-gate-tests.ps1
# Author      : jiaopengzi
# Blog        : https://jiaopengzi.com
# Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
# Description : 验证安装器前置门禁顺序及静默安装只读约束.
$ErrorActionPreference = 'Stop'
$source = Get-Content (Join-Path $PSScriptRoot '../installer/installer.nsi') -Raw
if ($source -notmatch '(?m)^!if "\$\{PBI_PACKAGE_DEPLOYMENT\}" == "framework-dependent"\s+!define PBI_CHECK_PREREQUISITES\s+!else if "\$\{PBI_PACKAGE_DEPLOYMENT\}" != "self-contained"') {
    throw '运行环境检查只能由已核验的轻量版部署模式启用'
}
# 脚本测试无需安装 NSIS. 排除仅轻量版编译的区段, 检查自包含向导没有检查入口或残留回调.
$bundled = $source -creplace '(?ms)^!ifdef PBI_CHECK_PREREQUISITES\r?\n.*?^!endif\r?$', ''
if ($bundled -match '\bPrerequisite|\\bootstrap|PBI_BOOTSTRAP|OnAbortCheck|LicensePageLeave|-CheckOnly') {
    throw '自包含向导不得保留环境页、前置文件、后台检查或安装前复检'
}
if ($bundled -notmatch '!insertmacro MUI_PAGE_LICENSE [^\r\n]+\s+!insertmacro MUI_PAGE_DIRECTORY' -or
    !$bundled.Contains('/ACCEPTMICROSOFTTERMS=') -or !$bundled.Contains('RunMaintenance ''-File "$PLUGINSDIR\maintenance\Install-Application.ps1" -Operation Install')) {
    throw '自包含向导应从许可直接进入目录页, 保留静默许可确认和应用安装'
}
if ($source -notmatch '(?s)!insertmacro MUI_PAGE_LICENSE .*?Page custom PrerequisitePageCreate PrerequisitePageLeave.*?!insertmacro MUI_PAGE_DIRECTORY' -or
    !$source.Contains('bootstrap\Prerequisite-Worker.ps1') -or !$source.Contains('bootstrap\Ensure-Prerequisites.ps1" -ManifestPath "$PLUGINSDIR\bootstrap\prerequisites.json" -CheckOnly')) {
    throw '轻量版必须保留许可后的运行环境页、后台检测和只读复检'
}
$section = $source.Substring($source.IndexOf('Section "pbi-utils" Main'))
$gate = $section.IndexOf('Call CheckPrerequisites')
$payload = $section.IndexOf('File /r "${PBI_PAYLOAD}\*"')
if ($gate -lt 0 -or $payload -lt 0 -or $gate -ge $payload) { throw '完整载荷释放前必须执行权威只读门禁' }
if ($section -match 'Ensure-Prerequisites\.ps1[^\r\n]*ManifestPath[^\r\n]*[^-]$') { throw '安装阶段不能隐式安装前置组件' }
if ($source -match '(?i)UpdatePageCreate|Update-Worker\.ps1|Updates\.psm1|api\.github\.com|gitee\.com') { throw '安装向导不得检查产品更新' }
if ($source -notmatch '(?m)^RequestExecutionLevel user\s*$') { throw '安装和卸载向导必须使用当前用户权限' }
if (!$section.Contains('RunMaintenance ''-File "$PLUGINSDIR\maintenance\Install-Application.ps1" -Operation Install') -or
    $source.Contains('$PLUGINSDIR\payload\maintenance\')) { throw '安装入口必须在应用载荷外临时运行' }
$uninstall = $source.Substring($source.IndexOf('Section "Uninstall"'))
if (!$uninstall.Contains('File /oname=cleanup-manifest.json "${PBI_PAYLOAD}\app\manifest.json"') -or
    !$uninstall.Contains('RunMaintenance ''-File "$PLUGINSDIR\maintenance\Install-Application.ps1" -Operation Uninstall') -or
    $uninstall.Contains('-File "$INSTDIR\maintenance\')) { throw '卸载必须从内嵌维护脚本和清单启动' }
Write-Host 'PASS 安装阶段在完整载荷释放前执行只读门禁 (仅 without-dotnet), with-dotnet 从许可直接进入目录页'
