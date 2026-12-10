<!--
 * FilePath    : pbi-utils\web\src\ui\UiSearchSelect.vue
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 为可搜索的下拉选择添加搜索图标与本地筛选防抖.
-->
<script setup lang="ts" generic="Value extends string | string[] | undefined">
import { onDeactivated, onScopeDispose, provide, ref, watch } from "vue"
import type { SelectInstance, TagTooltipProps } from "element-plus"
import UiIcon from "./UiIcon.vue"
import { createSearchDelay, selectSearchQuery } from "./searchDelay"

const select = ref<SelectInstance>()
const model = defineModel<Value>({ required: true })
const emit = defineEmits<{ change: [value: Value] }>()
const props = withDefaults(
    defineProps<{
        ariaLabel?: string
        placeholder?: string
        disabled?: boolean
        validateEvent?: boolean
        multiple?: boolean
        fitInputWidth?: boolean
        collapseTags?: boolean
        collapseTagsTooltip?: boolean
        maxCollapseTags?: number
        tagTooltip?: TagTooltipProps
    }>(),
    { disabled: undefined, validateEvent: true },
)
const applied = ref("")
let pending = ""
const delay = createSearchDelay(apply)
provide(selectSearchQuery, applied)

/** 应用最新词, 列表和高亮一起更新, 选项注册及选中值继续交给 ElSelect. */
function apply() {
    delay.cancel()
    applied.value = pending
}

/** 缓冲下拉搜索词; 清空时立即显示全部选项. */
function filter(query: string) {
    pending = query
    if (query) delay.schedule()
    else apply()
}

/** 关闭下拉框时清除筛选, 保留当前选择及键盘行为. */
function reset() {
    filter("")
}

/** Escape 清空筛选. 待筛选时 Enter 先更新候选列表, 避免选中上一批结果. */
function handleKeydown(event: KeyboardEvent) {
    if (event.isComposing || event.keyCode === 229) return
    if (event.key === "Escape" && select.value?.states.inputValue) {
        // 原生 Escape 清空输入但保留上次查询; 同步其查询状态, 允许用户重新输入同一个词.
        select.value.states.previousQuery = null
        reset()
    }
    if (event.key !== "Enter" || pending === applied.value) return
    event.preventDefault()
    event.stopPropagation()
    apply()
}

const listeners = {
    onKeydownCapture: handleKeydown,
    onCompositionstartCapture: delay.cancel,
    /** 组合结束后重新计时, ElSelect 的过滤回调随后提供最终文本. */
    onCompositionendCapture: () => {
        if (pending !== applied.value) filter(pending)
    },
}

watch([applied, () => select.value?.optionsArray], ([query, options]) => {
    for (const option of options ?? []) option.updateOption(query)
})
onDeactivated(reset)
onScopeDispose(delay.cancel)
</script>

<template>
    <el-select
        ref="select"
        v-model="model"
        v-bind="{ ...props, ...listeners }"
        filterable
        :filter-method="filter"
        @visible-change="(visible) => !visible && reset()"
        @change="emit('change', $event)"
    >
        <template #prefix><UiIcon name="search" monochrome /></template>
        <template v-if="$slots.label" #label="item"><slot name="label" v-bind="item" /></template>
        <slot />
    </el-select>
</template>
