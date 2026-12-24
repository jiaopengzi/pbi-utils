<!--
 * FilePath    : pbi-utils\web\src\features\scaffold\UdfLocalExportNamespaces.vue
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 勾选本地命名空间并为每个独立子包填写清单信息.
-->
<script setup lang="ts">
import { computed, ref, useId } from "vue"
import { useI18n } from "@/composables/i18n/useI18n"
import {
    invalidManifestVersion,
    maxExportManifests,
    maxManifestAuthorsLength,
    maxManifestDescriptionLength,
    type ExportManifestDraft,
} from "./udfExportManifest"

/** 每个包分两行显示基本信息和说明. 只渲染当前页, 选择与字段保留在整批草稿中. */
const props = defineProps<{ rows: ExportManifestDraft["rows"]; existingIds: string[]; busy: boolean }>()
const emit = defineEmits<{ preview: [] }>()
const { t, locale } = useI18n()
const descriptionId = useId()
const existing = computed(() => {
    const packages = props.existingIds.slice(0, 4).join(locale.value === "zh-cn" ? "、" : ", ")
    return t(props.existingIds.length > 4 ? "scaffold.exportManyExistingPackages" : "scaffold.exportExistingPackages", {
        packages,
        count: props.existingIds.length,
    })
})
const page = ref(1)
const pageSize = 8
const visible = computed(() => props.rows.slice((page.value - 1) * pageSize, page.value * pageSize))
const selected = computed(() => props.rows.filter((row) => row.selected).length)

/** 表头只改所有行的勾选状态. 重新勾选会还原之前填写的元数据. */
function toggleAll(checked: boolean): void {
    if (!props.busy) for (const row of props.rows) row.selected = checked
}
</script>
<template>
    <template v-if="existingIds.length">
        <p class="muted">{{ existing }}</p>
        <p>{{ t("scaffold.exportAdditionalHint") }}</p>
    </template>
    <p v-else class="muted">{{ t("scaffold.exportNamespaceHint") }}</p>
    <form data-test="udf-local-export-namespaces" @submit.prevent.stop="emit('preview')">
        <div class="scaffold-table-scroll">
            <table class="scaffold-table scaffold-records udf-namespace-packages" :aria-label="t('scaffold.exportManifestNamespaces')">
                <thead>
                    <tr>
                        <th scope="col">
                            <el-checkbox
                                :model-value="selected === rows.length"
                                :indeterminate="selected > 0 && selected < rows.length"
                                :aria-label="t('scaffold.exportSelectAllNamespaces')"
                                :disabled="busy"
                                :class="{ 'operation-lock': busy }"
                                @update:model-value="toggleAll($event === true)"
                                >{{ t("scaffold.exportManifestId") }}</el-checkbox
                            >
                        </th>
                        <th v-for="key in ['exportManifestVersion', 'authors']" :key="key" scope="col">
                            {{ t(`scaffold.${key}`) }}
                        </th>
                    </tr>
                </thead>
                <tbody v-for="row in visible" :key="row.id" :data-package="row.id">
                    <tr>
                        <td :data-label="t('scaffold.exportManifestId')">
                            <el-checkbox
                                :model-value="row.selected"
                                @update:model-value="!busy && (row.selected = $event === true)"
                                :disabled="busy"
                                :class="{ 'operation-lock': busy }"
                                :aria-label="t('scaffold.exportChoose', { name: row.id })"
                                >{{ row.id }}</el-checkbox
                            >
                            <div class="muted">{{ row.id }}/src/manifest.daxlib</div>
                        </td>
                        <td :data-label="t('scaffold.exportManifestVersion')">
                            <el-input
                                v-model="row.version"
                                :aria-label="row.id + ' · ' + t('scaffold.exportManifestVersion')"
                                :maxlength="64"
                                :disabled="busy || !row.selected"
                                :class="{ 'operation-lock': busy && row.selected }"
                                placeholder="1.0.0"
                                aria-required="true"
                            />
                            <div v-if="row.selected && invalidManifestVersion(row.version)" role="alert">{{ t("scaffold.exportManifestVersionError") }}</div>
                        </td>
                        <td :data-label="t('scaffold.authors')">
                            <el-input
                                v-model="row.authors"
                                :aria-label="row.id + ' · ' + t('scaffold.authors')"
                                :maxlength="row.authors.length > maxManifestAuthorsLength ? undefined : maxManifestAuthorsLength"
                                :disabled="busy || !row.selected"
                                :class="{ 'operation-lock': busy && row.selected }"
                                :placeholder="t('scaffold.localAuthorsHint')"
                                aria-required="true"
                            />
                            <div v-if="row.selected && row.authors.trim().length > maxManifestAuthorsLength" role="alert">
                                {{ t("scaffold.exportManifestAuthorsLimit", { count: maxManifestAuthorsLength }) }}
                            </div>
                        </td>
                    </tr>
                    <tr>
                        <td colspan="3">
                            <div class="udf-namespace-details">
                                <label :for="descriptionId + row.id">{{ t("scaffold.exportManifestDescription") }}</label>
                                <div class="udf-namespace-description">
                                    <el-input
                                        :id="descriptionId + row.id"
                                        v-model="row.description"
                                        type="textarea"
                                        :rows="3"
                                        resize="vertical"
                                        :aria-label="row.id + ' · ' + t('scaffold.exportManifestDescription')"
                                        :maxlength="maxManifestDescriptionLength"
                                        show-word-limit
                                        :disabled="busy || !row.selected"
                                        :class="{ 'operation-lock': busy && row.selected }"
                                        :placeholder="t('scaffold.exportManifestDescriptionHint')"
                                        aria-required="true"
                                    />
                                    <!-- Element Plus 禁用输入时隐藏计数, 未勾选及预览请求期间仍显示当前草稿长度. -->
                                    <span v-if="busy || !row.selected">{{ row.description.length }} / {{ maxManifestDescriptionLength }}</span>
                                </div>
                            </div>
                        </td>
                    </tr>
                </tbody>
            </table>
        </div>
        <div class="udf-namespace-summary">
            <span v-if="selected > maxExportManifests" role="alert">{{ t("scaffold.exportManifestLimit", { count: maxExportManifests }) }}</span>
            <span v-else class="muted" aria-live="polite">{{
                t(existingIds.length ? "scaffold.exportAdditionalCount" : "scaffold.exportSelectedNamespaces", { count: selected, total: rows.length })
            }}</span>
            <el-pagination
                v-if="rows.length > pageSize"
                v-model:current-page="page"
                :page-size="pageSize"
                :total="rows.length"
                layout="prev, pager, next"
                :aria-label="t('scaffold.packagePages')"
                :disabled="busy"
            />
        </div>
    </form>
