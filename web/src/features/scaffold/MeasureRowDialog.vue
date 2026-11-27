<!--
 * FilePath    : pbi-utils\web\src\features\scaffold\MeasureRowDialog.vue
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 编辑模板度量值的隔离草稿, 定位展开字段并校验后回填.
-->
<script setup lang="ts">
import { computed, provide, shallowRef, useId, useTemplateRef } from "vue"
import { useI18n } from "@/composables/i18n/useI18n"
import CodeEditor from "@/features/code/CodeEditor.vue"
import UiDialog from "@/ui/UiDialog.vue"
import MeasureValueTypeSwitch from "./MeasureValueTypeSwitch.vue"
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
// 弹窗显示自身草稿的问题, 与背景表格的校验和 ARIA 标识隔离.
provide(scaffoldValidationKey, shallowRef(undefined))
provide(scaffoldValidationPrefixKey, `measure-dialog-${useId()}`)
const problems = computed(() => {
    const draft = props.draft
    if (!draft) return {}
    return {
        value: measureTextIssue("value", draft.value, undefined, draft.isExpression),
        dataCategory: measureCategoryIssue(draft.dataCategory),
        description: measureTextIssue("description", draft.description),
        displayFolder: measureTextIssue("displayFolder", draft.displayFolder),
    }
})
const canSave = computed(() => !!props.draft && !props.disabled && !Object.values(problems.value).some(Boolean))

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
        :model-value="!!draft"
        :title="t('scaffold.editMeasureValue')"
        width="min(800px, calc(100vw - 32px))"
        :busy="disabled"
        @update:model-value="emit('close')"
        @opened="focusField"
    >
        <el-form
            v-if="draft"
            class="measure-form"
            :model="draft"
            :aria-label="t('scaffold.editMeasureValue')"
            label-position="top"
            status-icon
            @submit.prevent.stop
        >
            <div class="measure-value-toolbar">
                <strong :title="draft.name">{{ draft.name }}</strong>
                <el-form-item prop="isExpression"
                    ><MeasureValueTypeSwitch v-model="draft.isExpression" :label="t('scaffold.daxFormula')" :disabled="disabled"
                /></el-form-item>
            </div>
            <MeasureFormField field="value" :problem="problems.value">
                <CodeEditor
                    ref="code"
                    v-model="draft.value"
                    :placeholder="draft.isExpression ? t('format.placeholder', { language: 'DAX' }) : t('scaffold.textValuePlaceholder')"
                    :language="draft.isExpression ? 'dax' : 'plaintext'"
                    :label="t(draft.isExpression ? 'scaffold.daxFormula' : 'scaffold.literalValue')"
                    :rows="12"
                    :maxlength="32768"
                    :disabled="disabled"
                />
            </MeasureFormField>
            <div class="measure-edit-fields">
                <MeasureFormField field="dataCategory" :label="t('scaffold.dataCategory')" :problem="problems.dataCategory">
                    <el-select
                        v-model="draft.dataCategory"
                        :placeholder="t('scaffold.dataCategoryPlaceholder')"
                        :aria-label="t('scaffold.dataCategory')"
                        :disabled="disabled"
                    >
                        <el-option v-for="category in templateMeasureCategories" :key="category" :value="category" :label="t(`scaffold.category${category}`)" />
                    </el-select>
                </MeasureFormField>
                <MeasureFormField field="displayFolder" :label="t('scaffold.folder')" :problem="problems.displayFolder">
                    <el-input
                        ref="folder"
                        v-model="draft.displayFolder"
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
                        v-model="draft.description"
                        :placeholder="t('model.descriptionPlaceholder')"
                        type="textarea"
                        :rows="3"
                        resize="both"
                        :aria-label="t('scaffold.description')"
                        :disabled="disabled"
                    />
                </MeasureFormField>
                <el-form-item prop="enabled"
                    ><el-checkbox :model-value="draft.enabled" :disabled="disabled" @update:model-value="draft.enabled = $event === true">{{
                        t("scaffold.enabled")
                    }}</el-checkbox></el-form-item
                >
            </div>
        </el-form>
        <template #footer>
            <el-button :class="{ 'operation-lock': operationLocked }" :disabled="disabled" @click="emit('close')">{{ t("scaffold.cancel") }}</el-button>
            <el-button type="primary" :class="{ 'operation-lock': operationLocked }" :disabled="!canSave" @click="canSave && emit('save')">{{
                t("scaffold.save")
            }}</el-button>
        </template>
    </UiDialog>
</template>
