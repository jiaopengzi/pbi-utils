# -*- coding: utf-8 -*-
; FilePath    : pbi-utils\scripts\installer\installer.nsi
; Author      : jiaopengzi
; Blog        : https://jiaopengzi.com
; Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
; Description : 当前用户 NSIS 安装向导, 检查运行环境并调用文件事务维护脚本, 不依赖产品 .NET 启动.

Unicode true
!if "${NSIS_VERSION}" != "v${PBI_NSIS_VERSION}"
    !error "NSIS version differs from its bundled COPYING; review the license catalog before packaging."
!endif
!if "${PBI_PACKAGE_DEPLOYMENT}" != "self-contained"
    !if "${PBI_PACKAGE_DEPLOYMENT}" != "framework-dependent"
        !error "Installer deployment mode must match the verified payload."
    !endif
!endif
RequestExecutionLevel user
SetCompressor /SOLID lzma
SetCompressorDictSize 32
!include "MUI2.nsh"
!include "LogicLib.nsh"
!include "x64.nsh"
!include "nsDialogs.nsh"
!include "FileFunc.nsh"

!define PBI_DISPLAY_NAME "pbi-utils ${PBI_RELEASE_TAG}"
Name "${PBI_DISPLAY_NAME}"
OutFile "${PBI_OUTFILE}"
InstallDir "$LOCALAPPDATA\Programs\pbi-utils"
InstallDirRegKey HKCU "Software\pbi-utils\Desktop" "InstallRoot"
VIProductVersion "${PBI_FILE_VERSION}"
VIAddVersionKey "ProductName" "pbi-utils"
VIAddVersionKey "ProductVersion" "${PBI_RELEASE_TAG}"
VIAddVersionKey "FileVersion" "${PBI_RELEASE_TAG}"
VIAddVersionKey "CompanyName" "jiaopengzi"
VIAddVersionKey "FileDescription" "pbi-utils Setup"
VIAddVersionKey "LegalCopyright" "Copyright (c) 2026 jiaopengzi"
BrandingText "${PBI_DISPLAY_NAME}"
ShowInstDetails show
ShowUninstDetails show

Var PowerShell
Var RequiresReboot
Var CreateDesktopShortcut
Var CreateStartMenuShortcut
Var DesktopShortcutCheckbox
Var StartMenuShortcutCheckbox
Var RemoveUserDataCheckbox
Var RemoveUserData
Var PrerequisiteStatus
Var RegistrationNonInteractive
Var PrerequisiteDotnetStatus
Var PrerequisiteWebviewStatus
Var PrerequisiteInstallButton
Var PrerequisiteRetryButton
Var PrerequisiteCancelButton
Var PrerequisiteProgress
Var PrerequisiteAutoAdvance
Var PrerequisiteCanContinue
Var WorkRunning
Var WorkHandle
Var WorkInstallMissing
Var JobCount
Var JobRoot
!define PBS_MARQUEE 0x08
; NSIS 的页面导航消息. 正值 1 请求前进, 仍执行当前页的离开回调.
!define /math WM_NOTIFY_OUTER_NEXT ${WM_USER} + 8
; 状态颜色始终配合本地化文字, 不依赖颜色单独表达通过、缺失或失败.
!define PBI_STATUS_READY 16794A
!define PBI_STATUS_MISSING 9A5B00
!define PBI_STATUS_FAILED B42318
!define PBI_STATUS_NEUTRAL 515A6B
!define MUI_ICON "${PBI_ICON}"
!define MUI_UNICON "${PBI_ICON}"
; 安装欢迎页、安装完成页和卸载完成页共用 550×1054 BMP, 由 MUI2 适配控件尺寸.
!define MUI_WELCOMEFINISHPAGE_BITMAP "${__FILEDIR__}\assets\logo_w550_h1054.bmp"
!define MUI_UNWELCOMEFINISHPAGE_BITMAP "${__FILEDIR__}\assets\logo_w550_h1054.bmp"
!define MUI_ABORTWARNING
!define MUI_CUSTOMFUNCTION_ABORT OnAbortCheck
!define MUI_WELCOMEPAGE_TEXT "$(WelcomeDescription)"
!insertmacro MUI_PAGE_WELCOME
; 同页显示项目 MIT 与随包第三方许可全文, 用户勾选后可继续.
!define MUI_PAGE_HEADER_TEXT "$(LicenseTitle)"
!define MUI_PAGE_HEADER_SUBTEXT "$(LicenseSubtitle)"
!define MUI_LICENSEPAGE_BUTTON "$(^NextBtn)"
!define MUI_LICENSEPAGE_CHECKBOX
!define MUI_LICENSEPAGE_CHECKBOX_TEXT "$(LicenseAccept)"
!define MUI_PAGE_CUSTOMFUNCTION_SHOW LicensePageShow
!define MUI_PAGE_CUSTOMFUNCTION_LEAVE LicensePageLeave
!insertmacro MUI_PAGE_LICENSE "${PBI_LICENSE_TEXT}"
Page custom PrerequisitePageCreate PrerequisitePageLeave
!insertmacro MUI_PAGE_DIRECTORY
Page custom ShortcutOptionsCreate ShortcutOptionsLeave
!insertmacro MUI_PAGE_INSTFILES
!define MUI_FINISHPAGE_RUN
!define MUI_FINISHPAGE_RUN_FUNCTION LaunchApplication
!define MUI_FINISHPAGE_RUN_NOTCHECKED
!define MUI_FINISHPAGE_SHOWREADME
!define MUI_FINISHPAGE_SHOWREADME_TEXT "$(OpenNoticesText)"
!define MUI_FINISHPAGE_SHOWREADME_FUNCTION OpenLicenseNotices
!define MUI_FINISHPAGE_SHOWREADME_NOTCHECKED
!insertmacro MUI_PAGE_FINISH
UninstPage custom un.UninstallConfirmCreate un.UninstallConfirmLeave
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_UNPAGE_FINISH
!insertmacro MUI_LANGUAGE "SimpChinese"
!insertmacro MUI_LANGUAGE "English"
; 编译期按语言设置字体, 让对话框单位与控件布局随字体一起调整, 安装和卸载共用.
SetFont /LANG=${LANG_SIMPCHINESE} "Microsoft YaHei UI" 10
SetFont /LANG=${LANG_ENGLISH} "Segoe UI" 9

