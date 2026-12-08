<!--
 * FilePath    : pbi-utils\web\src\app\LocalDateRelationships.vue
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 按日期表列出报表保护原因、独立关系或将移除的配套关系, 不改变关系或推断筛选方向.
-->
<script setup lang="ts">
import { computed } from "vue"
import { isLocalDateTable, type DateRelationship, type ReportSkip } from "@/bridge/modelAccess"
import { useI18n } from "@/composables/i18n/useI18n"

import LocalDateTableList from "./LocalDateTableList.vue"
const props = defineProps<{ relationships: DateRelationship[]; removalTables?: string[]; reportSkips?: ReportSkip[] }>()
const hasUnknown = computed(() => props.reportSkips?.some((item) => item.status === "unknown"))
const { t } = useI18n()

/** 移除组严格采用确认名单. 保留组按表合并报表和关系信息, 同表只计一次, 自关联只列一次. */
const groups = computed(() => {
    const result = new Map<string, { table: string; reasons: Set<string>; references: Set<string> }>()
    /** 按模型名称忽略大小写匹配, 展示首次读取的原名. */
    function entry(table: string) {
        const key = table.toLowerCase()
        let item = result.get(key)
        if (!item) {
            item = { table, reasons: new Set(), references: new Set() }
            result.set(key, item)
        }
        return item
    }
    for (const name of props.removalTables ?? []) entry(name)
    for (const skip of props.reportSkips ?? []) {
        const item = entry(skip.table)
        item.reasons.add(t(skip.status === "used" ? "model.localDateReportUsed" : "model.localDateReportUnknown"))
        for (const reference of skip.references) item.references.add(reference)
    }
    for (const { fromTable, fromColumn, toTable, toColumn, isActive } of props.relationships) {
        const ends = [[fromTable, fromColumn, toTable, toColumn] as const]
        if (fromTable.toLowerCase() !== toTable.toLowerCase()) ends.push([toTable, toColumn, fromTable, fromColumn])
        for (const [name, column, table, field] of ends) {
            if (!isLocalDateTable(name)) continue
            if (props.removalTables && !result.has(name.toLowerCase())) continue
            const group = entry(name)
            if (!props.removalTables) group.reasons.add(t("model.localDateIndependent"))
            group.references.add(`[${column}] — ${table}[${field}] · ${t(isActive ? "model.active" : "model.inactive")}`)
        }
    }
    return [...result.values()].map(({ table, reasons, references }) => ({ table, reason: [...reasons].join(" · "), references: [...references] }))
})
</script>
<template>
    <LocalDateTableList
        class="local-date-links"
        :title="removalTables ? 'model.localDateToRemove' : 'model.localDateKept'"
        :items="groups"
        :note="hasUnknown ? t('model.localDateReportHelp') : undefined"
    />
</template>
