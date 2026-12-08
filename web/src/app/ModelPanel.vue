<!--
 * FilePath    : pbi-utils\web\src\app\ModelPanel.vue
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 展示真实模型快照和原始表达式, 保留模型顶部二级流程.
-->
<!-- 模型列表与代码展示, 不把高亮视为执行或验证. -->
<script setup lang="ts">
import { useI18n } from "@/composables/i18n/useI18n"
import { useOperationMessage } from "@/composables/ui/useFeedback"
import { provideConnectionDraftTarget } from "@/composables/app/useConnectionDrafts"
import UiPanel from "@/ui/UiPanel.vue"

import UiTabs from "@/ui/UiTabs.vue"
import { computed, ref, useTemplateRef, watch } from "vue"
import { scrollToWorkspaceSection } from "@/ui/scrollToWorkspaceSection"
import type { ProjectSnapshot, BridgeClient } from "../bridge/client"
import CodeBlock from "../features/code/CodeBlock.vue"
import ModelUdfLint from "./ModelUdfLint.vue"
import MeasuresPanel from "./MeasuresPanel.vue"
import ModelTablesPanel from "./ModelTablesPanel.vue"
import ConfigurationPanel from "@/features/configuration/ConfigurationPanel.vue"
import type { ConfigurationSection } from "@/features/configuration/draft"
import { hasPendingModelUpdate, isReadOnlyProject } from "@/bridge/modelAccess"
const { t } = useI18n()
const props = defineProps<{
    project: ProjectSnapshot
    bridge: BridgeClient
    initialTab?: string
    navigationId?: number
    /** 顶栏持有恢复提示时, 配置区只维护恢复操作和独立异常. */
    workspaceRecoveryNotices?: boolean
    editorBusy?: boolean
    externalLocked?: boolean
}>()
const emit = defineEmits<{
    busy: [value: boolean]
    updated: [value: ProjectSnapshot]
}>()
provideConnectionDraftTarget(() => props.project)
const readOnly = computed(() => isReadOnlyProject(props.project))
const hasModelFunctions = computed(() => props.project.model.functions.length > 0)
// 本地 PBIP 的入口可从当前快照显示, 配置上下文和提交仍由宿主核验写入能力.
const canGenerateSample = computed(() => !readOnly.value && !hasPendingModelUpdate(props.project) && props.project.projectPath.toLowerCase().endsWith(".pbip"))
const configurationSection = computed<ConfigurationSection>(() =>
    tab.value === "tables"
        ? "auxiliary"
        : tab.value === "templates"
          ? "measures"
          : tab.value === "time"
            ? "calendar"
            : tab.value === "sample"
              ? "sample"
              : "udfs",
)
const tabs = computed(() => [
    ["measures", t("model.measures")],
    ["tables", t("model.tables")],
    ...(!readOnly.value
        ? [["templates", t("model.templates")], ...(canGenerateSample.value ? [["sample", t("scaffold.sample")]] : []), ["time", t("model.time")]]
        : []),
    ["udf", t("model.udf")],
])
const configurationBusy = ref(false)
const panelBusy = ref(false)
const lintBusy = ref(false)
const exportBusy = ref(false)
const ownBusy = computed(() => configurationBusy.value || panelBusy.value || lintBusy.value || exportBusy.value)
const busy = computed(() => ownBusy.value || !!props.editorBusy || !!props.externalLocked)
const functionsHeading = useTemplateRef<HTMLElement>("functionsHeading")
/** 跳过导入目录直接阅读当前模型函数, 不触发导入、升级或扫描操作. */
function showFunctions(): void {
    scrollToWorkspaceSection(functionsHeading.value ?? undefined)
    functionsHeading.value?.focus({ preventScroll: true })
}
/** 同步子面板忙状态并通知父组件, value 为是否存在在途操作, 无返回值. */
function onBusy(value: boolean): void {
    panelBusy.value = value
}
watch(ownBusy, (value) => emit("busy", value), { flush: "sync" })
const tab = ref(tabs.value.some(([key]) => key === props.initialTab) ? props.initialTab! : "measures")
const tablePanel = useTemplateRef<InstanceType<typeof ModelTablesPanel>>("tablePanel")
const configurationPanel = useTemplateRef<InstanceType<typeof ConfigurationPanel>>("configurationPanel")
const tableReadStopped = ref(false)
const leavingTable = ref(false)
const configurationRead = computed(() => configurationPanel.value?.loadMessage)
const statisticsRead = computed(() => tablePanel.value?.statisticsStatus?.message)
const statisticsKind = computed(() => tablePanel.value?.statisticsStatus?.kind)
const tableActionsIdle = computed(() => !panelBusy.value && !lintBusy.value && !tablePanel.value?.actionsBusy && !props.editorBusy && !props.externalLocked)
const canLeaveTable = computed(
    () =>
        tab.value === "tables" &&
        !leavingTable.value &&
        tableActionsIdle.value &&
        (!configurationBusy.value || !!configurationRead.value) &&
        (!!configurationRead.value || statisticsKind.value === "automatic" || statisticsKind.value === "focus"),
)

