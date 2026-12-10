<!--
 * FilePath    : pbi-utils\web\src\features\scaffold\UdfLibrary.vue
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 复用 UDF 来源浏览、精确详情和本地函数管理, 由导入入口启用选择.
-->
<script setup lang="ts">
import { computed, onActivated, onDeactivated, onMounted, ref, watch } from "vue"
import type { BridgeClient } from "@/bridge/client"
import { scrollToWorkspaceSection } from "@/ui/scrollToWorkspaceSection"
import { useI18n } from "@/composables/i18n/useI18n"
import { useMessageNotices } from "@/composables/ui/useMessageNotices"
import UiIcon from "@/ui/UiIcon.vue"
import UiSearchInput from "@/ui/UiSearchInput.vue"
import UdfSelectedPackages from "./UdfSelectedPackages.vue"
import UdfLocalBrowser from "./UdfLocalBrowser.vue"
import UdfRevalidationDialog from "./UdfRevalidationDialog.vue"
import UdfPackageDetailDialog from "./UdfPackageDetailDialog.vue"
import UdfTagDialog from "./UdfTagDialog.vue"
import { formatLocalDateTime } from "@/ui/localDateTime"
import { useUdfCache } from "@/composables/features/scaffold/useUdfCache"
import UdfCatalogBrowser from "./UdfCatalogBrowser.vue"
import UdfSourceManager from "./UdfSourceManager.vue"
import UdfLocalManager from "./UdfLocalManager.vue"
import UdfBulkImportDialog from "./UdfBulkImportDialog.vue"
import type { UdfSelection } from "./contracts"
import { useUdfState } from "@/composables/features/scaffold/useUdfState"
import { useUdfRequests } from "@/composables/features/scaffold/useUdfRequests"
import { useUdfCatalog } from "@/composables/features/scaffold/useUdfCatalog"
import { useLocalUdfLibrary } from "@/composables/features/scaffold/useLocalUdfLibrary"
import { useUdfSources } from "@/composables/features/scaffold/useUdfSources"
import { useUdfBulkImport } from "@/composables/features/scaffold/useUdfBulkImport"
import "./udf.scss"
/** 组合来源、目录与本地库; 只为导入入口启用草稿选择, 并报告请求和模态占用. */
const model = defineModel<UdfSelection[]>({ default: () => [] })
const props = withDefaults(
    defineProps<{
        bridge: BridgeClient
        disabled?: boolean
        operationLocked?: boolean
        active?: boolean
        modelConfiguration?: boolean
        browseOnly?: boolean
    }>(),
    { active: true },
)
defineSlots<{ actions(props: { canSubmit: boolean }): unknown }>()
const emit = defineEmits<{ busy: [value: boolean]; validity: [value: boolean] }>()
const { t } = useI18n()
const { browseOnly } = props
const visible = ref(true)
const automaticReading = ref(true)
const state = useUdfState(props.bridge, model, () => props.disabled === true || !visible.value, browseOnly)
const requests = useUdfRequests(
    state,
    (value) => emit("busy", value),
    // 输入搜索静默读取本地目录, 继续复用串行请求和错误反馈.
    () => visible.value && props.active && !automaticReading.value && !state.searching.value,
)
const catalog = useUdfCatalog(state, requests)
const cache = useUdfCache(state, requests, catalog.load)
const bulk = browseOnly ? undefined : useUdfBulkImport(state, requests)
const local = useLocalUdfLibrary(state, requests, catalog.commitSelection)
const sourceActions = useUdfSources(state, requests, local.listLocal, cache.load)
const { source, sources, busy, locked, error, query, searching, uncertain, catalogStatus } = state
const searchPlaceholder = computed(() => t(source.value === "local" ? "scaffold.functionNameSearch" : "scaffold.packageSearch"))
const browseSection = ref<HTMLElement>()
const selectedSection = ref<HTMLElement>()
// 已初始化的目录不受当前搜索结果影响; 本地条目可独立于远端目录浏览.
const canBrowse = computed(() => state.locals.value.length > 0 || catalogStatus.value?.initialized === true || (browseOnly && source.value === "local"))
// 切换到空来源时仍允许查看和移除其他来源的已选草稿.
const showSelection = computed(() => !browseOnly && (canBrowse.value || model.value.length > 0))
const selectionCount = computed(() => model.value.reduce((total, item) => total + item.functions.length, 0))
/** 页内跳转保留目录、草稿和请求; 焦点随目标移动, 在途不改变操作上下文. */
function jumpTo(section: HTMLElement | undefined): void {
    if (locked.value || !section) return
    scrollToWorkspaceSection(section)
    section.focus({ preventScroll: true })
}
const { changeSource, openSources, sourceLabel, listSources } = sourceActions
const { listLocal } = local
// 来源、编辑器和批量导入共享同一错误通道, 只在此处提示一次.
useMessageNotices("scaffold.udf", () => [{ key: "error", message: error.value, type: "error" }], { ready: () => visible.value })
// 仅在当前来源确认为未初始化且页面可操作时提示; 同一来源配置不因搜索、切页或翻译重复提醒, 不自动发起更新.
useMessageNotices(
    "scaffold.udf.firstUpdate",
    () => [
        catalogStatus.value?.initialized === false &&
            state.currentSource.value?.kind !== "local" &&
            !!state.currentSource.value?.baseUrl?.trim() && {
                key: JSON.stringify([source.value, state.currentSource.value.baseline, state.currentSource.value.baseUrl]),
                message: t("scaffold.catalogFirstUpdateRequired"),
                once: true,
            },
    ],
    { ready: () => visible.value && props.active !== false && !locked.value && !props.operationLocked && !state.uncertain.value },
)
if (!browseOnly) watch(cache.valid, (value) => emit("validity", value), { immediate: true })
/** 首次读取本地资料, 侧栏返回时保留已读界面并检查外部变更; 失败沿共享请求通道反馈.
 * @param reopening 是否返回已挂载的侧栏.
 */
