<!--
 * FilePath    : pbi-utils\web\src\ui\UiDisclosure.vue
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 共享原生分区折叠, 保留键盘交互和内容挂载状态.
-->
<script setup lang="ts">
/** open 可同步调用方的展开状态, 省略时由浏览器管理; summaryId 供调用方定位标题. */
withDefaults(defineProps<{ open?: boolean; summaryId?: string }>(), { open: undefined })
/** 传递原生切换事件, 调用方可以按业务状态阻止标题点击. */
const emit = defineEmits<{ toggle: [event: Event]; "summary-click": [event: MouseEvent] }>()
</script>
<template>
    <details class="ui-disclosure" :open="open" @toggle="emit('toggle', $event)">
        <summary :id="summaryId" @click="emit('summary-click', $event)"><slot name="summary" /></summary>
        <slot />
    </details>
</template>
<style scoped lang="scss">
.ui-disclosure {
    min-width: 0;
    > summary {
        cursor: pointer;
        font-weight: 600;
        &:focus-visible {
            outline: 2px solid var(--el-color-primary);
            outline-offset: 4px;
        }
    }
}
:slotted(h2) {
    display: inline;
    font: inherit;
    line-height: 24px;
    margin: 0;
}
</style>
