<!--
 * FilePath    : pbi-utils\web\src\features\configuration\CalendarRelationshipWarning.vue
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 展示冻结基线中的日期关系及原定义, 收集明确的解除或换列选择.
-->
<script setup lang="ts">
import { computed, ref } from "vue"
import { useI18n } from "@/composables/i18n/useI18n"
import UiSelectOptionLabel from "@/ui/UiSelectOptionLabel.vue"
import UiSearchSelect from "@/ui/UiSearchSelect.vue"
import { useConnectionDraft } from "@/composables/app/useConnectionDrafts"
import UiDialog from "@/ui/UiDialog.vue"
import type { CalendarRelationshipConflict, CalendarRelationshipResolution } from "../scaffold/contracts"

/** 每次预检单独挂载. 关闭和复制仅影响界面, resolve 只返回完整的用户选择. */
const props = defineProps<{ table: string; conflicts: CalendarRelationshipConflict[] }>()
const emit = defineEmits<{ close: []; resolve: [items: CalendarRelationshipResolution[]] }>()
const { t } = useI18n()
const choices = ref<CalendarRelationshipResolution[]>(props.conflicts.map(({ name }) => ({ name, action: "replace" })))
useConnectionDraft("calendarRelationships", () =>
    choices.value.some((choice) => choice.action === "remove" || choice.fromColumn || choice.toColumn) ? choices.value : undefined,
)
const allSelected = computed(() => choices.value.length > 0 && choices.value.every((choice) => choice.action === "remove"))
const sides = ["from", "to"] as const
const copyStatus = ref("")
/** 将 TOM 的独立关系定义放入同一条 TMDL 命令, 保留各定义内部的缩进和相对层级. */
const backup = computed(() => {
    const definitions = props.conflicts.map((row) =>
        row.definitionTmdl
            .trimEnd()
            .split(/\r?\n/)
            .map((line) => (line ? "\t" + line : ""))
            .join("\n"),
    )
    return "createOrReplace\n" + definitions.join("\n\n")
})
const ready = computed(() =>
    choices.value.every(
        (choice, i) =>
            choice.action === "remove" ||
            sides.every(
                (side) =>
                    !props.conflicts[i]![side].candidates ||
                    props.conflicts[i]![side].candidates!.includes(choice[side === "from" ? "fromColumn" : "toColumn"] ?? ""),
            ),
    ),
)
const duplicate = computed(() => {
    const keys = choices.value.flatMap((choice, i) => {
        if (choice.action === "remove") return []
        const row = props.conflicts[i]!
        const from = JSON.stringify([row.from.table, choice.fromColumn ?? row.from.column])
        const to = JSON.stringify([row.to.table, choice.toColumn ?? row.to.column])
        return [JSON.stringify([from, to].toSorted())]
    })
    return new Set(keys).size !== keys.length
})

/** 全选解除关系, 已全部勾选时取消全部勾选, 保留已选的替换字段. */
function toggleSelectAll() {
    const action = allSelected.value ? "replace" : "remove"
    for (const choice of choices.value) choice.action = action
}

/** 复制预检基线中全部受影响关系的 TMDL, 失败保留弹窗和当前选择. */
async function copyBackup() {
    try {
        await navigator.clipboard.writeText(backup.value)
        copyStatus.value = "relationsCopied"
    } catch {
        copyStatus.value = "relationsCopyFailed"
    }
}

/** 仅返回明确解除或替换的字段, 防止切换选项后提交隐藏的旧字段. */
function submit() {
    if (!ready.value || duplicate.value) return
    emit(
        "resolve",
        choices.value.map((choice) => (choice.action === "remove" ? { name: choice.name, action: "remove" } : choice)),
    )
}
</script>

