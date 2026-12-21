/**
 * FilePath    : pbi-utils\web\src\composables\features\scaffold\useUdfDependencyOptions.ts
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 本地 UDF 依赖候选的按需读取、同代分页及精确版本归组.
 */
import { computed, ref, shallowRef, watch } from "vue"
import { BridgeError } from "@/bridge/client"
import type { LocalUdfDependency, UdfSourceEntry } from "@/features/scaffold/contracts"
import { isUdfPackageIdentifier } from "@/features/scaffold/udfLocalPackages"
import { isExactUdfVersion, sortUdfVersions } from "@/features/scaffold/udfVersions"
import type { UdfState } from "./useUdfState"
import type { UdfSources } from "./useUdfSources"

const digest = /^[a-f0-9]{64}$/u
export type DependencyState = Pick<UdfState, "bridge" | "definition" | "locals" | "sources">

/** 不同来源或远端包的同名函数分列. 本地同名版本各有独立 ID, 选版本时才确定 ID. */
export function dependencyKey(item: LocalUdfDependency): string {
    return item.function ? JSON.stringify([item.source, item.source === "local" ? "" : item.packageId.toLowerCase(), item.function.toLowerCase()]) : ""
}

/** 复核草稿的不可见身份字段. 无有效绑定的版本须重新选择, 不按名称猜测来源. */
export function validDependencyIdentity(item: LocalUdfDependency): boolean {
    if (item.baseline !== null && !digest.test(item.baseline)) return false
    if (item.source === "local") return /^[a-f0-9]{32}$/iu.test(item.packageId) && !!item.baseline
    return (
        isUdfPackageIdentifier(item.packageId) &&
        (item.source === "daxlib" || (/^source:[a-f0-9]{32}$/u.test(item.source) && digest.test(item.sourceBaseline ?? "")))
    )
}

/** 串行读取一个来源, 每页绑定首个回执的目录基线. 分页不连续、超限、重复身份或漂移时整源失败. */
async function readSource(bridge: UdfState["bridge"], source: UdfSourceEntry, signal: AbortSignal): Promise<LocalUdfDependency[]> {
    const result: LocalUdfDependency[] = []
    const identities = new Set<string>()
    const origin = { source: source.id, ...(source.kind === "custom" ? { sourceBaseline: source.baseline } : {}) }
    let total: number | undefined
    let catalogBaseline: string | undefined
    do {
        signal.throwIfAborted()
        const request = bridge.request("udf.catalog", { action: "dependencyOptions", ...origin, catalogBaseline, offset: result.length, limit: 500 })
        const cancel = () => void bridge.request("request.cancel", { requestId: request.id }).promise.catch(() => undefined)
        signal.addEventListener("abort", cancel, { once: true })
        // oxlint-disable-next-line no-await-in-loop -- 下一页必须沿用已确认的同代基线和偏移.
        const { dependencyPage: page } = await request.promise.finally(() => signal.removeEventListener("abort", cancel))
        signal.throwIfAborted()
        if (
            !page?.status.initialized ||
            !page.status.baseline ||
            !digest.test(page.status.baseline) ||
            (catalogBaseline && page.status.baseline !== catalogBaseline) ||
            !Number.isInteger(page.total) ||
            page.total < 0 ||
            page.total > 4096 * 128 ||
            (total !== undefined && total !== page.total) ||
            page.items.length > 500 ||
            result.length + page.items.length > page.total
        )
            throw new Error("UDF_CATALOG_INVALID")
        total = page.total
        catalogBaseline = page.status.baseline
        for (const option of page.items) {
            const item = { ...option, ...origin }
            const key = JSON.stringify([dependencyKey(item), item.version])
            if (
                !item.function.trim() ||
                item.function.length > 128 ||
                !isExactUdfVersion(item.version) ||
                !item.baseline ||
                !validDependencyIdentity(item) ||
                identities.has(key)
            )
                throw new Error("UDF_CATALOG_INVALID")
            identities.add(key)
            result.push(item)
        }
        if (page.nextOffset === null) {
            if (result.length !== total) throw new Error("UDF_CATALOG_INVALID")
            return result
        }
        if (!page.items.length || page.nextOffset !== result.length || result.length >= total) throw new Error("UDF_CATALOG_INVALID")
    } while (result.length < total)
    throw new Error("UDF_CATALOG_INVALID")
}

/** 同一编辑表单共享候选, 添加首行时才读取本地快照. 关闭、切换版本或移除末行取消读取, 失败不改草稿或其他来源. */
export function useUdfDependencyOptions(state: DependencyState, sourceLabel: UdfSources["sourceLabel"]) {
    const remote = shallowRef<LocalUdfDependency[]>([])
    const loading = ref(false)
    const unavailable = ref<string[]>([])
    const needed = computed(() => state.definition.dependencies.length > 0)
    watch(
        [needed, state.sources],
        async ([active, sources], _previous, cleanup) => {
            const controller = new AbortController()
            cleanup(() => controller.abort())
            const { signal } = controller
            remote.value = []
            unavailable.value = []
            loading.value = active
            if (!active) return
            for (const source of sources) {
                if (source.kind === "local") continue
                try {
                    // oxlint-disable-next-line no-await-in-loop -- 各来源共用宿主的目录读取通道, 避免并发争用.
                    const items = await readSource(state.bridge, source, signal)
                    if (signal.aborted) return
                    remote.value = [...remote.value, ...items]
                } catch (error) {
                    if (signal.aborted) return
                    if (error instanceof BridgeError && ["UDF_CATALOG_UNINITIALIZED", "UDF_CATALOG_UPDATE_REQUIRED"].includes(error.code)) continue
                    unavailable.value.push(source.id)
                }
            }
            loading.value = false
        },
        { immediate: true },
    )

    const groups = computed(() => {
        const map = new Map<string, Map<string, LocalUdfDependency>>()
        if (!needed.value) return map
        const add = (item: LocalUdfDependency) => {
            const key = dependencyKey(item)
            if (!map.has(key)) map.set(key, new Map())
            map.get(key)!.set(item.version, item)
        }
        for (const { id, baseline, definition } of state.locals.value)
            add({ source: "local", packageId: id, baseline, function: definition.name, version: definition.version })
        for (const item of remote.value) add(item)
        return map
    })
    const options = computed(() => {
        const choices = new Map<string, { label: string; value: string; disabled: boolean }>()
        const add = (item: LocalUdfDependency, disabled: boolean) => {
            const value = dependencyKey(item)
            if (!value || choices.has(value)) return
            const parts = [item.function, sourceLabel(item.source)]
            if (item.source !== "local") parts.push(item.packageId)
            choices.set(value, { value, label: parts.join(" · "), disabled })
        }
        for (const entries of groups.value.values()) add(entries.values().next().value!, false)
        // 来源失效时仍可读出保存的名称, 不把内部键显示在编辑框中, 也不把失效项提供给新行.
        for (const item of state.definition.dependencies) add(item, true)
        return [...choices.values()]
    })
    /** 只返回该来源、包和函数均存在的精确版本, 包括预发行版本. */
    function versions(item: LocalUdfDependency): string[] {
        return sortUdfVersions([...(groups.value.get(dependencyKey(item))?.keys() ?? [])])
    }
    return { groups, options, versions, loading, unavailable }
}
