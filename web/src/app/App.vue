<!--
 * FilePath    : pbi-utils\web\src\app\App.vue
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 组装独立业务工作区、设置与学习入口, 通过共享桥接读取模型和报表.
-->
<!-- 导航只管理显示状态; 业务读取由共享 C# 服务完成. -->
<script setup lang="ts">
import { computed, useTemplateRef } from "vue"
import { hasPendingModelUpdate } from "@/bridge/modelAccess"
import { modelRecoveryMessage } from "@/features/configuration/saveStatus"
import { modelReadIdentity } from "@/features/model/modelTarget"
import UiDialog from "@/ui/UiDialog.vue"
import UiPanel from "@/ui/UiPanel.vue"
import { useMessageNotices } from "@/composables/ui/useMessageNotices"
// 显式调用的确认框需要单独引入品牌 SCSS, 模板按需导入不会补齐其样式.
import "element-plus/es/components/message-box/style/index"
import UiIcon from "@/ui/UiIcon.vue"
import SearchDialog from "./SearchDialog.vue"
import HostDialog from "./HostDialog.vue"
import ModelPanel from "./ModelPanel.vue"
import DocumentationPanel from "./DocumentationPanel.vue"
import UdfLibrary from "@/features/scaffold/UdfLibrary.vue"
import FormatPanel from "./FormatPanel.vue"
import ModelEditPanel from "./ModelEditPanel.vue"
import SettingsWorkspace from "./SettingsWorkspace.vue"
import NewPanel from "./NewPanel.vue"
import SamplePanel from "./SamplePanel.vue"
import LearningPanel from "./LearningPanel.vue"
import ConnectionPanel from "./ConnectionPanel.vue"
import RecentConnectionsPanel from "./RecentConnectionsPanel.vue"
import { useApplicationWorkspace } from "@/composables/app/useApplicationWorkspace"
import { useProductUpdates } from "@/composables/app/useProductUpdates"
const modelTableEditor = useTemplateRef("modelTableEditor")
const auxiliaryOutlet = useTemplateRef<HTMLElement>("auxiliaryOutlet")
const {
    loss,
    saveReminder,
    recoveryPath,
    checking,
    copyLostDraft,
    verifyLostConnection,
    modules,
    page,
    collapsed,
    targetTab,
    navigationId,
    operationBusy,
    udfBusy,
    udfDisabled,
    modelPanelBusy,
    modelEditorBusy,
    modelEditorIdentity,
    modelEditorCreated,
    modelEditorActive,
    modelEditorLocked,
    acceptModelEditorState,
    recentConfirming,
    hostDialogActive,
    projectInspecting,
    requestBusy,
    busy,
    initializing,
    project,
    modelEditSession,
    acceptModelEditSession,
    desktopRefreshKey,
    recentLocalItems,
    bridge,
    error,
    saveMessage,
    pendingChanges,
    needsVerification,
    connectedDesktop,
    writable,
    preview,
    base,
    title,
    projectName,
    connectionLabel,
    openProject,
    updateRecentVisibility,
    deleteRecentProject,
    acceptEdit,
    finishEdits,
    navigate,
    disconnect,
    acceptConnection,
    showRecentFiles,
    t,
    elementLocale,
} = useApplicationWorkspace()
const productUpdates = useProductUpdates(
    () => bridge.value,
    () => !initializing.value,
)
// 由当前权威快照统一提示恢复状态. 切换编辑页或语言不重复弹出, 顶栏仍可查看完整指引.
const recoveryMessage = computed(() => (hasPendingModelUpdate(project.value) ? modelRecoveryMessage(project.value) : ""))
const recoveryLabel = computed(() =>
    needsVerification.value ? t("app.verify") : project.value?.saveResult?.errorCode ? t("app.savePending") : t("app.unsaved"),
)
useMessageNotices("application-workspace", () => [
    !!error.value && { key: "error", message: error.value, type: "error" },
    !!saveMessage.value && { key: "save", message: saveMessage.value },
    project.value &&
        !!recoveryMessage.value && {
            key: "recovery",
            message: recoveryMessage.value,
            identity: modelReadIdentity(project.value),
        },
])
</script>
<template>
    <el-config-provider :locale="elementLocale">
        <HostDialog :bridge="bridge" @active="hostDialogActive = $event" />
        <UiDialog
            v-if="loss"
            :model-value="true"
            :title="t('app.connectionLost', { name: loss.name })"
            :busy="!!loss.draft"
            @update:model-value="loss = undefined"
        >
            <p v-if="loss.pending">{{ t("app.lostPending") }}</p>
            <p v-if="loss.checkFile">{{ t("app.lostReport") }}</p>
            <template v-if="loss.draft">
                <p>{{ t("app.lostDraftHint") }}</p>
                <el-input type="textarea" readonly :rows="8" :aria-label="t('app.unsaved')" :model-value="loss.draft" />
            </template>
            <template #footer>
                <el-button @click="loss = undefined">{{ t(loss.draft ? "app.closeDraftCopy" : "app.closeLoss") }}</el-button>
                <el-button v-if="loss.draft" type="primary" @click="copyLostDraft">{{ t("app.copyDraft") }}</el-button>
            </template>
        </UiDialog>
        <a class="skip-link" href="#workspace-main">{{ t("app.skip") }}</a>
        <div :class="['shell', { collapsed }]">
            <aside class="sidebar">
                <a class="brand" href="#" :aria-label="t('app.brandConnections')" @click.prevent="navigate('connections')"
                    ><img class="brand-mark" :src="`${base}branding/logo.svg`" alt="pbi-utils" /><span>pbi-utils</span></a
                >
                <SearchDialog :disabled="busy || initializing" @select="navigate" />
                <nav :aria-label="t('app.navigation')">
                    <el-tooltip v-for="item in modules" :key="item[0]" :content="item[1]" placement="right" :disabled="!collapsed">
                        <el-button
                            :class="{ active: page === item[0] }"
                            :aria-label="item[1]"
                            :aria-current="page === item[0] ? 'page' : undefined"
                            :title="item[1]"
                            :disabled="busy || initializing"
                            @click="navigate(item[0]!)"
                            ><UiIcon :name="item[2]!" /><span class="nav-label">{{ item[1] }}</span></el-button
                        >
                    </el-tooltip>
                </nav>
                <div class="sidebar-footer">
                    <p v-if="preview">{{ t("app.preview") }}</p>
                    <el-button
                        class="collapse-button"
                        :aria-expanded="!collapsed"
                        :aria-label="collapsed ? t('app.expand') : t('app.collapse')"
                        @click="collapsed = !collapsed"
                        ><UiIcon name="panel-left-close" /><span class="nav-label">{{ collapsed ? t("app.expand") : t("app.collapse") }}</span></el-button
                    >
                </div>
            </aside>
            <main id="workspace-main" tabindex="-1">
                <header class="workspace-header">
                    <el-breadcrumb separator="/"
                        ><el-breadcrumb-item>{{ t("app.workspace") }}</el-breadcrumb-item><el-breadcrumb-item>{{ title }}</el-breadcrumb-item></el-breadcrumb
                    >
                    <div class="header-actions">
                        <span class="project-name" :title="project?.projectPath">{{ projectName }}</span>
                        <el-tag :type="project ? 'primary' : 'info'">{{ connectionLabel }}</el-tag>
                        <el-tag v-if="saveReminder" type="warning" role="status">{{ t("app.saveDesktopFile") }}</el-tag>
                        <el-tooltip
                            v-if="pendingChanges"
                            :content="recoveryMessage"
                            :disabled="!recoveryMessage"
                            placement="bottom"
                            effect="light"
                            popper-class="model-recovery-tip"
                        >
                            <span role="status" :tabindex="recoveryMessage ? 0 : undefined" :aria-label="[recoveryLabel, recoveryMessage].join(' ').trim()">
                                <el-tag type="warning">{{ recoveryLabel }}</el-tag>
                            </span>
                        </el-tooltip>
                        <template v-if="page !== 'udf'">
                            <el-button
                                v-if="!connectedDesktop && writable && pendingChanges"
                                type="primary"
                                :class="{ 'operation-lock': busy && !needsVerification }"
                                :disabled="busy || needsVerification"
                                @click="finishEdits()"
                                >{{ needsVerification ? t("app.saveVerify") : t("app.retrySave") }}</el-button
                            >
                            <el-button
                                v-if="project && !connectedDesktop && pendingChanges"
                                :class="{ 'operation-lock': busy && !needsVerification }"
                                :disabled="busy || needsVerification"
                                @click="finishEdits(true)"
                                >{{ t("app.discard") }}</el-button
                            >
                            <el-button v-if="recoveryPath" :disabled="busy || checking" :loading="checking" @click="verifyLostConnection">{{
                                t("app.reloadModel")
                            }}</el-button>
                            <el-button v-if="connectedDesktop && pendingChanges" :disabled="busy" @click="finishEdits(true)">{{
                                t("app.reloadModel")
                            }}</el-button>
                            <el-button
                                v-if="project"
                                :class="{ 'operation-lock': busy }"
                                :loading="projectInspecting"
                                :disabled="busy"
                                @click="openProject(true)"
                                ><UiIcon name="refresh-cw" monochrome />{{ t("app.refreshModel") }}</el-button
                            >
                            <el-button
                                v-if="project"
                                :class="{ 'operation-lock': busy && !pendingChanges }"
                                :disabled="busy || pendingChanges"
                                @click="disconnect"
                                ><UiIcon name="unplug" monochrome />{{ t("app.disconnect") }}</el-button
                            >
                        </template>
                    </div>
                </header>
                <section class="content" :class="{ 'connections-content': page === 'connections' }" :aria-busy="busy || initializing">
                    <template v-if="page === 'connections'">
                        <ConnectionPanel
                            v-if="bridge"
                            :bridge="bridge"
                            :active-project="project"
                            :desktop-refresh-key="desktopRefreshKey"
                            :disabled="busy || pendingChanges"
                            :operation-locked="busy && !pendingChanges"
                            @busy="operationBusy = $event"
                            @connected="acceptConnection"
                            @disconnected="project = undefined"
                            @view-model="navigate('model')"
                        >
                            <template #recent="{ source, serviceSignedIn, serviceRecents, openServiceRecent, deleteServiceRecent }">
                                <RecentConnectionsPanel
                                    v-if="showRecentFiles && (source === 'desktop' || (source === 'service' && serviceSignedIn))"
                                    :items="
                                        source === 'desktop'
                                            ? recentLocalItems
                                            : serviceRecents.map((item: { id: string; name: string; workspace: string }) => ({
                                                  id: item.id,
                                                  name: item.name,
                                                  detail: item.workspace,
                                              }))
                                    "
                                    :disabled="requestBusy || pendingChanges"
                                    :empty-description="source === 'service' ? t('connection.recentEmptyCloud') : undefined"
                                    :visibility-disabled="busy || !bridge || initializing"
                                    @hide="updateRecentVisibility(false)"
                                    @open="source === 'desktop' ? openProject(false, $event) : openServiceRecent($event)"
                                    @remove="source === 'desktop' ? deleteRecentProject($event) : deleteServiceRecent($event)"
                                    @confirming="recentConfirming = $event"
                                />
                            </template>
                        </ConnectionPanel>
                    </template>
                    <ModelPanel
                        v-else-if="page === 'model' && project && bridge"
                        :key="`model:${project.projectId}`"
                        :initial-tab="targetTab"
                        :navigation-id="navigationId"
                        :project="project"
                        workspace-recovery-notices
                        :bridge="bridge"
                        external-editor
                        :auxiliary-outlet="auxiliaryOutlet"
                        :editor-busy="modelEditorBusy"
                        @busy="modelPanelBusy = $event"
                        @editor-state="acceptModelEditorState"
                        @edit="modelTableEditor?.focus()"
                        @updated="acceptEdit"
                    />
                    <SettingsWorkspace
                        v-else-if="page === 'system' && bridge"
                        :bridge="bridge"
                        :updates="productUpdates"
                        :initial-tab="targetTab"
                        :navigation-id="navigationId"
                        @busy="operationBusy = $event"
                    />
                    <NewPanel
                        v-else-if="page === 'new' && bridge"
                        :bridge="bridge"
                        :can-connect="!pendingChanges"
                        @busy="operationBusy = $event"
                        @connected="acceptConnection"
                    />
                    <SamplePanel v-else-if="page === 'sample' && bridge" :bridge="bridge" @busy="operationBusy = $event" />
                    <UiPanel v-else-if="page === 'udf' && bridge" :aria-label="t('app.udf')">
                        <UdfLibrary :bridge="bridge" :disabled="udfDisabled" browse-only @busy="udfBusy = $event" />
                    </UiPanel>
                    <DocumentationPanel v-else-if="page === 'documentation' && bridge" :bridge="bridge" :disabled="busy" @busy="operationBusy = $event" />
                    <LearningPanel v-else-if="page === 'learning' && bridge" :bridge="bridge" :disabled="busy" @busy="operationBusy = $event" />
                    <UiPanel v-else-if="page !== 'format' || !bridge" class="connect-first-panel"
                        ><el-empty :description="t('app.connectFirst')" :image-size="88"
                            ><p>{{ t("app.accessBoundary") }}</p>
                            <el-button type="primary" :disabled="busy || !bridge" @click="navigate('connections')">
                                <UiIcon name="plug" monochrome />{{ t("app.connections") }}</el-button
                            ></el-empty
                        ></UiPanel
                    >
                    <KeepAlive>
                        <FormatPanel v-if="page === 'format' && bridge" :bridge="bridge" :disabled="busy" />
                    </KeepAlive>
                    <ModelEditPanel
                        ref="modelTableEditor"
                        v-if="modelEditorCreated && project && bridge"
                        v-show="modelEditorActive"
                        :key="modelEditorIdentity"
                        initial-operation="table.set"
                        :project="project"
                        :bridge="bridge"
                        :active="modelEditorActive"
                        :locked="modelEditorLocked"
                        :edit-session="modelEditSession"
                        @busy="modelEditorBusy = $event"
                        @updated="acceptEdit"
                        @draft-change="acceptModelEditSession"
                    />
                    <div v-if="modelEditorActive" ref="auxiliaryOutlet" />
                </section>
            </main>
        </div>
    </el-config-provider>
</template>
