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
import { provideConnectionDraftTarget } from "@/composables/app/useConnectionDrafts"
import UiPanel from "@/ui/UiPanel.vue"

import UiTabs from "@/ui/UiTabs.vue"
import { computed, ref, useTemplateRef, watch } from "vue"
import { scrollToWorkspaceSection } from "@/ui/scrollToWorkspaceSection"
import type { ProjectSnapshot, BridgeClient } from "../bridge/client"
import type { ModelEditorState, ModelEditSession } from "@/features/model/modelEditSession"
import { modelTargetKey } from "@/features/model/modelTarget"
import CodeBlock from "../features/code/CodeBlock.vue"
import ModelEditPanel from "./ModelEditPanel.vue"
import ModelUdfLint from "./ModelUdfLint.vue"
import MeasuresPanel from "./MeasuresPanel.vue"
import ModelTablesPanel from "./ModelTablesPanel.vue"
import ConfigurationPanel from "@/features/configuration/ConfigurationPanel.vue"
import type { ConfigurationSection } from "@/features/configuration/draft"
import { isReadOnlyProject } from "@/bridge/modelAccess"
const { t } = useI18n()
/** 默认组装内部编辑器; 外部宿主可独立拥有编辑器生命周期, editorBusy 仅参与控件锁, 不回传自身 busy. */
const props = defineProps<{
    project: ProjectSnapshot
    bridge: BridgeClient
    initialTab?: string
    navigationId?: number
    /** 顶栏持有恢复提示时, 配置区只维护恢复操作和独立异常. */
    workspaceRecoveryNotices?: boolean
    editSession?: ModelEditSession
    externalEditor?: boolean
    /** 应用持有编辑器时, 将辅助表放入其下方的实际 DOM 容器. */
    auxiliaryOutlet?: HTMLElement | null
    editorBusy?: boolean
    externalLocked?: boolean
}>()
const emit = defineEmits<{
    busy: [value: boolean]
    updated: [value: ProjectSnapshot]
    "draft-change": [value: ModelEditSession]
    "editor-state": [value: ModelEditorState]
    edit: []
}>()
provideConnectionDraftTarget(() => props.project)
const readOnly = computed(() => isReadOnlyProject(props.project))
const hasModelFunctions = computed(() => props.project.model.functions.length > 0)
const canGenerateSample = ref(false)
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
const editor = useTemplateRef("editor")
const functionsHeading = useTemplateRef<HTMLElement>("functionsHeading")
/** 定位内部或宿主拥有的同一个编辑器, 不变更当前模型、选择或草稿. */
function openEditor(): void {
    if (busy.value || readOnly.value) return
    if (props.externalEditor) emit("edit")
    else editor.value?.focus()
}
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
watch(
    () => ({ targetIdentity: modelTargetKey(props.project), active: !readOnly.value && tab.value === "tables", locked: ownBusy.value }),
    (state) => emit("editor-state", state),
    { immediate: true, flush: "sync" },
)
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
        :project="project"
        :bridge="bridge"
        :locked="configurationBusy || panelBusy || editorBusy || externalLocked"
        @busy="exportBusy = $event"
        @edit="openEditor"
        @updated="emit('updated', $event)"
    />
    <ModelEditPanel
        ref="editor"
        v-if="!externalEditor && !readOnly && tab === 'tables'"
        :key="tab + '-editor'"
        initial-operation="table.set"
        :project="project"
        :bridge="bridge"
        :locked="configurationBusy || exportBusy || externalLocked"
        :edit-session="editSession"
        @busy="onBusy"
        @updated="emit('updated', $event)"
        @draft-change="emit('draft-change', $event)"
    />
    <Teleport :to="auxiliaryOutlet ?? 'body'" :disabled="tab !== 'tables' || !auxiliaryOutlet">
        <ConfigurationPanel
            v-if="!readOnly"
            :workspace-recovery-notices="workspaceRecoveryNotices"
            v-show="['tables', 'templates', 'time', 'udf', 'sample'].includes(tab)"
            :project="project"
            :bridge="bridge"
            :section="configurationSection"
            :active="['tables', 'templates', 'time', 'udf', 'sample'].includes(tab)"
            :external-locked="exportBusy || panelBusy || lintBusy || editorBusy || externalLocked"
            @busy="configurationBusy = $event"
            @updated="emit('updated', $event)"
            @capability="canGenerateSample = $event"
        />
    </Teleport>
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
