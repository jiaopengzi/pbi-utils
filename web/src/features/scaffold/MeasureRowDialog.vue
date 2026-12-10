<!--
 * FilePath    : pbi-utils\web\src\features\scaffold\MeasureRowDialog.vue
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 编辑模板度量值的隔离草稿, 定位展开字段并校验后回填.
-->
<script setup lang="ts">
import { computed, provide, shallowRef, useId, useTemplateRef, watch } from "vue"
import { useI18n } from "@/composables/i18n/useI18n"
import CodeEditor from "@/features/code/CodeEditor.vue"
import UiDialog from "@/ui/UiDialog.vue"
import MeasureValueTypeSwitch from "./MeasureValueTypeSwitch.vue"
import MeasureColorPicker from "./MeasureColorPicker.vue"
import MeasureFormField from "./MeasureFormField.vue"
import type { TemplateMeasureDefinition } from "./contracts"
import { templateMeasureCategories } from "./dataCategories"
import { scaffoldValidationKey, scaffoldValidationPrefixKey } from "./validationContext"
import { measureCategoryIssue, measureTextIssue, type MeasureTextField } from "./validationSections"

const props = defineProps<{
    draft?: TemplateMeasureDefinition & { isExpression: boolean }
    field: MeasureTextField
    disabled: boolean
    operationLocked?: boolean
}>()
const emit = defineEmits<{ close: []; save: [] }>()
const { t } = useI18n()
const code = useTemplateRef("code")
const description = useTemplateRef("description")
const folder = useTemplateRef("folder")
// 父级关闭时立即撤销保存目标. 只保留离场动画所需的表单, 避免正文先消失造成弹窗收缩.
const displayed = shallowRef(props.draft)
watch(
    () => props.draft,
    (next) => {
        if (next) displayed.value = next
    },
    { flush: "sync" },
)

/** 动画结束后释放旧表单. 快速重开时不得清除新的编辑内容. */
function releaseDraft(): void {
    if (!props.draft) displayed.value = undefined
}
// 弹窗显示自身草稿的问题, 与背景表格的校验和 ARIA 标识隔离.
provide(scaffoldValidationKey, shallowRef(undefined))
provide(scaffoldValidationPrefixKey, `measure-dialog-${useId()}`)
const problems = computed(() => {
    const row = displayed.value
    if (!row) return {}
    return {
        value: measureTextIssue("value", row.value, undefined, row.isExpression),
        dataCategory: measureCategoryIssue(row.dataCategory),
        description: measureTextIssue("description", row.description),
        displayFolder: measureTextIssue("displayFolder", row.displayFolder),
    }
})
const valid = computed(() => !!displayed.value && !Object.values(problems.value).some(Boolean))
const canSave = computed(() => !!props.draft && !props.disabled && valid.value)

/** 打开动画结束后聚焦所选字段, 不改变原文或选择其他行. */
function focusField(): void {
    if (!props.draft || props.disabled) return
    if (props.field === "value") code.value?.focus()
    else if (props.field === "description") description.value?.focus()
    else folder.value?.focus()
}
</script>
<template>
    <UiDialog
        :model-value="!!props.draft"
        :title="t('scaffold.editMeasureValue')"
        width="min(800px, calc(100vw - 32px))"
        :busy="disabled"
        @update:model-value="emit('close')"
        @opened="focusField"
        @closed="releaseDraft"
    >
        <div v-if="displayed" :inert="!props.draft">
            <el-form class="measure-form" :model="displayed" :aria-label="t('scaffold.editMeasureValue')" label-position="top" status-icon @submit.prevent.stop>
                <div class="measure-value-toolbar">
                    <strong :title="displayed.name">{{ displayed.name }}</strong>
                    <MeasureColorPicker
                        v-if="!displayed.isExpression"
                        v-model="displayed.value"
                        :name="displayed.name"
                        :disabled="disabled"
                        :operation-locked="operationLocked"
                    />
                    <el-form-item prop="isExpression"
                        ><MeasureValueTypeSwitch v-model="displayed.isExpression" :label="t('scaffold.daxFormula')" :disabled="disabled"
                    /></el-form-item>
                </div>
                <MeasureFormField field="value" :problem="problems.value">
                    <CodeEditor
                        ref="code"
                        v-model="displayed.value"
                        :placeholder="displayed.isExpression ? t('format.placeholder', { language: 'DAX' }) : t('scaffold.textValuePlaceholder')"
                        :language="displayed.isExpression ? 'dax' : 'plaintext'"
                        :label="t(displayed.isExpression ? 'scaffold.daxFormula' : 'scaffold.literalValue')"
                        :rows="12"
                        :maxlength="32768"
                        :disabled="disabled"
                    />
                </MeasureFormField>
                <div class="measure-edit-fields">
                    <MeasureFormField field="dataCategory" :label="t('scaffold.dataCategory')" :problem="problems.dataCategory">
                        <el-select
                            v-model="displayed.dataCategory"
                            :placeholder="t('scaffold.dataCategoryPlaceholder')"
                            :aria-label="t('scaffold.dataCategory')"
                            :disabled="disabled"
                        >
                            <el-option
                                v-for="category in templateMeasureCategories"
                                :key="category"
                                :value="category"
                                :label="t(`scaffold.category${category}`)"
                            />
                        </el-select>
                    </MeasureFormField>
                    <MeasureFormField field="displayFolder" :label="t('scaffold.folder')" :problem="problems.displayFolder">
                        <el-input
                            ref="folder"
                            v-model="displayed.displayFolder"
                            :placeholder="t('model.folderPlaceholder')"
                            type="textarea"
                            :rows="1"
                            resize="none"
                            :aria-label="t('scaffold.folder')"
                            :disabled="disabled"
                        />
                    </MeasureFormField>
                    <MeasureFormField class="measure-description" field="description" :label="t('scaffold.description')" :problem="problems.description">
                        <el-input
                            ref="description"
                            v-model="displayed.description"
                            :placeholder="t('model.descriptionPlaceholder')"
                            type="textarea"
                            :rows="3"
                            resize="both"
                            :aria-label="t('scaffold.description')"
                            :disabled="disabled"
                        />
                    </MeasureFormField>
                    <el-form-item prop="enabled"
                        ><el-checkbox :model-value="displayed.enabled" :disabled="disabled" @update:model-value="displayed.enabled = $event === true">{{
                            t("scaffold.enabled")
                        }}</el-checkbox></el-form-item
                    >
                </div>
            </el-form>
        </div>
        <template #footer>
            <el-button :class="{ 'operation-lock': operationLocked }" :disabled="disabled" @click="emit('close')">{{ t("scaffold.cancel") }}</el-button>
            <el-button
                type="primary"
                :class="{ 'operation-lock': operationLocked || (!props.draft && !disabled && valid) }"
                :disabled="!canSave"
                @click="canSave && emit('save')"
                >{{ t("scaffold.save") }}</el-button
            >
        </template>
    </UiDialog>
</template>
