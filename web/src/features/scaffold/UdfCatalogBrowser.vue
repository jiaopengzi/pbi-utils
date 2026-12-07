<!--
 * FilePath    : pbi-utils\web\src\features\scaffold\UdfCatalogBrowser.vue
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 包级 UDF 目录卡片分页, 精确版本与完整详情按需读取, 隐藏选择保持.
-->
<script setup lang="ts">
import UdfLibraryCard from "./UdfLibraryCard.vue"
import UdfLocalBrowser from "./UdfLocalBrowser.vue"
import UdfFunctionPageActions from "./UdfFunctionPageActions.vue"
import { useI18n } from "@/composables/i18n/useI18n"
import UiIcon from "@/ui/UiIcon.vue"
import type { UdfState } from "@/composables/features/scaffold/useUdfState"
import type { UdfCatalog } from "@/composables/features/scaffold/useUdfCatalog"
import type { LocalUdfLibrary } from "@/composables/features/scaffold/useLocalUdfLibrary"
/** 展示宿主返回的包摘要; browseOnly 保留查询和分页, 仅导入流程发出选择意图. */
const props = defineProps<{ state: UdfState; catalog: UdfCatalog; local: LocalUdfLibrary; operationLocked?: boolean; browseOnly?: boolean }>()
const emit = defineEmits<{ selectSource: [] }>()
const {
    packageItems,
    model,
    source,
    query,
    searchQuery,
    searching,
    locals,
    prerelease,
    busy,
    locked,
    catalogStatus,
    currentSource,
    page,
    pageSize,
    total,
    packageTags,
    icons,
    uncertain,
} = props.state
const { t } = useI18n()
</script>
<template>
    <div class="scaffold-toolbar udf-search">
        <el-input
            v-model="query"
            :class="{ 'operation-lock': operationLocked || busy }"
            :disabled="(locked && !searching) || uncertain"
            :aria-label="t('scaffold.packageSearch')"
            :placeholder="t('scaffold.packageSearch')"
            clearable
            @keydown.enter.prevent="catalog.search"
            @compositionstart="catalog.compositionStart"
            @compositionend="catalog.compositionEnd"
        />
        <el-checkbox
            v-if="catalogStatus?.initialized"
            :model-value="prerelease"
            :disabled="locked || uncertain"
            :class="{ 'operation-lock': operationLocked || busy }"
            @update:model-value="prerelease = $event === true"
            @change="catalog.search"
            >{{ t("scaffold.prerelease") }}</el-checkbox
        >
        <el-button :class="{ 'operation-lock': operationLocked || busy }" :disabled="locked || uncertain" @click="catalog.search"
            ><UiIcon name="search" monochrome />{{ t("scaffold.search") }}</el-button
        >
    </div>
    <section class="udf-browser">
        <header v-if="catalogStatus?.initialized" class="udf-list-heading">
            <h4>{{ currentSource?.name ?? "-" }}</h4>
            <el-button
                v-if="!browseOnly"
                :disabled="locked || uncertain || !currentSource || !catalogStatus?.initialized"
                :class="{ 'operation-lock': operationLocked || busy }"
                @click="!browseOnly && !locked && !uncertain && currentSource && catalogStatus?.initialized && emit('selectSource')"
                >{{ t("scaffold.bulkImport") }}</el-button
            >
        </header>
        <div v-if="catalogStatus?.initialized" class="udf-library-grid">
            <UdfLibraryCard
                v-for="item in packageItems"
                :key="item.id"
                :pkg="item"
                :query="searchQuery"
                :browse-only="browseOnly"
                :icon="item.iconKey ? icons[item.iconKey] : undefined"
                :checked="
                    model.some(
                        (selection) =>
                            selection.source === source &&
                            selection.packageId === item.id &&
                            selection.version === item.version &&
                            selection.baseline === item.hash &&
                            selection.functions.length === item.functionCount,
                    )
                "
                :candidate="item.version.split('+')[0]!.includes('-') && !packageTags[item.id]"
                :disabled="locked || uncertain"
                :operation-locked="operationLocked || busy"
                @select="!browseOnly && catalog.selectPackage(item, $event)"
                @details="catalog.openPackage(item)"
                @versions="catalog.loadTags(item.id)"
            />
        </div>
        <UdfFunctionPageActions
            v-if="catalogStatus?.initialized"
            :page="page"
            :page-size="pageSize"
            :total="total"
            :has-items="packageItems.length > 0"
            :browse-only="browseOnly"
            package-mode
            :disabled="locked || uncertain"
            :operation-locked="operationLocked || busy"
            @select-page="!browseOnly && catalog.selectPage()"
            @change-page="catalog.changePage"
            @change-size="catalog.changePageSize"
        />
        <p v-if="catalogStatus?.initialized && !packageItems.length" class="udf-empty" role="status">{{ t("scaffold.noPackages") }}</p>
        <section class="udf-local-browser" :aria-label="t('scaffold.local')">
            <header class="udf-list-heading">
                <h4>{{ t("scaffold.local") }}</h4>
                <el-button :disabled="locked" :class="{ 'operation-lock': operationLocked || busy }" @click="local.listLocal">{{
                    t("scaffold.refresh")
                }}</el-button>
            </header>
            <p v-if="!locals.length" class="udf-empty">{{ t(browseOnly ? "scaffold.localLibraryEmpty" : "scaffold.localFunctionsEmpty") }}</p>
            <UdfLocalBrowser
                v-else
                v-model:details-open="state.localDetailOpen.value"
                :items="locals"
                :selections="model"
                :browse-only="browseOnly"
                :active-versions="state.localPackageTags.value"
                :query="searchQuery"
                :disabled="locked || uncertain"
                :busy="busy"
                :operation-locked="operationLocked || busy"
                :version-locked="state.tagPickerOpen.value || uncertain"
                embedded
                :empty-label="t('scaffold.noFunctions')"
                @select="(item, checked) => !browseOnly && local.toggleLocal(item, checked)"
                @versions="local.openTags"
                @detail-versions="local.openTags($event, true)"
                @select-page="!browseOnly && local.selectPage($event)"
                @edit="local.edit"
                @create="local.edit()"
                :read-install-tmdl="local.readInstallTmdl"
                :read-detail="local.readDetail"
                @delete="local.confirmRemoval"
            />
        </section>
    </section>
</template>
