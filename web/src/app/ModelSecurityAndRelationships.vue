<!--
 * FilePath    : pbi-utils\web\src\app\ModelSecurityAndRelationships.vue
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 只读展示模型关系、角色、行筛选表达式和对象权限.
-->
<script setup lang="ts">
import { computed } from "vue"
import type { ProjectSnapshot } from "@/bridge/client"
import { useI18n } from "@/composables/i18n/useI18n"
import UiDisclosure from "@/ui/UiDisclosure.vue"
import UiPanel from "@/ui/UiPanel.vue"
import ModelRolesPanel from "./ModelRolesPanel.vue"

/** 使用当前模型的完整快照渲染, 不发起读取或写入. 未知枚举保留引擎原值. */
const props = defineProps<{ model: ProjectSnapshot["model"]; limited?: boolean }>()
const relationshipCount = computed(() => (props.limited ? null : props.model.relationshipCount))
const roleCount = computed(() => (props.limited ? null : props.model.roleCount))
const { t } = useI18n()

// TOM 的单向筛选由 To 端传播到 From 端, 与字段排列顺序相反.
const labels = new Map([
    ["OneDirection", "model.singleDirection"],
    ["BothDirections", "model.bothDirections"],
    ["Automatic", "model.automatic"],
    ["None", "model.none"],
])

/** 按引擎枚举返回本地化标签, 空值使用统一未知标记. */
function label(value: string): string {
    const key = labels.get(value)
    return key ? t(key) : value || t("powerbi.unknown")
}

/** 将关系单端基数转成 Power BI 使用的 1 或 *, 未识别值原样展示. */
function cardinality(value: string): string {
    return value === "One" ? "1" : value === "Many" ? "*" : value || t("powerbi.unknown")
}
</script>
<template>
    <UiPanel class="relationships-panel">
        <UiDisclosure>
            <template #summary>
                <h2>{{ t("powerbi.relationships") }} ({{ relationshipCount ?? t("powerbi.unknown") }})</h2>
            </template>
            <div class="relationship-details">
                <p v-if="relationshipCount === null">{{ t("model.relationshipsUnavailable") }}</p>
                <p v-else-if="!model.relationships.length">{{ t("model.noRelationships") }}</p>
                <div v-else class="relationship-scroll">
                    <table :aria-label="t('powerbi.relationships')">
                        <thead>
                            <tr>
                                <th scope="col" class="endpoint">{{ t("model.fromField") }}</th>
                                <th scope="col">{{ t("model.crossFilter") }}</th>
                                <th scope="col" class="endpoint">{{ t("model.toField") }}</th>
                                <th scope="col">{{ t("model.cardinality") }}</th>
                                <th scope="col">{{ t("model.relationState") }}</th>
                                <th scope="col" class="relationship-name">{{ t("model.relationName") }}</th>
                            </tr>
                        </thead>
                        <tbody>
                            <tr v-for="row in model.relationships" :key="row.name">
                                <td class="endpoint"><strong>{{ row.fromTable }}</strong>[{{ row.fromColumn }}]</td>
                                <td>{{ label(row.crossFilteringBehavior) }}</td>
                                <td class="endpoint"><strong>{{ row.toTable }}</strong>[{{ row.toColumn }}]</td>
                                <td>{{ cardinality(row.fromCardinality) }}:{{ cardinality(row.toCardinality) }}</td>
                                <td>
                                    <el-tag :type="row.isActive ? 'success' : 'info'" size="small">{{
                                        t(row.isActive ? "model.active" : "model.inactive")
                                    }}</el-tag>
                                </td>
                                <td class="relationship-name">{{ row.name }}</td>
                            </tr>
                        </tbody>
                    </table>
                </div>
            </div>
        </UiDisclosure>
    </UiPanel>
    <ModelRolesPanel :count="roleCount" :roles="model.roles" />
</template>
<style scoped lang="scss">
.relationship-details {
    margin-top: 16px;
}
.relationship-scroll {
    overflow: auto;
}
table {
    width: 100%;
    min-width: 920px;
    border-collapse: collapse;
    table-layout: fixed;
    line-height: 1.55;
}
th,
td {
    padding: 10px 8px;
    text-align: center;
    overflow-wrap: anywhere;
    border-bottom: 1px solid var(--el-border-color-lighter);
}
th {
    background: var(--el-fill-color-light);
}
th,
strong {
    font-weight: 600;
}
tbody tr:nth-child(even) {
    background: var(--el-fill-color-lighter);
}
.endpoint,
.relationship-name {
    width: 20%;
    text-align: left;
}
td.relationship-name {
    color: var(--el-text-color-regular);
    font-size: 12px;
}
p {
    margin: 0;
}
</style>
