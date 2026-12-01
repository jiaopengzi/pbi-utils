/**
 * FilePath    : pbi-utils\web\src\composables\app\useDocumentationReader.ts
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 管理四个离线文档视图、按语言保留的搜索条件与分页, 排除过期读取结果.
 */
import { computed, reactive, ref, shallowRef, watch } from "vue"
import type { BridgeClient } from "@/bridge/client"
import type { DocumentationPage, DocumentationQuery } from "@/bridge/documentationContracts"
import { useI18n } from "@/composables/i18n/useI18n"
import { useFeedback } from "@/composables/ui/useFeedback"

/** 读取宿主提供的随包目录; 返回当前有效列表、目录来源及读操作. */
export function useDocumentationReader(bridge: BridgeClient) {
    const { locale, t, hostText } = useI18n()
    const { showFeedback } = useFeedback()
    const tab = ref("dax-category")
    const language = computed(() => (tab.value.startsWith("m-") ? "m" : "dax"))
    const view = computed(() => (tab.value.endsWith("-alpha") ? "alpha" : "category"))
    const terms = reactive({ dax: "", m: "" })
    const group = ref("")
    const currentPage = ref(1)
    const pageSize = 40
    const reloadId = ref(0)
    const reading = ref(false)
    const failed = ref(false)
    const response = shallowRef<{ request: DocumentationQuery; data: DocumentationPage }>()
    const search = computed({
        get: () => terms[language.value],
        set: (value: string) => {
            terms[language.value] = value
            selectGroup("")
        },
    })
    const params = computed<DocumentationQuery>(() => ({
        language: language.value,
        view: view.value,
        locale: locale.value,
        search: search.value.trim() || undefined,
        group: group.value || undefined,
        offset: (currentPage.value - 1) * pageSize,
        limit: pageSize,
    }))
    const directory = computed(() => {
        const last = response.value
        const now = params.value
        if (
            last &&
            last.request.language === now.language &&
            last.request.view === now.view &&
            last.request.locale === now.locale &&
            last.request.search === now.search
        )
            return last
        return undefined
    })
    const selection = computed(() => (directory.value?.request.group === params.value.group ? directory.value : undefined))
    const rows = computed(() => (selection.value?.request.offset === params.value.offset ? selection.value?.data.rows : undefined))
    /** 选择四种已知视图之一, 清除上个视图的分组键, 保留同语言的搜索词. */
    function selectTab(next: string): void {
        if (next === tab.value || !["dax-category", "dax-alpha", "m-category", "m-alpha"].includes(next)) return
        tab.value = next
        selectGroup("")
    }
    /** 分组属于当前视图, 切组和更改搜索时从第一页读取. */
    function selectGroup(next: string): void {
        group.value = next
        currentPage.value = 1
    }
    /** 用同一筛选重试读取随包目录, 页码超界时回到末页. */
    function reload(): void {
        reloadId.value++
    }
    watch(
        [params, reloadId],
        ([request], previous, cleanup) => {
            let current = true
            let delay: ReturnType<typeof setTimeout> | undefined
            cleanup(() => {
                current = false
                clearTimeout(delay)
            })
            failed.value = false
            reading.value = true
            /** 只让最新视图的读取更新数据或反馈错误, 作用域释放后丢弃迟到终态. */
            async function read(): Promise<void> {
                try {
                    const data = await bridge.request("documentation.query", request).promise
                    if (!current) return
                    response.value = { request, data }
                    const lastPage = Math.max(1, Math.ceil(data.total / pageSize))
                    if (currentPage.value > lastPage) currentPage.value = lastPage
                } catch (error) {
                    if (!current) return
                    failed.value = true
                    showFeedback({ type: "error", message: error instanceof Error ? hostText(error.message) : t("documentation.failure") })
                } finally {
                    if (current) reading.value = false
                }
            }
            const previousQuery = previous[0]
            if (previousQuery && previousQuery.language === request.language && previousQuery.search !== request.search)
                delay = setTimeout(() => void read(), 150)
            else void read()
        },
        { immediate: true },
    )
    return {
        tab,
        view,
        group,
        search,
        currentPage,
        pageSize,
        reading,
        failed,
        rows,
        version: computed(() => response.value?.data.version),
        attribution: computed(() => (response.value?.request.locale === locale.value ? response.value.data.attribution : undefined)),
        total: computed(() => selection.value?.data.total ?? 0),
        groups: computed(() => directory.value?.data.groups ?? []),
        selectTab,
        selectGroup,
        reload,
    }
}