LangString WelcomeDescription ${LANG_SIMPCHINESE} "此向导将安装 ${PBI_DISPLAY_NAME}。$\r$\n$\r$\n请先保存正在编辑的内容。如果本次安装的 pbi-utils 仍在运行，向导会在关闭它之前询问你。$\r$\n$\r$\n点击“下一步”继续。"
LangString WelcomeDescription ${LANG_ENGLISH} "This wizard will install ${PBI_DISPLAY_NAME}.$\r$\n$\r$\nSave your work. If this copy of pbi-utils is running, Setup will ask before closing it.$\r$\n$\r$\nClick Next to continue."
LangString CloseRunning ${LANG_SIMPCHINESE} "此安装的 pbi-utils 正在运行。要关闭其桌面窗口、结束 CLI 和 MCP 连接，并等待后台操作结束后继续吗？请先保存草稿。选择“否”将取消本次操作。"
LangString CloseRunning ${LANG_ENGLISH} "This copy of pbi-utils is running. Close its windows, end its CLI and MCP connections, and wait for background operations to finish? Save your drafts first. Choose No to cancel."
LangString LicenseTitle ${LANG_SIMPCHINESE} "许可与声明"
LangString LicenseTitle ${LANG_ENGLISH} "Licenses and notices"
LangString LicenseSubtitle ${LANG_SIMPCHINESE} "安装完成后，可在安装目录的 app 文件夹查看完整许可与声明。"
LangString LicenseSubtitle ${LANG_ENGLISH} "After installation, you can find the full licenses and notices in the app folder."
LangString LicenseAccept ${LANG_SIMPCHINESE} "我接受以上许可条款(&A)"
LangString LicenseAccept ${LANG_ENGLISH} "I &accept the license terms above"
LangString SilentTermsRequired ${LANG_SIMPCHINESE} "静默安装前请阅读随包许可，接受条款后传入 /ACCEPTMICROSOFTTERMS=1。"
LangString SilentTermsRequired ${LANG_ENGLISH} "Read the bundled license terms before silent setup. If you accept them, pass /ACCEPTMICROSOFTTERMS=1."
LangString OpenNoticesText ${LANG_SIMPCHINESE} "查看许可和第三方声明"
LangString OpenNoticesText ${LANG_ENGLISH} "View licenses and third-party notices"
LangString OpenNoticesFailed ${LANG_SIMPCHINESE} "无法打开声明。请在安装目录的 app 文件夹查看 THIRD-PARTY-NOTICES.txt。"
LangString OpenNoticesFailed ${LANG_ENGLISH} "Could not open the notices. Open THIRD-PARTY-NOTICES.txt in the installed app folder."
LangString ShortcutTitle ${LANG_SIMPCHINESE} "快捷方式"
LangString ShortcutTitle ${LANG_ENGLISH} "Shortcuts"
LangString ShortcutSubtitle ${LANG_SIMPCHINESE} "选择要创建的桌面和开始菜单入口。"
LangString ShortcutSubtitle ${LANG_ENGLISH} "Choose the desktop and Start menu shortcuts to create."
LangString ShortcutDescription ${LANG_SIMPCHINESE} "仅为当前 Windows 用户创建所选入口。"
LangString ShortcutDescription ${LANG_ENGLISH} "Create the selected shortcuts for the current Windows user."
LangString DesktopShortcutText ${LANG_SIMPCHINESE} "创建桌面快捷方式(&D)"
LangString DesktopShortcutText ${LANG_ENGLISH} "Create a &desktop shortcut"
LangString StartMenuShortcutText ${LANG_SIMPCHINESE} "创建开始菜单快捷方式(&M)"
LangString StartMenuShortcutText ${LANG_ENGLISH} "Create a Start &menu shortcut"
LangString ShortcutNotes ${LANG_SIMPCHINESE} "取消勾选会移除本次安装已有的对应入口。$\r$\n$\r$\n卸载时会检查桌面和开始菜单，仅清理属于本次安装的快捷方式。"
LangString ShortcutNotes ${LANG_ENGLISH} "Clearing an option removes this installation's existing shortcut.$\r$\n$\r$\nUninstall checks both locations and keeps shortcuts owned by other apps."
LangString ShortcutPageFailed ${LANG_SIMPCHINESE} "无法显示快捷方式选项，请重新运行安装程序。"
LangString ShortcutPageFailed ${LANG_ENGLISH} "The shortcut options could not be displayed. Please run Setup again."
LangString UninstallTitle ${LANG_SIMPCHINESE} "卸载 ${PBI_DISPLAY_NAME}"
LangString UninstallTitle ${LANG_ENGLISH} "Uninstall ${PBI_DISPLAY_NAME}"
LangString UninstallSubtitle ${LANG_SIMPCHINESE} "从当前 Windows 用户的账户中卸载应用。"
LangString UninstallSubtitle ${LANG_ENGLISH} "Remove the app from the current Windows account."
LangString UninstallDescription ${LANG_SIMPCHINESE} "卸载会清理属于本安装的快捷方式和 Power BI 外部工具登记，必要时请求管理员权限。其他安装的入口和数据目录之外的 Power BI 文件将保留。"
LangString UninstallDescription ${LANG_ENGLISH} "Uninstall removes this installation's shortcuts and Power BI external tool entry. It may request administrator permission. Other installations' entries and Power BI files outside the data folder are kept."
LangString UninstallLocation ${LANG_SIMPCHINESE} "卸载目录"
LangString UninstallLocation ${LANG_ENGLISH} "Installation folder"
LangString UninstallRemoveData ${LANG_SIMPCHINESE} "同时删除当前用户的数据目录 (&D)"
LangString UninstallRemoveData ${LANG_ENGLISH} "Also &delete the current user's data folder"
LangString UninstallDataHelp ${LANG_SIMPCHINESE} "勾选后删除 %USERPROFILE%\.pbi-utils 及全部内容，包括设置、模板和日志。若有待核验的操作，将保留整个目录并仅卸载程序。"
LangString UninstallDataHelp ${LANG_ENGLISH} "Delete all of %USERPROFILE%\.pbi-utils, including templates and logs. If verification is pending, remove only the app and keep all data."
LangString UninstallPending ${LANG_SIMPCHINESE} "程序已卸载。由于有操作结果待核验，已保留 %USERPROFILE%\.pbi-utils 中的全部数据。如需清理，请重新安装 pbi-utils，核实并登记结果。请勿重复执行原操作。"
LangString UninstallPending ${LANG_ENGLISH} "The app was removed. All data in %USERPROFILE%\.pbi-utils was kept because an operation needs verification. To clear the data, reinstall pbi-utils and verify and record the outcome first. Do not repeat the operation."
LangString UninstallPageFailed ${LANG_SIMPCHINESE} "无法显示卸载选项，请重新运行卸载程序。"
LangString UninstallPageFailed ${LANG_ENGLISH} "The uninstall options could not be displayed. Please run the uninstaller again."
LangString PlatformRequired ${LANG_SIMPCHINESE} "此安装包需要 64 位 Windows 和系统 Windows PowerShell."
LangString PlatformRequired ${LANG_ENGLISH} "This package requires 64-bit Windows and Windows PowerShell."
LangString Preparing ${LANG_SIMPCHINESE} "正在检查 .NET 桌面运行时和 WebView2; 缺少时将从微软下载并安装, 可能需要管理员确认."
LangString Preparing ${LANG_ENGLISH} "Checking .NET Desktop Runtime and WebView2. Missing prerequisites will be downloaded from Microsoft and may request administrator approval."
LangString PrerequisiteTitle ${LANG_SIMPCHINESE} "运行环境"
LangString PrerequisiteTitle ${LANG_ENGLISH} "Prerequisites"
LangString PrerequisiteSubtitle ${LANG_SIMPCHINESE} "安装前请检查所需运行环境。"
LangString PrerequisiteSubtitle ${LANG_ENGLISH} "Check the required runtimes before installation."
LangString PrerequisiteInstall ${LANG_SIMPCHINESE} "安装或更新组件"
LangString PrerequisiteInstall ${LANG_ENGLISH} "Install or update components"
LangString PrerequisiteCancel ${LANG_SIMPCHINESE} "取消下载"
LangString PrerequisiteCancel ${LANG_ENGLISH} "Cancel download"
LangString ComponentReady ${LANG_SIMPCHINESE} "已满足"
LangString ComponentReady ${LANG_ENGLISH} "Ready"
LangString ComponentBundled ${LANG_SIMPCHINESE} "随包提供"
LangString ComponentBundled ${LANG_ENGLISH} "Bundled"
LangString ComponentMissing ${LANG_SIMPCHINESE} "需要安装或更新"
LangString ComponentMissing ${LANG_ENGLISH} "Installation or update required"
LangString ComponentFailed ${LANG_SIMPCHINESE} "检测失败"
LangString ComponentFailed ${LANG_ENGLISH} "Check failed"
LangString ComponentChecking ${LANG_SIMPCHINESE} "正在检查"
LangString ComponentChecking ${LANG_ENGLISH} "Checking"
LangString WorkChecking ${LANG_SIMPCHINESE} "正在检查运行环境..."
LangString WorkChecking ${LANG_ENGLISH} "Checking prerequisites..."
LangString WorkDownloading ${LANG_SIMPCHINESE} "正在下载, 可以取消。"
LangString WorkDownloading ${LANG_ENGLISH} "Downloading; cancellation is available."
LangString WorkInstalling ${LANG_SIMPCHINESE} "微软安装程序正在运行, 请等待其结束并复检。"
LangString WorkInstalling ${LANG_ENGLISH} "Microsoft setup is running. Wait for it to finish and be checked."
LangString WorkCancelled ${LANG_SIMPCHINESE} "操作已取消, 可以重新检查。"
LangString WorkCancelled ${LANG_ENGLISH} "Cancelled. You can check again."
LangString WorkNetworkError ${LANG_SIMPCHINESE} "下载或网络失败。请重试或使用官方链接。"
LangString WorkNetworkError ${LANG_ENGLISH} "Download or network failed. Retry or use the official links."
LangString WorkSignatureError ${LANG_SIMPCHINESE} "下载文件签名或校验失败。请使用官方链接。"
LangString WorkSignatureError ${LANG_ENGLISH} "The downloaded file failed signature or hash verification. Use the official links."
LangString WorkInstallError ${LANG_SIMPCHINESE} "安装或安装后复检失败。请检查组件后重新检查。"
LangString WorkInstallError ${LANG_ENGLISH} "Installation or the post-install check failed. Check the components and retry."
LangString WorkProbeError ${LANG_SIMPCHINESE} "检测失败。请重试或手动检查运行环境。"
LangString WorkProbeError ${LANG_ENGLISH} "Detection failed. Retry or check the runtimes manually."
LangString WorkAbortWait ${LANG_SIMPCHINESE} "已请求取消下载; 如果微软安装程序已启动, 请等待其结束和复检。"
LangString WorkAbortWait ${LANG_ENGLISH} "Cancellation requested. If Microsoft setup has started, wait for it to finish and be checked."
LangString PrerequisiteReady ${LANG_SIMPCHINESE} "运行环境已就绪，点击“下一步”继续。"
LangString PrerequisiteReady ${LANG_ENGLISH} "The required runtimes are ready. Click Next to continue."
LangString PrerequisiteMissing ${LANG_SIMPCHINESE} "点击“安装或更新组件”补齐所需环境，完成后将自动检查。"
LangString PrerequisiteMissing ${LANG_ENGLISH} "Click Install or update components. Setup will check again when setup finishes."
LangString PrerequisiteRetry ${LANG_SIMPCHINESE} "重新检查"
LangString PrerequisiteRetry ${LANG_ENGLISH} "Check again"
LangString PrerequisiteDotnet ${LANG_SIMPCHINESE} ".NET Desktop Runtime 官方下载"
LangString PrerequisiteDotnet ${LANG_ENGLISH} ".NET Desktop Runtime download"
LangString PrerequisiteWebview ${LANG_SIMPCHINESE} "WebView2 官方下载"
LangString PrerequisiteWebview ${LANG_ENGLISH} "WebView2 download"
LangString Installing ${LANG_SIMPCHINESE} "正在安装程序文件、快捷方式和 Power BI 外部工具；登记时可能请求管理员权限..."
LangString Installing ${LANG_ENGLISH} "Installing files, shortcuts and the Power BI external tool. Administrator permission may be requested for registration..."
LangString Failed ${LANG_SIMPCHINESE} "安装未完成. 请查看上方详情; 如提示程序占用, 请正常关闭本软件及其 MCP 连接后重试."
LangString Failed ${LANG_ENGLISH} "Installation did not complete. Review the details above; if files are in use, close pbi-utils and its MCP connections normally, then retry."
LangString UninstallFailed ${LANG_SIMPCHINESE} "卸载未完成，请查看上方详情。若仅用户数据清理受阻，可以取消勾选数据清理后重新卸载。"
LangString UninstallFailed ${LANG_ENGLISH} "Uninstall did not complete. Review the details above. If data cleanup was blocked, you can run uninstall again and keep your user data."
LangString RestartRequired ${LANG_SIMPCHINESE} "运行环境安装需要重启 Windows. 请重启后使用 pbi-utils."
LangString RestartRequired ${LANG_ENGLISH} "A prerequisite requires a Windows restart. Restart before using pbi-utils."

