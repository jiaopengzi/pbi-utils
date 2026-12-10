<!--
 * FilePath    : pbi-utils\web\src\app\DocumentationPanel.vue
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 无需连接模型的 DAX 与 M 函数参考, 从随包目录展示四个视图、分页及出处.
-->
<script setup lang="ts">
import { computed, ref, watch } from "vue"
import type { BridgeClient } from "@/bridge/client"
import { useI18n } from "@/composables/i18n/useI18n"
import { useDocumentationReader } from "@/composables/app/useDocumentationReader"
import { useDocumentationActions } from "@/composables/app/useDocumentationActions"
import UiIcon from "@/ui/UiIcon.vue"
import UiPanel from "@/ui/UiPanel.vue"
import { formatLocalDateTime } from "@/ui/localDateTime"
import UiSearchHighlight from "@/ui/UiSearchHighlight.vue"
import UiSearchInput from "@/ui/UiSearchInput.vue"
import UiTabs from "@/ui/UiTabs.vue"

/** 当前页面读取随包目录, 并向父级导航报告在途导出操作. */
const props = defineProps<{ bridge: BridgeClient; disabled?: boolean }>()
const emit = defineEmits<{ busy: [value: boolean] }>()
const { t, locale } = useI18n()
const { tab, view, group, search, currentPage, pageSize, reading, failed, rows, version, attribution, total, groups, selectTab, selectGroup, reload } =
    useDocumentationReader(props.bridge)
const { exporting, exportHtml } = useDocumentationActions(
    props.bridge,
    () => !!props.disabled,
    (value) => emit("busy", value),
)
const locked = computed(() => !!props.disabled || exporting.value)
const tabs = computed(() => [
    ["dax-category", t("documentation.daxCategory")],
    ["dax-alpha", t("documentation.daxAlpha")],
    ["m-category", t("documentation.mCategory")],
    ["m-alpha", t("documentation.mAlpha")],
])
const selectedLabel = computed(() => groups.value.find((item) => item.key === group.value)?.label ?? t("documentation.all"))
const numbers = computed(() => new Intl.NumberFormat(locale.value))
const viewport = ref<HTMLElement>()
const searchInput = ref<InstanceType<typeof UiSearchInput>>()
/** 将待处理的词保存到原语言, 再切到目标文档视图. */
function changeTab(next: string) {
    if (next === tab.value) return
    searchInput.value?.flush()
    selectTab(next)
}
// 切组或翻页后从新页首行阅读, 保留键盘触发按钮的焦点.
watch(
    rows,
    (value) => {
        if (value && viewport.value) viewport.value.scrollTop = 0
    },
    { flush: "post" },
)
</script>
<template>
    <section class="documentation-reader" :aria-label="t('documentation.title')">
        <UiTabs :model-value="tab" :items="tabs" :disabled="locked" @update:model-value="changeTab" />
        <UiPanel class="documentation-card">
            <div class="documentation-toolbar">
                <UiSearchInput
                    ref="searchInput"
                    v-model="search"
                    :reset-key="tab"
                    :maxlength="160"
                    clearable
                    :disabled="locked"
                    :aria-label="t('documentation.search')"
                    :placeholder="t('documentation.search')"
                />
                <el-button :disabled="locked" :loading="exporting" @click="exportHtml"
                    ><UiIcon name="download" monochrome />{{ t("documentation.export") }}</el-button
                >
            </div>
            <div class="documentation-layout">
                <nav class="documentation-groups" :aria-label="t(view === 'alpha' ? 'documentation.alphabet' : 'documentation.categories')">
                    <h2>{{ t(view === "alpha" ? "documentation.alphabet" : "documentation.categories") }}</h2>
                    <div class="group-list">
                        <button type="button" :aria-current="!group ? 'true' : undefined" :disabled="locked" @click="selectGroup('')">
                            {{ t("documentation.all") }}
                        </button>
                        <button
                            v-for="item in groups"
                            :key="item.key"
                            type="button"
                            :aria-current="group === item.key ? 'true' : undefined"
                            :disabled="locked"
                            @click="selectGroup(item.key)"
                        >
                            <span>{{ item.label }}</span><span class="group-count">{{ numbers.format(item.count) }}</span>
                        </button>
                    </div>
                </nav>
                <section class="documentation-results" :aria-busy="reading">
                    <header class="results-heading">
                        <h2>{{ selectedLabel }}</h2>
                        <span v-if="rows" class="function-count">{{
                            t(total === 1 ? "documentation.single" : "documentation.count", { count: numbers.format(total) })
                        }}</span>
                    </header>
                    <div ref="viewport" class="table-viewport">
                        <table v-if="rows?.length" :aria-label="selectedLabel">
                            <thead>
                                <tr>
                                    <th scope="col">{{ t("documentation.name") }}</th>
                                    <th scope="col">{{ t("documentation.summary") }}</th>
                                    <th scope="col">{{ t("documentation.links") }}</th>
                                </tr>
                            </thead>
                            <tbody>
                                <tr v-for="row in rows" :key="row.name">
                                    <th scope="row">
                                        <code><UiSearchHighlight :text="row.name" :query="search.trim()" exact /></code>
                                        <small>{{ row.category }}</small>
                                    </th>
                                    <td>{{ row.summary }}</td>
                                    <td>
                                        <div class="documentation-links">
                                            <a
                                                :href="row.chineseUrl"
                                                target="_blank"
                                                rel="noopener noreferrer"
                                                :aria-label="t('documentation.reference', { name: row.name, source: t('documentation.chinese') })"
                                                >{{ t("documentation.chinese") }}</a
                                            >
                                            <a
                                                :href="row.englishUrl"
                                                target="_blank"
                                                rel="noopener noreferrer"
                                                :aria-label="t('documentation.reference', { name: row.name, source: t('documentation.english') })"
                                                >{{ t("documentation.english") }}</a
                                            >
                                            <a
                                                v-if="row.guideUrl"
                                                :href="row.guideUrl"
                                                target="_blank"
                                                rel="noopener noreferrer"
                                                :aria-label="t('documentation.reference', { name: row.name, source: 'DAX Guide' })"
                                                >DAX Guide</a
                                            >
                                        </div>
                                    </td>
                                </tr>
                            </tbody>
                        </table>
                        <el-button v-else-if="failed" :disabled="locked" @click="reload">{{ t("documentation.retry") }}</el-button>
                        <p v-else-if="reading" role="status" class="hint">{{ t("documentation.loading") }}</p>
                        <el-empty v-else :image-size="64" :description="t('documentation.empty')" />
                    </div>
                    <el-pagination
                        v-if="total > pageSize"
                        v-model:current-page="currentPage"
                        :page-size="pageSize"
                        :total="total"
                        layout="prev, pager, next"
                        :disabled="locked"
                        :aria-label="t('documentation.pages')"
                    />
                </section>
            </div>
            <footer class="documentation-source">
                <time v-if="version" :datetime="version">{{ t("documentation.version", { version: formatLocalDateTime(version) }) }}</time>
                <span v-if="attribution">{{ attribution }}</span>
            </footer>
        </UiPanel>
    </section>
