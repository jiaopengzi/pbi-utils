/**
 * FilePath    : pbi-utils\web\src\composables\app\useConnectionLoss.ts
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 消费宿主失联通知, 在模型页面卸载前收集尚未保存的编辑输入.
 */
import { computed, ref, shallowRef, watch, type Ref } from "vue"
import type { BridgeClient, ProjectSnapshot } from "@/bridge/client"
import { isConnectedDesktopProject, isModelUpdateComplete } from "@/bridge/modelAccess"
import { sameModelTarget } from "@/features/model/modelTarget"
import type { ModelEditSession } from "@/features/model/modelEditSession"
import { lostConfigurationDraft } from "@/features/configuration/session"
import { useConnectionDrafts } from "./useConnectionDrafts"
import { useI18n } from "@/composables/i18n/useI18n"
import { useFeedback } from "@/composables/ui/useFeedback"

/** 绑定当前客户端和目标, 仅对匹配的失联事件保留草稿并清空展示. 待核验提交继续使用原会话回读. */
export function useConnectionLoss(
    bridge: Ref<BridgeClient | undefined>,
    project: Ref<ProjectSnapshot | undefined>,
    tableDrafts: ReadonlyMap<string, ModelEditSession>,
    clear: () => void,
) {
    const { t } = useI18n()
    const { showFeedback } = useFeedback()
    const collect = useConnectionDrafts()
    const loss = shallowRef<{ name: string; draft: string; checkFile: boolean; pending: boolean }>()
    const recoveryPath = ref("")
    const checking = ref(false)
    const fileDirty = ref<boolean>()
    const awaitingFileSave = ref(false)
    let lastCommitBaseline: string | undefined
    const saveReminder = computed(() => awaitingFileSave.value && fileDirty.value !== false)
    watch(
        project,
        (current, previous) => {
            if (!current || !previous || !sameModelTarget(current, previous)) {
                fileDirty.value = current?.connection?.desktopHasUnsavedChanges ?? undefined
                awaitingFileSave.value = false
                lastCommitBaseline = undefined
                return
            }
            // 用户确认过的整份工程保存也完成了此前待保存的编辑, 不等待异步文件状态通知.
            if (isConnectedDesktopProject(current) && current.saveResult?.modelSaved && current.saveResult.fileSaved) {
                lastCommitBaseline = current.baselineId
                fileDirty.value = current.connection?.desktopHasUnsavedChanges ?? undefined
                awaitingFileSave.value = false
                return
            }
            // Desktop 打开报表即可自行标记 dirty. 只有本连接的已提交模型才需要顶栏提醒.
            // 同基线的只读刷新可能再次带回同一回执, 用户保存文件后不能据此重放提醒.
            if (
                isConnectedDesktopProject(current) &&
                current.saveResult?.modelSaved &&
                !current.saveResult.fileSaved &&
                isModelUpdateComplete(current) &&
                current.baselineId !== lastCommitBaseline
            ) {
                lastCommitBaseline = current.baselineId
                fileDirty.value = current.connection?.desktopHasUnsavedChanges ?? undefined
                awaitingFileSave.value = true
            }
        },
        { flush: "sync" },
    )
    watch(
        bridge,
        (client, _, onCleanup) => {
            if (!client) return
            onCleanup(
                client.onDesktopFileState((state) => {
                    const current = project.value
                    if (current?.connection?.kind === "desktop" && current.projectPath === state.projectPath && current.projectId === state.projectId) {
                        fileDirty.value = state.hasUnsavedChanges
                        if (!state.hasUnsavedChanges) awaitingFileSave.value = false
                    }
                }),
            )
            onCleanup(
                client.onConnectionLost((event) => {
                    if (recoveryPath.value === event.projectPath && !event.recoveryPending) {
                        recoveryPath.value = ""
                        if (loss.value) loss.value = { ...loss.value, pending: false }
                        return true
                    }
                    const current = project.value
                    if (!current || event.projectPath !== current.projectPath || event.projectId !== current.projectId) return false
                    const drafts = collect()
                    if (tableDrafts.size)
                        drafts.tables = Array.from(tableDrafts.values(), (table) => ({
                            object: table.objectName,
                            property: table.property,
                            value: table.value,
                        }))
                    const configuration = lostConfigurationDraft(client, current.projectPath)
                    if (configuration) drafts.configuration = configuration
                    const draft = Object.keys(drafts).length ? JSON.stringify(drafts, null, 2) : ""
                    const checkFile =
                        current.connection?.kind === "desktop" &&
                        (fileDirty.value ?? (current.saveResult?.modelSaved === true && !current.saveResult.fileSaved))
                    const name = current.model.name
                    recoveryPath.value = event.recoveryPending ? current.projectPath : ""
                    if (draft || checkFile || event.recoveryPending) loss.value = { name, draft, checkFile, pending: event.recoveryPending }
                    else showFeedback({ message: t("app.connectionLost", { name }), type: "warning" })
                    clear()
                    return true
                }),
            )
        },
        { flush: "sync" },
    )

    /** 由用户显式复制, 剪贴板拒绝时保留可选中的完整原文供手动保存. */
    async function copyLostDraft(): Promise<void> {
        if (!loss.value?.draft) return
        try {
            await navigator.clipboard.writeText(loss.value.draft)
            showFeedback({ message: t("model.copied"), type: "success" })
        } catch {
            showFeedback({ message: t("model.copyFailed"), type: "warning" })
        }
    }

    /** 仅回读原模型以核验上次提交. 宿主在确认后通知释放恢复上下文, 失败仍可再次核验. */
    async function verifyLostConnection(): Promise<void> {
        if (!bridge.value || !recoveryPath.value || checking.value) return
        checking.value = true
        try {
            await bridge.value.request("model.discard", {}).promise
        } catch (error) {
            showFeedback({ message: error instanceof Error ? error.message : t("app.connectionFailed"), type: "error" })
        } finally {
            checking.value = false
        }
    }
    return { loss, saveReminder, recoveryPath, checking, copyLostDraft, verifyLostConnection }
}
