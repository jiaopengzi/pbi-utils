<!--
 * FilePath    : pbi-utils\web\src\features\scaffold\CalendarTableFields.vue
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 日期表基本字段及只读代码预览.
-->
<script setup lang="ts">
import { computed, onBeforeUnmount, watch } from "vue"
import ScaffoldField from "./ScaffoldField.vue"
import CalendarFieldPicker from "./CalendarFieldPicker.vue"
import CalendarCodePreview from "./CalendarCodePreview.vue"
import WorkdayOverrides from "./WorkdayOverrides.vue"
import { calendarDateColumn, calendarNeedsLunar, selectedCalendarFields } from "./calendarFields"
import { vNumberAccessibility } from "@/ui/numberAccessibility"
import { useI18n } from "@/composables/i18n/useI18n"
import type { BridgeClient } from "@/bridge/client"
import type { CalendarPreviewContext, ScaffoldCalendarOptions, ScaffoldPeriodOptions, TemplateDetails } from "./contracts"
/** 编辑日期表当前草稿, 保留新建时已绑定的时间智能日期键. */
const calendar = defineModel<ScaffoldCalendarOptions>("calendar", { required: true })
const periods = defineModel<ScaffoldPeriodOptions>("periods", { required: true })
const calendarEnabled = defineModel<boolean>("calendarEnabled", { required: true })
const props = withDefaults(
    defineProps<{
        disabled: boolean
        operationLocked?: boolean
        details?: TemplateDetails
        bridge?: BridgeClient
        previewContext?: CalendarPreviewContext
        previewInvalidationKey?: string
        independent?: boolean
        /** 默认显示新建可选开关, 模型动作模式传 false 隐藏, 不改变字段和预览的锁. */
        showEnableSwitch?: boolean
    }>(),
    { showEnableSwitch: true },
)
const emit = defineEmits<{ dialog: [value: boolean] }>()
const { t } = useI18n()
const capability = computed(() => props.details?.calendarCapabilities?.find((item) => item.tableName === calendar.value.tableName))
const lunar = computed(() => calendarNeedsLunar(selectedCalendarFields(calendar.value)))
onBeforeUnmount(() => {
    emit("dialog", false)
})
watch(
    () => calendarDateColumn(calendar.value, capability.value),
    (value, previous) => {
        if (!props.independent && periods.value.dateTable === calendar.value.tableName && periods.value.dateColumn === previous)
            periods.value.dateColumn = value
    },
)
/** 更新当前草稿的字段和编号, 关闭或禁用时拒绝迟到变更. */
function changeFields(fields: string[], numbered: boolean): void {
    if (props.disabled || !calendarEnabled.value) return
    calendar.value.fields = fields
    calendar.value.numberedColumns = numbered
}
</script>
<template>
    <label v-if="showEnableSwitch !== false" class="scaffold-switch"
        ><el-switch
            :model-value="calendarEnabled"
            @update:model-value="calendarEnabled = $event === true"
            :class="{ 'operation-lock': disabled }"
            :disabled="disabled"
            :aria-label="t('scaffold.calendarEnable')"
            data-optional
        />{{ t("scaffold.calendarEnable") }}</label
    >
    <p v-if="showEnableSwitch && !calendarEnabled" class="muted">{{ t("scaffold.skip") }}</p>
    <div v-show="!showEnableSwitch || calendarEnabled">
        <div class="scaffold-grid">
            <ScaffoldField field="tableName"
                >{{ t("scaffold.tableName")
                }}<el-input
                    v-model="calendar.tableName"
                    :placeholder="t('scaffold.calendarNamePlaceholder')"
                    :class="{ 'operation-lock': disabled && calendarEnabled }"
                    :disabled="disabled || !calendarEnabled"
            /></ScaffoldField>
            <ScaffoldField field="startYear"
                >{{ t("scaffold.startYear")
                }}<el-input-number
                    v-number-accessibility
                    :model-value="calendar.startYear"
                    :placeholder="t('scaffold.startYear')"
                    @update:model-value="calendar.startYear = $event ?? 0"
                    :min="lunar ? 2000 : 1900"
                    :max="lunar ? 2099 : 2100"
                    :class="{ 'operation-lock': disabled && calendarEnabled }"
                    :disabled="disabled || !calendarEnabled"
            /></ScaffoldField>
            <ScaffoldField field="endYear"
                >{{ t("scaffold.endYear")
                }}<el-input-number
                    v-number-accessibility
                    :model-value="calendar.endYear"
                    :placeholder="t('scaffold.endYear')"
                    @update:model-value="calendar.endYear = $event ?? 0"
                    :min="lunar ? 2000 : 1900"
                    :max="lunar ? 2099 : 2100"
                    :class="{ 'operation-lock': disabled && calendarEnabled }"
                    :disabled="disabled || !calendarEnabled"
            /></ScaffoldField>
        </div>
        <ScaffoldField field="fields" tag="div" error-first>
            <CalendarFieldPicker
                :calendar="calendar"
                :fields="details?.calendarFields"
                :capability="capability"
                :disabled="disabled || !calendarEnabled"
                :operation-locked="operationLocked && calendarEnabled"
                @change="changeFields"
            />
        </ScaffoldField>
        <p class="muted">{{ t("scaffold.workdayHint") }}</p>
        <ScaffoldField field="workdays" tag="div">
            <h3>{{ t("scaffold.weeklyWorkdays") }}</h3>
            <el-checkbox-group
                :model-value="calendar.workdays ?? [0, 1, 2, 3, 4]"
                :disabled="disabled || !calendarEnabled"
                :class="{ 'operation-lock': disabled && calendarEnabled }"
                @update:model-value="calendar.workdays = $event.map(Number)"
            >
                <el-checkbox-button v-for="day in 7" :key="day" :value="day - 1">{{ t(`scaffold.weekday${day - 1}`) }}</el-checkbox-button>
            </el-checkbox-group>
        </ScaffoldField>
        <WorkdayOverrides
            v-model:calendar="calendar"
            :disabled="disabled"
            :calendar-enabled="calendarEnabled"
            :bridge="bridge"
            @dialog="emit('dialog', $event)"
        />
        <CalendarCodePreview
            v-if="bridge"
            :bridge="bridge"
            :context="previewContext"
            :preview-invalidation-key="previewInvalidationKey"
            :calendar="calendar"
            :enabled="calendarEnabled"
            :disabled="disabled"
        />
    </div>
</template>
