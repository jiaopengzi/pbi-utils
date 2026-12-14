<!--
 * FilePath    : pbi-utils\web\src\features\scaffold\TemplateQueries.vue
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 新建及当前模型的辅助表选择、查询分组与计算组标记草稿, 以及对应的只读 M/TMDL 预览.
-->
<script setup lang="ts">
import { computed, onBeforeUnmount, provide, ref, useId, watch } from "vue"
import { useI18n } from "@/composables/i18n/useI18n"
import { useFeedback } from "@/composables/ui/useFeedback"
import UiDisclosure from "@/ui/UiDisclosure.vue"
import UiIcon from "@/ui/UiIcon.vue"
import CodeEditor from "../code/CodeEditor.vue"
import ScaffoldField from "./ScaffoldField.vue"
import type { CalculationGroupId, DwmqhyDate, DwmqhyMarkers, TemplateQueryDefinition } from "./contracts"
import { auxiliaryTableIssue } from "./validation"
import { validUnitMarker } from "./validationRules"
import {
    tooltipMeasures,
    defaultDwmqhyMarkers,
    defaultUnitMarker,
    dwmqhyMarkerProblem,
    dwmqhyPreview,
    unitPreview,
    validDwmqhyMarkers,
} from "./auxiliaryTables"
import { resolveDwmqhyDate, type DwmqhyDateTable } from "./dwmqhyDate"
import DwmqhySettings from "./DwmqhySettings.vue"
import CalculationGroupPrecedenceInput from "./CalculationGroupPrecedenceInput.vue"
import { scaffoldValidationKey } from "./validationContext"
import {
    bindCalculationGroupPrecedence,
    calculationGroupPrecedenceError,
    isCalculationGroupId,
    parseCalculationGroupPrecedence,
    resolveCalculationGroupPrecedences,
    type CalculationGroupPrecedenceDraft,
    type CalculationGroupPriorityTable,
} from "./calculationGroupPriorities"
import { issue as fieldIssue } from "./validationRules"

/** 目录只读, 各入口保存选择和分组及标记草稿; disabled 阻止选择、编辑、展开和复制. */
const props = withDefaults(
    defineProps<{
        queries: TemplateQueryDefinition[]
        disabled: boolean
        dwmqhyFolder?: string
        dwmqhyDates?: readonly DwmqhyDateTable[]
        dwmqhyUnavailable?: boolean
        calculationGroupTables?: readonly CalculationGroupPriorityTable[]
    }>(),
    { dwmqhyDates: () => [], calculationGroupTables: () => [] },
)
const selected = defineModel<string[]>({ required: true })
const groups = defineModel<Record<string, string>>("groups", { required: true })
const unitMarker = defineModel<string>("unitMarker", { default: defaultUnitMarker })
const dwmqhyMarkers = defineModel<DwmqhyMarkers>("dwmqhyMarkers", { default: () => ({ ...defaultDwmqhyMarkers }) })
const dwmqhyDate = defineModel<DwmqhyDate>("dwmqhyDate")
const calculationGroupPrecedences = defineModel<CalculationGroupPrecedenceDraft>("calculationGroupPrecedences", { default: () => ({}) })
const { t } = useI18n()
const { showFeedback } = useFeedback()
const previews = ref(new Set<string>())
const rejectedPrecedences = ref<Partial<Record<CalculationGroupId, boolean>>>({})
const prefix = useId()
let disposed = false
const availableQueries = computed(() => props.queries.filter(({ id }) => isAvailable(id)))
const activeSelection = computed(() => selected.value.filter(isAvailable))
const priorityPreviews = computed(() => ({ Unit: resolvePreviewPriorities("Unit"), DWMQHY: resolvePreviewPriorities("DWMQHY") }))

/** 未选择的计算组用本轮选集加自身预览, 与实际选择后分配的优先级一致. */
function resolvePreviewPriorities(id: CalculationGroupId) {
    return resolveCalculationGroupPrecedences(
        props.queries,
        activeSelection.value.includes(id) ? activeSelection.value : [...activeSelection.value, id],
        calculationGroupPrecedences.value,
        props.calculationGroupTables,
    )
}

/** 仅本计算组优先级错误使其预览失效; 同批冲突的两项均无法预览最终优先级. */
function previewPrecedence(id: CalculationGroupId): number | undefined {
    const resolution = priorityPreviews.value[id]
    if (resolution.issues.some((item) => item.group === id || (item.kind === "collision" && item.owner === id))) return undefined
    return resolution.effective[id]
}

