<!--
 * FilePath    : pbi-utils\web\src\features\scaffold\UdfStep.vue
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 为模型配置与新建工程接入 UDF 精确选择、核验及导入动作.
-->
<script setup lang="ts">
import type { BridgeClient } from "@/bridge/client"
import UdfLibrary from "./UdfLibrary.vue"
import type { UdfSelection } from "./contracts"

/** 导入流程提供权威选择草稿与提交插槽, 库组件负责交互及精确版本核验. */
const model = defineModel<UdfSelection[]>({ required: true })
const props = withDefaults(
    defineProps<{ bridge: BridgeClient; disabled: boolean; operationLocked?: boolean; active?: boolean; modelConfiguration?: boolean }>(),
    { active: true },
)
defineSlots<{ actions(props: { canSubmit: boolean }): unknown }>()
const emit = defineEmits<{ busy: [value: boolean]; validity: [value: boolean] }>()
</script>
<template>
    <UdfLibrary v-model="model" v-bind="props" @busy="emit('busy', $event)" @validity="emit('validity', $event)">
        <template v-if="$slots.actions" #actions="scope"><slot name="actions" v-bind="scope" /></template>
    </UdfLibrary>
</template>