</template>
<style lang="scss" scoped>
.udf-namespace-packages {
    th {
        background: var(--el-fill-color-light);
        &:first-child {
            width: 36%;
        }
        &:nth-child(2) {
            width: 24%;
        }
    }
    tbody tr:first-child td {
        vertical-align: top;
        padding-block: 12px 8px;
        border-bottom: 0;
    }
    td[colspan] {
        padding: 0 8px 14px 30px;
        &::before {
            display: none;
        }
    }
    .el-checkbox {
        height: auto;
        min-height: 24px;
        max-width: 100%;
    }
    :deep(.el-checkbox__label) {
        white-space: normal;
        overflow-wrap: anywhere;
    }
    .muted {
        padding-left: 22px;
    }
}
.udf-namespace-details {
    display: grid;
    grid-template-columns: auto minmax(0, 1fr);
    gap: 12px;
    label {
        padding-top: 5px;
    }
}
// 为框内计数留出文字空间, 右侧避开滚动条和原生拖动手柄.
.udf-namespace-description {
    position: relative;
    :deep(.el-textarea__inner) {
        padding-right: 88px;
    }
    :deep(.el-input__count),
    > span {
        right: 20px;
        pointer-events: none;
    }
    > span {
        position: absolute;
        bottom: 5px;
        font-size: 12px;
        line-height: 14px;
        color: var(--el-color-info);
    }
}
@container scaffold-table (max-width: 919px) {
    .udf-namespace-packages {
        tbody {
            gap: 0;
            border-bottom: 1px solid var(--el-border-color-lighter);
        }
        tbody tr {
            border: 0;
        }
        td[colspan] {
            grid-column: 1 / -1;
            padding-left: 8px;
        }
    }
    .udf-namespace-details {
        grid-template-columns: minmax(0, 1fr);
        gap: 6px;
        label {
            font-weight: 600;
        }
    }
}
.udf-namespace-summary {
    display: flex;
    align-items: center;
    justify-content: space-between;
    gap: 12px;
}
[role="alert"] {
    color: var(--error);
}
</style>
