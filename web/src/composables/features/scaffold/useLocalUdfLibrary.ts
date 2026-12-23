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
import { useLocalUdfExport } from "@/composables/features/scaffold/useLocalUdfExport"
import { useI18n } from "@/composables/i18n/useI18n"
import type { UdfState } from "@/composables/features/scaffold/useUdfState"
import { isExactUdfVersion, latestStableUdfVersion } from "@/features/scaffold/udfVersions"
import { isUdfPackageIdentifier, localUdfPackageKey } from "@/features/scaffold/udfLocalPackages"
import { hasLocalReadmeImage, isLocalReadmeImageFile, localReadmeImagePrefix, rebaseLocalReadmeImages } from "@/features/scaffold/udfReadmeImage"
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
    let imageDraft: { id: string; uploaded: boolean; source?: Pick<LocalUdfEntry, "id" | "baseline"> } | undefined
    const readmePaths = new Map<string, string>()
    const readmeFiles = new Set<string>()
    const forkPrefixes = new Set<string>()
    watch(
        [editor, target],
        () => {
            editSession++
            imageDraft = undefined
            readmePaths.clear()
            readmeFiles.clear()
            forkPrefixes.clear()
        },
        { flush: "sync" },
    )
    /** 仅登记宿主为当前条目或本次图片草稿提供的文件号, 用于版本变化后的目标地址. */
    function rememberImage(path: string, file: string): void {
        if (!isLocalReadmeImageFile(file)) return
        readmePaths.set(path, file)
        readmeFiles.add(file)
    }
    /** 计算当前派生目标的最小路径改写, 让表单与已挂载编辑器使用同一替换范围. */
    function forkReadmePatch(markdown: string) {
        const { name, version } = definition
        if (!forking.value || !isUdfPackageIdentifier(name) || !isExactUdfVersion(version) || version === target.value?.definition.version) return
        const prefix = localReadmeImagePrefix(name, version)
        return rebaseLocalReadmeImages(markdown, prefix, (path) => {
            const known = readmePaths.get(path)
            if (known) return known
            const split = path.lastIndexOf("/") + 1
            const file = path.slice(split)
            if (forkPrefixes.has(path.slice(0, split)) && readmeFiles.has(file)) return file
        })
    }
    /** 在有效目标变化或保存前同步路径; 命令撤销可先恢复上次修改的原文. */
    function updateForkReadme(): void {
        const patch = forkReadmePatch(definition.description)
        if (!patch) return
        forkPrefixes.add(localReadmeImagePrefix(definition.name, definition.version))
        definition.description = patch.target
    }
    watch([() => definition.name, () => definition.version], updateForkReadme, { flush: "sync" })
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
    /** 打开共用版本对话框, 详情自身锁定外层时仍允许所查看版本进入选择器. */
    function openTags(item: LocalUdfEntry, fromDetail = false): void {
        if (state.busy.value || state.uncertain.value || state.tagPickerOpen.value || state.lifecycle.disposed) return
        if (fromDetail ? !state.localDetailOpen.value : state.locked.value) return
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
        const current = item ? await readEditEntry(item) : undefined
        if (item && !current) return
        openDraft(current)
    }
    /** 按需获取本版受管路径与序号. 列表滞后而正文已新增图片时, 重新读取一个完整权威条目. */
    async function readEditEntry(item: LocalUdfEntry): Promise<LocalUdfEntry | undefined> {
        const includeReadmeImagePaths = hasLocalReadmeImage(item.definition.description)
        const current = await call("udf.localGet", { id: item.id, ...(includeReadmeImagePaths ? { includeReadmeImagePaths } : {}) })
        if (!includeReadmeImagePaths && current && hasLocalReadmeImage(current.definition.description))
            return await call("udf.localGet", { id: item.id, includeReadmeImagePaths: true })
        return current
    }
    /** 从宿主条目独立复制草稿, 草稿就绪后发布编辑目标. */
    function openDraft(current?: LocalUdfEntry): void {
        forking.value = false
        Object.assign(
            definition,
            structuredClone(current?.definition ?? { schemaVersion: 1, name: "", version: "1.0.0", tmdl: "", description: "", dependencies: [] }),
        )
        definition.metadata = { authors: "", description: "", tags: "", ...current?.definition.metadata }
        if (current) {
            const { readmeImagePaths, ...entry } = current
            target.value = entry
            editor.value = true
            for (const [path, file] of Object.entries(readmeImagePaths ?? {})) rememberImage(path, file)
        } else {
            target.value = undefined
            editor.value = true
        }
    }
    /** 原编辑会话仍有效时切换同一逻辑包的精确版本, 不改导入选择或显示 tag. */
    async function switchEditVersion(id: string): Promise<boolean> {
        const previous = target.value
        if (!editor.value || !previous || forking.value || state.busy.value || state.lifecycle.disposed || previous.id === id) return false
        const key = localUdfPackageKey(previous.definition.name)
        const intended = locals.value.find((entry) => entry.id === id && localUdfPackageKey(entry.definition.name) === key)
        if (!intended) return false
        const session = editSession
        const current = await readEditEntry(intended)
        if (!current || session !== editSession || !editor.value || target.value !== previous || forking.value || state.lifecycle.disposed) return false
        if (current.id !== intended.id || current.definition.version !== intended.definition.version || localUdfPackageKey(current.definition.name) !== key) {
            error.value = t("scaffold.functionUnavailable")
            return false
        }
        if (imageDraft && !(await discardImageDraft())) return false
        if (session !== editSession || !editor.value || target.value !== previous || forking.value || state.lifecycle.disposed) return false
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
        updateForkReadme()
        const draft = JSON.parse(JSON.stringify(definition)) as LocalUdfDefinition
        if (draft.metadata && !Object.values(draft.metadata).some((field) => field?.trim())) delete draft.metadata
        if (imageDraft?.uploaded) draft.imageDraftId = imageDraft.id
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
            imageDraft = undefined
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
    /** 按首次上传尝试冻结的来源身份回收, 覆盖写入部分完成但回执失败的情况. 回收失败保留以供重试. */
    async function discardImageDraft(): Promise<boolean> {
        if (!editor.value || state.busy.value || state.lifecycle.disposed) return false
        const draft = imageDraft
        if (!draft) return true
        const session = editSession
        const result = await call("udf.localImageDiscard", { draftId: draft.id, ...draft.source })
        if (!result || imageDraft !== draft || session !== editSession || state.lifecycle.disposed) return false
        imageDraft = undefined
        return true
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
    /** 按当前编辑会话和已保存来源暂存图片. 保存时交付成功的草稿 ID, 包括已从正文移除的图片所占序号. */
    async function saveReadmeImage(dataUrl: string): Promise<string | undefined> {
        if (!editor.value || state.busy.value || state.lifecycle.disposed) return
        const { name, version } = definition
        if (!isUdfPackageIdentifier(name) || !isExactUdfVersion(version)) return
        const source = target.value
        const draft = (imageDraft ??= {
            id: crypto.randomUUID().replaceAll("-", ""),
            uploaded: false,
            source: source ? { id: source.id, baseline: source.baseline } : undefined,
        })
        const result = await call("udf.localImageSave", {
            dataUrl,
            draftId: draft.id,
            name,
            version,
            ...draft.source,
            ...(draft.uploaded ? { requireExistingDraft: true } : {}),
        })
        if (!result || draft !== imageDraft || state.lifecycle.disposed) return
        draft.uploaded = true
        rememberImage(result.path, result.path.slice(result.path.lastIndexOf("/") + 1))
        return result.path
    }
    /** 为当前详情按需读取原图标和说明图片. 精确条目发生变化时保留当前正文. */
    async function readDetail(item: LocalUdfEntry, includeReadmeImages: boolean, imageOffset?: number): Promise<LocalUdfEntry | undefined> {
        if (!state.localDetailOpen.value || state.busy.value) return
        const current = await call(
            "udf.localGet",
            {
                id: item.id,
                ...(includeReadmeImages ? { includeReadmeImages } : {}),
                ...(imageOffset !== undefined ? { imageOffset } : {}),
            },
            true,
        )
        if (current?.id === item.id && current.baseline === item.baseline && state.localDetailOpen.value) return current
    }
    return {
        exportActions: useLocalUdfExport(state, requests),
        listLocal,
        toggleLocal,
        openTags,
        chooseTag,
        changeVersion,
        selectPage,
        edit,
        switchEditVersion,
        fork,
        forkReadmePatch,
        save,
        discardImageDraft,
        remove,
        confirmRemoval,
        readInstallTmdl,
        saveReadmeImage,
        readDetail,
    }
}
export type LocalUdfLibrary = ReturnType<typeof useLocalUdfLibrary>