; 初始化系统自带的 64 位 PowerShell, 不要求终端安装开发工具.
Function .onInit
    ; 从 PowerShell 7/开发宿主启动时不继承其模块目录, 让系统 PS5.1 使用自己的默认模块.
    System::Call 'kernel32::SetEnvironmentVariableW(w "PSModulePath", p 0)'
    SetRegView 64
    SetShellVarContext current
    ; 静默安装不会显示许可页, 必须由调用者明确传入同意选项; 缺失或其他值在解包/安装前返回 2.
    IfSilent 0 silent_terms_done
        ${GetParameters} $0
        ClearErrors
        ${GetOptions} $0 "/ACCEPTMICROSOFTTERMS=" $1
        ${If} ${Errors}
        ${OrIf} $1 != "1"
            DetailPrint "$(SilentTermsRequired)"
            SetErrorLevel 2
            Abort
        ${EndIf}
    silent_terms_done:
    !insertmacro MUI_LANGDLL_DISPLAY
    ${IfNot} ${RunningX64}
        MessageBox MB_ICONSTOP "$(PlatformRequired)" /SD IDOK
        SetErrorLevel 3
        Abort
    ${EndIf}
    StrCpy $PowerShell "$WINDIR\Sysnative\WindowsPowerShell\v1.0\powershell.exe"
    IfFileExists "$PowerShell" +4 0
        MessageBox MB_ICONSTOP "$(PlatformRequired)" /SD IDOK
        SetErrorLevel 3
        Abort
    ; 引导文件在固实归档中排在应用载荷前, 仅用于只读检查.
    InitPluginsDir
    SetOutPath "$PLUGINSDIR\bootstrap"
    File /oname=Ensure-Prerequisites.ps1 "${PBI_PAYLOAD}\maintenance\Ensure-Prerequisites.ps1"
    File /oname=Prerequisite-Worker.ps1 "${PBI_PAYLOAD}\maintenance\Prerequisite-Worker.ps1"
    File /oname=Prerequisites.psm1 "${PBI_PAYLOAD}\maintenance\Prerequisites.psm1"
    File /oname=prerequisites.json "${PBI_PAYLOAD}\maintenance\prerequisites.json"
    StrCpy $WorkRunning 0
    StrCpy $PrerequisiteAutoAdvance 0
    StrCpy $JobCount 0
    StrCpy $RequiresReboot 0
    StrCpy $CreateDesktopShortcut ${BST_CHECKED}
    StrCpy $CreateStartMenuShortcut ${BST_CHECKED}
