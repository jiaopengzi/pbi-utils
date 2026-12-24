<!--
 * FilePath    : pbi-utils\web\src\features\scaffold\UdfLocalExportDialog.vue
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 复核 DAX Lib 多包导出版本、依赖冲突、索引位置和文件变更.
-->
<script setup lang="ts">
import { computed } from "vue"
import { useI18n } from "@/composables/i18n/useI18n"
import type { LocalUdfExportActions } from "@/composables/features/scaffold/useLocalUdfExport"
import UiDialog from "@/ui/UiDialog.vue"
import UdfLocalExportManifest from "./UdfLocalExportManifest.vue"
import UdfLocalExportNamespaces from "./UdfLocalExportNamespaces.vue"
import UdfLocalExportPackage from "./UdfLocalExportPackage.vue"

/** 仅操作本轮目录的预览和确认. 宿主重算有冲突时显示具体条目, 不允许提交旧摘要. */
const props = defineProps<{ actions: LocalUdfExportActions }>()
const { t } = useI18n()
const { preview, busy, stale, changed, needsRemoval, needsOverwrite, sameVersionAccepted, removalAccepted, canConfirm, allUnchanged, overrides } = props.actions
const { manifestDraft, canEditManifest, canPreviewManifest } = props.actions
const title = computed(() => {
    if (!manifestDraft.value) return t("scaffold.exportLocal")
    return t(manifestDraft.value.existingIds.length ? "scaffold.exportAdditionalTitle" : "scaffold.exportManifestTitle")
})
/** 两种布局的字段各自保留, 忽略请求期间的迟到切换和未知值. */
function setLayout(value: unknown): void {
    if (busy.value || !manifestDraft.value || manifestDraft.value.existingIds.length) return
    if (value === "single" || value === "namespaces") manifestDraft.value.mode = value
}
const placement = computed(() => preview.value?.packages.find((pkg) => pkg.indexMode === "append" || pkg.indexMode === "prepend")?.indexMode)
const confirmLabel = computed(() => {
    if (needsRemoval.value) return t(needsOverwrite.value ? "scaffold.exportRemoveOverwrite" : "scaffold.exportRemove")
    return t(needsOverwrite.value ? "scaffold.exportLocalOverwrite" : "scaffold.exportLocalConfirm")
})
// 安装步骤的包版本和函数版本可能不同, 用同批所有包实际选中的版本核对跨包函数.
const functionVersions = computed(
    () => new Map(preview.value?.packages.flatMap((pkg) => pkg.functions.map((fn) => [fn.name.toLowerCase(), fn.version] as const))),
)
// 逐文件展示内容差异. 全部相同时的再次覆盖在底部提示, 不伪造变更项.
const files = computed(() => {
    const plan = preview.value
    if (!plan) return []
    const replaced = new Set(plan.overwriteFiles)
    const unchanged = new Set(plan.unchangedFiles)
    return [
        ...plan.removedFiles.map((path) => ({ path, action: "remove" })),
        ...plan.files.map((path) => ({
            path,
            action: replaced.has(path) ? "exportLocalReplace" : unchanged.has(path) ? "exportFileKept" : "exportLocalCreate",
        })),
    ]
})
</script>
<template>
    <UiDialog
        :model-value="!!preview"
        :width="manifestDraft?.mode === 'single' ? undefined : 'min(1200px, calc(100vw - 32px))'"
        :title="title"
        :scroll-reset-key="manifestDraft?.mode ?? 'preview'"
        :busy="busy"
        @update:model-value="!$event && !busy && actions.dismiss()"
    >
        <div v-if="preview && manifestDraft" class="udf-export" :aria-busy="busy">
            <p v-if="preview.isSimulation" role="status">{{ t("scaffold.simulation") }}</p>
            <div class="udf-export-heading">
                <strong>{{ preview.directory }}</strong>
                <el-radio-group
                    v-if="!manifestDraft.existingIds.length && manifestDraft.rows.length > 1"
                    :model-value="manifestDraft.mode"
                    @update:model-value="setLayout"
                    :disabled="busy"
                    :class="{ 'operation-lock': busy }"
                    :aria-label="t('scaffold.exportManifestLayout')"
                    data-test="udf-local-export-layout"
                >
                    <el-radio value="namespaces">{{ t("scaffold.exportManifestNamespaces") }}</el-radio>
                    <el-radio value="single">{{ t("scaffold.exportManifestSingle") }}</el-radio>
                </el-radio-group>
            </div>
            <UdfLocalExportNamespaces
                v-if="manifestDraft.mode === 'namespaces'"
                :rows="manifestDraft.rows"
                :existing-ids="manifestDraft.existingIds"
                :busy="busy"
                @preview="actions.previewManifest"
            />
            <UdfLocalExportManifest
                v-else
                :draft="manifestDraft.single"
                :suggestions="preview.suggestedPackageIds"
                :busy="busy"
                @preview="actions.previewManifest"
            />
        </div>
        <div v-else-if="preview" data-test="udf-local-export-preview" class="udf-export" :aria-busy="busy">
            <p v-if="preview.isSimulation" role="status">{{ t("scaffold.simulation") }}</p>
            <div class="udf-export-heading">
                <strong>{{ preview.directory }}</strong>
                <el-button
                    v-if="canEditManifest"
                    :disabled="busy"
                    :class="{ 'operation-lock': busy }"
                    data-test="udf-local-export-edit"
                    @click="actions.editManifest"
                >
                    {{ t("scaffold.exportManifestEdit") }}
                </el-button>
                <el-button :disabled="busy" :class="{ 'operation-lock': busy }" data-test="udf-local-export-stable" @click="actions.upgradeVersions">
                    {{ t("scaffold.exportVersionStable") }}
                </el-button>
            </div>
            <p class="muted">{{ t("scaffold.exportLocalScope") }}</p>
            <div v-if="placement" class="udf-export-placement">
                <span>{{ t("scaffold.exportIndexPlace") }}</span>
                <el-radio-group
                    :model-value="placement"
                    :disabled="busy"
                    :class="{ 'operation-lock': busy }"
                    :aria-label="t('scaffold.exportIndexPlace')"
                    @update:model-value="actions.position"
                >
                    <el-radio value="append">{{ t("scaffold.exportIndex_append") }}</el-radio>
                    <el-radio value="prepend">{{ t("scaffold.exportIndex_prepend") }}</el-radio>
                </el-radio-group>
            </div>
            <div v-if="preview.issues.length" class="udf-export-issues" role="alert">
                <strong>{{ t("scaffold.exportResolve") }}</strong>
                <ul>
                    <li v-for="(issue, index) in preview.issues" :key="index">
                        {{ [issue.packageId, issue.name, t(`scaffold.exportIssue_${issue.code}`), issue.detail].filter(Boolean).join(" · ") }}
                    </li>
                </ul>
            </div>
            <UdfLocalExportPackage
                v-for="pkg in preview.packages"
                :key="pkg.packageId"
                :pkg="pkg"
                :function-versions="functionVersions"
                :busy="busy"
                :overrides="overrides.get(pkg.packageId)"
                @choose="actions.choose"
            />
            <section v-if="files.length" class="udf-export-files">
                <h3>{{ t("scaffold.files") }}</h3>
                <dl>
                    <template v-for="file in files" :key="file.path">
                        <dt :class="{ removal: file.action === 'remove' }">{{ t(`scaffold.${file.action}`) }}</dt>
                        <dd>{{ file.path }}</dd>
                    </template>
                </dl>
            </section>
        </div>
        <template #footer>
            <div v-if="!manifestDraft" class="udf-export-review" aria-live="polite">
                <span v-if="busy">{{ t("scaffold.exportUpdating") }}</span>
                <span v-else-if="stale">{{ t("scaffold.exportStale") }}</span>
                <span v-else-if="preview?.issues.length">{{ t("scaffold.exportResolve") }}</span>
                <span v-else-if="allUnchanged" class="udf-export-unchanged">{{ t("scaffold.exportUnchanged") }}</span>
                <template v-else>
                    <el-checkbox
                        v-if="changed.length"
                        :model-value="sameVersionAccepted"
                        @update:model-value="sameVersionAccepted = $event === true"
                        data-test="udf-local-export-change"
                    >
                        {{ t("scaffold.exportAcceptChange") }}
                    </el-checkbox>
                    <el-checkbox
                        v-if="needsRemoval"
                        :model-value="removalAccepted"
                        @update:model-value="removalAccepted = $event === true"
                        data-test="udf-local-export-removal"
                    >
                        {{ t("scaffold.exportAcceptRemoval") }}
                    </el-checkbox>
                </template>
            </div>
            <el-button data-test="udf-local-export-cancel" @click="actions.cancel">{{ t("scaffold.cancel") }}</el-button>
            <el-button
                v-if="manifestDraft"
                data-test="udf-local-export-next"
                type="primary"
                :disabled="!canPreviewManifest"
                :loading="busy"
                @click="actions.previewManifest"
            >
                {{ t("scaffold.exportManifestPreview") }}
            </el-button>
            <template v-else>
                <el-button v-if="stale && !busy" @click="actions.retry">{{ t("scaffold.exportRefresh") }}</el-button>
                <el-button data-test="udf-local-export-confirm" type="primary" :disabled="!canConfirm" @click="actions.confirm">
                    {{ confirmLabel }}
                </el-button>
            </template>
        </template>
    </UiDialog>
