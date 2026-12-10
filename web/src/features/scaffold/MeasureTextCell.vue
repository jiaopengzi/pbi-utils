<!--
 * FilePath    : pbi-utils\web\src\features\scaffold\MeasureTextCell.vue
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 模板度量值的单行预览与原文编辑, 按 F2 请求展开当前字段.
-->
<script setup lang="ts">
import { computed } from "vue"
import { useI18n } from "@/composables/i18n/useI18n"
import MeasureColorPicker from "./MeasureColorPicker.vue"
import MeasureFormField from "./MeasureFormField.vue"
import { measureTextIssue, type MeasureTextField } from "./validationSections"

const model = defineModel<string>({ required: true })
const props = defineProps<{ field: MeasureTextField; row: number; isExpression?: boolean; disabled: boolean; operationLocked?: boolean }>()
const emit = defineEmits<{ expand: [] }>()
const { t } = useI18n()
const label = computed(() => t(`scaffold.${props.field === "displayFolder" ? "folder" : props.field}`))
/** 根据当前语言和字段类型提供简短提示, 区分 DAX 公式与文本值. */
const placeholder = computed(() => {
    if (props.field === "value") return t(props.isExpression ? "scaffold.daxFormula" : "scaffold.textValuePlaceholder")
    return t(props.field === "displayFolder" ? "model.folderPlaceholder" : "model.descriptionPlaceholder")
})
const problem = computed(() => measureTextIssue(props.field, model.value, props.row, props.isExpression))
const preview = computed(() => model.value.replace(/\r\n|[\r\n\u2028\u2029]/gu, " "))

/** 只从可编辑控件请求详情, 输入法合成期间保留键盘控制权. */
function expand(event: KeyboardEvent): void {
    if (props.disabled || event.isComposing) return
    event.preventDefault()
    emit("expand")
}
</script>
<template>
    <MeasureFormField :field="field" :row="row" :problem="problem" :data-label="label">
        <div class="measure-text-controls">
            <div class="measure-text-cell" :title="problem ? undefined : model" @keydown.f2="expand">
                <el-input
                    v-model="model"
                    :placeholder="placeholder"
                    type="textarea"
                    :rows="1"
                    resize="none"
                    :class="{ 'operation-lock': operationLocked }"
                    :disabled="disabled"
                    :aria-label="`${label} ${row}`"
                    aria-keyshortcuts="F2"
                />
                <span aria-hidden="true" class="measure-text-cell__preview">{{ preview }}</span>
            </div>
            <MeasureColorPicker
                v-if="field === 'value' && !isExpression"
                v-model="model"
                :name="String(row)"
                :disabled="disabled"
                :operation-locked="operationLocked"
            />
        </div>
    </MeasureFormField>
</template>
