<!--
 * FilePath    : pbi-utils\web\src\features\scaffold\UdfLocalCard.vue
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 将当前本地精确版本的元数据提供给共享目录卡片.
-->
<script setup lang="ts">
import { computed } from "vue"
import UdfLibraryCard from "./UdfLibraryCard.vue"
import { localUdfTags } from "./udfLocalPackages"
import type { LocalUdfEntry, UdfCatalogPackage } from "./contracts"

/** 卡片只展示打开时的精确版本, 选择和版本切换由调用方核验. */
const props = defineProps<{ entry: LocalUdfEntry; query: string; checked: boolean; disabled: boolean; operationLocked?: boolean; browseOnly?: boolean }>()
const emit = defineEmits<{ select: [checked: boolean]; details: []; versions: [] }>()
const pkg = computed<UdfCatalogPackage>(() => ({
    id: props.entry.definition.name,
    version: props.entry.definition.version,
    hash: props.entry.baseline,
    description: props.entry.definition.metadata?.description ?? "",
    authors: props.entry.definition.metadata?.authors ?? "",
    tags: localUdfTags(props.entry.definition.metadata?.tags),
    committedAt: props.entry.updatedAt ?? null,
    iconKey: null,
    functionCount: 1,
}))
</script>
<template>
    <UdfLibraryCard
        :pkg="pkg"
        :query="query"
        :checked="checked"
        :browse-only="browseOnly"
        :disabled="disabled"
        :operation-locked="operationLocked"
        :icon="entry.definition.metadata?.iconDataUrl"
        @select="!browseOnly && emit('select', $event)"
        @details="emit('details')"
        @versions="emit('versions')"
    />
</template>