/** 新建工程缺少日期列时保留 DWMQHY 的草稿, 该项不参与当前选择. */
function isAvailable(id: string): boolean {
    return id !== "DWMQHY" || !props.dwmqhyUnavailable
}

// 与页面基础校验共用首个已选项错误, ScaffoldField 立即关联真实输入, 未选错误只保留草稿.
const issue = computed(() =>
    auxiliaryTableIssue({
        templateQueries: activeSelection.value,
        templateQueryGroups: groups.value,
        unitMarker: unitMarker.value,
        dwmqhyMarkers: dwmqhyMarkers.value,
        dwmqhyFolder: props.dwmqhyFolder,
        dwmqhyDate: dwmqhyDate.value,
        dwmqhyDates: props.dwmqhyDates,
        calculationGroupPrecedences: calculationGroupPrecedences.value,
        calculationGroupTables: props.calculationGroupTables,
        templateQueryDefinitions: props.queries,
    }),
)
provide(scaffoldValidationKey, issue)
const expanded = ref(false)
const selectedCount = computed(() => availableQueries.value.filter((query) => selected.value.includes(query.id)).length)
const allSelected = computed(() => availableQueries.value.length > 0 && selectedCount.value === availableQueries.value.length)
const unitCode = computed(() => {
    const query = props.queries.find((item) => item.id === "Unit")
    const precedence = previewPrecedence("Unit")
    return query && precedence !== undefined && validUnitMarker(unitMarker.value)
        ? unitPreview(bindCalculationGroupPrecedence(query.expression, precedence), unitMarker.value)
        : undefined
})
const dwmqhyCode = computed(() => {
    const query = props.queries.find((item) => item.id === "DWMQHY")
    const date = resolveDwmqhyDate(props.dwmqhyDates, dwmqhyDate.value)
    const precedence = previewPrecedence("DWMQHY")
    return query && precedence !== undefined && date.table && date.column && validDwmqhyMarkers(dwmqhyMarkers.value)
        ? dwmqhyPreview(bindCalculationGroupPrecedence(query.expression, precedence), dwmqhyMarkers.value, date)
        : undefined
})

/** 返回与复制相同的只读代码, 计算组标记无效时清除旧预览. */
function previewCode(query: TemplateQueryDefinition): string | undefined {
    if (!isAvailable(query.id)) return undefined
    if (query.id === "Unit") return unitCode.value
    return query.id === "DWMQHY" ? dwmqhyCode.value : query.expression
}

/** 两个入口共用名称标记输入. 仅更新对应组的原始值, 锁定或缺少日期时拒绝迟到事件. */
function setMeasureMarker(id: string, value: string): void {
    if (props.disabled || !isAvailable(id)) return
    if (id === "Unit") unitMarker.value = value
    else if (id === "DWMQHY") dwmqhyMarkers.value = { ...dwmqhyMarkers.value, period: value }
}

/** 空值或未完成的符号输入保留原文; 没有草稿时显示本次实际有效优先级. */
function precedenceText(id: string): string {
    if (!isCalculationGroupId(id)) return ""
    return calculationGroupPrecedences.value[id] ?? String(priorityPreviews.value[id].effective[id] ?? "")
}

/** 对已编辑的字段立即提示完整整数约束, 未选组的错误不阻挡提交其他辅助项. */
function precedenceProblem(id: string, row: number) {
    if (!isAvailable(id) || !isCalculationGroupId(id)) return undefined
    const raw = calculationGroupPrecedences.value[id]
    const message = raw === undefined ? undefined : calculationGroupPrecedenceError(raw)
    return message ? fieldIssue("template", "calculationGroupPrecedence", message, row) : undefined
}

/** 在合法原值保留时提示本次编辑已拒绝, 并沿用范围错误的字段提示处理未完成文本. */
function reportRejectedPrecedence(id: string): void {
    if (isCalculationGroupId(id) && parseCalculationGroupPrecedence(precedenceText(id)) !== undefined) rejectedPrecedences.value[id] = true
}

/** 保存原始文本, 未选项的优先级草稿只供预览; 锁定或不可用时拒绝迟到事件. */
function setPrecedence(id: string, value: string): void {
    if (!props.disabled && isAvailable(id) && isCalculationGroupId(id)) {
        rejectedPrecedences.value[id] = false
        calculationGroupPrecedences.value = { ...calculationGroupPrecedences.value, [id]: value }
    }
}

