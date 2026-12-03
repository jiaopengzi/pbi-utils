/**
 * FilePath    : pbi-utils\web\src\composables\features\scaffold\useLocalUdfLibrary.ts
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 宿主本地函数库读取、选择和基线保护的新增编辑删除.
 */
import { nextTick, watch } from "vue"
import type { LocalUdfDefinition, LocalUdfEntry, UdfSelection } from "@/features/scaffold/contracts"
import type { UdfRequests } from "@/composables/features/scaffold/useUdfRequests"
import { useI18n } from "@/composables/i18n/useI18n"
import type { UdfState } from "@/composables/features/scaffold/useUdfState"
import { latestStableUdfVersion } from "@/features/scaffold/udfVersions"
import { localUdfPackageKey } from "@/features/scaffold/udfLocalPackages"
/** 名称只用于同一逻辑包的草稿归组; 宿主读写与依赖身份仍使用精确 GUID 和基线. */
function samePackage(selection: UdfSelection, item: LocalUdfEntry): boolean {
    return (
        selection.source === "local" &&
        (selection.packageId === item.id || selection.functions.some((name) => localUdfPackageKey(name) === localUdfPackageKey(item.definition.name)))
    )
}
/** 从权威条目建立精确选择, 不以名称派生文件地址、稳定 ID 或写授权. */
function selectionFor(item: LocalUdfEntry): UdfSelection {
    return {
        source: "local",
        packageId: item.id,
        version: item.definition.version,
        functions: [item.definition.name],
        baseline: item.baseline,
    }
}
/** 所有条目由宿主读取; 管理动作保留精确 ID、基线和显式删除确认.
 * @param state 当前本地条目、编辑草稿和显式选择.
 * @param requests 当前挂载的串行请求入口.
 * @returns 本地读取、选择和CRUD动作; 失败保留原条目与选择.
 */
