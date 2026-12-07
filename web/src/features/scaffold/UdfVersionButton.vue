<!--
 * FilePath    : pbi-utils\web\src\features\scaffold\UdfVersionButton.vue
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 在卡片和详情中展示精确版本并打开共用版本选择器.
-->
<script setup lang="ts">
import { useI18n } from "@/composables/i18n/useI18n"

/** 由父级核实版本及操作锁. 禁用时不发出打开选择器的事件. */
defineProps<{ name: string; version: string; disabled?: boolean; operationLocked?: boolean; candidate?: boolean }>()
const emit = defineEmits<{ choose: [] }>()
const { t } = useI18n()
</script>
<template>
    <el-button
        :disabled="disabled"
        :class="{ 'operation-lock': operationLocked }"
        :aria-label="t('scaffold.packageTag', { name })"
        :title="candidate ? t('scaffold.choosePrereleaseTag') : undefined"
        @click="!disabled && emit('choose')"
        >{{ version }}</el-button
    >
</template>