async function readOnEntry(reopening: boolean): Promise<void> {
    if (reopening && state.uncertain.value) return
    automaticReading.value = true
    try {
        const previousSource = state.currentSource.value
        await listSources()
        if (!visible.value || state.lifecycle.disposed) return
        if (!reopening) await cache.initialize()
        else if (previousSource && previousSource.baseline !== state.currentSource.value?.baseline) {
            if (!state.currentSource.value) source.value = ""
            await changeSource()
        } else await cache.reloadIfChanged()
        if (visible.value && !state.lifecycle.disposed) await listLocal()
    } finally {
        automaticReading.value = false
    }
}
onMounted(() => readOnEntry(false))
if (browseOnly) {
    let activatedBefore = false
    onActivated(() => {
        visible.value = true
        if (activatedBefore) return readOnEntry(true)
        activatedBefore = true
    })
    onDeactivated(() => {
        visible.value = false
        catalog.cancelPendingSearch()
    })
}
</script>
<template>
    <div class="udf-step" :aria-busy="busy">
        <section class="udf-source-section" :aria-label="t('scaffold.sourceAndUpdates')">
            <div class="scaffold-toolbar udf-source-toolbar">
                <label class="udf-source-picker"
                    >{{ t("scaffold.source") }}
                    <el-select
                        v-model="source"
                        data-test="udf-source"
                        :placeholder="t('scaffold.chooseSource')"
                        :class="{ 'operation-lock': operationLocked || busy }"
                        :disabled="locked"
                        @change="changeSource"
                    >
                        <el-option v-for="item in sources" :key="item.id" :value="item.id" :label="sourceLabel(item.id)" />
                    </el-select>
                </label>
                <el-button
                    data-test="udf-refresh"
                    :class="{ 'operation-lock': operationLocked || busy }"
                    :disabled="locked || state.uncertain.value"
                    @click="cache.refresh"
                    ><UiIcon name="refresh-cw" monochrome />{{ t("scaffold.refreshSource") }}</el-button
                >
                <el-button data-test="udf-manage-sources" :class="{ 'operation-lock': operationLocked || busy }" :disabled="locked" @click="openSources">{{
                    t("scaffold.sourceManager")
                }}</el-button>
                <el-button data-test="udf-create-local" :class="{ 'operation-lock': operationLocked || busy }" :disabled="locked" @click="local.edit()"
                    ><UiIcon name="plus" monochrome />{{ t("scaffold.newFunction") }}</el-button
                >
                <el-button v-if="showSelection" :disabled="locked" :class="{ 'operation-lock': operationLocked || busy }" @click="jumpTo(selectedSection)">
                    {{ t("scaffold.selectedFunctionsLink", { count: selectionCount }) }}
                </el-button>
            </div>

            <p v-if="catalogStatus?.initialized && source !== 'local'" class="muted" role="status">
                {{ t("scaffold.catalogSummary", { packages: catalogStatus.packageCount, functions: catalogStatus.functionCount }) }} ·
                {{ t("scaffold.lastUpdated") }}: {{ formatLocalDateTime(catalogStatus.retrievedAt) }}
                <template v-if="source === 'daxlib' && catalogStatus.usedMirror"> · {{ t("scaffold.catalogMirrorSource") }}</template>
            </p>
            <p v-else-if="catalogStatus?.initialized === false" class="muted">{{ t("scaffold.catalogFirstUse") }}</p>
            <section v-if="state.uncertain.value" class="udf-stale" role="status">
                <p>{{ cache.failureMessage.value }}</p>
                <el-button :disabled="busy" @click="cache.verify">{{ t("scaffold.verifyCatalog") }}</el-button>
            </section>
        </section>
        <section v-if="canBrowse" ref="browseSection" tabindex="-1" class="udf-browse-section" :aria-label="t('scaffold.searchFunctions')">
            <h3>{{ t("scaffold.searchFunctions") }}</h3>
            <div class="scaffold-toolbar udf-search">
                <UiSearchInput
                    :model-value="query"
                    :reset-key="state.searchReset.value"
                    :class="{ 'operation-lock': operationLocked || busy }"
                    :disabled="(locked && !searching) || uncertain"
                    :aria-label="searchPlaceholder"
                    :placeholder="searchPlaceholder"
                    clearable
                    @draft="catalog.updateSearchDraft"
                    @update:model-value="catalog.applySearch"
                />
            </div>
            <template v-if="source !== 'local'">
                <UdfCatalogBrowser
                    :state="state"
                    :catalog="catalog"
                    :local="local"
                    :browse-only="browseOnly"
                    :operation-locked="operationLocked"
                    @select-source="bulk?.prepare()"
                />
            </template>
            <template v-else>
                <section class="udf-browser" :aria-label="t('scaffold.local')">
                    <header class="udf-list-heading">
                        <h4>{{ t("scaffold.local") }}</h4>
                        <div class="scaffold-toolbar udf-list-actions">
                            <el-button :class="{ 'operation-lock': operationLocked || busy }" :disabled="locked" @click="listLocal"
                                ><UiIcon name="refresh-cw" monochrome />{{ t("scaffold.refresh") }}</el-button
                            >
                            <el-button
                                v-if="bulk"
                                :class="{ 'operation-lock': operationLocked || busy }"
                                :disabled="locked || !state.currentSource.value"
                                @click="bulk.prepare"
                                >{{ t("scaffold.bulkImport") }}</el-button
                            >
                        </div>
                    </header>
                    <UdfLocalBrowser
                        v-model:details-open="state.localDetailOpen.value"
                        :items="state.locals.value"
                        :selections="model"
                        :browse-only="browseOnly"
                        :active-versions="state.localPackageTags.value"
                        :query="state.searchQuery.value"
                        :empty-label="browseOnly && !state.locals.value.length ? t('scaffold.localLibraryEmpty') : undefined"
                        :disabled="locked"
                        :busy="busy"
                        :operation-locked="operationLocked || busy"
                        :version-locked="state.tagPickerOpen.value || state.uncertain.value"
                        @select="local.toggleLocal"
                        @versions="local.openTags"
                        @detail-versions="local.openTags($event, true)"
                        @select-page="local.selectPage"
                        @edit="local.edit"
                        @create="local.edit()"
                        :read-install-tmdl="local.readInstallTmdl"
                        :read-detail="local.readDetail"
                        @delete="local.confirmRemoval"
                    />
                </section>
            </template>
        </section>
        <section v-if="showSelection" ref="selectedSection" tabindex="-1" class="udf-selected" aria-live="polite">
            <UdfSelectedPackages
                v-model="model"
                :cache="cache"
                :source-label="sourceLabel"
                :selection-fields="catalog.selectionFields"
                :locked="locked"
                :operation-locked="operationLocked || busy"
                :can-browse="canBrowse"
                :model-configuration="modelConfiguration"
                :selection-count="selectionCount"
                @browse="jumpTo(browseSection)"
            >
                <template v-if="$slots.actions" #actions="scope"><slot name="actions" v-bind="scope" /></template>
            </UdfSelectedPackages>
        </section>
    </div>
    <UdfRevalidationDialog v-if="!browseOnly" :actions="cache" />
    <UdfPackageDetailDialog
        v-model="state.detailOpen.value"
        :details="state.detail.value"
        :readme-images="state.detailImages.value"
        :busy="busy"
        :choose-version="catalog.openDetailTags"
        :version-locked="state.tagPickerOpen.value || state.uncertain.value"
        :read-install-tmdl="catalog.readInstallTmdl"
    />
    <UdfTagDialog :state="state" :catalog="catalog" :local="local" :browse-only="browseOnly" />
    <UdfSourceManager :state="state" :actions="sourceActions" />
    <UdfLocalManager :state="state" :actions="local" :source-label="sourceLabel" />
    <UdfBulkImportDialog v-if="bulk" :state="state" :actions="bulk" :cancel="requests.cancel" :source-label="sourceLabel(source)" />
</template>