<template>
    <UiDialog :model-value="true" :title="t('configuration.relationsTitle')" width="min(1000px, calc(100vw - 32px))" @update:model-value="emit('close')">
        <el-alert type="warning" :closable="false" show-icon :title="t('configuration.relationsIntro', { table, count: conflicts.length })" />
        <div class="relation-toolbar">
            <el-button @click="copyBackup">{{ t("configuration.relationsCopy") }}</el-button>
            <el-button @click="toggleSelectAll">{{ t(allSelected ? "configuration.relationsDeselectAll" : "configuration.relationsSelectAll") }}</el-button>
            <span role="status">{{ copyStatus ? t("configuration." + copyStatus) : "" }}</span>
        </div>
        <el-input
            v-if="copyStatus === 'relationsCopyFailed'"
            type="textarea"
            :rows="5"
            readonly
            :model-value="backup"
            :aria-label="t('configuration.relationsCopy')"
        />
        <div class="relation-list">
            <section v-for="(row, index) in conflicts" :key="row.name" class="relation-row">
                <div class="relation-details">
                    <strong>{{ row.from.table }}[{{ row.from.column }}] → {{ row.to.table }}[{{ row.to.column }}]</strong>
                    <small>{{ row.name }}</small>
                </div>
                <div v-if="choices[index]!.action === 'replace'" class="relation-fields">
                    <template v-for="side in sides" :key="side">
                        <div v-if="row[side].candidates?.length" class="relation-field">
                            <span>{{ row[side].column }} →</span>
                            <UiSearchSelect
                                v-model="choices[index]![side === 'from' ? 'fromColumn' : 'toColumn']"
                                :aria-label="row[side].table + '[' + row[side].column + '] ' + t('configuration.relationsReplace')"
                                :placeholder="t('configuration.relationsSelect')"
                            >
                                <template #label="{ label }">
                                    <input
                                        class="relation-selected-value"
                                        readonly
                                        :value="label"
                                        :aria-label="t('configuration.relationsSelected', { column: row[side].column })"
                                        @mousedown.stop
                                        @click.stop
                                    />
                                </template>
                                <el-option v-for="name in row[side].candidates" :key="name" :value="name" :label="name">
                                    <UiSelectOptionLabel :text="name" />
                                </el-option>
                            </UiSearchSelect>
                        </div>
                    </template>
                </div>
                <el-checkbox
                    class="relation-remove"
                    :model-value="choices[index]!.action === 'remove'"
                    @update:model-value="choices[index]!.action = $event ? 'remove' : 'replace'"
                >
                    {{ t("configuration.relationsRemove") }}
                </el-checkbox>
            </section>
        </div>
        <p class="relation-note" role="status">{{ t(duplicate ? "configuration.relationsDuplicate" : "configuration.relationsNote") }}</p>
        <template #footer>
            <el-button @click="emit('close')">{{ t("configuration.relationsClose") }}</el-button>
            <el-button type="primary" :disabled="!ready || duplicate" @click="submit">{{ t("configuration.relationsNext") }}</el-button>
        </template>
    </UiDialog>
</template>

<style scoped lang="scss">
.relation-toolbar {
    display: flex;
    align-items: center;
    flex-wrap: wrap;
    gap: 12px;
    margin: 16px 0;
    .el-button {
        margin: 0;
    }
}
.relation-list {
    display: grid;
    gap: 10px;
    margin-top: 16px;
}
.relation-row {
    display: grid;
    grid-template-columns: minmax(0, 1fr) minmax(0, 1fr) auto;
    grid-template-areas: "details fields remove";
    align-items: center;
    gap: 12px 24px;
    padding: 16px 18px;
    border: 1px solid var(--el-border-color-light);
    border-radius: var(--el-border-radius-base);
    overflow-wrap: anywhere;
}
.relation-details {
    grid-area: details;
    display: grid;
    gap: 6px;
    color: var(--el-text-color-primary);
}
.relation-row small {
    color: var(--el-text-color-secondary);
}
.relation-remove {
    grid-area: remove;
    justify-self: start;
    margin: 0;
}
.relation-fields {
    grid-area: fields;
    display: grid;
    gap: 8px;
}
.relation-field {
    display: flex;
    flex-wrap: wrap;
    align-items: center;
    gap: 4px 8px;
}
.relation-field .el-select {
    flex: 1 1 160px;
    max-width: 280px;
    min-width: 0;
}
/* 收起时仅让字段文本接收原生选择操作, 两侧空白及箭头继续打开筛选. */
.relation-field :deep(.el-select__placeholder:not(.is-transparent)) {
    z-index: 1;
    pointer-events: none;
}
.relation-field :deep(.el-select__placeholder.is-transparent) .relation-selected-value {
    visibility: hidden;
}
.relation-selected-value {
    field-sizing: content;
    max-width: 100%;
    padding: 0;
    border: 0;
    background: transparent;
    color: inherit;
    font: inherit;
    cursor: text;
    user-select: text;
    pointer-events: auto;
}
.relation-note {
    margin: 16px 0 0;
    line-height: 1.5;
}
@media (max-width: 760px) {
    .relation-row {
        grid-template-columns: minmax(0, 1fr) auto;
        grid-template-areas: "details remove" "fields fields";
        gap: 8px 12px;
    }
}
</style>
