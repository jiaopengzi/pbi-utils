<!--
 * FilePath    : pbi-utils\web\src\app\ModelTablesPanel.vue
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 组装表格选择、自动统计、抽样导出和分区详情, 保持共享操作锁与迟到结果保护.
-->
<script setup lang="ts">
import { computed, onBeforeUnmount, ref, watch } from "vue"
import UiDialog from "@/ui/UiDialog.vue"
import UiDisclosure from "@/ui/UiDisclosure.vue"
import UiIcon from "@/ui/UiIcon.vue"
import UiPanel from "@/ui/UiPanel.vue"
import UiSearchHighlight from "@/ui/UiSearchHighlight.vue"
import UiSearchInput from "@/ui/UiSearchInput.vue"
import TableEditors from "./TableEditors.vue"
import { provideTableEditors, useTableOutlets } from "@/composables/app/useTableEditors"
import { modelTargetKey } from "@/features/model/modelTarget"
import ModelTableDetails from "./ModelTableDetails.vue"
import ModelSecurityAndRelationships from "./ModelSecurityAndRelationships.vue"
import ModelTableExportToolbar from "./ModelTableExportToolbar.vue"
import { useModelTableExport, type ModelTableExportProps } from "@/composables/app/useModelTableExport"
import type { ProjectSnapshot } from "@/bridge/client"
import { useModelTableStatistics } from "@/composables/app/useModelTableStatistics"
import { useModelExportLocation } from "@/composables/app/useModelExportLocation"
import { useModelTableDeletion } from "@/composables/app/useModelTableDeletion"
const props = defineProps<ModelTableExportProps & { workspaceLoadMessage?: boolean; suspendStatistics?: boolean }>()
const emit = defineEmits<{ busy: [value: boolean]; updated: [value: ProjectSnapshot] }>()
const parentOutlets = useTableOutlets()
const localEditors = parentOutlets ? undefined : provideTableEditors(() => props.project)
const outlets = parentOutlets ?? localEditors!.outlets
const expanded = ref(new Set<string>())
/** 按折叠组件实际状态记录展开项, 搜索暂时隐藏后恢复原来的表. */
function expandTable(name: string, value: unknown): void {
    if (Array.isArray(value) && value.includes(name)) expanded.value.add(name)
    else expanded.value.delete(name)
}
watch(
    () => modelTargetKey(props.project),
    () => expanded.value.clear(),
)
const editing = ref(false)
/** 仅展开时登记真实容器, 隐藏后由应用保留已创建的编辑器. */
function bindEditor(name: string, element: unknown): void {
    if (element instanceof HTMLElement) outlets.set(name, element)
    else if (outlets.has(name)) outlets.set(name, null)
}
const locations = useModelExportLocation(props)
const exporting = useModelTableExport(
    props,
    (table) => statistics.hasRows(table),
    () => locations.refresh(false),
)
const {
    t,
    selected,
    selectionBaselineId,
    format,
    includeLog,
    scope,
    rowLimit,
    validLimit,
    busy,
    selectedTables,
    exportAvailable,
    selectAll,
    selectTable,
    selectionUnavailable,
    exportTables,
} = exporting
const deletion = useModelTableDeletion(
    props,
    () => selectedTables.value.map((table) => table.name),
    () => selectionBaselineId.value,
    () => busy.value || statistics.busy.value || locations.busy.value || !!props.locked,
    (project) => emit("updated", project),
)
const statistics = useModelTableStatistics(
    props,
    (project) => emit("updated", project),
    () => exporting.busy.value || locations.busy.value || deletion.busy.value,
)
const actionsBusy = computed(() => editing.value || busy.value || locations.busy.value || deletion.busy.value)
const operationBusy = computed(() => actionsBusy.value || statistics.busy.value)
const statisticsStatus = computed(() => ({
    kind: statistics.readKind.value,
    message: statistics.operationMessage.value,
    needsRead: statistics.needsRead.value,
}))
defineExpose({ actionsBusy, statisticsStatus })
const locked = computed(() => operationBusy.value || !!props.locked)
const query = ref("")
const searchRevision = ref(0)
const visibleTables = computed(() => {
    const words = query.value.trim().toLowerCase().split(/\s+/u)
    return props.project.model.tables.filter((table) => words.every((word) => table.name.toLowerCase().includes(word)))
})
const visibleEligible = computed(() => visibleTables.value.filter((table) => !selectionUnavailable(table)).map((table) => table.name))
const visibleSelected = computed(() => visibleEligible.value.filter((name) => selected.value.includes(name)))
const allSelected = computed(() => visibleEligible.value.length > 0 && visibleSelected.value.length === visibleEligible.value.length)
const indeterminate = computed(() => visibleSelected.value.length > 0 && !allSelected.value)
const hiddenSelected = computed(() => selectedTables.value.length - visibleSelected.value.length)
// 同模型统计刷新保留查询, 切换真实目标后清空, 避免旧条件遮住新模型.
watch(
    () => [props.project.projectId, props.project.connection?.instanceId, props.project.connection?.modelId],
    (next, previous) => {
        if (next.some((value, index) => value !== previous[index])) {
            query.value = ""
            searchRevision.value++
        }
    },
)
let disposed = false
watch(
    operationBusy,
    (value) => {
        if (!disposed) emit("busy", value)
    },
    { flush: "sync", immediate: true },
)
onBeforeUnmount(() => {
    disposed = true
})
/** 所有界面动作再次检查共享锁, 不能通过合成事件绕过真实disabled. */
function perform(action: () => void | Promise<void>): void {
    if (!locked.value) void action()
}
/** 内部行号不参与可见字段数量, 保留名称相似的普通数据列. */
const fieldCount = (table: ModelTableExportProps["project"]["model"]["tables"][number]) => table.columns.filter((column) => column.kind !== "RowNumber").length
</script>
<template>
    <UiPanel class="model-tables-panel">
        <UiDialog
            v-if="deletion.showDependencies.value"
            prompt-icon="info"
            :model-value="true"
            :title="deletion.dependencyTitle.value"
            @update:model-value="deletion.closeDependencies"
        >
            <p>{{ deletion.dependencyMessage.value }}</p>
            <ul v-if="deletion.dependencyPaths.value.length" class="table-dependencies">
                <li v-for="(path, index) in deletion.dependencyPaths.value" :key="index">{{ path }}</li>
            </ul>
            <template #footer><el-button @click="deletion.closeDependencies">{{ t("app.closeLoss") }}</el-button></template>
        </UiDialog>
        <UiDisclosure>
            <template #summary>
                <h2>{{ t("model.tableCount", { count: project.model.tables.length }) }}</h2>
            </template>
            <div class="tables-actions">
                <el-button :disabled="locked" :class="{ 'operation-lock': locked }" @click="perform(statistics.refresh)">
                    <UiIcon name="refresh-cw" monochrome />{{ t("model.statisticsRefresh") }}
                </el-button>
            </div>
            <ModelTableExportToolbar
                v-model:format="format"
                v-model:include-log="includeLog"
                v-model:scope="scope"
                v-model:row-limit="rowLimit"
                :locked="locked"
                :busy="busy"
                :export-available="exportAvailable"
                :valid-limit="validLimit"
                :location="locations.location.value"
                :opening="locations.opening.value"
                @export="perform(exportTables)"
                @open-directory="perform(locations.open)"
            />
            <div class="table-search-toolbar">
                <UiSearchInput
                    v-model="query"
                    :reset-key="searchRevision"
                    clearable
                    :disabled="locked"
                    :aria-label="t('model.tableSearch')"
                    :placeholder="t('model.tableSearch')"
                />
                <span class="table-selection-count">{{ t("model.exportSelectedCount", { count: selectedTables.length }) }}</span>
                <el-button
                    v-if="deletion.writable.value"
                    class="table-delete-button"
                    type="danger"
                    text
                    :disabled="locked || !selectedTables.length"
                    :loading="deletion.busy.value"
                    :class="{ 'operation-lock': locked && selectedTables.length > 0 }"
                    @click="perform(deletion.deleteSelected)"
                >
                    <UiIcon name="trash-2" monochrome />{{ t("model.deleteSelectedTables") }}
                </el-button>
            </div>
            <p class="table-search-summary" role="status">
                {{
                    t("model.tableSearchSummary", {
                        visible: visibleTables.length,
                        total: project.model.tables.length,
                        selected: selectedTables.length,
                        hidden: hiddenSelected,
                    })
                }}
            </p>
            <div class="table-list-head">
                <el-checkbox
                    :model-value="allSelected"
                    :indeterminate="indeterminate"
                    :disabled="locked || !visibleEligible.length"
                    :aria-label="
                        t(query.trim() ? 'model.tableSelectVisible' : deletion.writable.value ? 'model.tableDeleteSelectAll' : 'model.exportSelectAll')
                    "
                    @update:model-value="!locked && selectAll(Boolean($event), visibleEligible)"
                />
                <div class="table-title">
                    <span>{{ t("model.tableName") }}</span><span>{{ t("model.rowCount") }}</span><span>{{ t("model.storageSize") }}</span
                    ><span>{{ t("model.fieldCount") }}</span>
                </div>
            </div>
            <div v-for="table in visibleTables" :key="table.name" class="model-table-entry">
                <el-checkbox
                    class="table-selection"
                    :model-value="selected.includes(table.name)"
                    :disabled="locked || !!selectionUnavailable(table)"
                    :aria-label="t('model.exportSelectTable', { table: table.name })"
                    :title="selectionUnavailable(table) ? t(selectionUnavailable(table)) : undefined"
                    @update:model-value="!locked && selectTable(table, Boolean($event))"
                />
                <el-collapse :model-value="expanded.has(table.name) ? [table.name] : []" @change="expandTable(table.name, $event)"
                    ><el-collapse-item :name="table.name">
                        <template #title
                            ><div class="table-title">
                                <span class="table-name"><UiSearchHighlight :text="table.name" :query="query" /></span
                                ><span :title="statistics.countKind(table.name) === 'query' ? t('model.queryRowCount') : undefined">{{
                                    statistics.rowCount(table.name)
                                }}</span
                                ><span>{{ statistics.size(table.name) }}</span><span>{{ fieldCount(table) }}</span>
                            </div></template
                        >
                        <ModelTableDetails
                            :table="table"
                            :limited="!!project.connection?.isLimited"
                            :row-count="statistics.rowCount(table.name)"
                            :storage-size="statistics.size(table.name)"
                            :count-kind="statistics.countKind(table.name)"
                        >
                            <div v-if="deletion.writable.value && expanded.has(table.name)" :ref="(el) => bindEditor(table.name, el)" class="table-editor" />
                        </ModelTableDetails> </el-collapse-item
                ></el-collapse>
            </div>
            <el-empty
                v-if="!visibleTables.length"
                :description="t(project.model.tables.length ? 'model.tableSearchEmpty' : 'model.exportNoTables')"
                :image-size="64"
            />
        </UiDisclosure>
    </UiPanel>
    <TableEditors
        v-if="localEditors"
        :table-editors="localEditors"
        :project="project"
        :bridge="bridge"
        active
        :locked="locked"
        @busy="editing = $event"
        @updated="emit('updated', $event)"
    />
    <ModelSecurityAndRelationships :model="project.model" :limited="project.connection?.isLimited" />
