/**
 * FilePath    : pbi-utils\web\src\composables\features\scaffold\useLocalUdfExport.ts
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 本地函数导出版本选择、同目录重预览、变更确认及终态反馈.
 */
import { computed, ref } from "vue"
import type { LocalUdfExport, LocalUdfExportCandidate, LocalUdfExportOptions } from "@/features/scaffold/contracts"
import { useI18n } from "@/composables/i18n/useI18n"
import { useFeedback } from "@/composables/ui/useFeedback"
import type { UdfState } from "./useUdfState"
import type { UdfRequests } from "./useUdfRequests"

/** 只交付当前预览摘要, 导出范围由宿主按目录中的包清单决定.
 * @param state 当前函数库的请求锁与预览, 不修改导入草稿或本地条目.
 * @param requests 当前文档的串行请求通道, 负责取消和错误反馈.
 * @returns 目录选择、版本变更、确认、放弃及其可用状态. 请求失败后必须重新预览.
 */
export function useLocalUdfExport(state: UdfState, requests: UdfRequests) {
    const { t } = useI18n()
    const { showFeedback } = useFeedback()
    const { busy, localExportPreview: preview, lifecycle } = state
    const available = computed(() => !!state.locals.value.length && !state.uncertain.value)
    const stale = ref(false)
    const sameVersionAccepted = ref(false)
    const removalAccepted = ref(false)
    let options: LocalUdfExportOptions = {}
    let generation = 0
    const candidates = computed(() => preview.value?.packages.flatMap((pkg) => pkg.candidates) ?? [])
    const changed = computed(() => candidates.value.filter((row) => row.status === "changed"))
    const needsRemoval = computed(() => !!preview.value?.removedFiles.length || candidates.value.some((row) => row.status === "removed"))
    const needsOverwrite = computed(() => !!preview.value?.overwriteFiles.length || !!changed.value.length)
    const hasChanges = computed(() => {
        const plan = preview.value
        return !!plan && (needsRemoval.value || needsOverwrite.value || plan.files.length > plan.unchangedFiles.length)
    })
    const canConfirm = computed(
        () =>
            !!preview.value &&
            available.value &&
            !busy.value &&
            !stale.value &&
            !preview.value.issues.length &&
            hasChanges.value &&
            (!needsRemoval.value || removalAccepted.value) &&
            (!changed.value.length || sameVersionAccepted.value),
    )
    /** 只有当前目录的本轮成功结果可以交给确认. 每次重算必须单独核实新移除项和同版变动. */
    function accept(plan: LocalUdfExport, selected: LocalUdfExportOptions): void {
        options = selected
        sameVersionAccepted.value = false
        removalAccepted.value = false
        stale.value = false
        preview.value = plan
    }
    /** 不传网页路径、筛选条件或已选函数. 在释放请求锁前接管预览锁, 原生取消不会打开确认窗口. */
    async function prepare(): Promise<void> {
        if (!available.value || state.locked.value || lifecycle.disposed) return
        const current = ++generation
        await requests.run(async (request) => {
            const plan = await request("udf.localExportPreview", {})
            if (!lifecycle.disposed && !state.cancelling.value && current === generation) accept(plan, {})
        })
    }
    /** 只向宿主回送当前目录绑定的摘要与选择差异. 重算失败保留上次内容供调整, 禁用旧摘要提交. */
    async function revise(selected: LocalUdfExportOptions): Promise<void> {
        const previous = preview.value
        if (!previous || busy.value || lifecycle.disposed || !available.value) return
        stale.value = true
        const current = ++generation
        await requests.run(async (request) => {
            const plan = await request("udf.localExportPreview", { digest: previous.digest, options: selected })
            if (lifecycle.disposed || state.cancelling.value || current !== generation || previous !== preview.value) return
            if (previous.directory !== plan.directory) throw new Error(t("scaffold.exportDirectoryChanged"))
            accept(plan, selected)
        }, true)
    }
    /** 改变某一候选时保留其他包、其他函数及索引位置的选择. 拒绝迟到或非本行的版本. */
    async function choose(packageId: string, row: LocalUdfExportCandidate, version: string): Promise<void> {
        if (!preview.value?.packages.some((pkg) => pkg.packageId === packageId && pkg.candidates.includes(row))) return
        if (version !== "" && !row.versions.includes(version)) return
        const choices = (options.choices ?? []).filter((item) => item.packageId !== packageId || item.name !== row.name)
        choices.push({ packageId, name: row.name, version })
        await revise({ ...options, choices })
    }
    /** 两项批量动作都清空逐行覆盖, 由宿主从上次记录或最新稳定版本生成预览. */
    async function resetVersions(upgradeStable: boolean): Promise<void> {
        const selected: LocalUdfExportOptions = upgradeStable ? { upgradeStable: true } : {}
        if (options.indexPosition) selected.indexPosition = options.indexPosition
        await revise(selected)
    }
    /** 仅未标记的现有包说明接受插入位置, 不影响函数选择. */
    async function position(value: unknown): Promise<void> {
        if (value !== "append" && value !== "prepend") return
        await revise({ ...options, indexPosition: value })
    }
    /** 关闭或切走时立即废弃当前代次, 不恢复旧目录绑定. */
    function dismiss(): void {
        generation++
        preview.value = undefined
        options = {}
    }
    /** 取消重算只发当前在途请求的取消, 排空期间继续锁住外部操作. */
    async function cancel(): Promise<void> {
        if (!preview.value) return
        dismiss()
        if (busy.value) await requests.cancel()
    }
    /** 先进入请求锁再关闭模态, 操作消息保留提交前的取消入口. 失败或取消不重试旧摘要. */
    async function confirm(): Promise<void> {
        const plan = preview.value
        if (!plan || !canConfirm.value || lifecycle.disposed) return
        const input = { digest: plan.digest, allowOverwrite: needsOverwrite.value, allowRemoval: needsRemoval.value }
        const result = await requests.run(async (request) => {
            dismiss()
            return await request("udf.localExport", input)
        }, true)
        if (!result || lifecycle.disposed) return
        showFeedback(
            result.isSimulation
                ? { message: t("scaffold.simulation"), type: "info" }
                : { message: t("scaffold.exportLocalDone", { count: result.packages.length, directory: result.directory }) },
        )
    }
    return {
        available,
        prepare,
        preview,
        dismiss,
        cancel,
        confirm,
        choose,
        resetVersions,
        position,
        retry: () => revise(options),
        busy,
        stale,
        canConfirm,
        changed,
        sameVersionAccepted,
        removalAccepted,
        needsOverwrite,
        needsRemoval,
        hasChanges,
    }
}
export type LocalUdfExportActions = ReturnType<typeof useLocalUdfExport>