FunctionEnd

; 仅调用随包引导文件的只读检查, 返回码留在 $0 供实际安装阶段判定.
Function CheckPrerequisites
    nsExec::ExecToLog '"$PowerShell" -NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "$PLUGINSDIR\bootstrap\Ensure-Prerequisites.ps1" -ManifestPath "$PLUGINSDIR\bootstrap\prerequisites.json" -CheckOnly'
    Pop $0
FunctionEnd

; MUI 显示许可页时隐藏上下提示, 将其占用空间交给正文. 按当前字体和 DPI 的实际控件位置计算.
; 无参数和返回值. 若未能取得控件边界, 正文保持模板尺寸.
Function LicensePageShow
    ShowWindow $mui.LicensePage.TopText ${SW_HIDE}
    ShowWindow $mui.LicensePage.Text ${SW_HIDE}
    System::Store "S"
    System::Call 'user32::GetWindowRect(p $mui.LicensePage.TopText, @r0) i.r1'
    ${If} $1 != 0
        System::Call 'user32::MapWindowPoints(p 0, p $mui.LicensePage, p r0, i 2)'
        System::Call '*$0(i.r2, i.r3, i.r4, i)'
        System::Call 'user32::GetWindowRect(p $mui.LicensePage.Text, @r0) i.r1'
        ${If} $1 != 0
            System::Call 'user32::MapWindowPoints(p 0, p $mui.LicensePage, p r0, i 2)'
            System::Call '*$0(i, i, i, i.r5)'
            IntOp $4 $4 - $2
            IntOp $5 $5 - $3
            System::Call 'user32::MoveWindow(p $mui.LicensePage.LicenseText, i r2, i r3, i r4, i r5, i 1)'
        ${EndIf}
    ${EndIf}
    System::Store "L"
FunctionEnd

; 许可页向前离开时安排一次新的后台检查, 从目录页后退时不重复进入检查页.
Function LicensePageLeave
    StrCpy $PrerequisiteAutoAdvance 1
FunctionEnd