/** 停止表格页的自动读取链, 原请求仍负责取消排空和解除业务锁. */
async function cancelTableRead(): Promise<void> {
    tableReadStopped.value = true
    await (configurationRead.value ?? statisticsRead.value)?.cancel?.()
}
/** 返回连接时立即关闭表格提示, 由应用在只读请求终结后导航. */
function leaveTable(): void {
    if (!canLeaveTable.value) return
    leavingTable.value = true
    void cancelTableRead()
}
defineExpose({ canLeaveTable, leaveTable })
useOperationMessage(() => {
    if (tab.value !== "tables" || leavingTable.value) return
    if (statisticsKind.value === "manual") return statisticsRead.value
    if (statisticsKind.value === "focus") return
    const active = configurationRead.value ?? statisticsRead.value
    if (!active && (configurationBusy.value || !tableActionsIdle.value || !tablePanel.value?.statisticsStatus?.needsRead)) return
    return {
        message: t("model.tablesLoading"),
        cancel: active?.cancel ? cancelTableRead : undefined,
        cancelLabel: active?.cancelLabel,
        cancelDisabled: active?.cancelDisabled,
    }
})
watch(tab, () => {
    tableReadStopped.value = false
    leavingTable.value = false
})
const configurationActive = computed(() => tab.value !== "measures")
const configurationVisited = ref(configurationActive.value)
// 首次访问需要配置的页签才挂载面板; 随后保留该面板已读取的上下文和草稿.
watch(configurationActive, (active) => {
    if (active) configurationVisited.value = true
})
watch([() => props.initialTab, () => props.navigationId], ([value]) => {
    if (value) tab.value = tabs.value.some(([key]) => key === value) ? value : "measures"
})
watch(
    () => props.project.baselineId,
    () => {
        if (!tabs.value.some(([key]) => key === tab.value)) tab.value = "measures"
    },
)
</script>
<template>
    <UiTabs v-model="tab" :aria-label="t('model.workflow')" :disabled="busy" :items="tabs" />
    <div v-if="tab === 'udf' && !readOnly && hasModelFunctions" class="model-function-shortcut">
        <el-button text :disabled="busy" @click="showFunctions">{{ t("model.currentFunctions", { count: project.model.functions.length }) }}</el-button>
    </div>
    <MeasuresPanel v-if="tab === 'measures'" :project="project" :bridge="bridge" :locked="externalLocked" @busy="onBusy" @updated="emit('updated', $event)" />
    <ModelTablesPanel
        v-else-if="tab === 'tables'"
        ref="tablePanel"
        :project="project"
        :bridge="bridge"
        :locked="configurationBusy || panelBusy || editorBusy || externalLocked || leavingTable"
        workspace-load-message
        :suspend-statistics="tableReadStopped"
        @busy="exportBusy = $event"
        @updated="emit('updated', $event)"
    />
    <ConfigurationPanel
        v-if="!readOnly && configurationVisited"
        ref="configurationPanel"
        :workspace-recovery-notices="workspaceRecoveryNotices"
        :workspace-load-message="tab === 'tables'"
        v-show="configurationActive"
        :project="project"
        :bridge="bridge"
        :section="configurationSection"
        :active="configurationActive"
        :external-locked="exportBusy || panelBusy || lintBusy || editorBusy || externalLocked"
        @busy="configurationBusy = $event"
        @updated="emit('updated', $event)"
    />
    <UiPanel v-if="tab === 'udf' && (readOnly || hasModelFunctions)"
        ><h2 ref="functionsHeading" tabindex="-1">{{ t("model.currentFunctions", { count: project.model.functions.length }) }}</h2>
        <el-empty v-if="project.connection?.isLimited" :description="t('model.udfUnavailable')" :image-size="64" />
        <template v-else>
            <p>{{ t("model.functionCount", { level: project.model.compatibilityLevel, count: project.model.functions.length }) }}</p>

            <ModelUdfLint
                v-if="!readOnly"
                :project="project"
                :bridge="bridge"
                :locked="configurationBusy || panelBusy || editorBusy || externalLocked"
                @busy="lintBusy = $event"
                @updated="emit('updated', $event)"
            />
            <el-collapse
                ><el-collapse-item v-for="fn in project.model.functions" :key="fn.name" :name="fn.name" :title="fn.name"
                    ><p>{{ fn.description }}</p>
                    <CodeBlock :code="fn.expression" language="dax" /></el-collapse-item></el-collapse
            ><el-empty v-if="!project.model.functions.length" :description="t('model.udfEmpty')" :image-size="64" />
        </template>
    </UiPanel>
</template>
<style scoped lang="scss">
.model-function-shortcut {
    display: flex;
    justify-content: flex-end;
    margin: -12px 0 8px;
}
</style>
