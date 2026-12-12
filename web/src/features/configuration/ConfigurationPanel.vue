<!--
 * FilePath    : pbi-utils\web\src\features\configuration\ConfigurationPanel.vue
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 当前模型配置呈现器, 按宿主目标隔离草稿并在保存后回读, 不使用创建接口.
-->
<script setup lang="ts">
import { useTemplateRef } from "vue"
import type { ProjectSnapshot } from "@/bridge/client"
import UiDialog from "@/ui/UiDialog.vue"
import UiIcon from "@/ui/UiIcon.vue"
import UiPanel from "@/ui/UiPanel.vue"
import TemplateQueries from "../scaffold/TemplateQueries.vue"
import CalendarRelationshipWarning from "./CalendarRelationshipWarning.vue"
import ConfigurationRecovery from "./ConfigurationRecovery.vue"
import ConfigurationFields from "./ConfigurationFields.vue"
import "../scaffold/scaffold.scss"
import { useConfiguration, type ConfigurationProps } from "@/composables/features/configuration/useConfiguration"
const root = useTemplateRef<HTMLElement>("root")
const props = defineProps<ConfigurationProps>()
const emit = defineEmits<{ busy: [value: boolean]; updated: [value: ProjectSnapshot] }>()
const {
    context,
    auxiliaryQueries,
    dwmqhyDates,
    calculationGroupTables,
    draft,
    definitions,
    visited,
    prefix,
    formLocked,
    locked,
    canWrite,
    previewContext,
    canApply,
    load,
    loadMessage,
    apply,
    reloadMeasures,
    selectMeasureMode,
    finish,
    t,
    relationshipWarning,
    finishWarning,
    periodRemoval,
    finishPeriodRemoval,
    childBusy,
    dialog,
} = useConfiguration(props, emit, root)
defineExpose({ loadMessage })
</script>
<template>
    <section ref="root" class="scaffold-panel configuration-panel" :aria-busy="locked">
        <CalendarRelationshipWarning
            v-if="relationshipWarning"
            :table="relationshipWarning.table"
            :conflicts="relationshipWarning.conflicts"
            @close="finishWarning()"
            @resolve="finishWarning"
        />
        <UiDialog :model-value="!!periodRemoval" :title="t('configuration.periodRemovalTitle')" @update:model-value="$event || finishPeriodRemoval()">
            <template v-if="periodRemoval">
                <p>{{ t("configuration.periodRemovalMessage") }}</p>
                <ul>
                    <li v-for="name in periodRemoval" :key="name">{{ name }}</li>
                </ul>
            </template>
            <template #footer>
                <el-button @click="finishPeriodRemoval()">{{ t("scaffold.cancel") }}</el-button>
                <el-button type="danger" @click="finishPeriodRemoval(true)">{{ t("configuration.periodRemovalConfirm") }}</el-button>
            </template>
        </UiDialog>
        <UiPanel
            ><el-button v-if="!context" :disabled="locked" @click="load"><UiIcon name="refresh-cw" monochrome />{{ t("configuration.reloadModel") }}</el-button>
            <!-- 仅在顶栏明确接管提示时静默. 独立使用配置区时仍须展示自身回读结果. -->
            <ConfigurationRecovery
                :context="context"
                :locked="locked"
                :active="active && !workspaceRecoveryNotices"
                @complete="finish()"
                @discard="finish(true)"
                @dialog="dialog = $event"
            />
            <div class="scaffold-form">
                <TemplateQueries
                    v-if="section === 'auxiliary'"
                    v-model="draft.templateQueries"
                    v-model:groups="draft.templateQueryGroups"
                    v-model:unit-marker="draft.unitMarker"
                    v-model:dwmqhy-markers="draft.dwmqhyMarkers"
                    v-model:dwmqhy-date="draft.dwmqhyDate"
                    v-model:calculation-group-precedences="draft.calculationGroupPrecedences"
                    :dwmqhy-dates="dwmqhyDates"
                    :calculation-group-tables="calculationGroupTables"
                    :queries="auxiliaryQueries"
                    :disabled="locked || !canWrite"
                >
                    <template #hint><p class="muted">{{ t("configuration.auxiliaryApplyHint") }}</p></template>
                    <template #actions>
                        <el-button
                            type="primary"
                            :disabled="!canApply('auxiliary')"
                            :class="{ 'operation-lock': locked && canWrite && draft.templateQueries.length > 0 }"
                            @click="apply('auxiliary')"
                        >
                            {{ t("configuration.applyAuxiliary") }}
                        </el-button>
                    </template>
                </TemplateQueries>
                <ConfigurationFields
                    :draft="draft"
                    :bridge="bridge"
                    :step="section"
                    :active="active"
                    :visited="visited"
                    :id-prefix="prefix"
                    :labelled-by="
                        section === 'measures' ? 'tab-templates' : section === 'calendar' ? 'tab-time' : section === 'udfs' ? 'tab-udf' : 'tab-sample'
                    "
                    :disabled="formLocked || !canWrite"
                    :locked="locked || !canWrite"
                    :operation-locked="locked && canWrite"
                    :definitions="definitions"
                    :details="context?.details"
                    :period-measures="context?.project.model.periodMeasures ?? project.model.periodMeasures"
                    :preview-context="previewContext"
                    :can-generate-sample="context?.canGenerateSample === true"
                    :can-use-measure-config="context?.canUseMeasureConfig === true"
                    :measure-config-unavailable-reason="context?.measureConfigUnavailableReason"
                    model-configuration
                    @busy="childBusy = $event"
                    @dialog="dialog = $event"
                    @measure-mode="selectMeasureMode"
                >
                    <template #actions="{ operation, canSubmit }">
                        <el-button
                            type="primary"
                            :disabled="!canApply(operation, canSubmit)"
                            :class="{ 'operation-lock': locked && canWrite }"
                            @click="apply(operation, canSubmit)"
                            ><UiIcon v-if="operation === 'udfs'" name="upload" monochrome />{{
                                t(`configuration.apply${operation[0]!.toUpperCase()}${operation.slice(1)}`)
                            }}</el-button
                        >
                        <el-button
                            v-if="operation === 'measures'"
                            :disabled="locked || !context"
                            :class="{ 'operation-lock': locked && !!context }"
                            :title="t('configuration.reloadMeasuresHint')"
                            :aria-label="`${t('configuration.reloadMeasures')}. ${t('configuration.reloadMeasuresHint')}`"
                            @click="reloadMeasures"
                            >{{ t("configuration.reloadMeasures") }}</el-button
                        >
                    </template>
                </ConfigurationFields>
            </div></UiPanel
        >
    </section>
</template>
