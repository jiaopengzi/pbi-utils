<!--
 * FilePath    : pbi-utils\web\src\app\ModelRolesPanel.vue
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 分组只读展示角色表、原始 DAX 及配置的访问权限.
-->
<script setup lang="ts">
import type { ProjectSnapshot } from "@/bridge/client"
import { useI18n } from "@/composables/i18n/useI18n"
import CodeBlock from "@/features/code/CodeBlock.vue"
import UiDisclosure from "@/ui/UiDisclosure.vue"
import UiPanel from "@/ui/UiPanel.vue"

/** count 为当前角色总数, null 表示来源未提供角色数据; roles 为当前模型的只读快照. */
defineProps<{ count: number | null; roles: ProjectSnapshot["model"]["roles"] }>()
const { t } = useI18n()
const modelPermissions = new Map([
    ["None", "model.none"],
    ["ReadRefresh", "model.permissionReadRefresh"],
    ["Refresh", "model.permissionRefresh"],
    ["Administrator", "model.permissionAdministrator"],
])
const columnPermissions = new Map([
    ["Default", "model.permissionDefault"],
    ["None", "model.roleAccessRestricted"],
])

/** 本地化已知权限, 未识别的引擎值按原文显示, 空值返回统一未知标记. */
function permissionLabel(value: string, labels: ReadonlyMap<string, string>): string {
    const key = labels.get(value)
    return key ? t(key) : value || t("powerbi.unknown")
}
</script>
<template>
    <UiPanel class="roles-panel">
        <UiDisclosure>
            <template #summary>
                <h2>{{ t("powerbi.roles") }} ({{ count ?? t("powerbi.unknown") }})</h2>
            </template>
            <div class="role-details">
                <p v-if="count === null">{{ t("model.rolesUnavailable") }}</p>
                <p v-else-if="!roles.length">{{ t("model.noRoles") }}</p>
                <template v-else>
                    <details v-for="role in roles" :key="role.name" class="role-group" :open="roles.length === 1">
                        <summary class="role-summary">
                            <span class="role-title">
                                <strong>{{ role.name }}</strong>
                                <span v-if="role.modelPermission !== 'Read'" class="permission-label">
                                    {{ t("model.modelPermission") }} · {{ permissionLabel(role.modelPermission, modelPermissions) }}
                                </span>
                            </span>
                            <span v-if="role.tablePermissions.length" class="role-table-count">
                                {{ t("model.roleTableCount", { count: role.tablePermissions.length }) }}
                            </span>
                        </summary>
                        <p v-if="role.description" class="role-description">{{ role.description }}</p>
                        <p v-if="!role.tablePermissions.length" class="role-empty">{{ t("model.noTablePermissions") }}</p>
                        <ul v-else class="role-table-list">
                            <li v-for="permission in role.tablePermissions" :key="permission.table" class="role-table-row">
                                <div class="role-table-name">
                                    <strong>{{ permission.table }}</strong>
                                    <span v-if="permission.metadataPermission !== 'Default'" class="permission-label">
                                        {{
                                            permission.metadataPermission === "None"
                                                ? t("model.roleMetadataRestricted")
                                                : `${t("model.metadataPermission")} · ${permission.metadataPermission || t("powerbi.unknown")}`
                                        }}
                                    </span>
                                </div>
                                <div class="role-table-details">
                                    <CodeBlock v-if="permission.filterExpression" :code="permission.filterExpression" language="dax" compact />
                                    <span v-else class="no-row-filter">{{ t("model.roleNoRowFilter") }}</span>
                                    <div v-if="permission.columnPermissions.length" class="column-permissions">
                                        <span>{{ t("model.roleColumnPermissions") }}</span>
                                        <dl>
                                            <div v-for="column in permission.columnPermissions" :key="column.column" class="permission-label">
                                                <dt>{{ column.column }}</dt>
                                                <dd>{{ permissionLabel(column.metadataPermission, columnPermissions) }}</dd>
                                            </div>
                                        </dl>
                                    </div>
                                </div>
                            </li>
                        </ul>
                    </details>
                </template>
            </div>
        </UiDisclosure>
    </UiPanel>
</template>
<style scoped lang="scss">
.role-details {
    margin-top: 16px;
}
p,
ul,
dl,
dd {
    margin: 0;
}
.role-group {
    border: 1px solid var(--el-border-color-lighter);
    border-radius: var(--el-border-radius-base);
    overflow-wrap: anywhere;

    & + .role-group {
        margin-top: 8px;
    }

    &[open] > .role-summary {
        border-bottom-color: var(--el-border-color-lighter);

        &::after {
            transform: rotate(45deg);
        }
    }
}
.role-summary {
    display: flex;
    align-items: center;
    gap: 12px;
    min-height: 40px;
    padding: 7px 14px;
    list-style: none;
    cursor: pointer;
    background: var(--el-fill-color-lighter);
    border-bottom: 1px solid transparent;
    border-radius: calc(var(--el-border-radius-base) - 1px);

    &::-webkit-details-marker {
        display: none;
    }

    &::after {
        flex: 0 0 6px;
        height: 6px;
        border-right: 1px solid currentColor;
        border-bottom: 1px solid currentColor;
        color: var(--el-text-color-regular);
        content: "";
        transform: rotate(-45deg);
    }

    &:hover {
        background: var(--el-fill-color-light);
    }

    &:focus-visible {
        outline: 2px solid var(--el-color-primary);
        outline-offset: -2px;
    }
}
.role-title {
    display: flex;
    align-items: center;
    flex: 1;
    flex-wrap: wrap;
    gap: 4px 10px;

    strong {
        font-size: 15px;
    }
}
.role-table-count,
.no-row-filter,
.column-permissions,
.role-description,
.role-empty {
    color: var(--el-text-color-regular);
}
.role-table-count {
    flex: none;
    font-variant-numeric: tabular-nums;
}
.role-description,
.role-empty {
    padding: 9px 14px;
}
.role-description {
    white-space: pre-wrap;
}
.role-table-list {
    padding: 0;
    list-style: none;
}
.role-table-row {
    display: grid;
    grid-template-columns: clamp(8rem, 18%, 12rem) minmax(0, 1fr);
    align-items: start;
    gap: 14px;
    padding: 7px 14px;

    & + .role-table-row {
        border-top: 1px solid var(--el-border-color-lighter);
    }
}
.role-table-name,
.role-table-details {
    display: grid;
    gap: 5px;
    min-width: 0;
}
.role-table-name {
    justify-items: start;
}
.role-table-name > strong,
.no-row-filter {
    padding-block: 7px;
}
.role-table-name > strong:has(+ .permission-label) {
    padding-bottom: 0;
}
.permission-label {
    max-width: 100%;
    padding: 2px 6px;
    background: var(--el-fill-color-light);
    border-radius: var(--el-border-radius-base);
    color: var(--el-text-color-regular);
    font-size: 12px;
}
.column-permissions,
.column-permissions dl,
.column-permissions .permission-label {
    display: flex;
    align-items: baseline;
    flex-wrap: wrap;
    gap: 4px 8px;
}
.column-permissions dd {
    color: var(--el-text-color-primary);
}
</style>
