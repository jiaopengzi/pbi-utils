<!--
 * FilePath    : pbi-utils\web\src\features\scaffold\UdfLocalExportManifest.vue
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 为缺少清单的导出目录收集 DAX Lib 包的必填信息.
-->
<script setup lang="ts">
import { useI18n } from "@/composables/i18n/useI18n"
import type { LocalUdfExportManifest } from "./contracts"
import { invalidManifestId, invalidManifestVersion } from "./udfExportManifest"

/** 编辑未提交的清单, 允许手填包 ID. 格式错误就地显示, 宿主预览失败后保留输入. */
const props = defineProps<{ draft: LocalUdfExportManifest; suggestions: string[]; busy: boolean }>()
const emit = defineEmits<{ preview: [] }>()
const { t } = useI18n()
/** 将宿主提供的命名空间按输入筛选, 仅作补全建议, 不限定自定义前缀. */
function suggestId(input: string) {
    const query = input.trim().toLowerCase()
    return props.suggestions.filter((id) => id.toLowerCase().includes(query)).map((value) => ({ value }))
}
/** 只接收文本和当前可编辑的补全结果, 不将数字或迟到选项传入清单. */
function updateId(value: string | number) {
    if (!props.busy && typeof value === "string" && value.length <= 128) props.draft.id = value
}
</script>
<template>
    <p class="muted">{{ t("scaffold.exportManifestHint") }}</p>
    <el-form
        data-test="udf-local-export-manifest"
        class="udf-export-manifest"
        :model="draft"
        :disabled="busy"
        label-position="top"
        @submit.prevent.stop="emit('preview')"
    >
        <el-form-item required :label="t('scaffold.exportManifestId')" :error="invalidManifestId(draft.id) ? t('scaffold.exportManifestIdError') : ''">
            <el-autocomplete
                :model-value="draft.id"
                @update:model-value="updateId"
                :aria-label="t('scaffold.exportManifestId')"
                :fetch-suggestions="suggestId"
                :debounce="0"
                :maxlength="128"
                :placeholder="t('scaffold.exportManifestIdHint')"
                :class="{ 'operation-lock': busy }"
                fit-input-width
            />
        </el-form-item>
        <el-form-item
            required
            :label="t('scaffold.exportManifestVersion')"
            :error="invalidManifestVersion(draft.version) ? t('scaffold.exportManifestVersionError') : ''"
        >
            <el-input v-model="draft.version" :maxlength="64" placeholder="1.0.0" :class="{ 'operation-lock': busy }" />
        </el-form-item>
        <el-form-item required :label="t('scaffold.authors')">
            <el-input v-model="draft.authors" :maxlength="128" :placeholder="t('scaffold.localAuthorsHint')" :class="{ 'operation-lock': busy }" />
        </el-form-item>
        <el-form-item required :label="t('scaffold.exportManifestDescription')">
            <el-input
                v-model="draft.description"
                type="textarea"
                :maxlength="300"
                :rows="3"
                :placeholder="t('scaffold.exportManifestDescriptionHint')"
                :class="{ 'operation-lock': busy }"
                show-word-limit
            />
        </el-form-item>
    </el-form>
</template>
<style lang="scss" scoped>
.udf-export-manifest {
    display: grid;
    grid-template-columns: minmax(0, 2fr) minmax(0, 1fr);
    gap: 14px 16px;
    margin-top: 14px;
    .el-form-item {
        min-width: 0;
        margin-bottom: 0;
        &:nth-child(n + 3) {
            grid-column: 1 / -1;
        }
    }
    :deep(.el-form-item__error) {
        position: static;
        line-height: 1.4;
    }
}
</style>
