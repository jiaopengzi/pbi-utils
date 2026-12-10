<!--
 * FilePath    : pbi-utils\web\src\features\scaffold\MeasureColorPicker.vue
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 为文本色值提供色盘, 按值识别以支持改名与重新加载, 不新增持久化字段.
-->
<script setup lang="ts">
import { useI18n } from "@/composables/i18n/useI18n"
const props = defineProps<{ name: string; disabled: boolean; operationLocked?: boolean }>()
const model = defineModel<string>({ required: true })
const { t } = useI18n()
const hex = /^#[0-9a-f]{6}$/i
/** 仅确认有效颜色时回填大写色号, 忽略取消、临时输入及锁定后的迟到事件. */
function choose(value: string | null | undefined): void {
    if (!props.disabled && hex.test(model.value) && value && hex.test(value)) model.value = value.toUpperCase()
}
</script>
<template>
    <el-color-picker
        v-if="hex.test(model)"
        :model-value="model"
        color-format="hex"
        :clearable="false"
        :persistent="false"
        :aria-label="t('scaffold.pickThemeColor', { name })"
        :class="{ 'operation-lock': operationLocked }"
        :disabled="disabled"
        @update:model-value="choose"
    />
</template>
