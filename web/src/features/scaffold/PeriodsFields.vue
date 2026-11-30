<!--
 * FilePath    : pbi-utils\web\src\features\scaffold\PeriodsFields.vue
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 时间智能实际绑定、全局与分组选择.
-->
<script setup lang="ts">
import { computed } from "vue"
import UiSelectOptionLabel from "@/ui/UiSelectOptionLabel.vue"
import { generatedPeriodNameKeys, ownedPeriodIds, periodsByBase, samePeriodSelection, selectedBasePeriods } from "@/features/configuration/periodSelections"
import ScaffoldField from "./ScaffoldField.vue"
import { calendarColumnOutputName, calendarDateColumn, selectedCalendarFields } from "./calendarFields"
import { nameKey } from "./validationRules"
import { vNumberAccessibility } from "@/ui/numberAccessibility"
import { useI18n } from "@/composables/i18n/useI18n"
import type {
    ScaffoldCalendarOptions,
    ScaffoldPeriodMeasureInfo,
    ScaffoldPeriodOptions,
    ScaffoldPeriodTemplate,
    TemplateDetails,
    TemplateMeasureDefinition,
} from "./contracts"
/** 时间智能绑定仅从实际目录和启用配置生成选项, 分组选取保留其他组. */
const calendar = defineModel<ScaffoldCalendarOptions>("calendar", { required: true })
const periods = defineModel<ScaffoldPeriodOptions>("periods", { required: true })
const calendarEnabled = defineModel<boolean>("calendarEnabled", { required: true })
const periodsEnabled = defineModel<boolean>("periodsEnabled", { required: true })
const props = withDefaults(
    defineProps<{
        disabled: boolean
        definitions: ScaffoldPeriodTemplate[]
        details?: TemplateDetails
        periodMeasures?: readonly ScaffoldPeriodMeasureInfo[]
        measures: TemplateMeasureDefinition[]
        independent?: boolean
        /** 默认显示新建可选开关, 模型动作模式传 false 隐藏, 不改变字段的真实禁用条件. */
        showEnableSwitch?: boolean
    }>(),
    { showEnableSwitch: true },
)
const { t, locale } = useI18n()
/** 返回指定期间的本地化提示, 未知宿主定义使用原说明或标识. */
function periodMeaning(item: ScaffoldPeriodTemplate): string {
    const key = `scaffold.periodMeaning${item.id}`
    const translated = t(key)
    return translated === key ? item.description || item.id : translated.startsWith(item.id) ? translated : `${item.id}: ${translated}`
}
const capability = computed(() => props.details?.calendarCapabilities?.find((item) => item.tableName === calendar.value.tableName))
const groups = computed(() => [...new Set(props.definitions.map((item) => item.group))])
const tables = computed(() => props.details?.tables ?? [])
const dateTables = computed(() => [
    ...new Set([
        ...tables.value.filter((table) => table.columns.some((column) => /date/i.test(column.dataType))).map((table) => table.name),
        ...(!props.independent && calendarEnabled.value ? [calendar.value.tableName] : []),
    ]),
])
const dateColumns = computed(() => {
    const generated = !props.independent && periods.value.dateTable === calendar.value.tableName && calendarEnabled.value
    if (generated && capability.value?.mode !== "existing") return [calendarDateColumn(calendar.value, capability.value)]
    return [
        ...new Set([
            ...(tables.value
                .find((table) => table.name === periods.value.dateTable)
                ?.columns.filter((column) => /date/i.test(column.dataType))
                .flatMap((column) => {
                    const mapping = generated ? capability.value?.columns.find((item) => item.name === column.name) : undefined
                    if (!mapping) return [column.name]
                    return selectedCalendarFields(calendar.value).includes(mapping.field)
                        ? [calendarColumnOutputName(mapping.field, column.name, calendar.value.numberedColumns !== false)]
                        : []
                }) ?? []),
            ...(generated ? [calendarDateColumn(calendar.value, capability.value)] : []),
        ]),
    ]
})
const ownedByBase = computed(() => periodsByBase(props.periodMeasures ?? []))
const generatedNames = computed(() => generatedPeriodNameKeys(props.periodMeasures ?? []))
const baseMeasures = computed(() => {
    const options = [
        ...new Set([...tables.value.flatMap((table) => table.measures), ...props.measures.filter((item) => item.enabled).map((item) => item.name)]),
    ]
        .filter((name) => !generatedNames.value.has(nameKey(name)))
        .map((name) => ({ name, count: ownedByBase.value.get(nameKey(name))?.length ?? 0 }))
    // 把已有结果的基础度量列在开头, 两组内部维持原目录顺序.
    return props.independent ? options.toSorted((left, right) => Number(right.count > 0) - Number(left.count > 0)) : options
})
const periodSelectionAvailable = computed(() => periodsEnabled.value && (!props.independent || periods.value.baseMeasures.length > 0))
/** 仅接收合格基础度量值. 单选回显该基础度量的现有期间, 多选和零选清空草稿; 新建共享期间. */
function changeBaseMeasures(bases: string[]): void {
    if (props.disabled || !periodsEnabled.value || bases.some((name) => generatedNames.value.has(nameKey(name)))) return
    if (props.independent && !samePeriodSelection(periods.value.baseMeasures, bases))
        periods.value.templates = ownedPeriodIds(selectedBasePeriods(bases, ownedByBase.value))
    periods.value.baseMeasures = bases
}
/** 只在可编辑的期间区接收复选框变更, 锁定期间保留当前草稿. */
function changeTemplates(ids: unknown[]): void {
    if (props.disabled || !periodSelectionAvailable.value) return
    periods.value.templates = ids.map(String)
}

