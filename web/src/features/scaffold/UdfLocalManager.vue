<!--
 * FilePath    : pbi-utils\web\src\features\scaffold\UdfLocalManager.vue
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 本地UDF列表管理、定义编辑和精确基线删除确认弹窗.
-->
<script setup lang="ts">
import { computed, nextTick, ref, useTemplateRef, watch } from "vue"
import type { FormInstance, FormItemRule } from "element-plus"
import UdfFunctionRow from "./UdfFunctionRow.vue"
import { groupLocalUdfPackages, preferredLocalUdfEntry, type LocalUdfPackage } from "./udfLocalPackages"
import { useConnectionDraft } from "@/composables/app/useConnectionDrafts"
import UiDialog from "@/ui/UiDialog.vue"
import UiIcon from "@/ui/UiIcon.vue"
import CodeEditor from "@/features/code/CodeEditor.vue"
import { useI18n } from "@/composables/i18n/useI18n"
import type { UdfState } from "@/composables/features/scaffold/useUdfState"
import type { LocalUdfLibrary } from "@/composables/features/scaffold/useLocalUdfLibrary"
import type { UdfSources } from "@/composables/features/scaffold/useUdfSources"
import type { LocalUdfDependency } from "./contracts"
/** 定义与依赖沿用当前草稿, 取消不提交, 保存和删除只使用宿主条目身份. */
const props = defineProps<{
    state: Pick<UdfState, "manager" | "busy" | "locals" | "deleteTarget" | "editor" | "target" | "definition" | "sources" | "model" | "localPackageTags">
    actions: LocalUdfLibrary
    sourceLabel: UdfSources["sourceLabel"]
}>()
const { manager, busy, locals, deleteTarget, editor, target, definition, sources } = props.state
const definitionForm = useTemplateRef<FormInstance>("definitionForm")
const serverIssue = ref<"version" | "expression">()
const canScrollToField = typeof document.documentElement.scrollIntoView === "function"
let initialDefinition = ""
watch(
    editor,
    (open) => {
        if (open) {
            initialDefinition = JSON.stringify(definition)
            serverIssue.value = undefined
        }
    },
    { immediate: true, flush: "sync" },
)
useConnectionDraft("localFunction", () => (editor.value && JSON.stringify(definition) !== initialDefinition ? definition : undefined))
const { edit, save, remove } = props.actions
const { t } = useI18n()
const groups = computed(() => groupLocalUdfPackages(locals.value))
// 与宿主的 UdfValidation.LocalDefinition 对齐, 保留随输入的原始身份和版本.
const identifier = /^[A-Za-z_][A-Za-z0-9_.-]{0,127}$/u
const numericIdentifier = "(?:0|[1-9][0-9]*)"
const prereleaseIdentifier = `(?:${numericIdentifier}|[0-9]*[A-Za-z-][0-9A-Za-z-]*)`
const buildIdentifier = "[0-9A-Za-z-]+"
const exactVersion = new RegExp(
    String.raw`^${numericIdentifier}\.${numericIdentifier}\.${numericIdentifier}(?:-${prereleaseIdentifier}(?:\.${prereleaseIdentifier})*)?(?:\+${buildIdentifier}(?:\.${buildIdentifier})*)?$`,
    "u",
)
const digest = /^[a-f0-9]{64}$/u
const customSourceId = /^source:[a-f0-9]{32}$/u
const localPackageId = /^[a-fA-F0-9]{32}$/u
/** 把字段形状校验绑定到表单项. rule 只返回当前字段的翻译错误, 不改写用户输入. */
function textRule(check: (value: string) => boolean, message: string, required = true): FormItemRule {
    return {
        required,
        validator: (_rule, value: string | null) => check(value ?? "") || new Error(t(message)),
    }
}
const versionRule = textRule((value) => value.length <= 100 && value === value.trim() && exactVersion.test(value), "scaffold.localVersionFormat")
const definitionRules = {
    name: textRule((value) => value === value.trim() && identifier.test(value), "scaffold.localNameFormat"),
    version: versionRule,
    description: textRule((value) => value.length <= 8192, "scaffold.localDescriptionSize", false),
    expression: [
        textRule((value) => !!value.trim(), "scaffold.localExpressionRequired"),
        textRule((value) => new TextEncoder().encode(value).length <= 32768, "scaffold.functionSize", false),
    ],
}
const dependencyFunctionRule = textRule((value) => !!value.trim() && value.length <= 128, "scaffold.localDependencyFunction")
const dependencyBaselineRule = textRule((value) => !value || (value.length === 64 && digest.test(value)), "scaffold.localDependencyBaseline", false)
const dependencyKeys = new WeakMap<LocalUdfDependency, number>()
let nextDependencyKey = 0
/** 用行身份隔离校验状态; 移除依赖时, 相邻行不会继承该行的错误. */
function dependencyKey(item: LocalUdfDependency): number {
    const key = dependencyKeys.get(item)
    if (key !== undefined) return key
    const next = nextDependencyKey++
    dependencyKeys.set(item, next)
    return next
}
/** 返回依赖来源的规则, 自定义来源还需宿主登记基线. */
function dependencySourceRule(item: LocalUdfDependency): FormItemRule {
    return textRule(
        (value) =>
            value === "daxlib" ||
            value === "local" ||
            (value.length === 39 && customSourceId.test(value) && item.sourceBaseline?.length === 64 && digest.test(item.sourceBaseline)),
        "scaffold.localDependencySource",
    )
}
/** 按依赖来源返回包 ID 规则, 本地使用稳定 ID, 远端使用包名. */
function dependencyPackageRule(item: LocalUdfDependency): FormItemRule {
    return item.source === "local"
        ? textRule((value) => value.length === 32 && localPackageId.test(value), "scaffold.localDependencyLocalId")
        : textRule((value) => value === value.trim() && identifier.test(value), "scaffold.localDependencyPackage")
}
watch([() => definition.name, () => definition.version], () => {
    if (serverIssue.value === "version") serverIssue.value = undefined
})
watch(
    () => definition.expression,
    () => {
        if (serverIssue.value === "expression") serverIssue.value = undefined
    },
)
/** 只提交全部字段通过验证的活跃草稿, 宿主字段错误留在表单中. */
async function submitDefinition(): Promise<void> {
    const form = definitionForm.value
    if (!form || !editor.value || busy.value) return
    serverIssue.value = undefined
    if (!(await form.validate().catch(() => false)) || !editor.value || form !== definitionForm.value || busy.value) return
    const issue = await save()
    if (!issue || !editor.value || form !== definitionForm.value) return
    serverIssue.value = issue
    await nextTick()
    if (canScrollToField && editor.value && form === definitionForm.value) form.scrollToField(issue)
}
/** 管理行与浏览共用当前tag, 精确编辑/删除仍使用宿主GUID和基线. */
function current(group: LocalUdfPackage) {
    const selected = props.state.model.value.find((selection) => selection.source === "local" && group.versions.some((item) => item.id === selection.packageId))
    return preferredLocalUdfEntry(group, props.state.localPackageTags.value[group.key] ?? selected?.packageId)
}
/** 版本选择复用原子依赖核验, 已选包失败时共享受控tag不变. */
function changeVersion(group: LocalUdfPackage, id: string): void {
    if (busy.value) return
    const next = group.versions.find((item) => item.id === id)
    if (next) void props.actions.changeVersion(next, current(group))
}
</script>
<template>
    <UiDialog v-model="manager" :title="t('scaffold.localManager')" :busy="busy"
        ><p v-if="!busy && !groups.length" class="muted" role="status">{{ t("scaffold.localFunctionsEmpty") }}</p>
        <el-button :class="{ 'operation-lock': busy }" :disabled="busy" @click="edit()"
            ><UiIcon name="plus" monochrome />{{ t("scaffold.newFunction") }}</el-button
        >
        <div class="udf-function-grid udf-local-manager-packages">
            <UdfFunctionRow
                v-for="group in groups"
                :key="group.key"
                :group="group"
                :entry="current(group)"
                :disabled="busy"
                :operation-locked="busy"
                manage
                @change-version="changeVersion(group, $event)"
                @edit="edit(current(group))"
                @delete="deleteTarget = current(group)"
            /></div
    ></UiDialog>
    <UiDialog v-model="editor" :title="target ? t('scaffold.edit') : t('scaffold.newFunction')" :busy="busy"
        ><el-form
            v-if="editor"
            ref="definitionForm"
            class="scaffold-form"
            :model="definition"
            :rules="definitionRules"
            :disabled="busy"
            label-position="top"
            :scroll-to-error="canScrollToField"
            :scroll-into-view-options="{ block: 'nearest' }"
            @submit.prevent.stop="submitDefinition"
        >
            <el-form-item :label="t('scaffold.name')" prop="name">
                <el-input v-model="definition.name" :placeholder="t('model.functionNamePlaceholder')" :class="{ 'operation-lock': busy }" />
            </el-form-item>
            <el-form-item :label="t('scaffold.version')" prop="version" :error="serverIssue === 'version' ? t('scaffold.localVersionExists') : undefined">
                <el-input v-model="definition.version" :placeholder="t('scaffold.enterVersionPlaceholder')" :class="{ 'operation-lock': busy }" />
            </el-form-item>
            <el-form-item :label="t('scaffold.description')" prop="description">
                <CodeEditor
                    v-model="definition.description"
                    :placeholder="t('scaffold.markdownDescriptionPlaceholder')"
                    language="markdown"
                    :label="t('scaffold.description')"
                    :disabled="busy"
                    :rows="5"
                    :maxlength="8192"
                    @update:model-value="definitionForm?.clearValidate('description')"
                />
            </el-form-item>
            <el-form-item
                :label="t('scaffold.expression')"
                prop="expression"
                :error="serverIssue === 'expression' ? t('scaffold.localExpressionInvalid') : undefined"
            >
                <CodeEditor
                    v-model="definition.expression"
                    :placeholder="t('format.placeholder', { language: 'DAX' })"
                    :label="t('scaffold.expression')"
                    :disabled="busy"
                    :maxlength="32768"
                    @update:model-value="definitionForm?.clearValidate('expression')"
                />
            </el-form-item>
            <h3>{{ t("scaffold.declaredDependencies") }}</h3>
            <p>{{ t("scaffold.dependenciesHelp") }}</p>
            <div v-for="(item, index) in definition.dependencies" :key="dependencyKey(item)" class="scaffold-grid">
                <el-form-item :label="t('scaffold.source')" :prop="`dependencies.${index}.source`" :rules="dependencySourceRule(item)">
                    <el-select
                        v-model="item.source"
                        :placeholder="t('scaffold.chooseSource')"
                        @change="item.sourceBaseline = sources.find((entry) => entry.id === item.source)?.baseline"
                        :class="{ 'operation-lock': busy }"
                        ><el-option v-for="entry in sources" :key="entry.id" :value="entry.id" :label="sourceLabel(entry.id)"
                    /></el-select>
                </el-form-item>
                <el-form-item :label="t('scaffold.packageId')" :prop="`dependencies.${index}.packageId`" :rules="dependencyPackageRule(item)">
                    <el-input v-model="item.packageId" :placeholder="t('scaffold.packageId')" :class="{ 'operation-lock': busy }" />
                </el-form-item>
                <el-form-item :label="t('scaffold.version')" :prop="`dependencies.${index}.version`" :rules="versionRule">
                    <el-input v-model="item.version" :placeholder="t('scaffold.exactVersionPlaceholder')" :class="{ 'operation-lock': busy }" />
                </el-form-item>
                <el-form-item :label="t('scaffold.function')" :prop="`dependencies.${index}.function`" :rules="dependencyFunctionRule">
                    <el-input v-model="item.function" :placeholder="t('scaffold.function')" :class="{ 'operation-lock': busy }" />
                </el-form-item>
                <el-form-item :label="t('scaffold.baseline')" :prop="`dependencies.${index}.baseline`" :rules="dependencyBaselineRule">
                    <el-input
                        :model-value="item.baseline ?? ''"
                        :placeholder="t('scaffold.baseline')"
                        :class="{ 'operation-lock': busy }"
                        @update:model-value="item.baseline = $event || null"
                    />
                </el-form-item>
                <el-button :class="{ 'operation-lock': busy }" :disabled="busy" @click="definition.dependencies.splice(index, 1)">{{
                    t("scaffold.remove")
                }}</el-button>
            </div>
            <el-button
                :class="{ 'operation-lock': busy }"
                :disabled="busy || definition.dependencies.length >= 128"
                @click="definition.dependencies.push({ source: 'daxlib', packageId: '', version: '', function: '', baseline: null })"
                >{{ t("scaffold.add") }}</el-button
            >
        </el-form>
        <template #footer
            ><el-button :class="{ 'operation-lock': busy }" :disabled="busy" @click="editor = false">{{ t("scaffold.cancel") }}</el-button
            ><el-button type="primary" :class="{ 'operation-lock': busy }" :disabled="busy" @click="submitDefinition">{{
                t("scaffold.save")
            }}</el-button></template
        ></UiDialog
    >
    <UiDialog :model-value="!!deleteTarget" :title="t('scaffold.deleteTitle')" :busy="busy" @update:model-value="deleteTarget = undefined"
        ><p>{{ t("scaffold.deleteConfirm", { name: deleteTarget?.definition.name ?? "", version: deleteTarget?.definition.version ?? "" }) }}</p>
        <template #footer
            ><el-button :class="{ 'operation-lock': busy }" :disabled="busy" @click="deleteTarget = undefined">{{ t("scaffold.cancel") }}</el-button
            ><el-button type="danger" :class="{ 'operation-lock': busy }" :disabled="busy" @click="remove">{{
                t("scaffold.confirmDelete")
            }}</el-button></template
        ></UiDialog
    >
</template>
<style scoped lang="scss">
.udf-local-manager-packages {
    margin-top: 12px;
}
.scaffold-form :deep(.el-form-item) {
    margin-bottom: 0;
}
.scaffold-form :deep(.el-form-item__error) {
    position: static;
    flex-basis: 100%;
    line-height: 1.4;
}
.scaffold-form :deep(.el-form-item__content > .code-editor) {
    width: 100%;
}
</style>
