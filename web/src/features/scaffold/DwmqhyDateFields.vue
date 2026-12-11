<!--
 * FilePath    : pbi-utils\web\src\features\scaffold\DwmqhyDateFields.vue
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : DWMQHY 的可搜索限定日期列选择.
-->
<script setup lang="ts">
import { computed } from "vue"
import { useI18n } from "@/composables/i18n/useI18n"
import UiSearchSelect from "@/ui/UiSearchSelect.vue"
import UiSelectOptionLabel from "@/ui/UiSelectOptionLabel.vue"
import ScaffoldField from "./ScaffoldField.vue"
import type { DwmqhyDate } from "./contracts"
import { resolveDwmqhyDate, type DwmqhyDateTable } from "./dwmqhyDate"

const props = defineProps<{ dates: readonly DwmqhyDateTable[]; row: number; disabled: boolean; unavailable: boolean }>()
const draft = defineModel<DwmqhyDate>()
const { t } = useI18n()
const binding = computed(() => resolveDwmqhyDate(props.dates, draft.value))
const options = computed(() =>
    props.dates.flatMap(({ name: table, columns }) =>
        columns.map((column) => ({
            value: dateValue(table, column),
            label: `${table}[${column.replaceAll("]", "]]")}]`,
            date: { table, column },
        })),
    ),
)
const selected = computed(() => {
    const { table, column } = binding.value
    return table && column ? dateValue(table, column) : ""
})

/** 编码表列身份, 让同名列和含分隔符的名称都能独立选择. */
function dateValue(table: string, column: string): string {
    return JSON.stringify([table, column])
}

/** 只采用当前目录的日期列, 一次更新原始表名和列名. */
function setDate(value: string): void {
    if (props.disabled) return
    const option = options.value.find((item) => item.value === value)
    if (option) draft.value = option.date
}
</script>

<template>
    <div class="dwmqhy-settings__group">
        <ScaffoldField field="dwmqhyDateColumn" :row="row" tag="div">
            <span>{{ t("scaffold.dateColumn") }}</span>
            <UiSearchSelect
                :model-value="selected"
                :aria-label="t('scaffold.dateColumn')"
                :placeholder="t('model.dateColumnRequired')"
                :disabled="disabled || !options.length"
                :class="{ 'operation-lock': disabled && options.length > 0 }"
                @update:model-value="setDate"
            >
                <el-option v-for="{ value, label } in options" :key="value" :value="value" :label="label">
                    <UiSelectOptionLabel :text="label" />
                </el-option>
            </UiSearchSelect>
        </ScaffoldField>
        <p v-if="!options.length" class="muted dwmqhy-settings__empty" role="status">
            {{ t(unavailable ? "scaffold.dwmqhyNoDatesInTemplate" : "scaffold.dwmqhyNoDates") }}
        </p>
    </div>
</template>
