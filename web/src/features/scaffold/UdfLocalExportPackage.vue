<!--
 * FilePath    : pbi-utils\web\src\features\scaffold\UdfLocalExportPackage.vue
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 单包的导出候选、精确版本、依赖和索引预览.
-->
<script setup lang="ts">
import { computed } from "vue"
import { useI18n } from "@/composables/i18n/useI18n"
import UiSearchSelect from "@/ui/UiSearchSelect.vue"
import UiSelectOptionLabel from "@/ui/UiSelectOptionLabel.vue"
import type { LocalUdfExportCandidate, LocalUdfExportFunction, LocalUdfExportPackage } from "./contracts"

/** 展示宿主核验的单个包与安装顺序. 用户可指定、排除或撤销本行的手动选择, 不修改宿主快照. */
const props = defineProps<{ pkg: LocalUdfExportPackage; functionVersions: ReadonlyMap<string, string>; busy: boolean; overrides?: ReadonlySet<string> }>()
const emit = defineEmits<{ choose: [packageId: string, row: LocalUdfExportCandidate, version?: string] }>()
const { t } = useI18n()

/** 同行声明使用真实函数名称和精确版本. */
function label(item: LocalUdfExportFunction): string {
    return `${item.name}@${item.version}`
}
// 按宿主次序逐个列出函数. 包外本地函数和远端依赖使用步骤版本, 没有成员的外部包保留包标识.
const installLabels = computed(() =>
    props.pkg.installationOrder.flatMap((step) => {
        if (!step.functions.length) return step.packageId ? [label({ name: step.packageId, version: step.version })] : []
        return step.functions.map((name) => {
            const version = step.source === "local" ? props.functionVersions.get(name.toLowerCase()) : undefined
            return label({ name, version: version ?? step.version })
        })
    }),
)
/** 重新勾选时优先恢复存在的上次版本, 没有稳定版时必须通过下拉明确选择预发行版本. */
function preferred(row: LocalUdfExportCandidate): string {
    return row.versions.includes(row.previousVersion) ? row.previousVersion : row.latestStable
}
/** 上次版本缺失仍是待决的已选项, 用户可以明确取消勾选. */
function selected(row: LocalUdfExportCandidate): boolean {
    return !!row.version || row.status === "missing"
}
/** 选择精确版本会同时纳入当前行, 空串仅来自取消勾选动作. */
function choose(row: LocalUdfExportCandidate, version: string): void {
    if (!props.busy && (version || selected(row))) emit("choose", props.pkg.packageId, row, version)
}
</script>
<template>
    <section class="udf-export-package" :aria-label="pkg.packageId">
        <h3>{{ pkg.packageId }}@{{ pkg.version }}</h3>
        <div v-if="pkg.manifestChanges.length" class="udf-export-manifest-changes">
            <strong>{{ t("scaffold.exportManifestChanges") }}</strong>
            <code>{{ pkg.manifestChanges.join(", ") }}</code>
        </div>
        <div class="scaffold-table-scroll">
            <table class="scaffold-table scaffold-records" :aria-label="pkg.packageId">
                <thead>
                    <tr>
                        <th v-for="field in ['function', 'exportCurrent', 'declaredDependencies']" :key="field" scope="col">
                            {{ t(`scaffold.${field}`) }}
                        </th>
                    </tr>
                </thead>
                <tbody>
                    <tr v-for="row in pkg.candidates" :key="row.name" :data-function="row.name">
                        <td :data-label="t('scaffold.function')">
                            <el-checkbox
                                :model-value="selected(row)"
                                :aria-label="t('scaffold.exportChoose', { name: row.name })"
                                :disabled="busy || (!selected(row) && !preferred(row))"
                                :class="{ 'operation-lock': busy && (selected(row) || preferred(row)) }"
                                @update:model-value="choose(row, $event ? preferred(row) : '')"
                                >{{ row.name }}</el-checkbox
                            >
                        </td>
                        <td :data-label="t('scaffold.exportCurrent')">
                            <div class="udf-export-version">
                                <UiSearchSelect
                                    :model-value="row.version"
                                    :aria-label="t('scaffold.exportVersion', { name: row.name })"
                                    :title="row.version"
                                    :disabled="busy || !row.versions.length"
                                    :class="{ 'operation-lock': busy && !!row.versions.length }"
                                    :placeholder="t(!row.latestStable && row.versions.length ? 'scaffold.choosePrereleaseTag' : 'scaffold.chooseVersion')"
                                    @update:model-value="choose(row, $event)"
                                >
                                    <el-option v-for="tag in row.versions" :key="tag" :label="tag" :value="tag"><UiSelectOptionLabel :text="tag" /></el-option>
                                </UiSearchSelect>
                                <el-button
                                    v-if="overrides?.has(row.name)"
                                    link
                                    type="primary"
                                    size="small"
                                    class="udf-export-restore"
                                    :aria-label="t('scaffold.exportRestoreAutoFor', { name: row.name })"
                                    :disabled="busy"
                                    :class="{ 'operation-lock': busy }"
                                    @click="!busy && emit('choose', pkg.packageId, row)"
                                >
                                    {{ t("scaffold.exportRestoreAuto") }}
                                </el-button>
                            </div>
                        </td>
                        <td :data-label="t('scaffold.declaredDependencies')">
                            <div v-for="dep in row.dependencies" :key="label(dep)">{{ label(dep) }}</div>
                            <span v-if="!row.dependencies.length">-</span>
                        </td>
                    </tr>
                </tbody>
            </table>
        </div>
        <div v-if="installLabels.length > 1" class="udf-export-install">
            <strong>{{ t("scaffold.exportInstallationOrder") }}</strong>
            <ol :aria-label="t('scaffold.exportInstallationOrder')">
                <li v-for="(item, index) in installLabels" :key="index">{{ item }}</li>
            </ol>
        </div>
        <details v-if="pkg.indexMarkdown">
            <summary>{{ t("scaffold.exportIndex") }} · {{ t(`scaffold.exportIndex_${pkg.indexMode}`) }}</summary>
            <pre>{{ pkg.indexMarkdown }}</pre>
        </details>
    </section>
</template>
<style lang="scss" scoped>
.udf-export-package {
    padding-block: 14px;
    border-bottom: 1px solid var(--el-border-color);
    h3 {
        margin: 0;
        font-size: 16px;
        color: var(--brand-primary);
    }
    th {
        background: var(--el-fill-color-light);
        &:first-child {
            width: 35%;
        }
        &:nth-child(2) {
            width: 32%;
        }
    }
    .udf-export-version {
        display: flex;
        align-items: center;
        flex-wrap: wrap;
        gap: 4px 8px;
        .el-select {
            flex: 1 1 160px;
            min-width: 0;
        }
    }
    .el-checkbox {
        max-width: 100%;
        height: auto;
        min-height: 32px;
    }
    :deep(.el-checkbox__label) {
        white-space: normal;
        overflow-wrap: anywhere;
    }
    .udf-export-restore {
        white-space: normal;
        line-height: 1.5;
        text-align: left;
    }
    .udf-export-manifest-changes {
        margin-top: 6px;
        code {
            margin-left: 8px;
            font-family: var(--font-code);
        }
    }
    .udf-export-install {
        margin: 8px 0;
        ol {
            margin: 2px 0 0;
            padding-inline-start: 24px;
        }
    }
    summary {
        cursor: pointer;
        color: var(--brand-primary);
    }
    pre {
        white-space: pre-wrap;
        margin: 8px 0 0;
        padding: 12px;
        background: var(--el-fill-color-lighter);
        font: 13px/1.6 var(--font-code);
    }
}
</style>
