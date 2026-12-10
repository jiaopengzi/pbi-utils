<!--
 * FilePath    : pbi-utils\web\src\features\scaffold\CalendarFieldPicker.vue
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 共享日期字段平铺选择, 目录顺序编号及宿主目标锁定说明.
-->
<script setup lang="ts">
import UiSearchInput from "@/ui/UiSearchInput.vue"
import { computed, ref } from "vue"
import { useI18n } from "@/composables/i18n/useI18n"
import type { CalendarCapability, CalendarFieldDefinition, ScaffoldCalendarOptions } from "./contracts"
import {
    calendarColumnName,
    calendarColumnOutputName,
    calendarFieldDescription,
    calendarFields,
    effectiveFields,
    recommendedFields,
    selectedCalendarFields,
    simpleFields,
} from "./calendarFields"
const props = defineProps<{
    calendar: ScaffoldCalendarOptions
    disabled: boolean
    /** 仅临时操作锁保留可编辑控件外观, 业务关闭和必需字段不使用此样式. */
    operationLocked?: boolean
    fields?: CalendarFieldDefinition[]
    capability?: CalendarCapability
}>()
const emit = defineEmits<{ change: [fields: string[], numbered: boolean] }>()
const { t, locale, hostText } = useI18n()
const directory = computed(() => (props.fields?.length ? props.fields : calendarFields))
const search = ref("")
// 搜索只影响显示, 复选组仍持有完整选择, 不把隐藏选项误当成取消选择.
const matchingFields = computed(() => {
    const query = search.value.trim().toLocaleLowerCase()
    return directory.value.filter((field) =>
        [
            field.id,
            calendarColumnName(field.id, true),
            outputName(field.id),
            calendarFieldDescription(field.id, false),
            calendarFieldDescription(field.id, true),
        ].some((value) => value.toLocaleLowerCase().includes(query)),
    )
})
const groups = computed(() => [...new Set(directory.value.map((field) => field.group))])
const matchingGroups = computed(() => new Set(matchingFields.value.map((field) => field.group)))
const firstMatchingGroup = computed(() => groups.value.find((group) => matchingGroups.value.has(group)))
const locked = computed(() => [{ field: "Dates", reason: t("scaffold.dateKeyRequired") }, ...(props.capability?.lockedFields ?? [])])
const selected = computed(() => effectiveFields(selectedCalendarFields(props.calendar), locked.value))
const numbered = computed(() => props.calendar.numberedColumns === true)
const capabilityWarning = computed(() => {
    if (props.capability?.mode === "replace") return t("configuration.calendarReplaceWarning")
    const warning = props.capability?.warning
    return warning === "覆盖需要日期类型的 dates 列和单一 M 导入分区" ? t("scaffold.calendarReplacementUnavailable") : hostText(warning)
})
/** 宿主固定原因码使用共享字典, 其他诊断原文保留以免隐藏实际目标限制. */
function lockedReason(reason: string): string {
    return reason === "templateReference"
        ? t("scaffold.calendarTemplateReference")
        : reason === "existingReference"
          ? t("scaffold.calendarExistingReference")
          : reason
}
/** 展示宿主回读的实际列名, 更改编号后展示对应的标准名. */
function outputName(id: string): string {
    const capability = props.capability
    const retainNames = capability?.mode === "replace" || capability?.options?.numberedColumns === numbered.value
    const names =
        capability && capability.mode !== "new"
            ? capability.columns
                  .filter((column) => column.field === id)
                  .map((column) => (retainNames ? column.name : calendarColumnOutputName(id, column.name, numbered.value)))
            : undefined
    return names?.length ? names.join(" / ") : calendarColumnName(id, numbered.value)
}
/** 更新当前草稿字段, 禁用状态拒绝事件且保留必需列. */
function change(values: (string | number | boolean)[]): void {
    if (!props.disabled) emit("change", effectiveFields(values.map(String), locked.value), numbered.value)
}
/** 编号变更遵守真实禁用状态, 迟到组件事件不得改写关闭或只读草稿. */
function changeNumbering(value: string | number | boolean): void {
    if (!props.disabled) emit("change", selected.value, value === true)
}
</script>
<template>
    <div class="calendar-fields">
        <div class="scaffold-toolbar calendar-fields__toolbar">
            <h3>{{ t("scaffold.fieldSelection") }} <span aria-live="polite">{{ selected.length }} / {{ directory.length }}</span></h3>
            <el-button :disabled="disabled" :class="{ 'operation-lock': operationLocked }" @click="change(recommendedFields)">{{
                t("scaffold.recommendedFields")
            }}</el-button>
            <el-button :disabled="disabled" :class="{ 'operation-lock': operationLocked }" @click="change(simpleFields)">{{
                t("scaffold.simpleFields")
            }}</el-button>
            <el-button :disabled="disabled" :class="{ 'operation-lock': operationLocked }" @click="change(directory.map((field) => field.id))">{{
                t("scaffold.allFields")
            }}</el-button>
            <el-button :disabled="disabled" :class="{ 'operation-lock': operationLocked }" @click="change([])">{{ t("scaffold.clearFields") }}</el-button>
        </div>
        <UiSearchInput
            v-model="search"
            class="calendar-fields__search"
            :aria-label="t('scaffold.searchCalendarFields')"
            :placeholder="t('scaffold.searchCalendarFieldsHint')"
            :disabled="disabled"
            :class="{ 'operation-lock': operationLocked }"
            clearable
        />
        <el-checkbox :model-value="numbered" :disabled="disabled" :class="{ 'operation-lock': operationLocked }" @update:model-value="changeNumbering">
            {{ t("scaffold.numberColumns") }}
        </el-checkbox>
        <p v-if="capability?.mode === 'existing'" class="muted">{{ t("scaffold.existingCalendarColumns") }}</p>
        <p v-if="capabilityWarning" role="status" class="muted">{{ capabilityWarning }}</p>
        <p v-if="!matchingFields.length" role="status" class="muted">{{ t("scaffold.noCalendarFields") }}</p>
        <section
            v-for="group in groups"
            :key="group"
            v-show="matchingGroups.has(group)"
            class="calendar-fields__group"
            :class="{ 'calendar-fields__group--separated': group !== firstMatchingGroup }"
        >
            <h4>{{ t(`scaffold.fieldGroup${group}`) === `scaffold.fieldGroup${group}` ? group : t(`scaffold.fieldGroup${group}`) }}</h4>
            <el-checkbox-group :model-value="selected" :disabled="disabled" @update:model-value="change">
                <el-checkbox
                    v-for="field in directory.filter((item) => item.group === group)"
                    :key="field.id"
                    v-show="matchingFields.includes(field)"
                    :value="field.id"
                    :disabled="disabled || locked.some((item) => item.field === field.id)"
                    class="calendar-fields__choice"
                    :class="{ 'operation-lock': operationLocked && !locked.some((item) => item.field === field.id) }"
                >
                    <span class="calendar-fields__label"
                        ><strong>{{ calendarFieldDescription(field.id, locale === "en-us") }}</strong><span>{{ outputName(field.id) }}</span>
                        <span v-for="(item, index) in locked.filter((item) => item.field === field.id)" :key="index" class="calendar-fields__reason"
                            >{{ t("scaffold.fieldLocked") }}: {{ lockedReason(item.reason) }}</span
                        ></span
                    >
                </el-checkbox>
            </el-checkbox-group>
        </section>
    </div>