</template>
<style scoped lang="scss">
.documentation-reader {
    min-width: 0;
}
.documentation-card {
    margin-bottom: 0;
}
.documentation-toolbar,
.results-heading,
.documentation-source,
.documentation-links {
    display: flex;
    align-items: center;
    gap: 12px;
    flex-wrap: wrap;
}
.documentation-toolbar {
    justify-content: space-between;
    margin-bottom: 20px;
    .el-input {
        flex: 1 1 240px;
        max-width: 420px;
    }
}
.documentation-layout {
    display: grid;
    grid-template-columns: minmax(170px, 22%) minmax(0, 1fr);
    border-block: 1px solid var(--border);
    height: clamp(320px, calc(100dvh - 328px), 1200px);
}
.documentation-groups,
.documentation-results {
    display: flex;
    flex-direction: column;
    min-height: 0;
    min-width: 0;
    h2 {
        margin: 0;
        line-height: 1.5;
    }
}
.documentation-groups {
    padding: 16px 16px 12px 0;
    border-right: 1px solid var(--border);
    h2 {
        margin-bottom: 12px;
    }
}
.group-list {
    overflow-y: auto;
    padding: 4px;
    button {
        display: flex;
        justify-content: space-between;
        align-items: baseline;
        gap: 8px;
        width: 100%;
        padding: 7px 10px;
        line-height: 1.5;
        background: transparent;
        border: 0;
        border-inline-start: 3px solid transparent;
        border-radius: 3px;
        color: var(--text);
        text-align: start;
        cursor: pointer;
        overflow-wrap: anywhere;
        &:hover {
            background: var(--canvas);
        }
        &[aria-current] {
            color: var(--brand-primary);
            background: var(--primary-soft);
            border-inline-start-color: var(--brand-accent);
            font-weight: 600;
        }
        &:disabled {
            cursor: default;
        }
    }
}
.group-count,
.function-count,
.documentation-source,
th small {
    color: var(--muted);
    font-size: 12px;
    font-weight: 400;
}
.documentation-results {
    padding: 16px 0 12px 18px;
    gap: 12px;
    .el-pagination {
        justify-content: flex-end;
    }
}
.table-viewport {
    min-height: 0;
    overflow: auto;
    flex: 1;
}
table {
    width: 100%;
    border-collapse: separate;
    border-spacing: 0;
    text-align: start;
    line-height: 1.6;
    th,
    td {
        padding: 10px;
        border-bottom: 1px solid var(--border);
        vertical-align: top;
        overflow-wrap: anywhere;
        text-align: start;
    }
    thead th {
        position: sticky;
        top: 0;
        background: var(--canvas);
        font-size: 13px;
    }
    tbody th {
        width: 29%;
    }
    td:last-child {
        width: 20%;
    }
    th small {
        display: block;
        margin-top: 2px;
    }
    code {
        color: var(--brand-primary);
        font-size: 15px;
        font-weight: 700;
        font-synthesis: weight;
    }
}
.documentation-links {
    gap: 3px 4px;
    a {
        padding-inline: 0.15rem;
        border-radius: 0.3rem;
        color: var(--brand-primary);
        text-underline-offset: 3px;
        transition:
            background-color 0.15s ease,
            color 0.15s ease;
        &:focus-visible {
            background-color: var(--primary-soft);
        }
        &:hover {
            background-color: var(--brand-accent);
        }
        &:active {
            background-color: var(--brand-primary);
            color: var(--surface);
        }
    }
}
.documentation-source {
    gap: 4px 16px;
    margin-top: 12px;
    line-height: 1.6;
}
@media (max-width: 850px) {
    .documentation-layout {
        height: auto;
        grid-template-columns: 1fr;
    }
    .documentation-groups {
        border-right: 0;
        padding-right: 0;
        border-bottom: 1px solid var(--border);
    }
    .group-list {
        display: flex;
        flex-wrap: wrap;
        max-height: 125px;
        button {
            width: auto;
        }
    }
    .documentation-results {
        padding-left: 0;
    }
    .table-viewport {
        max-height: 65dvh;
    }
}
</style>
