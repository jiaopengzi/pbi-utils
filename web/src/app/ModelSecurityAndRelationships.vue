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
import CodeBlock from "@/features/code/CodeBlock.vue"
import UiPanel from "@/ui/UiPanel.vue"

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
    ["Default", "model.permissionDefault"],
    ["Read", "model.permissionRead"],
    ["ReadRefresh", "model.permissionReadRefresh"],
    ["Refresh", "model.permissionRefresh"],
    ["Administrator", "model.permissionAdministrator"],
])

/** 按引擎枚举返回本地化标签, 空值使用统一未知标记. */
function label(value: string): string {
    const key = labels.get(value)
    return key ? t(key) : value || t("powerbi.unknown")
}

/** 将关系单端基数转成 1 或 N, 未识别值原样展示. */
function cardinality(value: string): string {
    return value === "One" ? "1" : value === "Many" ? "N" : value || t("powerbi.unknown")
}
</script>
<template>
    <UiPanel class="relationships-panel">
        <h2>{{ t("powerbi.relationships") }} ({{ relationshipCount ?? t("powerbi.unknown") }})</h2>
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
                        <th scope="col">{{ t("model.securityFilter") }}</th>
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
                            <el-tag :type="row.isActive ? 'success' : 'info'" size="small">{{ t(row.isActive ? "model.active" : "model.inactive") }}</el-tag>
                        </td>
                        <td>{{ label(row.securityFilteringBehavior) }}</td>
                        <td class="relationship-name">{{ row.name }}</td>
                    </tr>
                </tbody>
            </table>
        </div>
    </UiPanel>
    <UiPanel class="roles-panel">
        <h2>{{ t("powerbi.roles") }} ({{ roleCount ?? t("powerbi.unknown") }})</h2>
        <p v-if="roleCount === null">{{ t("model.rolesUnavailable") }}</p>
        <p v-else-if="!model.roles.length">{{ t("model.noRoles") }}</p>
        <template v-else>
            <article v-for="role in model.roles" :key="role.name">
                <header>
                    <h3>{{ role.name }}</h3>
                    <span>{{ t("model.modelPermission") }} · {{ label(role.modelPermission) }}</span>
                </header>
                <p v-if="role.description" class="description">{{ role.description }}</p>
                <p v-if="!role.tablePermissions.length">{{ t("model.noTablePermissions") }}</p>
                <section v-for="permission in role.tablePermissions" :key="permission.table" class="table-permission">
                    <header>
                        <h4>{{ t("model.tableName") }} · {{ permission.table }}</h4>
                        <span>{{ t("model.metadataPermission") }} · {{ label(permission.metadataPermission) }}</span>
                    </header>
                    <dl v-if="permission.columnPermissions.length">
                        <template v-for="column in permission.columnPermissions" :key="column.column">
                            <dt>{{ t("model.columnName") }} · {{ column.column }}</dt>
                            <dd>{{ t("model.metadataPermission") }} · {{ label(column.metadataPermission) }}</dd>
                        </template>
                    </dl>
                    <div class="row-filter">
                        <span>{{ t("model.rowFilter") }}</span>
                        <CodeBlock v-if="permission.filterExpression" :code="permission.filterExpression" language="dax" />
                        <span v-else>{{ t("model.notSet") }}</span>
                    </div>
                </section>
            </article>
        </template>
    </UiPanel>
</template>
<style scoped lang="scss">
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
strong,
h3,
h4 {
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
p,
h3,
h4,
dd {
    margin: 0;
}
article {
    display: grid;
    gap: 12px;
    overflow-wrap: anywhere;
    line-height: 1.6;
    & + article {
        margin-top: 20px;
        padding-top: 20px;
        border-top: 1px solid var(--el-border-color);
    }
}
header,
.row-filter {
    display: flex;
    align-items: baseline;
    flex-wrap: wrap;
    gap: 8px 24px;
}
h3 {
    font-size: 15px;
}
h4 {
    font-size: 14px;
}
.description {
    white-space: pre-wrap;
}
.table-permission {
    min-width: 0;
    padding: 12px 16px;
    border: 1px solid var(--el-border-color-light);
    border-radius: var(--el-border-radius-base);
}
dl {
    display: grid;
    grid-template-columns: minmax(0, 1fr) minmax(0, 2fr);
    gap: 6px 16px;
}
.row-filter {
    margin-top: 12px;
    :deep(.code-block) {
        flex: 1 1 100%;
        margin: 0;
    }
}
</style>
