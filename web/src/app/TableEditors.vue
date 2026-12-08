<!--
 * FilePath    : pbi-utils\web\src\app\TableEditors.vue
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 按表挂载说明表单, 临时隐藏时保留原生输入和撤销历史.
-->
<script setup lang="ts">
import { ref, useTemplateRef } from "vue"
import type { BridgeClient, ProjectSnapshot } from "@/bridge/client"
import type { provideTableEditors } from "@/composables/app/useTableEditors"
import ModelEditPanel from "./ModelEditPanel.vue"
defineProps<{ tableEditors: ReturnType<typeof provideTableEditors>; project: ProjectSnapshot; bridge: BridgeClient; active: boolean; locked: boolean }>()
const emit = defineEmits<{ busy: [value: boolean]; updated: [value: ProjectSnapshot] }>()
const parking = useTemplateRef<HTMLElement>("parking")
const saving = ref("")
/** 保存期间收起表仍保留进度、取消和权威回读, 结束后恢复隐藏状态. */
function onBusy(name: string, value: boolean): void {
    saving.value = value ? name : ""
    emit("busy", value)
}
</script>
<template>
    <div ref="parking" hidden />
    <template v-if="parking">
        <Teleport v-for="[name, outlet] in tableEditors.outlets" :key="JSON.stringify([tableEditors.identity.value, name])" :to="outlet ?? parking">
            <ModelEditPanel
                initial-operation="table.set"
                :fixed-table="name"
                :project="project"
                :bridge="bridge"
                :active="active && (!!outlet || saving === name)"
                :locked="locked"
                @busy="onBusy(name, $event)"
                @updated="emit('updated', $event)"
                @draft-change="tableEditors.capture"
            />
        </Teleport>
    </template>
</template>
