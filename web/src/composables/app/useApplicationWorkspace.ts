/**
 * FilePath    : pbi-utils\web\src\composables\app\useApplicationWorkspace.ts
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 应用桥接启动、权威工作区与全局导航锁生命周期.
 */
import { useI18n } from "@/composables/i18n/useI18n"
import { useFeedback, useOperationMessage } from "@/composables/ui/useFeedback"
import { ElMessageBox } from "element-plus"
import { hasPendingModelUpdate, isConnectedDesktopProject, isModelUpdateComplete, isReadOnlyProject, requiresModelVerification } from "@/bridge/modelAccess"
import { useConnectionLoss } from "./useConnectionLoss"
import { useRecentProjects } from "@/composables/app/useRecentProjects"
import { reconcileProjectSnapshot } from "@/features/model/reconcileProjectSnapshot"
import { computed, onMounted, onUnmounted, ref, shallowRef, watch } from "vue"
import { elementLocale, setUiSettings } from "@/i18n"
import { savedStageWarningPrefix } from "@/i18n/hostMessages"
import { BridgeClient, BridgeError, hostTransport, type ProjectSnapshot } from "@/bridge/client"
import { provideTableEditors } from "./useTableEditors"
import { modelReadIdentity } from "@/features/model/modelTarget"
import { invalidateModelReads, modelReadCache } from "@/features/model/modelReadCache"

type ModelPanelNavigation = { canLeaveTable: boolean; leaveTable: () => void }

