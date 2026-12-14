<!--
 * FilePath    : pbi-utils\web\src\features\scaffold\BaseMeasureSelect.vue
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 时间智能和计算组共用的基础度量多选及已生成期间数展示.
-->
<script setup lang="ts">
import { computed } from "vue"
import UiSelectOptionLabel from "@/ui/UiSelectOptionLabel.vue"
import UiSearchSelect from "@/ui/UiSearchSelect.vue"
import { nameKey } from "./validationRules"
import { useI18n } from "@/composables/i18n/useI18n"

/** 选项由各入口核验, 已选标签和候选项共用期间计数, 锁定期间不回传迟到选择. */
const props = defineProps<{
    modelValue: string[]
    baseMeasures: readonly { name: string; count?: number }[]
    disabled: boolean
    locked: boolean
    label?: string
    /** 计算组独占整行时可显示更多标签, 时间智能保留原来的四项. */
    maxCollapseTags?: number
}>()
const emit = defineEmits<{ "update:modelValue": [names: string[]] }>()
const { t } = useI18n()
const counts = computed(() => new Map(props.baseMeasures.map(({ name, count }) => [nameKey(name), count])))
/** 仅将本轮可选名称交还给父级, 移除标签和点外关闭保持原控件行为. */
function update(names: string[]): void {
    if (!props.disabled && names.every((name) => counts.value.has(nameKey(name)))) emit("update:modelValue", names)
}
</script>
<template>
    <UiSearchSelect
        :model-value="modelValue"
        @update:model-value="update"
        :aria-label="label ?? t('scaffold.baseMeasures')"
        :placeholder="t('scaffold.baseMeasuresPlaceholder')"
        :class="{ 'operation-lock': locked }"
        :disabled="disabled"
        multiple
        fit-input-width
        collapse-tags
        collapse-tags-tooltip
        :max-collapse-tags="maxCollapseTags ?? 4"
        :tag-tooltip="{ popperStyle: { maxWidth: 'calc(100vw - 32px)', maxHeight: '40vh', overflowY: 'auto' } }"
    >
        <template #label="{ label, value }">
            <span class="scaffold-base-measure-selection">
                <span :title="label">{{ label }}</span>
                <span v-if="counts.get(nameKey(value))" class="scaffold-base-measure-count">
                    {{ t("scaffold.periodGeneratedCount", { count: counts.get(nameKey(value)) ?? 0 }) }}
                </span>
            </span>
        </template>
        <el-option v-for="{ name, count } in baseMeasures" :key="name" :label="name" :value="name">
            <span class="scaffold-base-measure-option" :title="name">
                <UiSelectOptionLabel :text="name" />
                <el-tag v-if="count" size="small" type="info" effect="plain">
                    {{ t("scaffold.periodGeneratedCount", { count }) }}
                </el-tag>
            </span>
        </el-option>
    </UiSearchSelect>
</template>
<style scoped lang="scss">
.scaffold-base-measure-selection,
.scaffold-base-measure-option {
    display: flex;
    align-items: center;
    gap: 8px;

    > span:first-child {
        min-width: 0;
        overflow: hidden;
        text-overflow: ellipsis;
    }
}
.scaffold-base-measure-count {
    flex-shrink: 0;
    color: var(--el-text-color-secondary);
}
</style>
