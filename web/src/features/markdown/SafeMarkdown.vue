<!--
 * FilePath    : pbi-utils\web\src\features\markdown\SafeMarkdown.vue
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 安全展示 Markdown 文档, 支持局部锚点、外链新窗口与本地代码着色.
-->
<script setup lang="ts">
import { computed, onMounted, ref, watch } from "vue"
import { paintCode } from "@/features/code/highlight"
import { renderMarkdown } from "./markdown"
/** 显示净化后的文档. 外链由浏览器新窗口流程处理, 桌面端在宿主中核验并转交系统浏览器. */
const props = withDefaults(
    defineProps<{ source: string; headingPrefix?: string; images?: Readonly<Record<string, string>>; pagedImages?: boolean; highlight?: string }>(),
    {
        headingPrefix: "markdown-heading-",
    },
)
const documentElement = ref<HTMLElement>()
const content = computed(() => {
    const images = props.pagedImages ? ([] as string[]) : undefined
    return { html: renderMarkdown(props.source, props.headingPrefix, props.images, images), images }
})
/** 净化后的代码围栏复用本地语法树着色, 未知语言和超长内容按共享边界保持完整原文.
 * 仅改写当前文档中的代码节点, 不执行代码或访问原始 HTML/外部媒体.
 */
function highlightFences(): void {
    for (const code of documentElement.value?.querySelectorAll<HTMLElement>("pre > code") ?? []) {
        const language = /\blanguage-(\S+)/.exec(code.className)?.[1] ?? "plaintext"
        paintCode(code, code.textContent ?? "", language)
    }
}
/** 仅在净化及代码着色后的文本节点内标记字面搜索词. 切换查询时保留链接、标题和原有排版, 不重新解析文档. */
function highlightMatches(): void {
    const root = documentElement.value
    if (!root) return
    const marks = root.querySelectorAll("mark")
    for (const mark of marks) mark.replaceWith(...mark.childNodes)
    if (marks.length) root.normalize()
    const query = props.highlight?.trim()
    if (!query) return
    const pattern = new RegExp(query.replace(/[.*+?^${}()|[\]\\]/gu, "\\$&"), "giu")
    const walker = document.createTreeWalker(root, NodeFilter.SHOW_TEXT)
    const nodes: Text[] = []
    while (walker.nextNode()) nodes.push(walker.currentNode as Text)
    for (const node of nodes) {
        let start = 0
        const parts: (string | HTMLElement)[] = []
        for (const hit of node.data.matchAll(pattern)) {
            const mark = document.createElement("mark")
            mark.textContent = hit[0]
            parts.push(node.data.slice(start, hit.index), mark)
            start = hit.index + hit[0].length
        }
        if (parts.length) node.replaceWith(...parts, node.data.slice(start))
    }
}
/** 绑定净化后的图片索引. 分批取得的静态 PNG 无需重复嵌入 HTML 字符串. */
function mountContent(): void {
    highlightFences()
    const images = content.value.images
    if (!images) return
    for (const image of documentElement.value?.querySelectorAll<HTMLImageElement>("img[data-markdown-image]") ?? []) {
        const source = images[Number(image.dataset.markdownImage)]
        if (source) image.src = source
    }
}
onMounted(() => {
    mountContent()
    if (props.highlight) highlightMatches()
})
watch(
    [content, () => props.highlight],
    ([next, query], [previous, previousQuery]) => {
        if (next !== previous) mountContent()
        // 不同源码可渲染为相同 HTML, 同轮清空搜索也要移除旧标记.
        if (query || previousQuery) highlightMatches()
    },
    { flush: "post" },
)
/** 将文档内锚点限制为当前正文的滚动, 外链保留浏览器的原生点击和键盘行为.
 * @param event 当前文档内的鼠标或键盘激活事件.
 * @returns 无返回值; 畸形或缺失的锚点保持原位置.
 */
