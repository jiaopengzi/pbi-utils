<!--
 * FilePath    : pbi-utils\web\src\features\scaffold\UdfSelectedPackages.vue
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 导入草稿的已选函数、基线核验及提交入口.
-->
<script setup lang="ts">
import { computed } from "vue"
import { useI18n } from "@/composables/i18n/useI18n"
import type { UdfCache } from "@/composables/features/scaffold/useUdfCache"
import ScaffoldField from "./ScaffoldField.vue"
import UdfFunctionList from "./UdfFunctionList.vue"
import type { UdfSelection } from "./contracts"

/** 展示并维护导入草稿, 由调用方提供提交动作, 缓存过期时先核验再继续. */
const model = defineModel<UdfSelection[]>({ required: true })
const props = defineProps<{
    cache: UdfCache
    sourceLabel: (id: string) => string
    selectionFields: (row: number) => string[]
    locked: boolean
    operationLocked?: boolean
    canBrowse: boolean
    modelConfiguration?: boolean
    selectionCount: number
}>()
defineSlots<{ actions(props: { canSubmit: boolean }): unknown }>()
const emit = defineEmits<{ browse: [] }>()
const { t } = useI18n()
// 编号独立于包来源连续累计, 移除或重排后随真实选择同步更新.
const selectionStarts = computed(() => {
    let start = 1
    return model.value.map((item) => {
        const current = start
        start += item.functions.length
        return current
    })
})
/** 只移除用户明确选中的包, 忙碌时保留原草稿. */
function remove(item: UdfSelection): void {
    if (!props.locked) model.value = model.value.filter((other) => other !== item)
}
</script>
<template>
    <div class="udf-list-heading">
        <h3>{{ t("scaffold.selected") }} <span class="muted">{{ selectionCount }}</span></h3>
        <el-button v-if="canBrowse" :disabled="locked" :class="{ 'operation-lock': operationLocked }" @click="emit('browse')">{{
            t("scaffold.searchFunctions")
        }}</el-button>
    </div>
    <p v-if="!model.length" class="muted">{{ t(modelConfiguration ? "scaffold.noSelectedModelFunctions" : "scaffold.noSelectedFunctions") }}</p>
    <ScaffoldField
        v-for="(item, index) in model"
        :key="`${item.source}/${item.packageId}`"
        field="packageId"
        :aliases="selectionFields(index + 1)"
        :row="index + 1"
        tag="div"
        class="scaffold-selection udf-selected-package"
    >
        <header class="udf-selected-package-heading">
            <div class="udf-selected-package-title">
                <h4>{{ item.source === "local" ? item.functions[0] : item.packageId }}</h4>
                <span class="muted">{{ sourceLabel(item.source) }}</span>
                <el-tag effect="plain">{{ cache.versionLabel(item) }}</el-tag>
                <span class="muted">{{ t("scaffold.packageFunctionCount", { count: item.functions.length }) }}</span>
            </div>
            <el-button
                :class="{ 'operation-lock': operationLocked }"
                :disabled="locked"
                :aria-label="t('scaffold.removeSelectedPackage', { name: item.source === 'local' ? item.functions[0]! : item.packageId })"
                @click="remove(item)"
                >{{ t("scaffold.remove") }}</el-button
            >
        </header>
        <UdfFunctionList :functions="item.functions" :start="selectionStarts[index]" />
    </ScaffoldField>
    <p v-if="!cache.valid.value" class="udf-stale" role="status">{{ t("scaffold.staleSelection") }}</p>
    <el-button v-if="!cache.valid.value" :disabled="locked" @click="cache.prepare">{{ t("scaffold.revalidate") }}</el-button>
    <div class="scaffold-toolbar udf-selected-actions">
        <slot name="actions" :can-submit="cache.valid.value"><p v-if="!modelConfiguration" class="muted">{{ t("scaffold.createUdfHint") }}</p></slot>
    </div>
    <p class="muted">{{ t(modelConfiguration ? "scaffold.existingUdfCompatibility" : "scaffold.compatibilityHint") }}</p>
</template>
