/**
 * FilePath    : pbi-utils\web\src\composables\features\scaffold\useUdfPackageSelection.ts
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 精确包的整包选择、版本变更与只读详情, 复用同源依赖和一次取消边界.
 */
import { nextTick, onBeforeUnmount, watch } from "vue"
import type { UdfCatalogPackage, UdfPackage, UdfSelection } from "@/features/scaffold/contracts"
import { isPrereleaseUdfVersion, latestStableUdfVersion } from "@/features/scaffold/udfVersions"
import { validateUdfSelections } from "@/features/scaffold/udfSelectionValidation"
import { useI18n } from "@/composables/i18n/useI18n"
import type { UdfState } from "./useUdfState"
import type { UdfRequest, UdfRequests } from "./useUdfRequests"

/** 包选择以完整函数集合传入现有导入契约, 失败/取消/来源漂移保留原草稿. */
export function useUdfPackageSelection(state: UdfState, requests: UdfRequests, load: () => Promise<boolean>) {
    const { t } = useI18n()
    /** 为整轮操作固定来源与目录见证; 返回检查器拒绝迟到回执及并发草稿变化. */
    function context() {
        const origin = { ...state.catalogReadOrigin.value },
            model = state.model.value
        return {
            origin,
            current: () =>
                !state.lifecycle.disposed &&
                state.model.value === model &&
                state.source.value === origin.source &&
                state.catalogReadOrigin.value.sourceBaseline === origin.sourceBaseline &&
                state.catalogStatus.value?.baseline === origin.catalogBaseline,
        }
    }
    /** 校验全部显式根与依赖, 不改变原数组; 返回宿主读取的精确包事实. */
    async function validate(request: UdfRequest, next: UdfSelection[]) {
        return await validateUdfSelections(
            request,
            next,
            state.statuses.value,
            () => new Error(t("scaffold.dependencyPreviewInvalid")),
            requests.validationOptions,
        )
    }
    /** 精确包身份和完整函数集合必须匹配当前卡片; 空包或漂移均拒绝. */
    function checkPackage(pkg: UdfPackage | undefined, item: Pick<UdfCatalogPackage, "id" | "version" | "hash">): UdfPackage {
        if (!pkg || pkg.id !== item.id || pkg.version !== item.version || pkg.hash !== item.hash || !pkg.functions.length)
            throw new Error(t("scaffold.functionUnavailable"))
        return pkg
    }
    /** 全局选择只有整批核验成功且所属状态未变化才原子更新. */
    async function commitSelection(next: UdfSelection[]): Promise<boolean> {
        if (state.browseOnly) return false
        const ctx = context(),
            resolved = await requests.run((request) => validate(request, next))
        if (!resolved || !ctx.current()) return false
        state.resolved.value = { ...state.resolved.value, ...resolved }
        state.model.value = next
        return true
    }
    /** 精确换版; 导入流程同时核验新版本的完整选择和依赖, 失败保留原标签. */
    async function changeTag(id: string, tag: string): Promise<void> {
        if (state.busy.value || (state.disabled() && !state.tagPickerOpen.value) || state.uncertain.value) return
        const detail = state.detailOpen.value && state.detail.value?.id === id ? state.detail.value : undefined
        const ctx = context(),
            previousTags = { ...state.packageTags.value }
        const result = await requests.run(async (request) => {
            const tags = state.tagOptions.value[id] ?? (await request("udf.catalog", { action: "versions", ...ctx.origin, packageId: id })).versions ?? []
            const exact = tag === "latest" ? latestStableUdfVersion(tags) : tag
            if (!exact || !tags.includes(exact)) throw new Error(t("scaffold.functionUnavailable"))
            const pkg = (await request("udf.catalog", { action: "package", ...ctx.origin, packageId: id, version: exact })).package
            if (!pkg || pkg.id !== id || pkg.version !== exact || !pkg.functions.length) throw new Error(t("scaffold.functionUnavailable"))
            // 查阅只依赖当前精确包, 即使目录尚缺导入依赖, 也可以查阅这个版本.
            if (state.browseOnly) return { pkg }
            const selection: UdfSelection = {
                ...ctx.origin,
                packageId: id,
                version: exact,
                baseline: pkg.hash,
                functions: pkg.functions.map((fn) => fn.name),
            }
            const exists = state.model.value.some((item) => item.source === ctx.origin.source && item.packageId === id)
            const next = state.model.value.map((item) => (item.source === ctx.origin.source && item.packageId === id ? selection : item))
            const resolved = await validate(request, exists ? next : [...next, selection])
            return { next, resolved, pkg }
        })
        if (!result || !ctx.current()) return
        if (result.next && result.resolved) {
            state.model.value = result.next
            state.resolved.value = { ...state.resolved.value, ...result.resolved }
        }
        state.packageTags.value =
            tag === "latest" ? Object.fromEntries(Object.entries(previousTags).filter(([key]) => key !== id)) : { ...previousTags, [id]: result.pkg.version }
        if (detail && state.detailOpen.value && state.detail.value === detail && (detail.version !== result.pkg.version || detail.hash !== result.pkg.hash))
            showPackage(result.pkg)
        state.tagPickerOpen.value = false
        state.page.value = 1
        await load()
    }
    /** 预发行可浏览; 加入草稿前须明确固定对应的精确标签. */
    function needsExactTag(item: UdfCatalogPackage): boolean {
        return isPrereleaseUdfVersion(item.version) && state.packageTags.value[item.id] !== item.version
    }
    /** 卡片选中与本页全选均读取整包, 统一版本、依赖及预算核验后一次合并. */
    async function selectPackages(items: UdfCatalogPackage[]): Promise<void> {
        const ctx = context()
        const result = await requests.run(async (request) => {
            const next = state.model.value.map((item) => ({ ...item, functions: [...item.functions] }))
            for (const item of items) {
                if (needsExactTag(item)) throw new Error(t("scaffold.choosePrereleaseTag"))
                const index = next.findIndex((entry) => entry.source === ctx.origin.source && entry.packageId === item.id),
                    existing = next[index]
                if (
                    existing &&
                    (existing.version !== item.version || existing.baseline !== item.hash || existing.catalogBaseline !== ctx.origin.catalogBaseline)
                )
                    throw new Error(t("scaffold.staleSelection"))
                const pkg = checkPackage(
                    // oxlint-disable-next-line no-await-in-loop -- 整批包选择共用一个取消身份, 首错停止且不发布部分草稿.
                    (await request("udf.catalog", { action: "package", ...ctx.origin, packageId: item.id, version: item.version })).package,
                    item,
                )
                const selection: UdfSelection = {
                    ...ctx.origin,
                    packageId: item.id,
                    version: item.version,
                    baseline: item.hash,
                    functions: pkg.functions.map((fn) => fn.name),
                }
                if (index >= 0) next[index] = selection
                else next.push(selection)
            }
            return { next, resolved: await validate(request, next) }
        })
        if (!result || !ctx.current()) return
        state.resolved.value = { ...state.resolved.value, ...result.resolved }
        state.model.value = result.next
    }
    /** 勾选整包, 取消勾选立即移除该包; 过期选择仍可移除, 禁用时拒绝事件. */
    async function selectPackage(item: UdfCatalogPackage, checked: boolean): Promise<void> {
        if (state.browseOnly || state.locked.value || state.uncertain.value) return
        if (!checked) {
            state.model.value = state.model.value.filter((entry) => entry.source !== state.source.value || entry.packageId !== item.id)
            return
        }
        await selectPackages([item])
    }
    /** 当前显示页以完整包加入, 搜索/分页隐藏的其他来源和包选择保持不变. */
    async function selectPage(): Promise<void> {
        if (state.browseOnly || state.locked.value || state.uncertain.value) return
        const selectable = state.packageItems.value.filter((item) => !needsExactTag(item))
        if (selectable.length) await selectPackages(selectable)
    }
    let pictureRequestId: string | undefined
    /** 关闭详情时取消当前包的图片读取. 迟到回执也无法写入别的详情. */
    function cancelDetailImages(): void {
        if (!pictureRequestId) return
        const requestId = pictureRequestId
        pictureRequestId = undefined
        void state.bridge.request("request.cancel", { requestId }).promise.catch(() => undefined)
    }
    watch(
        state.detailOpen,
        (open) => {
            if (!open) cancelDetailImages()
        },
        { flush: "sync" },
    )
    onBeforeUnmount(cancelDetailImages)

    /** 正文先显示, 已打开的精确包才按需取图. 可选图片失败时仍展示正文与说明文字. */
    async function loadDetailImages(pkg: UdfPackage, ctx: ReturnType<typeof context>): Promise<void> {
        if (!pkg.readme.trim()) return
        await nextTick()
        const isCurrent = () => ctx.current() && state.detailOpen.value && state.detail.value === pkg
        if (!isCurrent()) return
        const request = state.bridge.request("udf.catalog", {
            action: "package",
            ...ctx.origin,
            packageId: pkg.id,
            version: pkg.version,
            includeReadmeImages: true,
        })
        pictureRequestId = request.id
        try {
            const loaded = (await request.promise).package
            if (pictureRequestId === request.id && isCurrent() && loaded?.id === pkg.id && loaded.version === pkg.version && loaded.hash === pkg.hash)
                state.detailImages.value = loaded.readmeImages
        } catch {
            // 图片为可选内容; 关闭、网络失败或旧目录变化均不影响正文或安装脚本.
        } finally {
            if (pictureRequestId === request.id) pictureRequestId = undefined
        }
    }

    /** 先废弃旧版本图片请求, 再发布精确详情并按需读取新图. */
    function showPackage(pkg: UdfPackage): void {
        cancelDetailImages()
        state.detailImages.value = undefined
        state.detail.value = pkg
        state.detailOpen.value = true
        void loadDetailImages(pkg, context())
    }

    /** 只读完整包详情, 复核精确身份与请求开始的来源/目录, 不改变已选草稿. */
    async function openPackage(item: UdfCatalogPackage): Promise<void> {
        if (state.locked.value || state.uncertain.value) return
        const ctx = context(),
            result = await requests.run(async (request) =>
                checkPackage((await request("udf.catalog", { action: "package", ...ctx.origin, packageId: item.id, version: item.version })).package, item),
            )
        if (!result || !ctx.current()) return
        showPackage(result)
    }
    /** 在同代目录读取打开包的安装脚本; 精确身份不一致、取消或关闭详情时不提供可复制文本. */
    async function readInstallTmdl(pkg: UdfPackage): Promise<string | undefined> {
        if (!state.detailOpen.value || state.detail.value !== pkg || state.uncertain.value) return
        const ctx = context()
        const script = await requests.run(async (request) => {
            const result = await request("udf.catalog", { action: "tmdl", ...ctx.origin, packageId: pkg.id, version: pkg.version })
            if (result.id !== pkg.id || result.version !== pkg.version || result.hash !== pkg.hash || !result.tmdl?.trim())
                throw new Error(t("scaffold.functionUnavailable"))
            return result.tmdl
        })
        return ctx.current() && state.detailOpen.value && state.detail.value === pkg ? script : undefined
    }
    return { commitSelection, changeTag, selectPackage, selectPage, needsExactTag, openPackage, readInstallTmdl }
}