; 先创建可重绘的检查页, 再启动只读任务. 首轮检查通过时自动进入目录页.
Function PrerequisitePageCreate
    ${If} $PrerequisiteAutoAdvance != 1
        Abort
    ${EndIf}
    !insertmacro MUI_HEADER_TEXT "$(PrerequisiteTitle)" "$(PrerequisiteSubtitle)"
    nsDialogs::Create 1018
    Pop $0
    ${If} $0 == error
        SetErrorLevel 4
        Quit
    ${EndIf}
    GetFunctionAddress $0 PrerequisiteOnBack
    nsDialogs::OnBack $0
    ${NSD_CreateLabel} 0 0 100% 15u ""
    Pop $PrerequisiteDotnetStatus
    ${NSD_CreateLabel} 0 20u 100% 15u ""
    Pop $PrerequisiteWebviewStatus
    ${NSD_CreateLabel} 0 40u 100% 20u "$(WorkChecking)"
    Pop $PrerequisiteStatus
    ${NSD_CreateProgressBar} 0 61u 100% 5u ""
    Pop $PrerequisiteProgress
    ${NSD_AddStyle} $PrerequisiteProgress ${PBS_MARQUEE}
    ${NSD_CreateButton} 0 70u 30% 18u "$(PrerequisiteInstall)"
    Pop $PrerequisiteInstallButton
    ${NSD_OnClick} $PrerequisiteInstallButton PrerequisiteInstallClick
    ${NSD_CreateButton} 34% 70u 30% 18u "$(PrerequisiteRetry)"
    Pop $PrerequisiteRetryButton
    ${NSD_OnClick} $PrerequisiteRetryButton PrerequisiteRetryClick
    ${NSD_CreateButton} 68% 70u 30% 18u "$(PrerequisiteCancel)"
    Pop $PrerequisiteCancelButton
    ${NSD_OnClick} $PrerequisiteCancelButton PrerequisiteCancelClick
    ${NSD_CreateLink} 0 100u 100% 15u "$(PrerequisiteDotnet)"
    Pop $0
    ${NSD_OnClick} $0 PrerequisiteDotnetClick
    ${NSD_CreateLink} 0 120u 100% 15u "$(PrerequisiteWebview)"
    Pop $0
    ${NSD_OnClick} $0 PrerequisiteWebviewClick
    ${NSD_CreateTimer} PrerequisiteTimer 250
    StrCpy $2 0
    Call StartPrerequisiteWork
    nsDialogs::Show
    ${NSD_KillTimer} PrerequisiteTimer
FunctionEnd

; $2 为 0 检查或 1 安装缺失项. 启动时显示动画, 启动失败时留在本页并允许重试.
Function StartPrerequisiteWork
    ${If} $WorkRunning == 1
        Return
    ${EndIf}
    IntOp $JobCount $JobCount + 1
    StrCpy $JobRoot "$PLUGINSDIR\prerequisite-$JobCount"
    CreateDirectory "$JobRoot"
    StrCpy $PrerequisiteCanContinue 0
    StrCpy $WorkInstallMissing $2
    StrCpy $WorkRunning 1
    SetCtlColors $PrerequisiteDotnetStatus ${PBI_STATUS_NEUTRAL} SYSCLR:15
    SetCtlColors $PrerequisiteWebviewStatus ${PBI_STATUS_NEUTRAL} SYSCLR:15
    ${NSD_SetText} $PrerequisiteDotnetStatus ".NET Desktop Runtime: $(ComponentChecking)"
    ${NSD_SetText} $PrerequisiteWebviewStatus "WebView2: $(ComponentChecking)"
    SetCtlColors $PrerequisiteStatus ${PBI_STATUS_NEUTRAL} SYSCLR:15
    ${NSD_SetText} $PrerequisiteStatus "$(WorkChecking)"
    ShowWindow $PrerequisiteProgress ${SW_SHOW}
    SendMessage $PrerequisiteProgress ${PBM_SETMARQUEE} 1 0
    GetDlgItem $1 $HWNDPARENT 1
    EnableWindow $1 0
    GetDlgItem $1 $HWNDPARENT 3
    EnableWindow $1 0
    GetDlgItem $1 $HWNDPARENT 2
    EnableWindow $1 $WorkInstallMissing
    EnableWindow $PrerequisiteRetryButton 0
    EnableWindow $PrerequisiteInstallButton 0
    EnableWindow $PrerequisiteCancelButton $WorkInstallMissing
    ; 每轮使用独立目录, 持有真实句柄直至退出, 避免旧结果或 PID 复用导致提前放行.
    System::Call 'kernel32::GlobalAlloc(i 0x40, i 68) p .r6'
    System::Call 'kernel32::GlobalAlloc(i 0x40, i 16) p .r7'
    StrCpy $8 0
    ${If} $6 != 0
    ${AndIf} $7 != 0
        System::Call '*$6(i 68)'
        System::Call 'kernel32::CreateProcessW(p 0, w `"$PowerShell" -NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -WindowStyle Hidden -File "$PLUGINSDIR\bootstrap\Prerequisite-Worker.ps1" -ManifestPath "$PLUGINSDIR\bootstrap\prerequisites.json" -WorkRoot "$JobRoot" -InstallMissing $2`, p 0, p 0, i 0, i 0x08000000, p 0, p 0, p r6, p r7) i .r8'
        ${If} $8 != 0
            System::Call '*$7(p .r9, p .r5)'
            StrCpy $WorkHandle $9
            System::Call 'kernel32::CloseHandle(p r5)'
        ${EndIf}
    ${EndIf}
    ${If} $6 != 0
        System::Call 'kernel32::GlobalFree(p r6)'
    ${EndIf}
    ${If} $7 != 0
        System::Call 'kernel32::GlobalFree(p r7)'
    ${EndIf}
    ${If} $8 == 0
        StrCpy $WorkRunning 0
        StrCpy $PrerequisiteAutoAdvance 0
        SendMessage $PrerequisiteProgress ${PBM_SETMARQUEE} 0 0
        ShowWindow $PrerequisiteProgress ${SW_HIDE}
        SetCtlColors $PrerequisiteStatus ${PBI_STATUS_FAILED} SYSCLR:15
        ${NSD_SetText} $PrerequisiteStatus "$(WorkProbeError)"
        EnableWindow $PrerequisiteCancelButton 0
        EnableWindow $PrerequisiteRetryButton 1
        GetDlgItem $1 $HWNDPARENT 3
        EnableWindow $1 1
        GetDlgItem $1 $HWNDPARENT 2
        EnableWindow $1 1
    ${EndIf}
FunctionEnd

