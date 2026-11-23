<!--
 * FilePath    : pbi-utils\web\src\features\scaffold\MeasureValueTypeSwitch.vue
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 表格与编辑弹窗共用的文本和 DAX 开关, 仅向父级回传类型选择.
-->
<script setup lang="ts">
import { useI18n } from "@/composables/i18n/useI18n"

/** 表格与弹窗均在开关内显示当前类型, label 提供对应的读屏名称. */
defineProps<{ label: string; disabled: boolean }>()
const isExpression = defineModel<boolean>({ required: true })
const { t } = useI18n()
</script>
<template>
    <el-switch
        :model-value="isExpression"
        class="measure-value-type"
        :disabled="disabled"
        inline-prompt
        :width="58"
        :active-text="t('scaffold.daxShort')"
        :inactive-text="t('scaffold.textShort')"
        :aria-label="label"
        @update:model-value="isExpression = $event === true"
    />
</template>
