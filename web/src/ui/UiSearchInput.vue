<!--
 * FilePath    : pbi-utils\web\src\ui\UiSearchInput.vue
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 带搜索图标的共享输入框, 即时显示输入并防抖提交搜索词.
-->
<script setup lang="ts">
import { onActivated, onDeactivated, onScopeDispose, ref, watch } from "vue"
import type { InputInstance } from "element-plus"
import UiIcon from "./UiIcon.vue"
import { createSearchDelay } from "./searchDelay"

/** v-model 返回已应用的查询, draft 通知即时编辑. resetKey 切换时以当前模型值恢复输入. */
const props = withDefaults(
    defineProps<{ ariaLabel?: string; placeholder?: string; maxlength?: number; clearable?: boolean; disabled?: boolean; resetKey?: string | number }>(),
    { disabled: undefined },
)
const model = defineModel<string>({ required: true })
const emit = defineEmits<{ draft: [value: string]; enter: [event: KeyboardEvent]; keydown: [event: KeyboardEvent] }>()
const input = ref<InputInstance>()
const draft = ref(model.value)
let active = true
let composing = false
const delay = createSearchDelay(flush)

/** 应用待处理输入, 停用、禁用或输入法组合期间保留草稿. */
function flush() {
    delay.cancel()
    if (active && !props.disabled && !composing && draft.value !== model.value) model.value = draft.value
}

/** 启用时从最后一次输入开始计时, 清空时立即恢复未筛选的结果. */
function resume() {
    if (!active || props.disabled || composing || draft.value === model.value) return
    if (draft.value === "") flush()
    else delay.schedule()
}

/** 接收 Element Plus 完成输入法组合后的文本并同步回显. */
function updateDraft(value: string) {
    if (props.disabled || !active || draft.value === value) return
    draft.value = value
    emit("draft", value)
    delay.cancel()
    resume()
}

/** 组合开始后暂停先前的定时器, 避免输入候选词期间更新结果. */
function startComposition() {
    composing = true
    delay.cancel()
}

/** 组合结束后重新计时; 随后到达的新值会替换待处理的草稿. */
function endComposition() {
    composing = false
    resume()
}

/** 非输入法的 Enter 先提交查询, 其他键盘操作由调用方处理. */
function keydown(event: Event) {
    if (!(event instanceof KeyboardEvent) || event.isComposing || event.keyCode === 229 || composing || props.disabled) return
    if (event.key !== "Enter") {
        emit("keydown", event)
        return
    }
    event.preventDefault()
    flush()
    emit("enter", event)
}

/** 将焦点交给真实输入元素, 供弹窗打开时调用. */
function focus() {
    input.value?.focus()
}

watch([model, () => props.resetKey], ([value]) => {
    delay.cancel()
    draft.value = value
})
watch(
    () => props.disabled,
    (disabled) => (disabled ? delay.cancel() : resume()),
)
onDeactivated(() => {
    active = false
    composing = false
    delay.cancel()
})
onActivated(() => {
    active = true
    resume()
})
onScopeDispose(delay.cancel)
defineExpose({ focus, flush })
</script>

<template>
    <el-input
        ref="input"
        :disabled="disabled"
        :aria-label="ariaLabel"
        :placeholder="placeholder"
        :maxlength="maxlength"
        :clearable="clearable"
        :model-value="draft"
        @update:model-value="updateDraft"
        @compositionstart="startComposition"
        @compositionend="endComposition"
        @keydown="keydown"
    >
        <template #prefix><UiIcon name="search" monochrome /></template>
    </el-input>
</template>
