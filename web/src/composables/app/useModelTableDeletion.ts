/**
 * FilePath    : pbi-utils\web\src\composables\app\useModelTableDeletion.ts
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 冻结所选表或全模型本地日期表和完整基线, 复用共享编辑保存通道并等待取消与迟到请求排空.
 */
import { computed, onBeforeUnmount, ref, shallowRef, watch } from "vue"
import { BridgeError, type BridgeClient, type ProjectSnapshot } from "@/bridge/client"
import { hasPendingModelUpdate, isLocalDateTable, isModelUpdateComplete, isReadOnlyProject, localDateTables } from "@/bridge/modelAccess"
import { readModelForOperation } from "@/features/model/operationFreshness"
import { modelTargetKey, sameModelTarget } from "@/features/model/modelTarget"
import { dismissTransientMessage } from "@/ui/message"
import { useI18n } from "@/composables/i18n/useI18n"
import { useFeedback, useOperationMessage } from "@/composables/ui/useFeedback"

type Props = { project: ProjectSnapshot; bridge: BridgeClient; locked?: boolean }

/**
 * 普通删除绑定 getTables 与最后勾选时的 getBaseline. 清理日期表独立绑定整个当前模型, 不读取勾选状态.
 * 返回可写状态、busy 和删除动作; onUpdated 只接收同一目标的权威结果, 失败保留选择.
 */