/** 按选中标记更新整个期间目录的显式选择, 表单禁用时保留草稿. */
function selectAll(selected: boolean): void {
    if (props.disabled || !periodSelectionAvailable.value) return
    periods.value.templates = selected ? [...new Set(props.definitions.map(({ id }) => id))] : []
}
/** 组选或清空只影响显式选择, 保留其他组. */
function selectGroup(group: string, selected: boolean): void {
    if (props.disabled || !periodSelectionAvailable.value) return
    const ids = props.definitions.filter((item) => item.group === group).map((item) => item.id)
    periods.value.templates = [...new Set([...periods.value.templates.filter((id) => !ids.includes(id)), ...(selected ? ids : [])])]
}
/** 从主机标签生成英文期间显示, 标识仍保持后端 ID. */
function groupLabel(group: string): string {
    return t(
        `scaffold.${({ Day: "dayGroup", Week: "weekGroup", Month: "monthGroup", Quarter: "quarterGroup", HalfYear: "halfGroup", Year: "yearGroup", 日: "dayGroup", "日/当前值": "dayGroup", 周: "weekGroup", 月: "monthGroup", 季度: "quarterGroup", 半年: "halfGroup", 年度: "yearGroup", 年: "yearGroup" } as Record<string, string>)[group] ?? "functions"}`,
    )
}
</script>
<template>
    <label v-if="showEnableSwitch !== false" class="scaffold-switch"
        ><el-switch
            :model-value="periodsEnabled"
            @update:model-value="periodsEnabled = $event === true"
            :class="{ 'operation-lock': disabled }"
            :disabled="disabled"
            :aria-label="t('scaffold.periodsEnable')"
            data-optional
        />{{ t("scaffold.periodsEnable") }}</label
    >
    <p v-if="showEnableSwitch && !periodsEnabled" class="muted">{{ t("scaffold.skip") }}</p>
    <div v-show="!showEnableSwitch || periodsEnabled">
        <div class="scaffold-grid scaffold-period-grid">
            <ScaffoldField field="periodDateTable"
                >{{ t("scaffold.dateTable")
                }}<el-select
                    v-model="periods.dateTable"
                    :placeholder="t('scaffold.dateRolePlaceholder')"
                    :class="{ 'operation-lock': disabled && periodsEnabled }"
                    :disabled="disabled || !periodsEnabled"
                    filterable
                    @change="periods.dateColumn = ''"
                    ><el-option v-for="name in dateTables" :key="name" :value="name"><UiSelectOptionLabel :text="name" /></el-option></el-select
            ></ScaffoldField>
            <ScaffoldField field="periodDateColumn"
                >{{ t("scaffold.dateColumn")
                }}<el-select
                    v-model="periods.dateColumn"
                    :placeholder="t('model.dateColumnRequired')"
                    :class="{ 'operation-lock': disabled && periodsEnabled }"
                    :disabled="disabled || !periodsEnabled"
                    filterable
                    ><el-option v-for="name in dateColumns" :key="name" :value="name"><UiSelectOptionLabel :text="name" /></el-option></el-select
            ></ScaffoldField>
            <ScaffoldField field="periodMeasureTable"
                >{{ t("scaffold.measureTable")
                }}<el-select
                    v-model="periods.measureTable"
                    :placeholder="t('model.outputRequired')"
                    :class="{ 'operation-lock': disabled && periodsEnabled }"
                    :disabled="disabled || !periodsEnabled"
                    filterable
                    ><el-option v-for="table in tables" :key="table.name" :value="table.name"><UiSelectOptionLabel :text="table.name" /></el-option></el-select
            ></ScaffoldField>
            <ScaffoldField field="periodFolder"
                >{{ t("scaffold.folder")
                }}<el-input
                    v-model="periods.folder"
                    :placeholder="t('model.folderPlaceholder')"
                    :class="{ 'operation-lock': disabled && periodsEnabled }"
                    :disabled="disabled || !periodsEnabled"
            /></ScaffoldField>
            <ScaffoldField field="periodNumberDigits"
                >{{ t("scaffold.numberDigits")
                }}<el-input-number
                    v-number-accessibility
                    :model-value="periods.numberDigits"
                    :placeholder="t('scaffold.numberDigits')"
                    @update:model-value="periods.numberDigits = $event ?? 0"
                    :min="0"
                    :max="8"
                    :class="{ 'operation-lock': disabled && periodsEnabled }"
                    :disabled="disabled || !periodsEnabled"
            /></ScaffoldField>
            <ScaffoldField field="periodPercentDigits"
                >{{ t("scaffold.percentDigits")
                }}<el-input-number
                    v-number-accessibility
                    :model-value="periods.percentDigits"
                    :placeholder="t('scaffold.percentDigits')"
                    @update:model-value="periods.percentDigits = $event ?? 0"
                    :min="0"
                    :max="8"
                    :class="{ 'operation-lock': disabled && periodsEnabled }"
                    :disabled="disabled || !periodsEnabled"
            /></ScaffoldField>
            <!-- 普通容器不把标题和留白的点击转发给第一个已选标签的移除按钮. -->
            <ScaffoldField field="periodBaseMeasures" tag="div" class="scaffold-period-bases">
                <span>{{ t("scaffold.baseMeasures") }}</span>
                <el-select
                    :model-value="periods.baseMeasures"
                    @update:model-value="changeBaseMeasures"
                    :aria-label="t('scaffold.baseMeasures')"
                    :placeholder="t('scaffold.baseMeasuresPlaceholder')"
                    :class="{ 'operation-lock': disabled && periodsEnabled }"
                    :disabled="disabled || !periodsEnabled"
                    multiple
                    filterable
                    fit-input-width
                    collapse-tags
                    collapse-tags-tooltip
                    :max-collapse-tags="4"
                    :tag-tooltip="{ popperStyle: { maxWidth: 'calc(100vw - 32px)', maxHeight: '40vh', overflowY: 'auto' } }"
                >
                    <template #label="{ label, value }">
                        <span class="scaffold-base-measure-selection">
                            <span :title="label">{{ label }}</span>
                            <span v-if="ownedByBase.has(nameKey(value))" class="scaffold-base-measure-count">
                                {{ t("scaffold.periodGeneratedCount", { count: ownedByBase.get(nameKey(value))?.length ?? 0 }) }}
                            </span>
                        </span>
                    </template>
                    <el-option v-for="{ name, count } in baseMeasures" :key="name" :label="name" :value="name">
                        <span class="scaffold-base-measure-option" :title="name">
                            <UiSelectOptionLabel :text="name" />
                            <el-tag v-if="count" size="small" type="info" effect="plain">
                                {{ t("scaffold.periodGeneratedCount", { count }) }}
                            </el-tag>
                        </span>
                    </el-option>
                </el-select></ScaffoldField
            >
        </div>
        <ScaffoldField field="periodTemplates" tag="div" error-first>
            <p v-if="independent && periods.baseMeasures.length !== 1" class="muted">
                {{ t(periods.baseMeasures.length === 0 ? "scaffold.periodSelectBaseHint" : "scaffold.periodMultipleBasesHint") }}
            </p>
            <p class="muted">{{ t("scaffold.periodExplanationHint") }}</p>
            <div class="scaffold-toolbar">
                <el-button
                    :class="{ 'operation-lock': disabled && periodSelectionAvailable }"
                    :disabled="disabled || !periodSelectionAvailable || !definitions.length"
                    @click="selectAll(true)"
                    >{{ t("scaffold.periodSelectAll") }}</el-button
                >
                <el-button
                    :class="{ 'operation-lock': disabled && periodSelectionAvailable }"
                    :disabled="disabled || !periodSelectionAvailable"
                    @click="selectAll(false)"
                    >{{ t("scaffold.periodClearAll") }}</el-button
                >
            </div>
            <section v-for="group in groups" :key="group" class="scaffold-period-group">
                <div class="scaffold-toolbar">
                    <h3>{{ groupLabel(group) }}</h3>
                    <el-button
                        :class="{ 'operation-lock': disabled && periodSelectionAvailable }"
                        :disabled="disabled || !periodSelectionAvailable"
                        @click="selectGroup(group, true)"
                        >{{ t("scaffold.selectGroup") }}</el-button
                    ><el-button
                        :class="{ 'operation-lock': disabled && periodSelectionAvailable }"
                        :disabled="disabled || !periodSelectionAvailable"
                        @click="selectGroup(group, false)"
                        >{{ t("scaffold.clearGroup") }}</el-button
                    >
                </div>
                <el-checkbox-group
                    :model-value="periods.templates"
                    @update:model-value="changeTemplates"
                    :class="{ 'operation-lock': disabled && periodSelectionAvailable }"
                    :disabled="disabled || !periodSelectionAvailable"
                >
                    <!-- 空触发按键保留复选框原生空格键行为. -->
                    <el-tooltip
                        v-for="item in definitions.filter((definition) => definition.group === group)"
                        :key="item.id"
                        :content="periodMeaning(item)"
                        :trigger="['hover', 'focus']"
                        :trigger-keys="[]"
                    >
                        <el-checkbox-button :value="item.id" :class="{ 'operation-lock': disabled && periodSelectionAvailable }">
                            {{ locale === "zh-cn" ? item.label : item.id }}
                        </el-checkbox-button>
                    </el-tooltip>
                </el-checkbox-group>
            </section>
        </ScaffoldField>
        <slot />
    </div>
</template>

<style scoped lang="scss">
.scaffold-period-grid {
    grid-template-columns: repeat(3, minmax(0, 1fr));
}
.scaffold-period-bases {
    grid-column: 1 / -1;
    display: grid;
    gap: 6px;
    min-width: 0;
}
.scaffold-base-measure-selection,
.scaffold-base-measure-option {
    display: flex;
    align-items: center;
    gap: 8px;

    > span:first-child {
        min-width: 0;
        overflow: hidden;
        text-overflow: ellipsis;
    }
}
.scaffold-base-measure-count {
    flex-shrink: 0;
    color: var(--el-text-color-secondary);
}
</style>