/** 管理桥接、当前工作区与导航锁. modelPanel 提供表格离开入口, beforeConnectionAction 排空可能占用宿主门闩的后台读取. */
export function useApplicationWorkspace(modelPanel: () => ModelPanelNavigation | null, beforeConnectionAction: () => Promise<void> | undefined) {
    const { showRecentFiles, t, hostText } = useI18n()

    const modules = computed(() => [
        ["connections", t("app.connections"), "plug"],
        ["model", t("app.model"), "database"],
        ["udf", t("app.udf"), "udf"],
        ["format", t("app.format"), "braces"],
        ["documentation", t("documentation.title"), "book-open"],
        ["new", t("app.new"), "folder"],
        ["sample", t("app.sample"), "flask-conical"],
        ["learning", t("learning.title"), "globe"],
        ["system", t("app.settings"), "settings"],
    ])
    const page = ref("connections")
    const collapsed = ref(false)
    const targetTab = ref("")
    const navigationId = ref(0)
    let navigationAttempt = 0
    const pageOperationBusy = ref(false)
    const modelPanelBusy = ref(false)
    const modelEditorBusy = ref(false)
    const udfBusy = ref(false)
    // 路由用例、模型面板和持久属性编辑器各自拥有忙状态, 任一通道结束都不能解除其他通道的锁.
    const operationBusy = computed({
        get: () => pageOperationBusy.value || modelPanelBusy.value || modelEditorBusy.value,
        set: (value: boolean) => (pageOperationBusy.value = value),
    })
    const recentConfirming = ref(false)
    const hostDialogActive = ref(false)
    const projectLoading = ref(false)
    const projectInspecting = ref(false)
    const activeProjectRequestId = ref("")
    const projectCancellationRequested = ref(false)
    const requestBusyOutsideModelPanel = computed(
        () => pageOperationBusy.value || modelEditorBusy.value || preferenceSaving.value || projectLoading.value || recentDeleting.value,
    )
    const requestBusy = computed(() => modelPanelBusy.value || requestBusyOutsideModelPanel.value)
    const navigationBusyOutsideModelPanel = computed(() => requestBusyOutsideModelPanel.value || recentConfirming.value || hostDialogActive.value)
    // UDF 的请求和模态有独立占用, 不把其自身的占用传回库组件作为外层禁用状态.
    const udfDisabled = computed(() => modelPanelBusy.value || navigationBusyOutsideModelPanel.value)
    const busy = computed(() => udfBusy.value || udfDisabled.value)
    const { showFeedback } = useFeedback()
    const initializing = ref(true)
    let mounted = true
    let startingBridge: BridgeClient | undefined
    const project = shallowRef<ProjectSnapshot>()
    const tableEditors = provideTableEditors(() => project.value)
    const connectionNavigationPending = ref(false)
    const leaveTablePending = ref(false)
    const canLeaveTable = computed(
        () =>
            page.value === "model" &&
            modelPanelBusy.value &&
            !navigationBusyOutsideModelPanel.value &&
            !udfBusy.value &&
            !leaveTablePending.value &&
            modelPanel()?.canLeaveTable === true,
    )
    const connectionNavigationDisabled = computed(() => initializing.value || leaveTablePending.value || (busy.value && !canLeaveTable.value))
    const desktopRefreshKey = ref(0)
    const bridge = shallowRef<BridgeClient>()
    // 隐藏路由也丢弃旧目标/基线统计, 防止之后回到相同标识时复用更早的一份结果.
    watch(
        () => project.value && modelReadIdentity(project.value),
        () => {
            if (bridge.value) modelReadCache(bridge.value).statistics = undefined
        },
        { flush: "sync" },
    )
    const error = ref("")
    const saveMessage = ref("")
    const connectionMessage = ref("")
    useOperationMessage(() =>
        connectionMessage.value
            ? {
                  message: t(connectionMessage.value),
                  cancel: activeProjectRequestId.value ? cancelProjectRequest : undefined,
                  cancelLabel: t("connection.cancel"),
                  cancelDisabled: projectCancellationRequested.value,
              }
            : undefined,
    )
    const { loss, saveReminder, recoveryPath, checking, copyLostDraft, verifyLostConnection } = useConnectionLoss(bridge, project, tableEditors.drafts, () => {
        project.value = undefined
        connectionNavigationPending.value = false
        leaveTablePending.value = false
        saveMessage.value = ""
        error.value = ""
        modelPanelBusy.value = false
        modelEditorBusy.value = false
        if (bridge.value) invalidateModelReads(bridge.value)
        desktopRefreshKey.value++
        if (page.value === "model") page.value = "connections"
    })
    const pendingChanges = computed(() => !!recoveryPath.value || hasPendingModelUpdate(project.value))
    const { preferenceSaving, recentDeleting, recentProjects, recentLocalItems, updateRecentVisibility, deleteRecentProject } = useRecentProjects(
        bridge,
        busy,
        initializing,
        pendingChanges,
        error,
        () => mounted,
        beforeConnectionAction,
    )
    const needsVerification = computed(() => requiresModelVerification(project.value))
    const connectedDesktop = computed(() => isConnectedDesktopProject(project.value))
    const writable = computed(() => !!project.value && !isReadOnlyProject(project.value))
    const preview = __MOCK_BRIDGE__
    const base = import.meta.env.BASE_URL
    const title = computed(() => modules.value.find((m) => m[0] === page.value)?.[1] ?? t("app.connections"))
    const projectName = computed(() =>
        project.value?.projectPath.startsWith("model://") ? project.value.model.name : (project.value?.projectPath.split(/[\\/]/).pop() ?? t("")),
    )
    const online = computed(() => !!project.value?.projectPath.startsWith("model://"))
    const connectionLabel = computed(() =>
        project.value
            ? `${hostText(project.value.connection?.label) || (online.value ? t("app.onlineModel") : t("app.pbip"))}${writable.value ? t("app.readWrite") : t("app.readOnly")}`
            : t("app.disconnected"),
    )
    /** 生产必须连接真实桥接并先核验 app.info 响应; 浏览器模拟为显式构建模式, 失败保留连接错误. */
    async function connect() {
        try {
            const transport = preview ? new (await import("@/bridge/mock")).MockTransport(true, false) : hostTransport()
            const client = new BridgeClient(transport)
            startingBridge = client
            const info = await client.request("app.info", {}).promise
            if (!mounted) return
            try {
                const preferences = await client.request("ui.settings", {}).promise
                if (!mounted) return
                setUiSettings(preferences)
                if (preferences.warning) error.value = preferences.warning
            } catch (cause) {
                if (mounted) error.value = cause instanceof Error ? cause.message : t("app.connectionFailed")
            }
            try {
                const recent = await client.request("project.recent", {}).promise
                if (mounted) recentProjects.value = recent
            } catch (cause) {
                if (mounted) error.value = cause instanceof Error ? cause.message : t("app.recentFailed")
            }
            if (mounted) {
                bridge.value = client
                if (info.hasExternalToolTarget === true) await connectExternalTool()
            }
        } catch (e) {
            if (mounted) error.value = e instanceof Error ? e.message : t("app.connectionFailed")
            startingBridge?.dispose()
        } finally {
            if (mounted) initializing.value = false
        }
    }
    /** 消费当前桌面启动的唯一报表目标; 失败保留桥接和连接页, 取消等原请求终态后才解除初始化锁. */
    async function connectExternalTool() {
        if (!bridge.value || !mounted) return
        projectLoading.value = true
        projectCancellationRequested.value = false
        connectionMessage.value = "connection.connectingExternalTool"
        try {
            const request = bridge.value.request("project.connectExternalTool", {})
            activeProjectRequestId.value = request.id
            const snapshot = await request.promise
            if (!mounted) return
            acceptConnection(snapshot)
        } catch (cause) {
            if (mounted) {
                const message = cause instanceof Error ? cause.message : t("app.connectionFailed")
                if (cause instanceof BridgeError && cause.code === "CANCELLED") showFeedback({ message, type: "info" })
                else error.value = message
            }
        } finally {
            if (mounted) {
                projectLoading.value = false
                connectionMessage.value = ""
                activeProjectRequestId.value = ""
                projectCancellationRequested.value = false
            }
        }
    }
    /** 重开宿主绑定的最近文件或刷新当前模型; 按宿主阶段更新提示, 失败保留上一份快照. */
    async function openProject(refresh = false, recentId?: string) {
        if (!bridge.value || busy.value || (!refresh && !recentId)) return
        projectLoading.value = true
        projectInspecting.value = refresh
        projectCancellationRequested.value = false
        error.value = ""
        connectionMessage.value = refresh ? "app.refreshingModel" : "connection.connectingDesktop"
        try {
            const pending = beforeConnectionAction()
            if (pending) await pending
            if (!mounted) return
            const request = recentId
                ? bridge.value.request("project.openRecent", { id: recentId }, undefined, () => {
                      if (mounted) connectionMessage.value = "connection.connectingDesktop"
                  })
                : bridge.value.request("project.inspect", {})
            activeProjectRequestId.value = request.id
            const snapshot = await request.promise
            if (!mounted) return
            project.value = refresh ? reconcileProjectSnapshot(project.value, snapshot) : snapshot
            invalidateModelReads(bridge.value)
            if (recentId) {
                desktopRefreshKey.value++
                connectionNavigationPending.value = true
            }
            activeProjectRequestId.value = ""
            if (recentId) {
                const recent = await bridge.value.request("project.recent", {}).promise
                if (mounted) recentProjects.value = recent
            }
        } catch (e) {
            if (mounted) {
                const message = e instanceof Error ? e.message : t("app.projectFailed")
                if (e instanceof BridgeError && e.code === "CANCELLED") showFeedback({ message, type: "info" })
                else error.value = message
            }
        } finally {
            if (mounted) {
                projectLoading.value = false
                projectInspecting.value = false
                connectionMessage.value = ""
                activeProjectRequestId.value = ""
                projectCancellationRequested.value = false
            }
        }
    }
    /** 对当前文件连接或刷新发送一次取消, 原请求返回权威终态前继续锁定导航并保留旧模型. */
    async function cancelProjectRequest() {
        const requestId = activeProjectRequestId.value
        if (!bridge.value || !requestId || projectCancellationRequested.value) return
        projectCancellationRequested.value = true
        try {
            await bridge.value.request("request.cancel", { requestId }).promise
        } catch (cause) {
            if (mounted && activeProjectRequestId.value === requestId) {
                projectCancellationRequested.value = false
                error.value = cause instanceof Error ? cause.message : t("connection.cancelFailed")
            }
        }
    }
    /** 接收实际保存结果, 部分完成按警告展示, 不把引擎提交误报为文件保存. */
    function acceptEdit(snapshot: ProjectSnapshot) {
        if (!mounted || !project.value || project.value.projectPath !== snapshot.projectPath || project.value.projectId !== snapshot.projectId) return
        project.value = snapshot
        const result = snapshot.saveResult
        saveMessage.value =
            hasPendingModelUpdate(snapshot) || (result && connectedDesktop.value && isModelUpdateComplete(snapshot))
                ? ""
                : result && (result.errorCode || !result.modelSaved || !result.fileSaved || !result.desktopSynchronized)
                  ? result.message
                  : (snapshot.warnings.find((warning) => warning.startsWith(savedStageWarningPrefix)) ?? "")
    }
    /** Desktop 恢复只回读连接模型且不撤销或重放已发生提交; 离线目标沿用原保存和草稿恢复. */
    async function finishEdits(discard = false) {
        if (!bridge.value || !project.value || busy.value || !pendingChanges.value || (needsVerification.value && !(connectedDesktop.value && discard))) return
        const identity = modelReadIdentity(project.value)
        try {
            if (discard)
                await ElMessageBox.confirm(
                    connectedDesktop.value ? t("app.reloadModelConfirm") : project.value?.saveResult?.errorCode ? t("app.discardSync") : t("app.discardDraft"),
                    t(connectedDesktop.value ? "app.reloadModel" : "app.discard"),
                    {
                        confirmButtonText: t(connectedDesktop.value ? "app.reloadModel" : "app.discard"),
                        cancelButtonText: t("app.cancel"),
                        type: "warning",
                    },
                )
        } catch {
            return
        }
        // 确认期间宿主可能已切换模型或完成恢复, 旧提示不能提交到后来的目标或保存状态.
        if (busy.value || !project.value || identity !== modelReadIdentity(project.value)) return
        operationBusy.value = true
        error.value = ""
        saveMessage.value = ""
        try {
            const pending = beforeConnectionAction()
            if (pending) await pending
            if (!mounted) return
            const snapshot = await bridge.value.request(discard ? "model.discard" : "model.save", {}).promise
            acceptEdit(snapshot)
            if (!hasPendingModelUpdate(snapshot) && !saveMessage.value && snapshot.saveResult?.message)
                showFeedback({ message: snapshot.saveResult.message, type: preview ? "info" : "success" })
        } catch (e) {
            error.value = e instanceof Error ? e.message : t("app.saveFailed")
        } finally {
            operationBusy.value = false
        }
    }
    /** 按 target 与 tab 导航. 自动表格读取允许排队返回连接页, 原请求排空前保留页面与模型锁. */
    function navigate(target: string, tab = "") {
        if (initializing.value || leaveTablePending.value) return
        const attempt = ++navigationAttempt
        if (target === "connections" && canLeaveTable.value) {
            const panel = modelPanel()
            if (!panel) return
            leaveTablePending.value = true
            panel.leaveTable()
            return
        }
        if (!busy.value && modules.value.some(([key]) => key === target)) {
            // 用户可在模型内手动切换页签, 再次搜索同一目标时仍需通知面板定位.
            if (page.value === target && targetTab.value === tab && !(target === "model" && tab)) return
            const pending = page.value === "connections" && target !== "connections" ? beforeConnectionAction() : undefined
            if (pending)
                void pending.then(() => {
                    if (mounted && !busy.value && attempt === navigationAttempt) showPage(target, tab)
                })
            else showPage(target, tab)
        }
    }
    /** 应用已校验的导航目标, 更新同页可重复定位的页签订阅. */
    function showPage(target: string, tab: string) {
        page.value = target
        targetTab.value = tab
        navigationId.value++
    }
    /** 断开同时清除当前工作区展示和宿主持有的在线目标. */
    async function disconnect() {
        if (!bridge.value || busy.value) return
        operationBusy.value = true
        error.value = ""
        try {
            const pending = beforeConnectionAction()
            if (pending) await pending
            if (!mounted) return
            await bridge.value.request("project.disconnect", {}).promise
            project.value = undefined
            invalidateModelReads(bridge.value)
        } catch (e) {
            error.value = e instanceof Error ? e.message : t("app.disconnectFailed")
        } finally {
            operationBusy.value = false
        }
    }
    /** 接受已连接模型并排队进入模型页; 等待原请求链排空, 避免卸载中断后续上下文读取或留下导航锁. */
    function acceptConnection(snapshot: ProjectSnapshot) {
        if (!mounted) return
        if (bridge.value) invalidateModelReads(bridge.value)
        project.value = snapshot
        connectionNavigationPending.value = true
        saveMessage.value = ""
        error.value = ""
        if (bridge.value && (!snapshot.projectPath.startsWith("model://") || snapshot.connection?.kind === "desktop"))
            void bridge.value
                .request("project.recent", {})
                .promise.then((result) => (recentProjects.value = result))
                .catch((e: unknown) => {
                    error.value = e instanceof Error ? e.message : t("app.recentFailed")
                })
    }
    // 连接成功和离开表格都在原请求链排空后导航, 取消受理本身不解除全局锁.
    watch(
        [connectionNavigationPending, leaveTablePending, busy, initializing],
        ([connected, leavingTable, blocked, starting]) => {
            if (!mounted || blocked || starting) return
            if (leavingTable) {
                leaveTablePending.value = false
                navigate("connections")
            } else if (connected) {
                connectionNavigationPending.value = false
                navigate("model")
            }
        },
        { flush: "post" },
    )
    onMounted(connect)
    onUnmounted(() => {
        mounted = false
        if (activeProjectRequestId.value && !projectCancellationRequested.value)
            void bridge.value?.request("request.cancel", { requestId: activeProjectRequestId.value }).promise.catch(() => undefined)
        startingBridge?.dispose()
        bridge.value?.dispose()
    })
    return {
        loss,
        saveReminder,
        recoveryPath,
        checking,
        copyLostDraft,
        verifyLostConnection,
        modules,
        page,
        collapsed,
        targetTab,
        navigationId,
        connectionNavigationPending,
        connectionNavigationDisabled,
        operationBusy,
        udfBusy,
        udfDisabled,
        modelPanelBusy,
        modelEditorBusy,
        tableEditors,
        recentConfirming,
        hostDialogActive,
        projectInspecting,
        requestBusy,
        busy,
        initializing,
        project,
        desktopRefreshKey,
        recentLocalItems,
        bridge,
        error,
        saveMessage,
        pendingChanges,
        needsVerification,
        connectedDesktop,
        writable,
        preview,
        base,
        title,
        projectName,
        connectionLabel,
        openProject,
        updateRecentVisibility,
        deleteRecentProject,
        acceptEdit,
        finishEdits,
        navigate,
        disconnect,
        acceptConnection,
        showRecentFiles,
        t,
        hostText,
        elementLocale,
    }
}