; 输入状态 $2 和标签句柄 $R0, 输出文字 $3 并先设置颜色; SetCtlColors 颜色必须为编译期常量.
; 使用系统不透明背景清除旧文字, 未知状态保持检查中, 调用方随后更新文本触发重绘.
Function PrerequisiteStatusText
    StrCpy $3 "$(ComponentChecking)"
    SetCtlColors $R0 ${PBI_STATUS_NEUTRAL} SYSCLR:15
    ${If} $2 == "ready"
        StrCpy $3 "$(ComponentReady)"
        SetCtlColors $R0 ${PBI_STATUS_READY} SYSCLR:15
    ${ElseIf} $2 == "bundled"
        StrCpy $3 "$(ComponentBundled)"
        SetCtlColors $R0 ${PBI_STATUS_READY} SYSCLR:15
    ${ElseIf} $2 == "missing"
        StrCpy $3 "$(ComponentMissing)"
        SetCtlColors $R0 ${PBI_STATUS_MISSING} SYSCLR:15
    ${ElseIf} $2 == "failed"
        StrCpy $3 "$(ComponentFailed)"
        SetCtlColors $R0 ${PBI_STATUS_FAILED} SYSCLR:15
    ${EndIf}
FunctionEnd

; 轮询工作进程及状态并刷新界面, 只有成功退出且报告就绪才允许继续.
Function PrerequisiteTimer
    ${If} $WorkRunning != 1
        Return
    ${EndIf}
    ; 先观察持有的进程句柄, 再读取状态; 已退出时一定读取最终原子状态.
    System::Call 'kernel32::GetExitCodeProcess(p $WorkHandle, *i .r9) i .r8'
    ${If} $8 == 0
        SetCtlColors $PrerequisiteStatus ${PBI_STATUS_FAILED} SYSCLR:15
        ${NSD_SetText} $PrerequisiteStatus "$(WorkProbeError)"
        Return
    ${EndIf}
    ReadINIStr $4 "$JobRoot\state.ini" "state" "phase"
    ReadINIStr $2 "$JobRoot\state.ini" "state" "dotnet"
    StrCpy $R0 $PrerequisiteDotnetStatus
    Call PrerequisiteStatusText
    ${NSD_SetText} $PrerequisiteDotnetStatus ".NET Desktop Runtime: $3"
    ReadINIStr $2 "$JobRoot\state.ini" "state" "webview2"
    StrCpy $R0 $PrerequisiteWebviewStatus
    Call PrerequisiteStatusText
    ${NSD_SetText} $PrerequisiteWebviewStatus "WebView2: $3"
    SetCtlColors $PrerequisiteStatus ${PBI_STATUS_NEUTRAL} SYSCLR:15
    ${If} $4 == "downloading"
        ${NSD_SetText} $PrerequisiteStatus "$(WorkDownloading)"
    ${ElseIf} $4 == "installing"
        ${NSD_SetText} $PrerequisiteStatus "$(WorkInstalling)"
    ${ElseIf} $4 == "checking"
        ${NSD_SetText} $PrerequisiteStatus "$(WorkChecking)"
    ${ElseIf} $4 == "ready"
        SetCtlColors $PrerequisiteStatus ${PBI_STATUS_READY} SYSCLR:15
        ${NSD_SetText} $PrerequisiteStatus "$(PrerequisiteReady)"
    ${ElseIf} $4 == "missing"
        SetCtlColors $PrerequisiteStatus ${PBI_STATUS_MISSING} SYSCLR:15
        ${NSD_SetText} $PrerequisiteStatus "$(PrerequisiteMissing)"
    ${ElseIf} $4 == "cancelled"
        ${NSD_SetText} $PrerequisiteStatus "$(WorkCancelled)"
    ${ElseIf} $4 == "failed"
        SetCtlColors $PrerequisiteStatus ${PBI_STATUS_FAILED} SYSCLR:15
        ReadINIStr $5 "$JobRoot\state.ini" "state" "error"
        ${If} $5 == "signature"
            ${NSD_SetText} $PrerequisiteStatus "$(WorkSignatureError)"
        ${ElseIf} $5 == "probe"
            ${NSD_SetText} $PrerequisiteStatus "$(WorkProbeError)"
        ${ElseIf} $5 == "install"
        ${OrIf} $5 == "postcheck"
            ${NSD_SetText} $PrerequisiteStatus "$(WorkInstallError)"
        ${Else}
            ${NSD_SetText} $PrerequisiteStatus "$(WorkNetworkError)"
        ${EndIf}
    ${EndIf}
    ; 等待保留的真实 worker 句柄退出, 确保安装后的复检及清理已经排空.
    ${If} $9 == 259
        Return
    ${EndIf}
    System::Call 'kernel32::CloseHandle(p $WorkHandle)'
    StrCpy $WorkHandle 0
    StrCpy $WorkRunning 0
    SendMessage $PrerequisiteProgress ${PBM_SETMARQUEE} 0 0
    ShowWindow $PrerequisiteProgress ${SW_HIDE}
    StrCpy $0 $PrerequisiteAutoAdvance
    StrCpy $PrerequisiteAutoAdvance 0
    ReadINIStr $5 "$JobRoot\state.ini" "state" "reboot"
    ${If} $5 == 1
        StrCpy $RequiresReboot 1
    ${EndIf}
    EnableWindow $PrerequisiteCancelButton 0
    EnableWindow $PrerequisiteRetryButton 1
    ${If} $9 != 0
        SetCtlColors $PrerequisiteStatus ${PBI_STATUS_FAILED} SYSCLR:15
        ${NSD_SetText} $PrerequisiteStatus "$(WorkProbeError)"
    ${ElseIf} $4 == "ready"
        StrCpy $PrerequisiteCanContinue 1
        ${If} $0 == 1
            ; 排队而非立即重入页面回调, 让定时器先完成本轮资源清理.
            System::Call 'user32::PostMessageW(p $HWNDPARENT, i ${WM_NOTIFY_OUTER_NEXT}, p 1, p 0) i .r0'
            ${If} $0 != 0
                Return
            ${EndIf}
        ${EndIf}
        GetDlgItem $1 $HWNDPARENT 1
        EnableWindow $1 1
    ${ElseIf} $4 == "missing"
        EnableWindow $PrerequisiteInstallButton 1
    ${ElseIf} $4 != "failed"
    ${AndIf} $4 != "cancelled"
        SetCtlColors $PrerequisiteStatus ${PBI_STATUS_FAILED} SYSCLR:15
        ${NSD_SetText} $PrerequisiteStatus "$(WorkProbeError)"
    ${EndIf}
    GetDlgItem $1 $HWNDPARENT 3
    EnableWindow $1 1
    GetDlgItem $1 $HWNDPARENT 2
    EnableWindow $1 1