function navigateFragment(event: MouseEvent): void {
    if (!(event.target instanceof Element)) return
    const href = event.target.closest("a")?.getAttribute("href")
    if (!href?.startsWith("#")) return
    event.preventDefault()
    if (event.type !== "click" || event.button !== 0) return
    let fragment: string
    try {
        fragment = decodeURIComponent(href.slice(1))
    } catch {
        return
    }
    const heading = [...(documentElement.value?.querySelectorAll<HTMLElement>("h1[id],h2[id],h3[id],h4[id],h5[id],h6[id]") ?? [])].find(
        (item) => item.id === `${props.headingPrefix}${fragment}`,
    )
    heading?.scrollIntoView({ block: "start" })
}
</script>
<template>
    <div ref="documentElement" class="safe-markdown" @click="navigateFragment" @auxclick="navigateFragment" v-html="content.html" />
</template>
<style scoped lang="scss">
.safe-markdown {
    font-size: var(--markdown-font-size, 14px);
    line-height: var(--markdown-line-height, 1.75);
    overflow-wrap: anywhere;
    min-width: 0;
    color: var(--el-text-color-primary);
    :deep(img) {
        max-width: 100%;
        height: auto;
    }
    :deep(> :first-child) {
        margin-top: 0;
    }
    :deep(> :last-child) {
        margin-bottom: 0;
    }
    :deep(h1),
    :deep(h2),
    :deep(h3),
    :deep(h4),
    :deep(h5),
    :deep(h6) {
        line-height: 1.4;
        margin: var(--markdown-heading-margin, 24px 0 12px);
        font-weight: 600;
        scroll-margin-top: 16px;
    }
    :deep(h1) {
        font-size: var(--markdown-h1-size, 28px);
        letter-spacing: -0.02em;
    }
    :deep(h2) {
        font-size: var(--markdown-h2-size, 22px);
        margin-top: var(--markdown-h2-margin-top, 32px);
    }
    :deep(h3) {
        font-size: var(--markdown-h3-size, 18px);
    }
    :deep(h4),
    :deep(h5),
    :deep(h6) {
        font-size: 15px;
    }
    :deep(p),
    :deep(ul),
    :deep(ol),
    :deep(blockquote),
    :deep(pre),
    :deep(table) {
        margin: var(--markdown-block-margin, 16px 0);
    }
    :deep(ul),
    :deep(ol) {
        padding-left: 24px;
    }
    :deep(li + li) {
        margin-top: 6px;
    }
    :deep(li > ul),
    :deep(li > ol) {
        margin-block: 6px;
    }
    :deep(blockquote) {
        margin-inline: 0;
        padding: 4px 16px;
        border-left: 3px solid var(--el-color-primary);
        background: var(--el-fill-color-light);
        color: var(--el-text-color-regular);
    }
    :deep(code) {
        font-family: var(--font-code, Consolas, monospace);
        font-size: 0.92em;
    }
    :deep(:not(pre) > code) {
        padding: 2px 5px;
        border-radius: 4px;
        background: var(--el-fill-color);
    }
    :deep(pre) {
        padding: var(--markdown-code-padding, 16px);
        overflow: auto;
        max-width: 100%;
        border: 1px solid var(--el-border-color-light);
        border-radius: var(--el-border-radius-base);
        background: var(--el-fill-color-light);
        white-space: pre;
        overflow-wrap: normal;
    }
    :deep(pre > code) {
        display: block;
        line-height: 1.7;
    }
    :deep(table) {
        display: block;
        overflow-x: auto;
        border-collapse: collapse;
        max-width: 100%;
    }
    :deep(th),
    :deep(td) {
        padding: 8px 12px;
        border: 1px solid var(--el-border-color);
        text-align: left;
    }
    :deep(th) {
        background: var(--el-fill-color-light);
        font-weight: 600;
    }
    :deep(tr:nth-child(even)) {
        background: var(--el-fill-color-lighter);
    }
    :deep(a) {
        color: var(--el-color-primary);
        text-decoration: underline;
        text-underline-offset: 3px;
    }
    :deep(a:focus-visible) {
        outline: 2px solid var(--el-color-primary);
        outline-offset: 3px;
    }
    :deep(hr) {
        margin-block: 20px;
        border: 0;
        border-top: 1px solid var(--el-border-color);
    }
}
</style>
