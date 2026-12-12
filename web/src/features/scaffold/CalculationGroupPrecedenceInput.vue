<!--
 * FilePath    : pbi-utils\web\src\features\scaffold\CalculationGroupPrecedenceInput.vue
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 使用数字步进控件编辑计算组优先级, 同时保留有符号草稿与输入校验.
-->
<script setup lang="ts">
import { computed, ref, watch } from "vue"
import type { DirectiveBinding } from "vue"
import { vNumberAccessibility } from "@/ui/numberAccessibility"
import { isCalculationGroupPrecedenceEdit, maximumCalculationGroupPrecedence, parseCalculationGroupPrecedence } from "./calculationGroupPriorities"

const props = defineProps<{ id: string; ariaLabel: string; ariaDescribedby?: string; disabled: boolean }>()
const text = defineModel<string>({ required: true })
const emit = defineEmits<{ "rejected-edit": [] }>()
const draft = ref(text.value)
const numberValue = computed(() => parseCalculationGroupPrecedence(draft.value) ?? null)
watch(text, (value) => (draft.value = value), { flush: "sync" })

/** 同步保留本次编辑, 供数字控件在父级回传前执行解析和显示. */
function setDraft(value: string): void {
    draft.value = value
    text.value = value
}

/** 显示原始草稿, 使未完成或越界的输入在数字控件重新渲染时仍可修正. */
function formatValue(): string {
    return draft.value
}

/** 记录手输草稿, 仅把完整且合法的数字交给步进控件, 防止越界草稿被钳制. */
function parseEdit(value: string): string {
    if (!props.disabled) {
        if (isCalculationGroupPrecedenceEdit(value)) setDraft(value)
        else emit("rejected-edit")
    }
    return numberValue.value === null ? "" : draft.value
}

/** 校验选区替换后的完整内容, 阻止非法编辑时保留浏览器的原文本和选区. */
function guardInsertion(event: Event, inserted: string | null | undefined): void {
    const input = event.target
    if (inserted === null || inserted === undefined || !(input instanceof HTMLInputElement) || input.selectionStart === null || input.selectionEnd === null)
        return
    const next = input.value.slice(0, input.selectionStart) + inserted + input.value.slice(input.selectionEnd)
    if (props.disabled) event.preventDefault()
    else if (!isCalculationGroupPrecedenceEdit(next)) {
        event.preventDefault()
        emit("rejected-edit")
    }
}

/** 提前拦截有文本的普通插入, 输入法候选交给 ElInput 在组合结束后处理. */
function guardInput(event: InputEvent): void {
    if (!event.isComposing && event.inputType.startsWith("insert")) guardInsertion(event, event.data)
}

/** 粘贴整次成功或整次拒绝, 不把带其他字符的剪贴板内容裁剪为一个数字. */
function guardPaste(event: ClipboardEvent): void {
    guardInsertion(event, event.clipboardData?.getData("text/plain"))
}

// ElInputNumber 将原生监听器透传给组合控件根元素, 组件事件声明不包含这些 DOM 事件.
const nativeListeners = { onBeforeinput: guardInput, onPaste: guardPaste }

/** 将拒绝提示关联到数字控件内部输入, 保留 ScaffoldField 设置的其他描述. */
function describeInput(root: HTMLElement, { value, oldValue }: DirectiveBinding<string | undefined>): void {
    if (value === oldValue) return
    const input = root.querySelector("input")
    if (!input) return
    const ids = new Set((input.getAttribute("aria-describedby") ?? "").split(/\s+/).filter(Boolean))
    if (oldValue) ids.delete(oldValue)
    if (value) ids.add(value)
    if (ids.size) input.setAttribute("aria-describedby", [...ids].join(" "))
    else input.removeAttribute("aria-describedby")
}

const vDescribeInput = { mounted: describeInput, updated: describeInput }

/** 步进结果写回同一草稿, 手输值已由解析器处理并保留原文. */
function updateValue(value: number | null | undefined): void {
    if (!props.disabled && typeof value === "number" && value !== numberValue.value) setDraft(String(value))
}
</script>

<template>
    <el-input-number
        :id="id"
        v-number-accessibility
        v-describe-input="ariaDescribedby"
        :model-value="numberValue"
        :disabled="disabled"
        :aria-label="ariaLabel"
        :min="0"
        :max="maximumCalculationGroupPrecedence"
        controls-position="right"
        align="left"
        :formatter="formatValue"
        :parser="parseEdit"
        v-bind="nativeListeners"
        @update:model-value="updateValue"
    />
</template>
