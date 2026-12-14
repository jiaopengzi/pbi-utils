<!--
 * FilePath    : pbi-utils\web\src\features\configuration\CalculationMarkerReview.vue
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 在计算组旁核对当前公式与度量名称的标记差异, 选择仅回填当前草稿.
-->
<script setup lang="ts">
import { computed } from "vue"
import type { ProjectSnapshot } from "@/bridge/client"
import { useI18n } from "@/composables/i18n/useI18n"
import type { CalculationGroupId } from "../scaffold/contracts"
import { validUnitMarker } from "../scaffold/validationRules"

/** 对照宿主给出的原标记与分组名称. 不默认采纳推测, 操作锁定时禁止回传. */
const props = defineProps<{
    settings: NonNullable<ProjectSnapshot["model"]["auxiliarySettings"]>
    group: CalculationGroupId
    value: string
    decision?: string
    disabled: boolean
}>()
const emit = defineEmits<{ choose: [marker: string] }>()
const { t } = useI18n()
const choices = computed(() => props.settings.markerDifferences?.filter(({ group }) => group === props.group) ?? [])
const count = computed(() => choices.value.reduce((sum, item) => sum + item.measures.length, 0))
const configured = computed(() => (props.group === "Unit" ? props.settings.unitMarker : props.settings.dwmqhyMarkers?.period))
const resolved = computed(() => props.decision === props.value)
const custom = computed(() => validUnitMarker(props.value) && props.value !== configured.value && !choices.value.some((item) => item.marker === props.value))
</script>
<template>
    <el-alert
        v-if="configured && choices.length"
        :data-marker-review="group"
        class="marker-review"
        :type="resolved ? 'info' : 'warning'"
        :closable="false"
        show-icon
    >
        <template #title>{{ t("configuration.markerMismatch", { group, marker: configured, count }) }}</template>
        <div v-for="item in choices" :key="item.marker" class="marker-row">
            <details>
                <summary>{{ t("configuration.markerCandidates", { marker: item.marker, count: item.measures.length }) }}</summary>
                <ul>
                    <li v-for="name in item.measures" :key="name">{{ name }}</li>
                </ul>
            </details>
            <el-button
                size="small"
                :disabled="disabled"
                :type="resolved && decision === item.marker ? 'primary' : 'default'"
                @click="emit('choose', item.marker)"
                >{{ t("configuration.markerAdopt", { marker: item.marker }) }}</el-button
            >
        </div>
        <div class="marker-row">
            <span role="status">{{ resolved ? t("configuration.markerChosen", { marker: value }) : t("configuration.markerPending") }}</span>
            <el-button v-if="custom" size="small" :disabled="disabled" @click="emit('choose', value)">{{
                t("configuration.markerUseInput", { marker: value })
            }}</el-button>
            <el-button
                size="small"
                :disabled="disabled"
                :type="resolved && decision === configured ? 'primary' : 'default'"
                @click="emit('choose', configured)"
                >{{ t("configuration.markerRestore", { marker: configured }) }}</el-button
            >
        </div>
    </el-alert>
</template>
<style scoped lang="scss">
.marker-review {
    margin-block: 8px;
    overflow-wrap: anywhere;
    :deep(.el-alert__content) {
        flex: 1;
        min-width: 0;
    }
}
.marker-row {
    display: flex;
    flex-wrap: wrap;
    align-items: flex-start;
    gap: 8px;
    margin-top: 6px;
    > :first-child {
        flex: 1 1 20rem;
        min-width: 0;
    }
    summary {
        cursor: pointer;
    }
    ul {
        max-height: 9rem;
        overflow: auto;
        padding-left: 1.25rem;
    }
    .el-button {
        margin: 0;
        max-width: 100%;
        white-space: normal;
        height: auto;
    }
}
</style>
