<!--
 * FilePath    : pbi-utils\web\src\features\scaffold\UdfLocalBrowser.vue
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 本地同名逻辑包的名称模糊分页、当前版本选择、详情和就地管理.
-->
<script setup lang="ts">
import { computed, nextTick, onBeforeUnmount, ref, shallowRef, watch } from "vue"
import { useI18n } from "@/composables/i18n/useI18n"
import UdfPackageDetailDialog from "./UdfPackageDetailDialog.vue"
import UdfLocalActions from "./UdfLocalActions.vue"
import UdfLocalCard from "./UdfLocalCard.vue"
import { groupLocalUdfPackages, preferredLocalUdfEntry, type LocalUdfPackage } from "./udfLocalPackages"
import UdfFunctionPageActions from "./UdfFunctionPageActions.vue"
import { matchUdfFunction } from "./udfSearch"
import type { LocalUdfEntry, UdfSelection } from "./contracts"
/** 本地数据和远端快照分离; 过滤/分页不修改稳定ID、定义和隐藏选择. */
const props = defineProps<{
    items: LocalUdfEntry[]
    selections: UdfSelection[]
    query: string
    disabled: boolean
    operationLocked?: boolean
    busy?: boolean
    embedded?: boolean
    browseOnly?: boolean
    emptyLabel?: string
    activeVersions?: Record<string, string>
    readInstallTmdl?: (entry: LocalUdfEntry) => Promise<string | undefined>
}>()
const emit = defineEmits<{
    select: [item: LocalUdfEntry, checked: boolean]
    selectPage: [items: LocalUdfEntry[]]
    edit: [item: LocalUdfEntry]
    create: []
    delete: [item: LocalUdfEntry]
    versions: [current: LocalUdfEntry]
}>()
const detailsOpen = defineModel<boolean>("detailsOpen", { default: false })
const { t } = useI18n(),
    page = ref(1),
    size = ref(50),
    detail = shallowRef<LocalUdfEntry>()
let disposed = false
onBeforeUnmount(() => {
    disposed = true
})
/** 显式展示tag优先; 没有展示草稿时使用已选GUID和包默认规则, 不由展示变化替换已选项. */
function current(group: LocalUdfPackage): LocalUdfEntry {
    const selected = props.browseOnly
        ? undefined
        : props.selections.find((selection) => selection.source === "local" && group.versions.some((item) => item.id === selection.packageId))
    return preferredLocalUdfEntry(group, props.activeVersions?.[group.key] ?? selected?.packageId)
}
const filtered = computed(() =>
    groupLocalUdfPackages(props.items)
        .flatMap((group) => {
            const item = current(group)
            const { name, description, tmdl, metadata } = item.definition
            const match = matchUdfFunction(
                { name, description: [metadata?.description, metadata?.authors, metadata?.tags, description].join("\n"), expression: tmdl },
                props.query,
            )
            return match ? [{ group, item, match }] : []
        })
        .toSorted((first, second) => first.match.rank - second.match.rank),
)
const visible = computed(() => filtered.value.slice((page.value - 1) * size.value, page.value * size.value))
watch(
    () => props.query,
    () => {
        page.value = 1
    },
)
watch(
    () => filtered.value.length,
    () => {
        page.value = Math.min(page.value, Math.max(1, Math.ceil(filtered.value.length / size.value)))
    },
)
/** 禁用后拒绝迟到事件; 详情只显示读取时冻结的原文, 编辑仍重新读取宿主基线. */
function select(item: LocalUdfEntry, checked: boolean): void {
    if (!props.browseOnly && !props.disabled) emit("select", item, checked)
}
/** 冻结本次可见页的精确条目, 不改变搜索隐藏或其他页的选择; 父级原子验证完整候选. */
function selectPage(): void {
    if (!props.browseOnly && !props.disabled && visible.value.length)
        emit(
            "selectPage",
            visible.value.map((entry) => entry.item),
        )
}
function view(item: LocalUdfEntry): void {
    if (!props.disabled) {
        detail.value = item
        detailsOpen.value = true
    }
}
/** 先关闭详情并等待父级释放该模态的锁, 再按当前真实禁用状态交接编辑; 卸载/重复事件不发请求. */
async function actOnDetail(action: "create" | "edit" | "delete"): Promise<void> {
    const item = detail.value
    if (props.busy || !detailsOpen.value || !item) return
    detailsOpen.value = false
    await nextTick()
    if (disposed || props.disabled || props.busy || detailsOpen.value || detail.value !== item) return
    if (action === "edit") emit("edit", item)
    if (action === "delete") emit("delete", item)
    if (action === "create") emit("create")
}
function changePage(value: number): void {
    if (!props.disabled && Number.isInteger(value) && value > 0) page.value = value
}
function changeSize(value: number): void {
    if (!props.disabled && [50, 100, 200, 500].includes(value)) {
        size.value = value
        page.value = 1
    }
}
</script>
<template>
    <div class="udf-library-grid">
        <UdfLocalCard
            v-for="entry in visible"
            :key="entry.group.key"
            :entry="entry.item"
            :query="query"
            :browse-only="browseOnly"
            :disabled="disabled"
            :operation-locked="operationLocked"
            :checked="
                selections.some(
                    (selection) =>
                        selection.source === 'local' &&
                        selection.packageId === entry.item.id &&
                        selection.version === entry.item.definition.version &&
                        selection.baseline === entry.item.baseline &&
                        selection.functions.includes(entry.item.definition.name),
                )
            "
            @select="select(entry.item, $event)"
            @versions="!disabled && emit('versions', entry.item)"
            @details="view(entry.item)"
        />
    </div>
    <p v-if="!filtered.length && (!embedded || emptyLabel)" class="udf-empty" role="status">{{ emptyLabel ?? t("scaffold.noFunctions") }}</p>
    <UdfFunctionPageActions
        v-if="!embedded || filtered.length"
        :page="page"
        :page-size="size"
        :total="filtered.length"
        :has-items="visible.length > 0"
        :browse-only="browseOnly"
        :disabled="disabled"
        :operation-locked="operationLocked"
        @select-page="selectPage"
        @change-page="changePage"
        @change-size="changeSize"
    />
    <UdfPackageDetailDialog v-if="detail" v-model="detailsOpen" :local="detail" :busy="busy" :read-local-install-tmdl="readInstallTmdl">
        <template #local-actions>
            <UdfLocalActions :disabled="busy" :operation-locked="operationLocked" @action="actOnDetail" />
        </template>
    </UdfPackageDetailDialog>
</template>
