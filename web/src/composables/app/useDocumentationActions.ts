/**
 * FilePath    : pbi-utils\web\src\composables\app\useDocumentationActions.ts
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 处理随包文档的四页导出, 呈现宿主阶段并等待真实取消或发布终态.
 */
import { ref, computed, onScopeDispose } from "vue"
import { BridgeError, type BridgeClient, type BridgePhase } from "@/bridge/client"
import { useI18n } from "@/composables/i18n/useI18n"
import { useFeedback, useOperationMessage } from "@/composables/ui/useFeedback"

/** 通过单个宿主请求选择导出目录及确认覆盖, 返回操作状态和导出入口. */
export function useDocumentationActions(bridge: BridgeClient, disabled: () => boolean, setBusy: (value: boolean) => void) {
    const { t, hostText } = useI18n()
    const { showFeedback } = useFeedback()
    const exporting = ref(false)
    const phase = ref<BridgePhase>()
    const requestId = ref("")
    const cancelRequested = ref(false)
    let alive = true
    onScopeDispose(() => {
        alive = false
        if (exporting.value) setBusy(false)
    })
    const label = computed(() => {
        if (phase.value === "committing") return t("documentation.committing")
        if (phase.value === "canceling" || cancelRequested.value) return t("documentation.canceling")
        return t("documentation.exporting")
    })
    useOperationMessage(() =>
        exporting.value
            ? {
                  message: label.value,
                  cancel: requestId.value && phase.value !== "committing" ? cancel : undefined,
                  cancelDisabled: cancelRequested.value || phase.value === "canceling",
              }
            : undefined,
    )

    /** 对在途请求发送取消, 接受回执后仍保留锁直到原请求排空; 失败允许再次取消. */
    async function cancel(): Promise<void> {
        const id = requestId.value
        if (!id || cancelRequested.value || phase.value === "committing" || phase.value === "canceling") return
        cancelRequested.value = true
        try {
            const result = await bridge.request("request.cancel", { requestId: id }).promise
            if (alive && requestId.value === id) cancelRequested.value = result.accepted
        } catch (error) {
            if (alive && requestId.value === id) {
                cancelRequested.value = false
                throw error
            }
        }
    }

    /** 接收在途请求的宿主阶段, 发布开始后停止显示取消入口. */
    function onPhase(value: BridgePhase): void {
        if (alive) phase.value = value
    }

    /** 由宿主绑定导出目标及覆盖确认, 并等待同一请求的权威终态. */
    async function exportHtml(): Promise<void> {
        if (disabled() || exporting.value) return
        exporting.value = true
        setBusy(true)
        try {
            const request = bridge.request("documentation.export", {}, undefined, onPhase)
            requestId.value = request.id
            const result = await request.promise
            if (alive) showFeedback({ message: t("documentation.exported", { count: result.files.length }) })
        } catch (error) {
            if (!alive) return
            if (error instanceof BridgeError && (error.code === "CANCELLED" || error.code === "PREVIEW_ONLY")) {
                showFeedback({ type: "info", message: t(error.code === "CANCELLED" ? "documentation.cancelled" : "documentation.simulation") })
            } else showFeedback({ type: "error", message: error instanceof Error ? hostText(error.message) : String(error) })
        } finally {
            if (alive) {
                exporting.value = false
                requestId.value = ""
                phase.value = undefined
                cancelRequested.value = false
                setBusy(false)
            }
        }
    }
    return { exporting, exportHtml }
}
