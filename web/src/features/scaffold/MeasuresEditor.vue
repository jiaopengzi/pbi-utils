<!--
 * FilePath    : pbi-utils\web\src\features\scaffold\MeasuresEditor.vue
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 编辑模板度量值及其文本或 DAX 类型, 长值复用专业编辑器.
-->
<script setup lang="ts">
import { ref, shallowRef, watch } from "vue"
import { useI18n } from "@/composables/i18n/useI18n"
import { useConnectionDraft } from "@/composables/app/useConnectionDrafts"
import type { BridgeClient } from "@/bridge/client"
import type { Methods } from "@/bridge/methods"
import ThemeColorsDialog from "./ThemeColorsDialog.vue"
import MeasureTextCell from "./MeasureTextCell.vue"
import MeasureRowDialog from "./MeasureRowDialog.vue"
import { measureCategoryIssue, type MeasureTextField } from "./validationSections"
import UiIcon from "@/ui/UiIcon.vue"
import MeasureFormField from "./MeasureFormField.vue"
import MeasureValueTypeSwitch from "./MeasureValueTypeSwitch.vue"
import type { TemplateMeasureDefinition } from "./contracts"
import { templateMeasureCategories } from "./dataCategories"
const model = defineModel<TemplateMeasureDefinition[]>({ required: true })
const props = defineProps<{
    bridge: BridgeClient
    context?: Extract<Methods["configuration.themeColors"]["params"], { kind: "model" }>
    active?: boolean
    disabled: boolean
    operationLocked?: boolean
}>()
const emit = defineEmits<{ dialog: [value: boolean] }>()
const { t } = useI18n()
const target = shallowRef<TemplateMeasureDefinition>()
const editing = ref<TemplateMeasureDefinition & { isExpression: boolean }>()
useConnectionDraft("templateMeasure", () =>
    editing.value && target.value && JSON.stringify(editing.value) !== JSON.stringify({ ...target.value, isExpression: target.value.isExpression === true })
        ? editing.value
        : undefined,
)
const field = ref<MeasureTextField>("value")
const rowKeys = new WeakMap<TemplateMeasureDefinition, symbol>()
const themeOpen = ref(false)
watch([editing, themeOpen], ([row, theme]) => emit("dialog", !!row || theme), { flush: "sync" })
// 切换目标、来源或离开本页时, 关闭旧预览并丢弃在途结果.
watch([model, () => props.active, () => JSON.stringify(props.context)], () => {
    themeOpen.value = false
})
watch(
    () => target.value && model.value.includes(target.value),
    (present) => {
        if (present === false) close()
    },
)
/** 为行对象提供稳定的渲染键, 改名或删除前一行时保留本行输入框、选区及撤销记录. */
function rowKey(item: TemplateMeasureDefinition): symbol {
    let key = rowKeys.get(item)
    if (!key) {
        key = Symbol()
        rowKeys.set(item, key)
    }
    return key
}
/** 新增文本类型的记录, 不默认覆盖现有记录. */
function add(): void {
    model.value.push({ name: "", value: "", isExpression: false, dataCategory: "Uncategorized", enabled: true, description: "", displayFolder: "" })
}
/** 为操作列或 F2 选中的行创建独立草稿, 默认聚焦度量值正文. */
function edit(item: TemplateMeasureDefinition, selected: MeasureTextField = "value"): void {
    if (props.disabled) return
    target.value = item
    field.value = selected
    editing.value = { ...item, isExpression: item.isExpression === true }
}
/** 放弃弹窗草稿并释放行引用, 行内已输入的原文保留. */
function close(): void {
    editing.value = undefined
    target.value = undefined
}
/** 回填经面板校验的可编辑字段, 锁定或行已替换时禁止写入. */
function save(): void {
    if (!editing.value || props.disabled || !target.value || !model.value.includes(target.value)) return
    const { value, isExpression, dataCategory, description, displayFolder, enabled } = editing.value
    Object.assign(target.value, { value, isExpression, dataCategory, description, displayFolder, enabled })
    close()
}
</script>
<template>
    <el-form class="measure-form" :model="{ rows: model, measures: model.length }" :aria-label="t('scaffold.measures')" status-icon @submit.prevent.stop>
        <div class="scaffold-table-scroll">
            <table class="scaffold-measures scaffold-records scaffold-table">
                <thead>
                    <tr>
                        <th
                            v-for="field in ['name', 'valueKind', 'value', 'dataCategory', 'folder', 'description', 'enabled', 'actions']"
                            :key="field"
                            scope="col"
                        >
                            {{ t(`scaffold.${field}`) }}
                        </th>
                    </tr>
                </thead>
                <tbody>
                    <tr v-for="(item, index) in model" :key="rowKey(item)">
                        <MeasureFormField field="name" :row="index + 1" :data-label="t('scaffold.name')">
                            <el-input
                                v-model="item.name"
                                :placeholder="t('model.measureNamePlaceholder')"
                                :class="{ 'operation-lock': operationLocked }"
                                :disabled="disabled"
                                :aria-label="`${t('scaffold.name')} ${index + 1}`"
                                maxlength="200"
                            />
                        </MeasureFormField>
                        <td :data-label="t('scaffold.valueKind')">
                            <el-form-item :prop="`rows.${index}.isExpression`">
                                <MeasureValueTypeSwitch
                                    :model-value="item.isExpression === true"
                                    :disabled="disabled"
                                    :class="{ 'operation-lock': operationLocked }"
                                    :label="`${t('scaffold.daxFormula')} ${index + 1}`"
                                    @update:model-value="item.isExpression = $event"
                            /></el-form-item>
                        </td>
                        <MeasureTextCell
                            field="value"
                            v-model="item.value"
                            :row="index + 1"
                            :is-expression="item.isExpression"
                            :disabled="disabled"
                            :operation-locked="operationLocked"
                            @expand="edit(item, 'value')"
                        />
                        <MeasureFormField
                            field="dataCategory"
                            :row="index + 1"
                            :problem="measureCategoryIssue(item.dataCategory, index + 1)"
                            :data-label="t('scaffold.dataCategory')"
                        >
                            <el-select
                                v-model="item.dataCategory"
                                :placeholder="t('scaffold.dataCategoryPlaceholder')"
                                :class="{ 'operation-lock': operationLocked }"
                                :disabled="disabled"
                                :aria-label="`${t('scaffold.dataCategory')} ${index + 1}`"
                                ><el-option
                                    v-for="category in templateMeasureCategories"
                                    :key="category"
                                    :value="category"
                                    :label="t(`scaffold.category${category}`)"
                            /></el-select>
                        </MeasureFormField>
                        <MeasureTextCell
                            v-for="metadata in ['displayFolder', 'description'] as const"
                            :key="metadata"
                            :field="metadata"
                            v-model="item[metadata]"
                            :row="index + 1"
                            :disabled="disabled"
                            :operation-locked="operationLocked"
                            @expand="edit(item, metadata)"
                        />
                        <td :data-label="t('scaffold.enabled')">
                            <el-form-item :prop="`rows.${index}.enabled`">
                                <el-checkbox
                                    :model-value="item.enabled"
                                    @update:model-value="item.enabled = $event === true"
                                    :class="{ 'operation-lock': operationLocked }"
                                    :disabled="disabled"
                                    :aria-label="`${t('scaffold.enabled')} ${index + 1}`"
                            /></el-form-item>
                        </td>
                        <td :data-label="t('scaffold.actions')">
                            <div class="measure-row-actions">
                                <el-button
                                    type="primary"
                                    plain
                                    :class="{ 'operation-lock': operationLocked }"
                                    :disabled="disabled"
                                    :title="t('scaffold.edit')"
                                    :aria-label="`${t('scaffold.edit')} ${index + 1}`"
                                    @click="edit(item)"
                                >
                                    <UiIcon name="pencil" monochrome />
                                </el-button>
                                <el-button
                                    type="danger"
                                    plain
                                    :class="{ 'operation-lock': operationLocked }"
                                    :disabled="disabled"
                                    :title="t('scaffold.remove')"
                                    :aria-label="`${t('scaffold.remove')} ${index + 1}`"
                                    @click="model.splice(index, 1)"
                                >
                                    <UiIcon name="trash-2" monochrome />
                                </el-button>
                            </div>
                        </td>
                    </tr>
                </tbody>
            </table>
        </div>
        <MeasureFormField field="measures" class="measure-add">
            <el-button :class="{ 'operation-lock': operationLocked }" :disabled="disabled" @click="add"
                ><UiIcon name="plus" monochrome />{{ t("scaffold.add") }}</el-button
            >
            <el-button :class="{ 'operation-lock': operationLocked }" :disabled="disabled" @click="!disabled && (themeOpen = true)"
                ><UiIcon name="plus" monochrome />{{ t("scaffold.addThemeColors") }}</el-button
            >
        </MeasureFormField>
    </el-form>
    <MeasureRowDialog :draft="editing" :field="field" :disabled="disabled" :operation-locked="operationLocked" @close="close" @save="save" />
    <ThemeColorsDialog v-model="themeOpen" :bridge="bridge" :context="context" :measures="model" :disabled="disabled" />
</template>