</template>
<style scoped lang="scss">
.table-editor {
    min-width: 0;
    // 表详情网格已提供底部留白, 不叠加独立面板的外边距.
    :deep(.copy-change) {
        margin-bottom: 0;
    }
}
.model-tables-panel {
    // 表头保留与折叠行一致的内边距、左边框和展开图标空间.
    --table-row-inline-padding: 16px;
    --table-row-border: 3px;
    --table-arrow-width: 16px;
    --table-arrow-gap: 12px;
}
.table-search-toolbar {
    display: flex;
    gap: 12px;
    align-items: center;
    flex-wrap: wrap;
    :deep(.el-input) {
        max-width: 420px;
    }
}
.table-selection-count {
    color: var(--el-text-color-regular);
    font-size: 13px;
}
.table-search-summary {
    color: var(--el-text-color-regular);
    font-size: 12px;
    margin: 12px 0;
}
.tables-actions {
    display: flex;
    flex-wrap: wrap;
    justify-content: flex-end;
    gap: 12px;
    align-items: center;
    margin-block: 16px;
    :deep(.el-button + .el-button) {
        margin-left: 0;
    }
}
.table-list-head,
.model-table-entry {
    display: grid;
    grid-template-columns: 28px minmax(0, 1fr);
    gap: 12px;
}
.table-list-head {
    align-items: center;
    color: var(--el-text-color-secondary);
    font-size: 12px;
    padding: 0 calc(var(--table-row-inline-padding) + var(--table-arrow-width) + var(--table-arrow-gap)) 8px 0;
    .table-title {
        margin-left: calc(var(--table-row-inline-padding) + var(--table-row-border));
        width: auto;
    }
}
.table-title {
    display: grid;
    grid-template-columns: minmax(0, 1fr) minmax(0, clamp(76px, 12%, 144px)) minmax(0, clamp(76px, 14%, 168px)) minmax(0, clamp(64px, 8%, 96px));
    width: 100%;
    align-items: center;
    gap: 12px;
    text-align: left;
    > span:not(:first-child) {
        text-align: right;
        font-variant-numeric: tabular-nums;
    }
}
.table-name {
    overflow-wrap: anywhere;
    font-weight: 600;
}
.model-table-entry {
    margin-bottom: 0;
    border-bottom: 1px solid var(--el-border-color-light);
    :deep(.el-collapse) {
        border: 0;
    }
    :deep(.el-collapse-item) {
        border-left: var(--table-row-border) solid transparent;
    }
    :deep(.el-collapse-item.is-active) {
        border-left-color: var(--el-color-primary);
    }
    :deep(.el-collapse-item__header) {
        min-height: 44px;
        height: auto;
        padding: 8px var(--table-row-inline-padding);
        border-bottom: 1px solid var(--el-border-color-light);
        line-height: 1.5;
    }
    :deep(.el-collapse-item__title) {
        flex: 1 1 0;
        min-width: 0;
    }
    :deep(.el-collapse-item__arrow) {
        flex: 0 0 var(--table-arrow-width);
        margin-left: var(--table-arrow-gap);
    }
    :deep(.el-collapse-item.is-active > .el-collapse-item__header) {
        background: var(--el-color-primary-light-9);
    }
    :deep(.el-collapse-item__wrap) {
        border-bottom: 0;
    }
    :deep(.el-collapse-item__content) {
        padding-bottom: 0;
    }
}
.table-dependencies {
    list-style: none;
    display: grid;
    gap: 8px;
    padding: 14px 16px;
    background: var(--canvas);
    border-radius: 6px;
    white-space: pre-wrap;
    overflow-wrap: anywhere;
    margin: 0;
}
.table-selection {
    align-self: start;
    margin-top: 6px;
}
</style>