export function useModelTableDeletion(
    props: Props,
    getTables: () => string[],
    getBaseline: () => string,
    isLocked: () => boolean,
    onUpdated: (project: ProjectSnapshot) => void,
) {
    const { t, hostText } = useI18n()
    const { showFeedback } = useFeedback()
    const dependencies = ref("")
    const reviewingLinks = ref(false)
    const review = shallowRef<ReturnType<typeof localDateTables>>()
    const removingLocalDates = ref(false)
    const busy = ref(false),
        cancelling = ref(false),
        committing = ref(false)
    const active = shallowRef<{ id: string; bridge: BridgeClient }>()
    const writable = computed(() => !isReadOnlyProject(props.project))
    const showLocalDates = computed(() => writable.value && props.project.model.tables.some((table) => isLocalDateTable(table.name)))
    const canRemoveLocalDates = computed(() => showLocalDates.value && !hasPendingModelUpdate(props.project))
    const progressKey = computed(() => {
        if (cancelling.value) return "model.tableDeleteCancelling"
        if (removingLocalDates.value) return committing.value ? "model.localDateRemoving" : "model.localDateChecking"
        return committing.value ? "model.tableDeleteProcessing" : "model.tableDeleteChecking"
    })
    let disposed = false,
        generation = 0,
        stopRequested = false
    const identity = () => modelTargetKey(props.project)

    /** 取消只请求停止提交前准备, 接受取消仍由原请求终态解除 busy. */
    async function cancel(): Promise<void> {
        if (!active.value || cancelling.value || committing.value) return
        stopRequested = true
        cancelling.value = true
        const request = active.value
        try {
            const result = await request.bridge.request("request.cancel", { requestId: request.id }).promise
            if (active.value === request && !result.accepted) cancelling.value = false
        } catch {
            if (active.value === request) cancelling.value = false
        }
    }
    useOperationMessage(() =>
        busy.value
            ? {
                  message: t(progressKey.value),
                  cancel: active.value ? cancel : undefined,
                  cancelLabel: t("model.cancel"),
                  cancelDisabled: cancelling.value || committing.value,
              }
            : undefined,
    )
    /** 关闭只读详情或切换目标时释放本轮冻结的关联清单. */
    function closeDependencies() {
        dependencies.value = ""
        reviewingLinks.value = false
        review.value = undefined
    }
    watch(identity, () => {
        closeDependencies()
        generation++
        void cancel()
    })

    /** 整批只发一次 model.edit, 不把破坏性选择自动改绑到刷新后的模型基线或重放失败提交. */
    async function remove(operation: "table.deleteBatch" | "table.removeLocalDateTables"): Promise<void> {
        if (disposed || dependencies.value || reviewingLinks.value || busy.value || isLocked() || !writable.value || hasPendingModelUpdate(props.project))
            return
        const local = operation === "table.removeLocalDateTables"
        const tables = local ? [] : [...getTables()]
        if (local ? !canRemoveLocalDates.value : !tables.length) return
        const original = props.project,
            bridge = props.bridge,
            target = identity(),
            epoch = ++generation
        removingLocalDates.value = local
        const baselineId = local ? original.baselineId : getBaseline()
        const stale = () => new Error(t(local ? "model.localDateStale" : "model.tableDeleteStale"))
        let writing = false
        stopRequested = false
        const current = () => !disposed && epoch === generation && target === identity()
        /** 名单确定后立即校验完整批次. 普通选择超限时连读取也不发送, 日期清理则须先核实报表. */
        const checkedValue = () => {
            const value = JSON.stringify({ projectId: original.projectId, baselineId, tables })
            if (tables.length > 2000 || value.length > 30000) throw new Error(t(local ? "model.localDateBounds" : "model.tableDeleteBounds"))
            return value
        }
        try {
            const selectedValue = local ? undefined : checkedValue()
            if (baselineId !== original.baselineId) throw stale()
            dismissTransientMessage()
            busy.value = true
            cancelling.value = false
            committing.value = false
            const fresh = await readModelForOperation(bridge, original, (id) => (active.value = { id, bridge }), local)
            if (!current() || stopRequested || !sameModelTarget(original, props.project)) return
            if (props.project.baselineId !== baselineId) throw stale()
            if (fresh.baselineId !== baselineId) {
                onUpdated(fresh)
                throw stale()
            }
            // 报表可在模型基线不变时单独修改. 仅从本次重读生成名单, 无可移除表时只展示保护原因.
            if (local) {
                const dates = localDateTables(fresh)
                if (!dates.complete) throw new Error(t("model.relationshipsUnavailable"))
                review.value = dates
                tables.push(...dates.removable)
                if (!tables.length) {
                    reviewingLinks.value = true
                    return
                }
            }
            const value = selectedValue ?? checkedValue()
            writing = true
            const request = bridge.request("model.edit", { operation, objectName: "tables", property: "items", value, table: "" }, undefined, (phase) => {
                if (current() && phase === "committing") committing.value = true
            })
            active.value = { id: request.id, bridge }
            const snapshot = await request.promise
            if (!current()) return
            onUpdated(snapshot)
            if (isModelUpdateComplete(snapshot)) {
                const detail = hostText(snapshot.saveResult?.message)
                const message = local
                    ? [t("model.localDateRemoved", { count: tables.length }), detail || t("model.tableDeleteSimulation")].join("\n")
                    : detail || t("model.tableDeleteSimulation")
                showFeedback({ message, type: snapshot.saveResult ? "success" : "info" })
            }
        } catch (error) {
            if (!current()) return
            // 依赖拒绝发生在修改前, 用可滚动的只读清单保留引用名称, 不再弹出第二条错误.
            if (error instanceof BridgeError && error.code === "TABLE_REFERENCED") {
                dependencies.value = error.message || t(local ? "model.localDateBlocked" : "model.tableDeleteBlocked")
                return
            }
            if (writing) {
                try {
                    const snapshot = await bridge.request("project.inspect", {}).promise
                    if (current() && sameModelTarget(original, snapshot)) {
                        onUpdated(snapshot)
                        // 权威挂起状态由顶栏统一提示, 避免先报异常再重复要求核验.
                        if (hasPendingModelUpdate(snapshot)) return
                    }
                } catch {
                    /* 权威回读失败时保留原选择和首个错误, 不推断提交结果. */
                }
            }
            if (!current()) return
            const cancelled = error instanceof BridgeError && error.code === "CANCELLED"
            showFeedback({ message: error instanceof Error ? hostText(error.message) : t("model.saveFailed"), type: cancelled ? "warning" : "error" })
        } finally {
            if (!reviewingLinks.value && !dependencies.value) review.value = undefined
            active.value = undefined
            busy.value = false
            cancelling.value = false
            committing.value = false
        }
    }
    onBeforeUnmount(() => {
        disposed = true
        generation++
        void cancel()
    })
    return {
        busy,
        writable,
        removingLocalDates,
        showLocalDates,
        canRemoveLocalDates,
        deleteSelected: () => remove("table.deleteBatch"),
        removeLocalDates: () => remove("table.removeLocalDateTables"),
        showDependencies: computed(() => reviewingLinks.value || !!dependencies.value),
        review,
        closeDependencies,
        dependencyTitle: computed(() =>
            t(reviewingLinks.value ? "model.localDateNone" : removingLocalDates.value ? "model.localDateBlocked" : "model.tableDeleteBlocked"),
        ),
        dependencyMessage: computed(() => (dependencies.value ? hostText(dependencies.value) : "")),
    }
}
