/**
 * FilePath    : pbi-utils\web\src\composables\features\scaffold\useLocalUdfExport.ts
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 本地函数导出版本选择、同目录重预览、变更确认及终态反馈.
 */
import { computed, ref, shallowRef } from "vue"
import type { LocalUdfExport, LocalUdfExportCandidate, LocalUdfExportOptions } from "@/features/scaffold/contracts"
import { createManifestDraft, manifestOptions, type ExportManifestDraft } from "@/features/scaffold/udfExportManifest"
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
    const options = shallowRef<LocalUdfExportOptions>({})
    // 编辑草稿独立于已核验的选项. 预览后返回编辑仍保留未勾选包和另一种布局的表单内容.
    const drafts = ref<ExportManifestDraft>()
    const editing = ref(false)
    const manifestDraft = computed(() => (editing.value ? drafts.value : undefined))
    const canEditManifest = computed(() => !!drafts.value)
    const pendingManifest = computed(() => manifestDraft.value && manifestOptions(manifestDraft.value, options.value))
    const canPreviewManifest = computed(() => available.value && !busy.value && !!pendingManifest.value)
    // 只记录本次显式的勾选、改版和排除. 宿主补齐的候选不回填到 choices, 避免下次改版产生伪冲突.
    const overrides = computed(() => {
        const names = new Map<string, Set<string>>()
        for (const { packageId, name } of options.value.choices ?? []) {
            if (!names.has(packageId)) names.set(packageId, new Set())
            names.get(packageId)!.add(name)
        }
        return names
    })
    let generation = 0
    const candidates = computed(() => preview.value?.packages.flatMap((pkg) => pkg.candidates) ?? [])
    const changed = computed(() => candidates.value.filter((row) => row.status === "changed"))
    const needsRemoval = computed(() => !!preview.value?.removedFiles.length || candidates.value.some((row) => row.status === "removed"))
    // 只有所有目标文件都相同时, 确认才会改为覆盖全部输出. 混合新增及未变文件时沿用宿主列出的覆盖范围.
    const allUnchanged = computed(() => {
        const plan = preview.value
        return (
            !!plan?.files.length &&
            !needsRemoval.value &&
            !changed.value.length &&
            !plan.overwriteFiles.length &&
            plan.files.length === plan.unchangedFiles.length
        )
    })
    const needsOverwrite = computed(() => allUnchanged.value || !!preview.value?.overwriteFiles.length || !!changed.value.length)
    const canConfirm = computed(
        () =>
            !!preview.value &&
            !preview.value.needsManifest &&
            !manifestDraft.value &&
            available.value &&
            !busy.value &&
            !stale.value &&
            !preview.value.issues.length &&
            (!!preview.value.files.length || needsRemoval.value) &&
            (!needsRemoval.value || removalAccepted.value) &&
            (!changed.value.length || sameVersionAccepted.value),
    )
    /** 新选目录时询问可新增的包. 重算继续保留建议和编辑入口, 不因同一批建议再次打开表单. */
    function accept(plan: LocalUdfExport, selected: LocalUdfExportOptions, initial = false): void {
        options.value = selected
        editing.value = plan.needsManifest || (initial && plan.packages.length > 0 && plan.suggestedPackageIds.length > 0)
        if (editing.value) drafts.value ??= createManifestDraft(plan)
        sameVersionAccepted.value = false
        removalAccepted.value = false
        stale.value = false
        preview.value = plan
    }
    /** 仅允许新建清单时重新编辑, 保持原目录绑定. */
    function editManifest(): void {
        if (!busy.value && drafts.value) editing.value = true
    }
    /** 同一包重新预览保留手动选择. 改包 ID 后丢弃属于原包的版本选择, 请求失败保留完整输入. */
    async function previewManifest(): Promise<void> {
        if (canPreviewManifest.value && pendingManifest.value) await revise(pendingManifest.value)
    }
    /** 不传网页路径、筛选条件或已选函数. 在释放请求锁前接管预览锁, 原生取消不会打开确认窗口. */
    async function prepare(): Promise<void> {
        if (!available.value || state.locked.value || lifecycle.disposed) return
        const current = ++generation
        await requests.run(async (request) => {
            const plan = await request("udf.localExportPreview", {})
            if (!lifecycle.disposed && !state.cancelling.value && current === generation) accept(plan, {}, true)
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
    /** 只修改当前行, 空串显式排除, 未指定版本撤销本行覆盖并重新解析. 拒绝迟到或非本行的版本. */
    async function choose(packageId: string, row: LocalUdfExportCandidate, version?: string): Promise<void> {
        if (!preview.value?.packages.some((pkg) => pkg.packageId === packageId && pkg.candidates.includes(row))) return
        if (version && !row.versions.includes(version)) return
        const choices = (options.value.choices ?? []).filter((item) => item.packageId !== packageId || item.name !== row.name)
        if (version !== undefined) choices.push({ packageId, name: row.name, version })
        await revise({ ...options.value, choices })
    }
    /** 批量升级只清空逐行覆盖, 保留包清单和索引位置. */
    async function upgradeVersions(): Promise<void> {
        const selected = { ...options.value, upgradeStable: true }
        delete selected.choices
        await revise(selected)
    }
    /** 仅未标记的现有包说明接受插入位置, 不影响函数选择. */
    async function position(value: unknown): Promise<void> {
        if (value !== "append" && value !== "prepend") return
        await revise({ ...options.value, indexPosition: value })
    }
    /** 关闭或切走时立即废弃当前代次, 不恢复旧目录绑定. */
    function dismiss(): void {
        generation++
        preview.value = undefined
        drafts.value = undefined
        editing.value = false
        options.value = {}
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
        upgradeVersions,
        manifestDraft,
        canEditManifest,
        editManifest,
        canPreviewManifest,
        previewManifest,
        position,
        overrides,
        retry: () => revise(options.value),
        busy,
        stale,
        canConfirm,
        changed,
        sameVersionAccepted,
        removalAccepted,
        needsOverwrite,
        needsRemoval,
        allUnchanged,
    }
}
export type LocalUdfExportActions = ReturnType<typeof useLocalUdfExport>