/** 全选当前可用项, 保留暂时禁用项已有的选择意图. 清除时取消全部选择. */
function selectAll(enabled: boolean): void {
    if (props.disabled || availableQueries.value.length === 0) return
    selected.value = enabled ? props.queries.filter(({ id }) => isAvailable(id) || selected.value.includes(id)).map(({ id }) => id) : []
}

/** 按目录类型选择只读预览与复制的代码语言, 计算组显示 TMDL. */
function language(query: TemplateQueryDefinition): "TMDL" | "M" {
    return query.kind === "calculationGroup" ? "TMDL" : "M"
}

// 折叠仅影响展示, 校验问题出现时先展开, 让原字段关联与父级聚焦保持可达.
watch(
    issue,
    (value) => {
        if (value) expanded.value = true
    },
    { immediate: true, flush: "sync" },
)
/** 操作锁期间保持原状, 有校验问题时保持内容展开以支持工具栏定位; 无问题时原生键盘和鼠标切换均可用. */
function toggleDetails(event: Event): void {
    if (props.disabled) return
    const details = event.target as HTMLDetailsElement
    if (issue.value) details.open = true
    expanded.value = details.open
}

/** 按目录顺序生成显式选择快照, 忽略在途或未知 ID, 不接收代码文本. */
function select(id: string, enabled: boolean): void {
    if (props.disabled || !isAvailable(id) || !props.queries.some((query) => query.id === id)) return
    const ids = new Set(selected.value)
    if (enabled) ids.add(id)
    else ids.delete(id)
    selected.value = props.queries.filter((query) => ids.has(query.id)).map((query) => query.id)
}

/** 保存当前查询的原始分组覆盖, 包括显式空串; 锁定或未知ID不发更新, 不改变选择及目录原文. */
function setGroup(id: string, value: string): void {
    if (props.disabled || !props.queries.some((query) => query.id === id && query.kind !== "calculationGroup")) return
    groups.value = { ...groups.value, [id]: value }
}

/** 独立切换已知查询的只读预览, 默认全部折叠, 操作锁期间保留各项展开状态. */
function togglePreview(id: string): void {
    if (props.disabled || !isAvailable(id) || !props.queries.some((query) => query.id === id)) return
    if (previews.value.has(id)) previews.value.delete(id)
    else previews.value.add(id)
}

/** 复制当前预览的完整代码, 失败保留可手动选择的编辑器, 卸载后的迟到结果不弹出消息. */
async function copy(query: TemplateQueryDefinition): Promise<void> {
    if (props.disabled || disposed || !props.queries.includes(query)) return
    try {
        const code = previewCode(query)
        if (code === undefined) return
        await navigator.clipboard.writeText(code)
        if (!disposed) showFeedback({ message: t("model.copied") })
    } catch {
        if (!disposed) showFeedback({ message: t("model.copyFailed"), type: "error" })
    }
}

onBeforeUnmount(() => {
    disposed = true
})
</script>