</template>
<style scoped lang="scss">
.calendar-fields__toolbar {
    flex-wrap: wrap;
    gap: 8px;
}
.calendar-fields__search {
    width: min(360px, 100%);
    display: block;
    margin-bottom: 8px;
}
.calendar-fields__group {
    margin-block: 16px;
}
.calendar-fields__group--separated {
    border-top: 1px solid var(--el-border-color-light);
    margin-top: 20px;
    padding-top: 16px;
}
.calendar-fields__group h4 {
    margin: 0 0 12px;
    font-size: 16px;
    font-weight: 700;
    line-height: 1.4;
}
.calendar-fields__group :deep(.el-checkbox-group) {
    display: grid;
    grid-template-columns: repeat(auto-fit, minmax(min(245px, 100%), 1fr));
    gap: 8px 16px;
}
.calendar-fields__choice {
    min-width: 0;
    height: auto;
    min-height: 54px;
    margin: 0;
    align-items: flex-start;
    white-space: normal;
}
.calendar-fields__choice :deep(.el-checkbox__input) {
    margin-top: 4px;
}
.calendar-fields__label {
    min-width: 0;
    display: flex;
    flex-direction: column;
    gap: 2px;
    overflow-wrap: anywhere;
}
.calendar-fields__label > span {
    font-size: 12px;
}
.calendar-fields__reason {
    color: var(--el-text-color-secondary);
}
</style>
