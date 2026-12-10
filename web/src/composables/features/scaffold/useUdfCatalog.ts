/**
 * FilePath    : pbi-utils\web\src\composables\features\scaffold\useUdfCatalog.ts
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 按页读取轻量包摘要, 按需详情和逐库精确tag选择, 保留跨页草稿.
 */
import { computed, nextTick, onBeforeUnmount, watch } from "vue"
import type { UdfRequests } from "./useUdfRequests"
import { useI18n } from "@/composables/i18n/useI18n"
import type { UdfState } from "./useUdfState"
import { readUdfPackagePage } from "@/features/scaffold/udfPackagePages"
import { isPrereleaseUdfVersion } from "@/features/scaffold/udfVersions"
import { useUdfPackageSelection } from "./useUdfPackageSelection"
/** 缓存图标只生成一个本地对象URL, 切代/来源或卸载立即回收, 行内不重复base64正文. */
function releaseIcons(values: Record<string, string | null>, keep: Record<string, string | null> = {}): void {
    for (const url of Object.values(values)) if (url?.startsWith("blob:") && !Object.values(keep).includes(url)) URL.revokeObjectURL(url)
}
/** 已选条目的所有身份/版本错误均关联其自身行. */
function selectionFields(_row: number): string[] {
    return ["source", "sourceBaseline", "catalogBaseline", "functions", "baseline", "version"]
}
/** 函数分页和选择均绑定宿主来源/目录基线, 失败只保留原草稿, 不产生部分选择. */
export function useUdfCatalog(state: UdfState, requests: UdfRequests) {
    const { t } = useI18n()
    const totalSelected = computed(() => state.model.value.reduce((total, item) => total + item.functions.length, 0))
    let searchPending = false
    let draftQuery = ""
    watch(state.icons, (next, previous) => releaseIcons(previous, next), { flush: "sync" })
    /** 获取当前显示页; 输入触发的读取还须匹配最新的输入草稿. */
    async function load(searching = false): Promise<boolean> {
        // 未确认提交允许只读核验当前缓存; 搜索和选择动作仍由各自 guard 拒绝.
        if (!state.currentSource.value || state.source.value === "local") return false
        const source = state.source.value,
            origin = { ...state.catalogReadOrigin.value },
            requestedPage = state.page.value,
            requestedQuery = state.query.value
        // 当前页须由这次读取确认. 失败时侧栏重开可重读, 不复用上一查询或分页的结果.
        state.searched.value = false
        const packageVersions = { ...state.packageTags.value }
        for (const selection of state.model.value)
            if (selection.source === source) {
                if (
                    selection.catalogBaseline === state.catalogStatus.value?.baseline &&
                    selection.version &&
                    state.tagOptions.value[selection.packageId]?.includes(selection.version) &&
                    !packageVersions[selection.packageId]
                )
                    packageVersions[selection.packageId] = selection.version
            }
        const result = await requests.run(
            async (request) => {
                let page = await readUdfPackagePage(
                    request,
                    origin,
                    {
                        query: requestedQuery,
                        offset: (requestedPage - 1) * state.pageSize.value,
                        limit: state.pageSize.value,
                        packageVersions,
                    },
                    () => new Error(t("scaffold.functionPageInvalid")),
                )
                const restoredTags: Record<string, string[]> = {}
                let restored = false
                // 先用包页见证同一目录代, 再恢复已选历史tag; 跨代旧tag不进入查询覆盖.
                for (const selection of state.model.value) {
                    if (
                        selection.source !== source ||
                        selection.catalogBaseline !== page.status.baseline ||
                        !selection.version ||
                        packageVersions[selection.packageId]
                    )
                        continue
                    let tags = state.tagOptions.value[selection.packageId]
                    if (!tags) {
                        // oxlint-disable-next-line no-await-in-loop -- 仅对已有显式选择逐库核标签, 共用本次取消身份和同代见证.
                        const response = await request("udf.catalog", {
                            action: "versions",
                            ...origin,
                            catalogBaseline: page.status.baseline,
                            packageId: selection.packageId,
                        })
                        tags = response.versions ?? []
                    }
                    restoredTags[selection.packageId] = tags
                    if (tags.includes(selection.version)) {
                        packageVersions[selection.packageId] = selection.version
                        restored = true
                    }
                }
                if (restored)
                    page = await readUdfPackagePage(
                        request,
                        { ...origin, catalogBaseline: page.status.baseline },
                        {
                            query: requestedQuery,
                            offset: (requestedPage - 1) * state.pageSize.value,
                            limit: state.pageSize.value,
                            packageVersions,
                        },
                        () => new Error(t("scaffold.functionPageInvalid")),
                    )
                const icons: Record<string, string | null> = {}
                for (const library of page.items) {
                    if (!library.iconKey || Object.hasOwn(state.icons.value, library.iconKey) || Object.hasOwn(icons, library.iconKey)) continue
                    // oxlint-disable-next-line no-await-in-loop -- 同一逻辑读操作只持有一个取消身份, 同页去重后逐个读取.
                    const response = await request("udf.catalog", {
                        action: "icon",
                        ...origin,
                        catalogBaseline: page.status.baseline,
                        packageId: library.id,
                        version: library.version,
                        iconKey: library.iconKey,
                    })
                    if (!response.icon || response.icon.key !== library.iconKey) throw new Error(t("scaffold.functionPageInvalid"))
                    const data = response.icon.dataUrl
                    if (data && (!data.startsWith("data:image/png;base64,") || data.length > 175000)) throw new Error(t("scaffold.functionPageInvalid"))
                    icons[library.iconKey] = data
                }
                return { page, icons, restoredTags }
            },
            true,
            ["UDF_CATALOG_UNINITIALIZED", "UDF_CATALOG_UPDATE_REQUIRED"],
        )
        if (
            state.lifecycle.disposed ||
            source !== state.source.value ||
            requestedQuery !== state.query.value ||
            (searching && (requestedQuery !== draftQuery || state.disabled()))
        )
            return false
        if (!result && ["UDF_CATALOG_UNINITIALIZED", "UDF_CATALOG_UPDATE_REQUIRED"].includes(state.lastErrorCode.value)) {
            const empty = { initialized: false, baseline: null, retrievedAt: null, packageCount: 0, versionCount: 0, functionCount: 0 }
            state.catalogStatus.value = empty
            state.statuses.value = { ...state.statuses.value, [source]: empty }
            state.packageItems.value = []
            state.total.value = 0
            state.searchQuery.value = requestedQuery
            return true
        }
        if (
            !result ||
            source !== state.source.value ||
            origin.sourceBaseline !== state.catalogReadOrigin.value.sourceBaseline ||
            origin.catalogBaseline !== state.catalogStatus.value?.baseline
        )
            return false
        state.packageItems.value = result.page.items
        state.catalogStatus.value = result.page.status
        state.statuses.value = { ...state.statuses.value, [source]: result.page.status }
        state.packageTags.value = packageVersions
        state.tagOptions.value = { ...state.tagOptions.value, ...result.restoredTags }
        state.total.value = result.page.total
        const iconUrls: Record<string, string | null> = {}
        for (const [key, data] of Object.entries(result.icons)) {
            if (!data) {
                iconUrls[key] = null
                continue
            }
            const bytes = Uint8Array.from(atob(data.slice("data:image/png;base64,".length)), (character) => character.charCodeAt(0))
            if (bytes.length > 131072) continue
            iconUrls[key] = URL.createObjectURL(new Blob([bytes], { type: "image/png" }))
        }
        state.icons.value = { ...state.icons.value, ...iconUrls }
        state.catalogCache.value = true
        state.catalogRetrievedAt.value = result.page.status.retrievedAt
        state.searchQuery.value = requestedQuery
        state.searched.value = true
        return true
    }
    /** 搜索读取等待现有操作排空; 无远端目录时只过滤已读取的本地函数. */
    async function search(): Promise<void> {
        if (state.lifecycle.disposed || state.uncertain.value || state.disabled() || state.query.value !== draftQuery) return
        if (state.busy.value || state.searching.value) {
            searchPending = true
            return
        }
        searchPending = false
        if (state.searched.value && state.searchQuery.value === state.query.value) return
        state.page.value = 1
        if (state.source.value === "local" || !state.catalogStatus.value?.initialized) {
            state.searchQuery.value = state.query.value
            return
        }
        state.searching.value = true
        try {
            await load(true)
        } finally {
            state.searching.value = false
            if (searchPending) void search()
        }
    }
    /** 记录未应用草稿以拒绝迟到的搜索结果; 回到曾被丢弃的同一查询时重新读取. */
    function updateSearchDraft(value: string): void {
        const reverted = draftQuery !== state.query.value && value === state.query.value
        draftQuery = value
        if (reverted && !state.searched.value && !state.searching.value && state.catalogStatus.value?.initialized) void search()
    }
    /** 接收搜索框完成防抖的文本; 来源或页面变更由各自的生命周期处理. */
    function applySearch(value: string): void {
        state.query.value = value
        void search()
    }
    /** 页码和大小仅接受产品选项; 翻页不会清除选择. */
    async function changePage(page: number): Promise<void> {
        if (state.locked.value || !Number.isInteger(page) || page < 1 || page > Math.max(1, Math.ceil(state.total.value / state.pageSize.value))) return
        state.page.value = page
        await load()
    }
    async function changePageSize(size: number): Promise<void> {
        if (state.locked.value || ![50, 100, 200, 500].includes(size)) return
        state.pageSize.value = size
        state.page.value = 1
        await load()
    }
    // 等本轮串行操作处理回执和后续请求; 不取消在途的选择核验.
    watch(state.busy, async (busy) => {
        if (busy || !searchPending || state.searching.value) return
        await nextTick()
        if (searchPending) void search()
    })
    /** 暂停未启动的查询, 保留输入供同一来源的页面重新激活时读取. */
    function cancelPendingSearch(): void {
        searchPending = false
    }
    watch(
        state.searchReset,
        () => {
            cancelPendingSearch()
            draftQuery = ""
            state.searchQuery.value = ""
        },
        { flush: "sync" },
    )
    onBeforeUnmount(() => {
        cancelPendingSearch()
        releaseIcons(state.icons.value)
    })
    /** 按需读取精确版本. 已打开的详情可使用自己的版本入口, 并预选正在查看的版本. */
    async function loadTags(id: string, detailVersion?: string): Promise<void> {
        if (state.busy.value || state.uncertain.value || state.tagPickerOpen.value || state.lifecycle.disposed) return
        if (detailVersion === undefined ? state.locked.value : !state.detailOpen.value || state.detail.value?.id !== id) return
        const origin = { ...state.catalogReadOrigin.value }
        state.localTagEntry.value = undefined
        state.tagPickerId.value = id
        const displayedVersion = state.packageItems.value.find((item) => item.id === id)?.version
        state.tagPickerValue.value =
            detailVersion ?? state.packageTags.value[id] ?? (displayedVersion && isPrereleaseUdfVersion(displayedVersion) ? "" : "latest")
        state.tagPickerOpen.value = true
        if (state.tagOptions.value[id]) return
        const result = await requests.call("udf.catalog", { action: "versions", ...origin, packageId: id })
        if (
            result?.versions &&
            origin.source === state.source.value &&
            origin.sourceBaseline === state.catalogReadOrigin.value.sourceBaseline &&
            origin.catalogBaseline === state.catalogReadOrigin.value.catalogBaseline
        )
            state.tagOptions.value = { ...state.tagOptions.value, [id]: result.versions }
    }
    /** 只允许当前打开的精确包发起详情选版. */
    function openDetailTags(): void {
        const item = state.detail.value
        if (state.detailOpen.value && item) void loadTags(item.id, item.version)
    }
    const selection = useUdfPackageSelection(state, requests, load)
    return {
        load,
        cancelPendingSearch,
        applySearch,
        updateSearchDraft,
        changePage,
        changePageSize,
        loadTags,
        openDetailTags,
        ...selection,
        totalSelected,
        selectionFields,
    }
}
export type UdfCatalog = ReturnType<typeof useUdfCatalog>
