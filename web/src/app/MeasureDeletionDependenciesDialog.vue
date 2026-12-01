<!--
 * FilePath    : pbi-utils\web\src\app\MeasureDeletionDependenciesDialog.vue
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 按待删除的度量值展示宿主预检识别的模型内引用.
-->
<script setup lang="ts">
import { computed } from "vue"
import type { MeasureDeletionDependencies } from "@/bridge/client"
import { useI18n } from "@/composables/i18n/useI18n"
import { measureKey } from "@/features/model/measureHierarchy"
import UiDialog from "@/ui/UiDialog.vue"

/** details 为本次删除预检的结构化拒绝原因; close 只关闭明细. */
const props = defineProps<{ details?: MeasureDeletionDependencies }>()
const emit = defineEmits<{ close: [] }>()
const { t } = useI18n()

/** 以表和度量值的完整身份分组去重, 分别保留目标及引用者的宿主顺序. */
const groups = computed(() => {
    const targets = new Map<string, { table: string; name: string; references: Map<string, { table: string; name: string }> }>()
    for (const row of props.details?.references ?? []) {
        const target = { table: row.targetTable, name: row.targetName }
        const key = measureKey(target)
        let group = targets.get(key)
        if (!group) {
            group = { ...target, references: new Map() }
            targets.set(key, group)
        }
        const referencing = { table: row.referencingTable, name: row.referencingName }
        group.references.set(measureKey(referencing), referencing)
    }
    return targets
})
</script>

<template>
    <UiDialog
        :model-value="!!details"
        :title="t('model.measureDeleteDependenciesTitle')"
        width="min(760px, calc(100vw - 32px))"
        scroll-reset-key="measure-deletion-dependencies"
        @update:model-value="!$event && emit('close')"
    >
        <template v-if="details">
            <p class="dependency-summary">{{ t("model.measureDeleteDependenciesIntro") }}</p>
            <div class="dependency-groups">
                <section v-for="[key, target] in groups" :key="key" class="dependency-group">
                    <h3>{{ target.table }} · {{ target.name }}</h3>
                    <ul>
                        <li v-for="[referenceKey, referencing] in target.references" :key="referenceKey">{{ referencing.table }} · {{ referencing.name }}</li>
                    </ul>
                </section>
            </div>
            <p v-if="details.hasOtherBlockers" class="dependency-note">{{ t("model.measureDeleteDependenciesOther") }}</p>
            <p v-if="details.truncated" class="dependency-note">{{ t("model.measureDeleteDependenciesTruncated") }}</p>
        </template>
        <template #footer>
            <el-button type="primary" @click="emit('close')">{{ t("model.measureDeleteDependenciesClose") }}</el-button>
        </template>
    </UiDialog>
</template>

<style scoped lang="scss">
.dependency-summary {
    margin: 0 0 16px;
}
.dependency-groups {
    display: grid;
    gap: 12px;
}
.dependency-group {
    min-width: 0;
    padding: 12px 16px;
    border: 1px solid var(--el-border-color);
    border-radius: var(--el-border-radius-base);
    h3 {
        margin: 0 0 6px;
        font-size: 14px;
        color: var(--el-text-color-primary);
    }
    ul {
        display: grid;
        gap: 4px;
        margin: 0;
        padding-inline-start: 20px;
    }
}
.dependency-note {
    margin: 12px 0 0;
    color: var(--el-text-color-secondary);
}
</style>