FunctionEnd

Function PrerequisiteRetryClick
    Pop $0
    StrCpy $2 0
    Call StartPrerequisiteWork
FunctionEnd
Function PrerequisiteInstallClick
    Pop $0
    StrCpy $2 1
    Call StartPrerequisiteWork
FunctionEnd
; 取消请求只创建标记, worker 不会强杀已启动的微软安装器.
Function RequestPrerequisiteCancel
    FileOpen $0 "$JobRoot\cancel" w
    FileWrite $0 "1"
    FileClose $0
    SetCtlColors $PrerequisiteStatus ${PBI_STATUS_NEUTRAL} SYSCLR:15
    ${NSD_SetText} $PrerequisiteStatus "$(WorkAbortWait)"
FunctionEnd
Function PrerequisiteCancelClick
    Pop $0
    Call RequestPrerequisiteCancel
FunctionEnd
Function OnAbortCheck
    ${If} $WorkRunning == 1
        ${If} $WorkInstallMissing == 1
            Call RequestPrerequisiteCancel
            MessageBox MB_ICONINFORMATION "$(WorkAbortWait)"
        ${EndIf}
        Abort
    ${EndIf}
FunctionEnd
Function PrerequisiteDotnetClick
    Pop $0
    ExecShell "open" "https://dotnet.microsoft.com/download/dotnet"
FunctionEnd
Function PrerequisiteWebviewClick
    Pop $0
    ExecShell "open" "https://developer.microsoft.com/microsoft-edge/webview2/"
FunctionEnd
; 向前离开只接受本轮已经排空的成功结果, 实际安装前还会重新检查环境.
Function PrerequisitePageLeave
    ${If} $WorkRunning == 1
    ${OrIf} $PrerequisiteCanContinue != 1
        Abort
    ${EndIf}
FunctionEnd

; 工作进程必须先退出, 才允许后退销毁页面. 后退不要求运行环境已满足.
Function PrerequisiteOnBack
    ${If} $WorkRunning == 1
        Abort
    ${EndIf}
FunctionEnd

; 显示两个默认选中的快捷方式选项, 从本轮状态恢复回退选择; 控件创建失败时终止安装并返回 4.
Function ShortcutOptionsCreate
    !insertmacro MUI_HEADER_TEXT "$(ShortcutTitle)" "$(ShortcutSubtitle)"
    nsDialogs::Create 1018
    Pop $0
    ${If} $0 == error
        Call ShortcutOptionsFailed
    ${EndIf}
    ${NSD_CreateLabel} 0 0 100% 24u "$(ShortcutDescription)"
    Pop $0
    ${NSD_CreateCheckbox} 0 34u 100% 16u "$(DesktopShortcutText)"
    Pop $DesktopShortcutCheckbox
    ${If} $DesktopShortcutCheckbox == error
        Call ShortcutOptionsFailed
    ${EndIf}
    ${NSD_CreateCheckbox} 0 62u 100% 16u "$(StartMenuShortcutText)"
    Pop $StartMenuShortcutCheckbox
    ${If} $StartMenuShortcutCheckbox == error
        Call ShortcutOptionsFailed
    ${EndIf}
    ${NSD_SetState} $DesktopShortcutCheckbox $CreateDesktopShortcut
    ${NSD_SetState} $StartMenuShortcutCheckbox $CreateStartMenuShortcut
    ${NSD_OnClick} $DesktopShortcutCheckbox ShortcutOptionsChanged
    ${NSD_OnClick} $StartMenuShortcutCheckbox ShortcutOptionsChanged
    ${NSD_CreateLabel} 0 88u 100% 48u "$(ShortcutNotes)"
    Pop $0
    nsDialogs::Show
FunctionEnd

; 接收 nsDialogs 栈上的控件句柄, 立即保存鼠标/空格键切换后的两项状态, 保证返回上页再进入时不丢选择.
Function ShortcutOptionsChanged
    Pop $0
    Call ShortcutOptionsLeave
FunctionEnd

; 读取本页复选框, 将确定的 0/1 留在安装变量中供维护脚本使用, 不执行任何快捷方式写入.
Function ShortcutOptionsLeave
    ${NSD_GetState} $DesktopShortcutCheckbox $CreateDesktopShortcut
    ${NSD_GetState} $StartMenuShortcutCheckbox $CreateStartMenuShortcut
FunctionEnd

; 页面或必选控件无法创建时报告错误并退出, 不静默跳过选项页继续安装.
Function ShortcutOptionsFailed
    MessageBox MB_ICONSTOP "$(ShortcutPageFailed)" /SD IDOK
    SetErrorLevel 4
    Quit
FunctionEnd

; 首次执行始终不关闭进程. 仅事务的占用预检可返回 10, 用户明确同意后再核验归属并执行.
!macro RunMaintenance Args
    StrCpy $RegistrationNonInteractive 0
    IfSilent 0 +2
        StrCpy $RegistrationNonInteractive 1
    StrCpy $1 0
    maintenance_retry:
    nsExec::ExecToLog '"$PowerShell" -NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass ${Args} -RegistrationNonInteractive $RegistrationNonInteractive -CloseRunning $1'
    Pop $0
    ${If} $0 == 10
        ${If} $RegistrationNonInteractive == 1
        ${OrIf} $1 == 1
            SetErrorLevel 3
            Abort
        ${EndIf}
        MessageBox MB_YESNO|MB_DEFBUTTON2|MB_ICONQUESTION "$(CloseRunning)" /SD IDNO IDYES maintenance_close
        SetErrorLevel 130
        Abort
        maintenance_close:
        StrCpy $1 1
        Goto maintenance_retry
    ${EndIf}
!macroend

