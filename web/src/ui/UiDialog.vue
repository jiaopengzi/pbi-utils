<!--
 * FilePath    : pbi-utils\web\src\ui\UiDialog.vue
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 统一模态居中、焦点恢复与滚动范围, 保存中锁定关闭入口.
-->
<script setup lang="ts">
import { nextTick, onBeforeUnmount, useId, watch } from "vue"
import UiIcon from "./UiIcon.vue"
/** promptIcon 仅供文字提示使用, 保持编辑器、表单和全屏预览的原有布局.
 * 标题与宽度由调用方声明. fullscreen 切换同一弹窗布局, beforeClose 可先退出子视图, 调用 done 才关闭.
 * scrollResetKey 为可选精确内容身份, 仅启用方在打开或身份变化时回到正文起点.
 * header-actions 插槽在保留标题语义和原生关闭按钮的前提下, 为当前弹窗提供右侧操作.
 */
const props = defineProps<{
    modelValue: boolean
    title: string
    promptIcon?: string
    busy?: boolean
    width?: string
    fullscreen?: boolean
    beforeClose?: (done: () => void) => void
    scrollResetKey?: string
}>()
const emit = defineEmits<{ "update:modelValue": [value: boolean]; opened: []; closed: [] }>()
const scrollBodyClass = `ui-dialog-scroll-${useId()}`
let scrollRevision = 0,
    resetPending = false
/** 等待真实正文挂载后重置双轴; 关闭、卸载或后续身份使旧回调失效, 不操作页面和其他弹窗的滚动. */
async function resetBodyScroll(revision: number, key: string | undefined): Promise<void> {
    await nextTick()
    if (!resetPending || revision !== scrollRevision || !props.modelValue || key === undefined || key !== props.scrollResetKey) return
    const body = document.getElementsByClassName(scrollBodyClass).item(0)
    if (!(body instanceof HTMLElement)) return
    resetPending = false
    body.scrollTop = 0
    body.scrollLeft = 0
}
watch(
    () => [props.modelValue, props.scrollResetKey] as const,
    ([open, key]) => {
        const revision = ++scrollRevision
        resetPending = open && key !== undefined
        if (resetPending) void resetBodyScroll(revision, key)
    },
    { immediate: true, flush: "post" },
)
/** opened 只补偿首次渲染尚未出现的正文; 已归零后不因动画终态再次打断用户阅读, 原事件仍同步转发. */
function opened(): void {
    if (resetPending) void resetBodyScroll(scrollRevision, props.scrollResetKey)
    emit("opened")
}
onBeforeUnmount(() => {
    scrollRevision++
    resetPending = false
})
</script>
<template>
    <el-dialog
        :model-value="modelValue"
        :title="title"
        :fullscreen="fullscreen"
        :before-close="beforeClose"
        :width="width ?? 'min(640px, calc(100vw - 32px))'"
        :header-class="$slots['header-actions'] ? 'ui-dialog-action-header' : undefined"
        :body-class="scrollResetKey === undefined ? undefined : scrollBodyClass"
        class="feature-dialog"
        :class="{ 'prompt-dialog': promptIcon }"
        append-to-body
        align-center
        :show-close="!busy"
        :close-on-click-modal="false"
        :close-on-press-escape="!busy"
        @update:model-value="emit('update:modelValue', $event)"
        @opened="opened"
        @closed="emit('closed')"
    >
        <template v-if="promptIcon || $slots['header-actions']" #header="{ titleId, titleClass }">
            <span v-if="promptIcon" class="prompt-symbol" aria-hidden="true"><UiIcon :name="promptIcon" monochrome /></span>
            <span :id="titleId" :class="titleClass" role="heading" aria-level="2">{{ title }}</span>
            <slot name="header-actions" />
        </template>
        <slot />
        <template v-if="$slots.footer" #footer><slot name="footer" /></template>
    </el-dialog>
</template>

<style lang="scss">
@use "./prompt-dialog";

// 带标题操作时让关闭按钮参与同一行布局, 四周沿用弹窗内边距.
.feature-dialog .ui-dialog-action-header {
    display: flex;
    align-items: center;
    gap: 12px;
    padding-right: 0;

    .el-dialog__title {
        margin-right: auto;
        line-height: 32px;
    }

    .el-dialog__headerbtn {
        position: static;
        display: grid;
        place-items: center;
        width: 32px;
        height: 32px;
    }
}
</style>
