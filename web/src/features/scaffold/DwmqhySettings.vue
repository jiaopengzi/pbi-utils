<!--
 * FilePath    : pbi-utils\web\src\features\scaffold\DwmqhySettings.vue
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 同排显示 DWMQHY 的日期列和度量值标记.
-->
<script setup lang="ts">
import { computed, useId } from "vue"
import { useI18n } from "@/composables/i18n/useI18n"
import { conflictingDwmqhyMarkers, dwmqhyMarkerFields } from "./auxiliaryTables"
import { issue } from "./validationRules"
import type { DwmqhyDate, DwmqhyMarkers } from "./contracts"
import DwmqhyDateFields from "./DwmqhyDateFields.vue"
import type { DwmqhyDateTable } from "./dwmqhyDate"
import ScaffoldField from "./ScaffoldField.vue"

const props = defineProps<{ dates: readonly DwmqhyDateTable[]; row: number; selected: boolean; disabled: boolean; unavailable: boolean }>()
const date = defineModel<DwmqhyDate>("date")
const markers = defineModel<DwmqhyMarkers>("markers", { required: true })
const { t } = useI18n()
const prefix = useId()
// 表单只将焦点移至首个错误, 同时为每个冲突输入关联本行的提示.
const conflicts = computed(() => (props.selected ? conflictingDwmqhyMarkers(markers.value) : []))

/** 返回当前标记的冲突提示. 未选中或无冲突时保留单字段校验. */
function markerProblem(field: (typeof dwmqhyMarkerFields)[number]["field"]) {
    return conflicts.value.some((item) => item.field === field) ? issue("template", field, "DwmqhyMarkerConflict", props.row) : undefined
}

/** 保留标记原文, 禁用时忽略由旧界面迟到的编辑事件. */
function setMarker(key: keyof DwmqhyMarkers, value: string): void {
    if (!props.disabled && !props.unavailable) markers.value = { ...markers.value, [key]: value }
}
</script>

<template>
    <div class="dwmqhy-settings">
        <div class="dwmqhy-settings__fields">
            <DwmqhyDateFields v-model="date" :dates="dates" :row="row" :disabled="disabled || unavailable" :unavailable="unavailable" />
            <div class="dwmqhy-settings__group dwmqhy-settings__markers" role="group" :aria-label="t('scaffold.dwmqhyMarkersTitle')">
                <ScaffoldField v-for="{ key, field } in dwmqhyMarkerFields" :key="key" :field="field" :row="row" :problem="markerProblem(field)" tag="div">
                    <label :for="`${prefix}-${field}`">{{ t(`scaffold.${field}`) }}</label>
                    <el-input
                        :id="`${prefix}-${field}`"
                        :model-value="markers[key]"
                        :placeholder="t('scaffold.measureMarkerPlaceholder')"
                        :disabled="disabled || unavailable"
                        :class="{ 'operation-lock': disabled && !unavailable }"
                        @update:model-value="setMarker(key, $event)"
                    />
                </ScaffoldField>
            </div>
        </div>
    </div>
</template>

<style scoped lang="scss">
.dwmqhy-settings {
    min-inline-size: 0;
    padding: 12px 14px;
    margin-block: 10px 12px;
    overflow-x: auto;
    background: var(--el-fill-color-extra-light);
    border: 1px solid var(--el-border-color-lighter);
    border-radius: var(--el-border-radius-base);

    :deep(.dwmqhy-settings__group) {
        display: grid;
        grid-template-columns: subgrid;
        align-content: start;
        row-gap: 8px;
        min-inline-size: 0;
    }

    .dwmqhy-settings__fields {
        display: grid;
        grid-template-columns: minmax(0, 1.5fr) repeat(3, minmax(0, 1fr));
        align-items: start;
        gap: 12px;
        min-inline-size: 34rem;
    }

    :deep(.dwmqhy-settings__group > .scaffold-field) {
        display: grid;
        align-content: start;
        gap: 4px;
        min-width: 0;
    }

    :deep(.dwmqhy-settings__group > .scaffold-field > :is(label, span:first-child)) {
        font-size: var(--el-font-size-small);
        line-height: 1.5;
        color: var(--el-text-color-regular);
    }

    :deep(.dwmqhy-settings__empty) {
        grid-column: 1 / -1;
        margin: 0;
    }
}

.dwmqhy-settings__markers {
    grid-column: span 3;
}
</style>