<template>
    <UiDisclosure
        class="template-queries"
        :open="expanded"
        :summary-id="`${prefix}-title`"
        @toggle="toggleDetails"
        @summary-click="(disabled || !!issue) && $event.preventDefault()"
    >
        <template #summary>
            {{ t("scaffold.queryTitle") }}
            <span class="muted">{{ t("scaffold.helperSelection", { count: selectedCount }) }}</span>
            <slot name="review-status" />
            <span v-if="issue" class="template-query-issue">{{ t("scaffold.helperFixErrors") }}</span>
        </template>
        <p class="muted">{{ t("scaffold.queryHint") }}</p>
        <slot name="hint" />
        <div class="template-query-toolbar">
            <el-checkbox
                data-template-select-all
                :model-value="allSelected"
                :indeterminate="selectedCount > 0 && !allSelected"
                :disabled="disabled || !availableQueries.length"
                :class="{ 'operation-lock': disabled && availableQueries.length > 0 }"
                @update:model-value="selectAll($event === true)"
                >{{ t("scaffold.querySelectAll") }}</el-checkbox
            >
            <slot name="actions" />
        </div>
        <article v-for="(query, index) in queries" :key="query.id" class="template-query">
            <div class="template-query-toolbar" :class="{ 'calculation-toolbar': isCalculationGroupId(query.id) }">
                <el-checkbox
                    :data-template-query="query.id"
                    :model-value="activeSelection.includes(query.id)"
                    :disabled="disabled || !isAvailable(query.id)"
                    :class="{ 'operation-lock': disabled && isAvailable(query.id) }"
                    @update:model-value="select(query.id, $event === true)"
                    >{{ query.id }}</el-checkbox
                >
                <ScaffoldField
                    v-if="query.kind !== 'calculationGroup'"
                    class="template-query-group"
                    :data-template-group="query.id"
                    field="templateQueryGroups"
                    :row="index + 1"
                    tag="div"
                >
                    <label :id="`${prefix}-${query.id}-group-label`" :for="`${prefix}-${query.id}-group`">{{ t("scaffold.queryGroup") }}</label>
                    <el-input
                        :id="`${prefix}-${query.id}-group`"
                        :aria-labelledby="`${prefix}-${query.id}-group-label`"
                        :model-value="groups[query.id] ?? query.queryGroup"
                        :placeholder="t('scaffold.queryGroupPlaceholder')"
                        :disabled="disabled"
                        :class="{ 'operation-lock': disabled }"
                        maxlength="200"
                        @update:model-value="setGroup(query.id, $event)"
                    />
                </ScaffoldField>
                <template v-else-if="isCalculationGroupId(query.id)">
                    <span class="muted template-query-summary">{{ t(query.id === "Unit" ? "scaffold.unitSummary" : "scaffold.queryDWMQHY") }}</span>
                    <ScaffoldField
                        class="template-query-group calculation-marker"
                        :field="query.id === 'Unit' ? 'unitMarker' : 'dwmqhyPeriodMarker'"
                        :row="index + 1"
                        :problem="
                            query.id === 'DWMQHY'
                                ? dwmqhyMarkerProblem(dwmqhyMarkers, 'dwmqhyPeriodMarker', index + 1, activeSelection.includes(query.id))
                                : undefined
                        "
                        tag="div"
                    >
                        <label :for="prefix + '-' + query.id + '-marker'">{{
                            t(query.id === "Unit" ? "scaffold.unitMarker" : "scaffold.dwmqhyPeriodMarker")
                        }}</label>
                        <el-input
                            :id="prefix + '-' + query.id + '-marker'"
                            :model-value="query.id === 'Unit' ? unitMarker : dwmqhyMarkers.period"
                            :aria-label="query.id + ' ' + t('scaffold.unitMarker')"
                            :placeholder="t('scaffold.measureMarkerPlaceholder')"
                            :disabled="disabled || !isAvailable(query.id)"
                            :class="{ 'operation-lock': disabled && isAvailable(query.id) }"
                            @update:model-value="setMeasureMarker(query.id, $event)"
                        />
                    </ScaffoldField>
                </template>
                <span v-if="!isCalculationGroupId(query.id)" class="template-query-spacer" />
                <ScaffoldField
                    v-if="query.kind === 'calculationGroup' && isCalculationGroupId(query.id)"
                    class="template-query-precedence"
                    :data-calculation-precedence="query.id"
                    field="calculationGroupPrecedence"
                    :row="index + 1"
                    :problem="precedenceProblem(query.id, index + 1)"
                    tag="div"
                >
                    <label :for="`${prefix}-${query.id}-precedence`">{{ t("scaffold.calculationGroupPrecedence") }}</label>
                    <CalculationGroupPrecedenceInput
                        :id="`${prefix}-${query.id}-precedence`"
                        :aria-label="t('scaffold.calculationGroupPrecedenceFor', { name: query.id })"
                        :aria-describedby="rejectedPrecedences[query.id] && isAvailable(query.id) ? `${prefix}-${query.id}-precedence-hint` : undefined"
                        :model-value="precedenceText(query.id)"
                        :disabled="disabled || !isAvailable(query.id)"
                        :class="{ 'operation-lock': disabled && isAvailable(query.id) }"
                        @update:model-value="setPrecedence(query.id, $event)"
                        @rejected-edit="reportRejectedPrecedence(query.id)"
                    />
                    <span
                        v-if="rejectedPrecedences[query.id] && isAvailable(query.id)"
                        :id="`${prefix}-${query.id}-precedence-hint`"
                        class="template-query-precedence-hint"
                        role="status"
                    >
                        {{ t("scaffold.calculationGroupPrecedenceRejected") }}
                    </span>
                </ScaffoldField>
                <el-button
                    :disabled="disabled || previewCode(query) === undefined"
                    :class="{ 'operation-lock': disabled && isAvailable(query.id) }"
                    :aria-label="t('scaffold.queryPreview', { name: query.id, language: language(query) })"
                    :aria-expanded="previews.has(query.id) && previewCode(query) !== undefined"
                    :aria-controls="`${prefix}-${query.id}`"
                    @click="togglePreview(query.id)"
                    >{{ query.kind === "calculationGroup" ? "TMDL" : t("scaffold.queryCode") }}</el-button
                >
                <el-button
                    :data-template-copy="query.id"
                    :disabled="disabled || previewCode(query) === undefined"
                    :class="{ 'operation-lock': disabled && isAvailable(query.id) }"
                    :aria-label="t('scaffold.queryCopy', { name: query.id, language: language(query) })"
                    @click="copy(query)"
                    ><UiIcon name="copy" monochrome />{{ t("model.copy") }}</el-button
                >
            </div>
            <slot v-if="isCalculationGroupId(query.id)" name="bases" :group="query.id" :selected="activeSelection.includes(query.id)" />
            <slot v-if="isCalculationGroupId(query.id) && activeSelection.includes(query.id)" name="marker-review" :group="query.id" />
            <DwmqhySettings
                v-if="query.id === 'DWMQHY'"
                v-model:date="dwmqhyDate"
                v-model:markers="dwmqhyMarkers"
                :selected="activeSelection.includes(query.id)"
                :dates="dwmqhyDates"
                :row="index + 1"
                :disabled="disabled"
                :unavailable="dwmqhyUnavailable === true"
            >
                <slot name="tooltips" :row="index + 1">
                    <p class="muted template-tooltip-list">{{ t("scaffold.tooltipMeasures") }} · DWMQHY · {{ tooltipMeasures.join("、") }}</p>
                </slot>
            </DwmqhySettings>
            <p v-else class="muted">{{ t(`scaffold.query${query.id}`) }}</p>
            <div :id="`${prefix}-${query.id}`" v-show="previews.has(query.id)">
                <CodeEditor
                    v-if="previews.has(query.id) && previewCode(query) !== undefined"
                    :model-value="previewCode(query)!"
                    :language="language(query).toLowerCase()"
                    :label="t('scaffold.queryPreview', { name: query.id, language: language(query) })"
                    readonly
                    :disabled="disabled"
                    :rows="10"
                />
            </div>
        </article>
    </UiDisclosure>
