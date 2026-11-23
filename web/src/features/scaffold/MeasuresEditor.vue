<!--
 * FilePath    : pbi-utils\web\src\features\scaffold\MeasuresEditor.vue
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 编辑模板度量值及其文本或 DAX 类型, 长值复用专业编辑器.
-->
<script setup lang="ts">
import { ref, watch } from "vue"
import { useI18n } from "@/composables/i18n/useI18n"
import UiDialog from "@/ui/UiDialog.vue"
import UiIcon from "@/ui/UiIcon.vue"
import ScaffoldField from "./ScaffoldField.vue"
import MeasureValueTypeSwitch from "./MeasureValueTypeSwitch.vue"
import CodeEditor from "@/features/code/CodeEditor.vue"
import type { TemplateMeasureDefinition } from "./contracts"
import { templateMeasureCategories } from "./dataCategories"
const model = defineModel<TemplateMeasureDefinition[]>({ required: true })
const props = defineProps<{ disabled: boolean; operationLocked?: boolean }>()
const emit = defineEmits<{ dialog: [value: boolean] }>()
const { t } = useI18n()
type MeasureEditDraft = Pick<TemplateMeasureDefinition, "value" | "dataCategory" | "description" | "displayFolder" | "enabled"> & {
    target: TemplateMeasureDefinition
    isExpression: boolean
}
const editing = ref<MeasureEditDraft>()
watch(editing, (value) => emit("dialog", value !== undefined), { flush: "sync" })
/** 新增文本类型的记录, 不默认覆盖现有记录. */
function add(): void {
    model.value.push({ name: "", value: "", isExpression: false, dataCategory: "Uncategorized", enabled: true, description: "", displayFolder: "" })
}
/** 复制当前行可在弹窗编辑的字段, 取消时一起丢弃. */
function edit(target: TemplateMeasureDefinition): void {
    if (props.disabled) return
    const { value, isExpression, dataCategory, description, displayFolder, enabled } = target
    editing.value = { target, value, isExpression: isExpression === true, dataCategory, description, displayFolder, enabled }
}
/** 将弹窗字段一并写回打开时的同一行, 锁定或行已替换时禁止写入其他记录. */
function save(): void {
    if (!editing.value || props.disabled) return
    const { target, ...fields } = editing.value
    if (model.value.includes(target)) Object.assign(target, fields)
    editing.value = undefined
}
</script>
<template>
    <div class="scaffold-table-scroll">
        <table class="scaffold-measures scaffold-records scaffold-table">
            <thead>
                <tr>
                    <th v-for="field in ['name', 'valueKind', 'value', 'dataCategory', 'description', 'folder', 'enabled', 'actions']" :key="field" scope="col">
                        {{ t(`scaffold.${field}`) }}
                    </th>
                </tr>
            </thead>
            <tbody>
                <tr v-for="(item, index) in model" :key="index">
                    <ScaffoldField tag="td" field="name" :row="index + 1" :data-label="t('scaffold.name')">
                        <el-input
                            v-model="item.name"
                            :class="{ 'operation-lock': operationLocked }"
                            :disabled="disabled"
                            :aria-label="`${t('scaffold.name')} ${index + 1}`"
                            maxlength="200"
                        />
                    </ScaffoldField>
                    <td :data-label="t('scaffold.valueKind')">
                        <MeasureValueTypeSwitch
                            :model-value="item.isExpression === true"
                            :disabled="disabled"
                            :class="{ 'operation-lock': operationLocked }"
                            :label="`${t('scaffold.daxFormula')} ${index + 1}`"
                            @update:model-value="item.isExpression = $event"
                        />
                    </td>
                    <ScaffoldField tag="td" field="value" :row="index + 1" :data-label="t('scaffold.value')">
                        <div class="scaffold-value">
                            <el-input
                                v-model="item.value"
                                :title="item.value"
                                :class="{ 'operation-lock': operationLocked }"
                                :disabled="disabled"
                                :aria-label="`${t('scaffold.value')} ${index + 1}`"
                            /><el-button :class="{ 'operation-lock': operationLocked }" :disabled="disabled" @click="edit(item)">{{
                                t("scaffold.edit")
                            }}</el-button>
                        </div>
                    </ScaffoldField>
                    <ScaffoldField tag="td" field="dataCategory" :row="index + 1" :data-label="t('scaffold.dataCategory')">
                        <el-select
                            v-model="item.dataCategory"
                            :class="{ 'operation-lock': operationLocked }"
                            :disabled="disabled"
                            :aria-label="`${t('scaffold.dataCategory')} ${index + 1}`"
                            ><el-option
                                v-for="category in templateMeasureCategories"
                                :key="category"
                                :value="category"
                                :label="t(`scaffold.category${category}`)"
                        /></el-select>
                    </ScaffoldField>
                    <ScaffoldField tag="td" field="description" :row="index + 1" :data-label="t('scaffold.description')">
                        <el-input
                            v-model="item.description"
                            :class="{ 'operation-lock': operationLocked }"
                            :disabled="disabled"
                            :aria-label="`${t('scaffold.description')} ${index + 1}`"
                        />
                    </ScaffoldField>
                    <ScaffoldField tag="td" field="displayFolder" :row="index + 1" :data-label="t('scaffold.folder')">
                        <el-input
                            v-model="item.displayFolder"
                            :class="{ 'operation-lock': operationLocked }"
                            :disabled="disabled"
                            :aria-label="`${t('scaffold.folder')} ${index + 1}`"
                        />
                    </ScaffoldField>
                    <td :data-label="t('scaffold.enabled')">
                        <el-checkbox
                            :model-value="item.enabled"
                            @update:model-value="item.enabled = $event === true"
                            :class="{ 'operation-lock': operationLocked }"
                            :disabled="disabled"
                            :aria-label="`${t('scaffold.enabled')} ${index + 1}`"
                        />
                    </td>
                    <td :data-label="t('scaffold.actions')">
                        <el-button
                            :class="{ 'operation-lock': operationLocked }"
                            :disabled="disabled"
                            :aria-label="`${t('scaffold.remove')} ${index + 1}`"
                            @click="model.splice(index, 1)"
                            >{{ t("scaffold.remove") }}</el-button
                        >
                    </td>
                </tr>
            </tbody>
        </table>
    </div>
    <el-button :class="{ 'operation-lock': operationLocked }" :disabled="disabled" @click="add"
        ><UiIcon name="plus" monochrome />{{ t("scaffold.add") }}</el-button
    >
    <UiDialog
        :model-value="editing !== undefined"
        :title="t('scaffold.editMeasureValue')"
        width="min(800px, calc(100vw - 32px))"
        :busy="disabled"
        @update:model-value="editing = undefined"
    >
        <div v-if="editing" class="measure-value-toolbar">
            <strong :title="editing.target.name">{{ editing.target.name }}</strong>
            <MeasureValueTypeSwitch v-model="editing.isExpression" :label="t('scaffold.daxFormula')" :disabled="disabled" />
        </div>
        <CodeEditor
            v-if="editing"
            v-model="editing.value"
            :language="editing.isExpression ? 'dax' : 'plaintext'"
            :label="t(editing.isExpression ? 'scaffold.daxFormula' : 'scaffold.literalValue')"
            :rows="12"
            :maxlength="32768"
            :disabled="disabled"
        />
        <div v-if="editing" class="measure-edit-fields">
            <label>
                {{ t("scaffold.dataCategory") }}
                <el-select v-model="editing.dataCategory" :aria-label="t('scaffold.dataCategory')" :disabled="disabled">
                    <el-option v-for="category in templateMeasureCategories" :key="category" :value="category" :label="t(`scaffold.category${category}`)" />
                </el-select>
            </label>
            <label>
                {{ t("scaffold.description") }}
                <el-input
                    v-model="editing.description"
                    type="textarea"
                    :autosize="{ minRows: 1, maxRows: 3 }"
                    resize="none"
                    :aria-label="t('scaffold.description')"
                    :disabled="disabled"
                />
            </label>
            <label>
                {{ t("scaffold.folder") }}
                <el-input v-model="editing.displayFolder" :aria-label="t('scaffold.folder')" :disabled="disabled" />
            </label>
            <el-checkbox :model-value="editing.enabled" :disabled="disabled" @update:model-value="editing.enabled = $event === true">{{
                t("scaffold.enabled")
            }}</el-checkbox>
        </div>
        <template #footer
            ><el-button :class="{ 'operation-lock': operationLocked }" :disabled="disabled" @click="editing = undefined">{{ t("scaffold.cancel") }}</el-button
            ><el-button type="primary" :class="{ 'operation-lock': operationLocked }" :disabled="disabled" @click="save">{{
                t("scaffold.save")
            }}</el-button></template
        >
    </UiDialog>
</template>