</template>
<style lang="scss" scoped>
.udf-export {
    min-width: 0;
    overflow-wrap: anywhere;
    line-height: 1.55;
    p {
        margin: 6px 0;
    }
}
.udf-export-heading,
.udf-export-placement {
    display: flex;
    align-items: center;
    flex-wrap: wrap;
    gap: 4px 12px;
    strong {
        margin-right: auto;
    }
    .el-button + .el-button {
        margin-left: 0;
    }
}
.udf-export-issues {
    margin-top: 8px;
    padding: 10px 14px;
    border-radius: var(--el-border-radius-base);
    background: var(--error-soft);
    color: var(--error);
    ul {
        margin: 4px 0 0;
        padding-left: 20px;
    }
}
.udf-export-files {
    h3 {
        margin: 14px 0 8px;
        font-size: 16px;
    }
    dl {
        margin: 0;
        display: grid;
        grid-template-columns: auto minmax(0, 1fr);
        gap: 5px 16px;
        padding: 10px 14px;
        background: var(--el-fill-color-lighter);
    }
    dt {
        color: var(--muted);
    }
    .removal {
        color: var(--error);
    }
    dd {
        margin: 0;
        font: 13px/1.65 var(--font-code);
    }
}
.udf-export-review {
    display: flex;
    align-items: center;
    flex-wrap: wrap;
    gap: 4px 16px;
    margin-right: auto;
    .udf-export-unchanged {
        color: var(--el-color-warning);
    }
    .el-checkbox {
        height: auto;
        min-height: 32px;
        margin: 0;
    }
    :deep(.el-checkbox__label) {
        white-space: normal;
        text-align: left;
    }
}
</style>
