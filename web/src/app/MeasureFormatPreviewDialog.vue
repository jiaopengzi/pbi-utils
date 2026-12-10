<!--
 * FilePath    : pbi-utils\web\src\app\MeasureFormatPreviewDialog.vue
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 批量 DAX 格式化预览、局部搜索及展开时的代码展示.
-->
<script setup lang="ts">
import { computed, ref, watch } from "vue"
import type { CollapseModelValue } from "element-plus"
import type { MeasureChange } from "@/bridge/client"
import { useI18n } from "@/composables/i18n/useI18n"
import CodeBlock from "@/features/code/CodeBlock.vue"
import { measureExpressionForEditor } from "@/features/code/measureExpression"
import { filterHierarchyMeasures, measureKey, type HierarchyMeasure } from "@/features/model/measureHierarchy"
import UiDialog from "@/ui/UiDialog.vue"
import UiSearchHighlight from "@/ui/UiSearchHighlight.vue"
import UiSearchInput from "@/ui/UiSearchInput.vue"

/** preview 是整批预览, measures 为已选度量值及其显示文件夹. 筛选只改变展示, 保存、放弃及取消交给页面执行. */
const props = defineProps<{
    preview?: { items: readonly MeasureChange[]; skippedCount: number }
    measures: readonly HierarchyMeasure[]
    busy: boolean
    saving: boolean
    saveDisabled: boolean
    cancelDisabled: boolean
}>()
const emit = defineEmits<{ save: []; discard: [close?: () => void]; cancel: [] }>()
const { t } = useI18n()
const query = ref("")
const searchRevision = ref(0)
const searching = computed(() => !!query.value.trim())
const searchItems = computed(() => {
    const folders = new Map(props.measures.map((measure) => [measureKey(measure), measure.displayFolder]))
    return (props.preview?.items ?? []).map((item) => ({
        item,
        table: item.table,
        name: item.name,
        expression: item.expression,
        displayFolder: item.displayFolder ?? folders.get(measureKey(item)),
    }))
})
const visibleItems = computed(() =>
    searching.value ? filterHierarchyMeasures(searchItems.value, query.value).map(({ item }) => item) : (props.preview?.items ?? []),
)
// 只在展开时渲染表达式, 避免大批预览同时执行高亮和布局.
const expanded = ref<CollapseModelValue>([])
const expandedKeys = computed(() => new Set(Array.isArray(expanded.value) ? expanded.value : [expanded.value]))
watch(
    () => props.preview,
    () => {
        query.value = ""
        searchRevision.value++
        expanded.value = []
    },
)
// 筛选隐藏的行释放代码块和展开状态, 清空搜索时仍由用户逐项打开.
watch(visibleItems, (items) => {
    if (!expandedKeys.value.size) return
    const visibleKeys = new Set(items.map(measureKey))
    expanded.value = [...expandedKeys.value].filter((key) => typeof key === "string" && visibleKeys.has(key))
})
</script>

<template>
    <UiDialog
        :model-value="!!preview"
        :title="t('model.formattedCount', { count: preview?.items.length ?? 0 })"
        :busy="busy"
        :before-close="(close) => emit('discard', close)"
        width="min(960px, calc(100vw - 32px))"
        :scroll-reset-key="query"
    >
        <template #header-actions>
            <div class="format-preview-actions">
                <el-button :disabled="saveDisabled" :loading="saving" type="primary" @click="emit('save')">{{ t("model.saveFormatted") }}</el-button>
                <el-button :disabled="busy" @click="emit('discard')">{{ t("model.discardFormatted") }}</el-button>
                <el-button v-if="saving" :disabled="cancelDisabled" @click="emit('cancel')">{{ t("model.cancel") }}</el-button>
            </div>
        </template>
        <template v-if="preview">
            <div class="format-preview-search">
                <UiSearchInput
                    v-model="query"
                    :reset-key="searchRevision"
                    clearable
                    :aria-label="t('model.searchLabel')"
                    :placeholder="t('model.searchPlaceholder')"
                />
            </div>
            <p v-if="preview.skippedCount" class="format-preview-summary">{{ t("model.formatSkipped", { count: preview.skippedCount }) }}</p>
            <el-collapse v-model="expanded" class="format-preview">
                <el-collapse-item v-for="item in visibleItems" :key="measureKey(item)" :name="measureKey(item)">
                    <template #title>
                        <UiSearchHighlight v-if="searching" :text="`${item.table} · ${item.name}`" :query="query" />
                        <template v-else>{{ item.table }} · {{ item.name }}</template>
                    </template>
                    <CodeBlock v-if="expandedKeys.has(measureKey(item))" :code="measureExpressionForEditor(item.expression!)" language="dax" />
                </el-collapse-item>
            </el-collapse>
            <el-empty v-if="!visibleItems.length" :description="t('model.measureEmpty')" :image-size="64" />
        </template>
    </UiDialog>
</template>

<style scoped lang="scss">
.format-preview-actions {
    display: flex;
    flex-wrap: wrap;
    justify-content: flex-end;
    gap: 12px;

    :deep(.el-button + .el-button) {
        margin-left: 0;
    }
}
.format-preview-search {
    position: sticky;
    top: 0;
    z-index: 1;
    padding-bottom: 12px;
    background: var(--el-dialog-bg-color);

    :deep(.el-input) {
        max-width: 560px;
    }
}
.format-preview-summary {
    margin: 0 0 12px;
}
</style>