Section "pbi-utils" Main
    ; 静默和交互路径均在释放应用载荷前独立复检, 不自动安装依赖.
    Call CheckPrerequisites
    ${If} $0 != 0
        ${If} $0 == "error"
        ${OrIf} $0 == "timeout"
            StrCpy $0 4
        ${EndIf}
        SetErrorLevel $0
        Abort
    ${EndIf}
    SetOutPath "$PLUGINSDIR\payload"
    File /r "${PBI_PAYLOAD}\*"
    ; 卸载器先生成在 staging, 跟随程序文件一起由维护事务交付.
    WriteUninstaller "$PLUGINSDIR\payload\uninstall.exe"
    DetailPrint "$(Installing)"
    !insertmacro RunMaintenance '-File "$PLUGINSDIR\payload\maintenance\Install-Application.ps1" -Operation Install -PayloadRoot "$PLUGINSDIR\payload" -InstallRoot "$INSTDIR" -CreateDesktopShortcut $CreateDesktopShortcut -CreateStartMenuShortcut $CreateStartMenuShortcut'
    ${If} $0 != 0
        MessageBox MB_ICONSTOP "$(Failed)" /SD IDOK
        ${If} $0 == "error"
        ${OrIf} $0 == "timeout"
            StrCpy $0 4
        ${EndIf}
        SetErrorLevel $0
        Abort
    ${EndIf}
    ${If} $RequiresReboot == 1
        SetRebootFlag true
        SetErrorLevel 3010
        MessageBox MB_ICONINFORMATION "$(RestartRequired)" /SD IDOK
    ${EndIf}
SectionEnd

; 用户在完成页显式选择后启动 GUI; 需要重启时不抢先启动.
Function LaunchApplication
    ${If} $RequiresReboot == 0
        Exec '"$WINDIR\explorer.exe" "$INSTDIR\app\PbiUtils.Desktop.exe"'
    ${EndIf}
FunctionEnd

; 完成页通过桌面 Shell 打开纯文本声明, 避免阅读器继承向导的提升权限.
Function OpenLicenseNotices
    ClearErrors
    Exec '"$WINDIR\explorer.exe" "$INSTDIR\app\THIRD-PARTY-NOTICES.txt"'
    ${If} ${Errors}
        MessageBox MB_ICONEXCLAMATION "$(OpenNoticesFailed)" /SD IDOK
    ${EndIf}
FunctionEnd

; NSIS 的卸载器从临时副本执行; 原安装目录交给相同维护引擎精确清理.
Function un.onInit
    System::Call 'kernel32::SetEnvironmentVariableW(w "PSModulePath", p 0)'
    SetRegView 64
    SetShellVarContext current
    StrCpy $PowerShell "$WINDIR\Sysnative\WindowsPowerShell\v1.0\powershell.exe"
    StrCpy $RemoveUserData ${BST_UNCHECKED}
FunctionEnd

; 显示安装路径和数据删除选择; 路径只读, 默认保留用户数据, 页面或复选框无法创建时退出.
Function un.UninstallConfirmCreate
    !insertmacro MUI_HEADER_TEXT "$(UninstallTitle)" "$(UninstallSubtitle)"
    nsDialogs::Create 1018
    Pop $0
    ${If} $0 == error
        Call un.UninstallConfirmFailed
    ${EndIf}
    GetDlgItem $0 $HWNDPARENT 1
    ${NSD_SetText} $0 "$(^UninstallBtn)"
    ${NSD_CreateLabel} 0 0 100% 42u "$(UninstallDescription)"
    Pop $0
    ${NSD_CreateLabel} 0 48u 100% 12u "$(UninstallLocation)"
    Pop $0
    ${NSD_CreateText} 0 62u 100% 14u "$INSTDIR"
    Pop $0
    ${NSD_Edit_SetReadOnly} $0 1
    ${NSD_CreateCheckbox} 0 92u 100% 15u "$(UninstallRemoveData)"
    Pop $RemoveUserDataCheckbox
    ${If} $RemoveUserDataCheckbox == error
        Call un.UninstallConfirmFailed
    ${EndIf}
    ${NSD_SetState} $RemoveUserDataCheckbox $RemoveUserData
    ${NSD_CreateLabel} 0 110u 100% 36u "$(UninstallDataHelp)"
    Pop $0
    nsDialogs::Show
FunctionEnd

; 点击卸载时读取当前选择, 只将明确选中映射为 1; 静默卸载不进入此页, 保持初始化的 0.
Function un.UninstallConfirmLeave
    StrCpy $RemoveUserData ${BST_UNCHECKED}
    ${NSD_GetState} $RemoveUserDataCheckbox $0
    ${If} $0 == ${BST_CHECKED}
        StrCpy $RemoveUserData ${BST_CHECKED}
    ${EndIf}
FunctionEnd

; 选择页不可用时退出并返回 4, 避免跳过用户选择直接卸载.
Function un.UninstallConfirmFailed
    MessageBox MB_ICONSTOP "$(UninstallPageFailed)" /SD IDOK
    SetErrorLevel 4
    Quit
FunctionEnd

Section "Uninstall"
    ; 维护代码和应用清单由卸载器自身释放, 不以提升后的权限导入安装目录中的脚本.
    InitPluginsDir
    SetOutPath "$PLUGINSDIR\maintenance"
    File "${PBI_PAYLOAD}\maintenance\*.psm1"
    File "${PBI_PAYLOAD}\maintenance\Install-Application.ps1"
    File "${PBI_PAYLOAD}\maintenance\ExternalTool-Worker.ps1"
    File /oname=cleanup-manifest.json "${PBI_PAYLOAD}\app\manifest.json"
    SetOutPath "$SYSDIR"
    !insertmacro RunMaintenance '-File "$PLUGINSDIR\maintenance\Install-Application.ps1" -Operation Uninstall -InstallRoot "$INSTDIR" -RemoveUserData $RemoveUserData'
    ; 程序已卸载, 数据按预告完整保留. 只展示这一项结果, 跳过通用成功页和失败提示.
    ${If} $0 == 11
    ${AndIf} $RemoveUserData == ${BST_CHECKED}
        MessageBox MB_ICONEXCLAMATION "$(UninstallPending)" /SD IDOK
        SetErrorLevel 11
        Quit
    ${EndIf}
    ${If} $0 != 0
        MessageBox MB_ICONSTOP "$(UninstallFailed)" /SD IDOK
        ${If} $0 == "error"
        ${OrIf} $0 == "timeout"
            StrCpy $0 4
        ${EndIf}
        SetErrorLevel $0
        Abort
    ${EndIf}
SectionEnd