</template>

<style scoped lang="scss">
.template-queries {
    margin-top: 24px;
    > :deep(summary) {
        padding-block: 10px;
        span {
            margin-left: 12px;
            font-weight: 400;
        }
    }
}
.template-query-issue {
    color: var(--el-color-danger);
}
.template-query {
    --calculation-label-width: 100px;
    min-width: 0;
    padding-block: 12px;
    border-top: 1px solid var(--el-border-color-lighter);
    p {
        margin-block: 4px 12px;
    }
}
.template-query-toolbar {
    display: flex;
    align-items: center;
    flex-wrap: wrap;
    gap: 12px;
    min-width: 0;
    .el-checkbox {
        margin-right: 0;
    }
    .el-button + .el-button {
        margin-left: 0;
    }
}
.template-query-spacer {
    flex: 1;
}
.template-query-precedence {
    display: grid;
    grid-template-columns: auto 6.5rem;
    align-items: center;
    gap: 8px;
    min-width: 0;
    :deep(.el-input-number) {
        width: 100%;
    }
    :deep(.scaffold-field__error) {
        grid-column: 1 / -1;
    }
}
.template-query-precedence-hint {
    grid-column: 1 / -1;
    color: var(--el-color-danger);
    font-size: var(--el-font-size-small);
}
.template-query-group {
    display: grid;
    grid-template-columns: auto minmax(0, 1fr);
    align-items: center;
    gap: 8px;
    width: min(280px, 100%);
    .el-input {
        min-width: 0;
    }
    :deep(.scaffold-field__error) {
        grid-column: 1 / -1;
    }
}
.calculation-toolbar {
    .el-checkbox {
        flex: 0 0 var(--calculation-label-width);
    }
    .template-query-summary {
        flex: 1;
        font-size: var(--el-font-size-small);
    }
    .calculation-marker {
        width: auto;
        grid-template-columns: auto minmax(0, 208px);
        margin-right: 12px;
    }
}
.template-query .template-tooltip-list {
    grid-column: 1 / -1;
    margin: 0;
}
</style>