export function useLocalUdfLibrary(state: UdfState, requests: UdfRequests, commitSelection: (next: UdfSelection[]) => Promise<boolean>) {
    const { model, locals, target, deleteTarget, definition, editor, forking, error } = state
    const { t } = useI18n()
    const { call } = requests
    let editSession = 0
    watch(
        editor,
        () => {
            editSession++
        },
        { flush: "sync" },
    )
    /** 读取本地库, 不从网页文件系统构造条目. */
    async function listLocal(): Promise<void> {
        const result = await call("udf.localList", {}, true)
        if (result) locals.value = result.items
    }
    /** 同名包仅保留一个明确 tag; 整轮依赖验证成功才替换原精确 ID/基线和当前 tag. */
    async function toggleLocal(item: LocalUdfEntry, checked: unknown): Promise<void> {
        if (state.locked.value || state.uncertain.value) return
        const remaining = model.value.filter((selection) => !samePackage(selection, item))
        if (!checked) model.value = remaining
        else if (await commitSelection([...remaining, selectionFor(item)]))
            state.localPackageTags.value = { ...state.localPackageTags.value, [localUdfPackageKey(item.definition.name)]: item.id }
    }
    /** 当前 tag 切换在已选组先核验依赖, 失败/取消保留旧选择和 tag; 未选组仅更新展示草稿, 不访问宿主. */
    async function changeVersion(next: LocalUdfEntry, previous: LocalUdfEntry): Promise<boolean> {
        const pickerOwnsVersion = state.tagPickerOpen.value && state.localTagEntry.value === previous
        if ((state.locked.value && !pickerOwnsVersion) || state.busy.value || state.uncertain.value || state.lifecycle.disposed) return false
        const key = localUdfPackageKey(next.definition.name)
        if (key !== localUdfPackageKey(previous.definition.name) || !locals.value.some((item) => item.id === next.id && item.baseline === next.baseline))
            return false
        const selected = model.value.find((item) => samePackage(item, previous))
        if (selected) {
            const remaining = model.value.filter((item) => !samePackage(item, previous))
            if (!(await commitSelection([...remaining, selectionFor(next)]))) return false
        }
        state.localPackageTags.value = { ...state.localPackageTags.value, [key]: next.id }
        return true
    }
    /** 打开共用版本对话框, 初值精确绑定点选的本地条目. */
    function openTags(item: LocalUdfEntry): void {
        if (state.locked.value || state.uncertain.value || state.lifecycle.disposed) return
        state.localTagEntry.value = item
        state.tagPickerId.value = item.definition.name
        state.tagPickerValue.value = item.definition.version
        state.tagPickerOpen.value = true
    }
    /** 从当前宿主条目解析标签, 保留旧选择直到新版本的依赖核验成功. */
    async function chooseTag(): Promise<void> {
        const previous = state.localTagEntry.value
        if (!state.tagPickerOpen.value || !previous) return
        const key = localUdfPackageKey(previous.definition.name)
        const versions = locals.value.filter((entry) => localUdfPackageKey(entry.definition.name) === key)
        const tag = state.tagPickerValue.value
        const exact = tag === "latest" ? latestStableUdfVersion(versions.map((entry) => entry.definition.version)) : tag
        const next = versions.find((entry) => entry.definition.version === exact)
        if (next && (await changeVersion(next, previous))) state.tagPickerOpen.value = false
    }
    /** 将本显示页按精确 ID/版本/基线一次合并, 保留隐藏和其他来源选择; 依赖冲突或取消不产生部分选择.
     * @param items 本地列表实际显示页每个包当前 tag 的完整条目, 同名多 tag 的歧义候选整批拒绝.
     * @returns 完整依赖核验完成后更新草稿, 失败由共享请求入口反馈并保留旧选择.
     */
    async function selectPage(items: LocalUdfEntry[]): Promise<void> {
        if (state.locked.value || state.uncertain.value || !items.length) return
        const entries = new Map(items.map((item) => [item.id, item]))
        const keys = new Set<string>()
        for (const item of entries.values()) {
            const key = localUdfPackageKey(item.definition.name)
            if (keys.has(key)) {
                error.value = t("scaffold.dependencyPreviewInvalid")
                return
            }
            keys.add(key)
        }
        const next = model.value.filter((item) => ![...entries.values()].some((entry) => samePackage(item, entry)))
        for (const item of entries.values()) next.push(selectionFor(item))
        if (await commitSelection(next))
            state.localPackageTags.value = {
                ...state.localPackageTags.value,
                ...Object.fromEntries([...entries.values()].map((item) => [localUdfPackageKey(item.definition.name), item.id])),
            }
    }
    /** 获取当前条目再编辑, 目标携带当前宿主基线. */
    async function edit(item?: LocalUdfEntry): Promise<void> {
        if (state.locked.value || state.lifecycle.disposed) return
        const current = item ? await call("udf.localGet", { id: item.id }) : undefined
        if (item && !current) return
        openDraft(current)
        editor.value = true
    }
    /** 从宿主条目独立复制草稿, 草稿就绪后发布编辑目标. */
    function openDraft(current?: LocalUdfEntry): void {
        forking.value = false
        Object.assign(
            definition,
            structuredClone(current?.definition ?? { schemaVersion: 1, name: "", version: "1.0.0", tmdl: "", description: "", dependencies: [] }),
        )
        definition.metadata = { authors: "", description: "", tags: "", ...current?.definition.metadata }
        target.value = current
    }
    /** 原编辑会话仍有效时切换同一逻辑包的精确版本, 不改导入选择或显示 tag. */
    async function switchEditVersion(id: string): Promise<boolean> {
        const previous = target.value
        if (!editor.value || !previous || forking.value || state.busy.value || state.lifecycle.disposed || previous.id === id) return false
        const key = localUdfPackageKey(previous.definition.name)
        const intended = locals.value.find((entry) => entry.id === id && localUdfPackageKey(entry.definition.name) === key)
        if (!intended) return false
        const session = editSession
        const current = await call("udf.localGet", { id })
        if (!current || session !== editSession || !editor.value || target.value !== previous || forking.value || state.lifecycle.disposed) return false
        if (current.id !== intended.id || current.definition.version !== intended.definition.version || localUdfPackageKey(current.definition.name) !== key) {
            error.value = t("scaffold.functionUnavailable")
            return false
        }
        openDraft(current)
        return true
    }
    /** 在现有编辑会话中派生版本, 保留源身份与当前草稿, 等待输入新版本号. */
    function fork(): void {
        if (!editor.value || !target.value || forking.value || state.busy.value || state.lifecycle.disposed) return
        forking.value = true
        definition.version = ""
    }
    /** 保存已通过表单校验的草稿; 宿主复核身份、定义和基线, 可定位的错误交回字段. */
    async function save(): Promise<"version" | "tmdl" | undefined> {
        if (!editor.value || state.busy.value || state.lifecycle.disposed) return undefined
        const draft = JSON.parse(JSON.stringify(definition)) as LocalUdfDefinition
        if (draft.metadata && !Object.values(draft.metadata).some((field) => field?.trim())) delete draft.metadata
        const value = await call(
            "udf.localSave",
            {
                ...(target.value ? { id: target.value.id, baseline: target.value.baseline, ...(forking.value ? { fork: true } : {}) } : {}),
                definition: draft,
            },
            false,
            ["UDF_LOCAL_VERSION_EXISTS", "UDF_LOCAL_FORK_VERSION_REQUIRED", "UDF_DEFINITION_INVALID"],
        )
        if (value) {
            // 新版本使用独立 ID, 保留原条目及已选基线. 原地更新只使回执对应 ID 的旧选择失效.
            locals.value = [...locals.value.filter((item) => item.id !== value.id), value]
            state.localPackageTags.value = { ...state.localPackageTags.value, [localUdfPackageKey(value.definition.name)]: value.id }
            editor.value = false
            if (model.value.some((item) => item.source === "local" && item.packageId === value.id))
                model.value = model.value.filter((item) => item.source !== "local" || item.packageId !== value.id)
            await nextTick()
            await listLocal()
        } else if (!state.lifecycle.disposed) {
            if (state.lastErrorCode.value === "UDF_LOCAL_VERSION_EXISTS" || state.lastErrorCode.value === "UDF_LOCAL_FORK_VERSION_REQUIRED") return "version"
            if (state.lastErrorCode.value === "UDF_DEFINITION_INVALID") return "tmdl"
        }
        return undefined
    }
    /** 删除仅使用确认时冻结的 ID/基线, 成功后取消相关选择. */
    async function remove(): Promise<void> {
        const current = deleteTarget.value
        if (!current) return
        const result = await call("udf.localDelete", { id: current.id, baseline: current.baseline, confirm: true })
        if (result?.deleted) {
            locals.value = locals.value.filter((item) => item.id !== current.id)
            state.localPackageTags.value = Object.fromEntries(Object.entries(state.localPackageTags.value).filter(([, id]) => id !== current.id))
            deleteTarget.value = undefined
            model.value = model.value.filter((item) => item.source !== "local" || item.packageId !== current.id)
            await nextTick()
            await listLocal()
        }
    }
    /** 冻结列表当前版本, 仅在用户确认后由 remove 提交删除. */
    function confirmRemoval(item: LocalUdfEntry): void {
        if (!state.locked.value && !state.lifecycle.disposed) deleteTarget.value = item
    }
    /** 只复制与打开详情时相同版本及基线的宿主安装脚本. */
    async function readInstallTmdl(item: LocalUdfEntry): Promise<string | undefined> {
        if (!state.localDetailOpen.value || state.busy.value) return
        const current = await call("udf.localGet", { id: item.id, includeInstallTmdl: true }, true)
        if (current?.baseline === item.baseline && state.localDetailOpen.value) return current.installTmdl
    }
    return {
        listLocal,
        toggleLocal,
        openTags,
        chooseTag,
        changeVersion,
        selectPage,
        edit,
        switchEditVersion,
        fork,
        save,
        remove,
        confirmRemoval,
        readInstallTmdl,
    }
}
export type LocalUdfLibrary = ReturnType<typeof useLocalUdfLibrary>
