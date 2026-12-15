<!--
 * FilePath    : pbi-utils\web\src\features\scaffold\UdfLocalManager.vue
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 本地 UDF 定义编辑、单字段全屏与精确基线删除确认弹窗.
-->
<script setup lang="ts">
import { computed, nextTick, ref, useTemplateRef, watch } from "vue"
import { ElMessageBox } from "element-plus"
import type { FormInstance, FormItemRule, InputInstance, SelectInstance } from "element-plus"
import { useConnectionDraft } from "@/composables/app/useConnectionDrafts"
import UiTabs from "@/ui/UiTabs.vue"
import UdfLocalMetadata from "./UdfLocalMetadata.vue"
import { groupLocalUdfPackages, isUdfPackageIdentifier, localUdfPackageKey } from "./udfLocalPackages"
import { isExactUdfVersion } from "./udfVersions"
import UiDialog from "@/ui/UiDialog.vue"
import UiIcon from "@/ui/UiIcon.vue"
import CodeEditor from "@/features/code/CodeEditor.vue"
import { useI18n } from "@/composables/i18n/useI18n"
import type { UdfState } from "@/composables/features/scaffold/useUdfState"
import type { LocalUdfLibrary } from "@/composables/features/scaffold/useLocalUdfLibrary"
import type { UdfSources } from "@/composables/features/scaffold/useUdfSources"
import type { LocalUdfDependency } from "./contracts"
import { clipboardImage, isLocalReadmeImagePath, readReadmeImage } from "./udfReadmeImage"
import "./udf-definition.scss"
/** 定义与依赖沿用当前草稿, 取消不提交, 保存和删除只使用宿主条目身份. */
const props = defineProps<{
    state: Pick<UdfState, "busy" | "deleteTarget" | "editor" | "target" | "forking" | "definition" | "sources" | "locals">
    actions: Pick<LocalUdfLibrary, "save" | "remove" | "fork" | "switchEditVersion" | "saveReadmeImage" | "forkReadmePatch" | "discardImageDraft">
    sourceLabel: UdfSources["sourceLabel"]
}>()
const { busy, deleteTarget, editor, target, forking, definition, sources, locals } = props.state
const definitionForm = useTemplateRef<FormInstance>("definitionForm")
const versionInput = useTemplateRef<InputInstance>("versionInput")
const versionSelect = useTemplateRef<SelectInstance>("versionSelect")
const switchingVersion = ref(false)
const editVersions = computed(() => {
    const entry = target.value
    if (!entry || forking.value) return []
    const key = localUdfPackageKey(entry.definition.name)
    return groupLocalUdfPackages(locals.value.filter((item) => localUdfPackageKey(item.definition.name) === key))[0]?.versions ?? []
})
const serverIssue = ref<"version" | "tmdl">()
const canScrollToField = typeof document.documentElement.scrollIntoView === "function"
const fields = ["tmdl", "description"] as const
type Field = (typeof fields)[number]
const active = ref("tmdl")
const readingIcon = ref(false)
const readingReadmeImage = ref(false)
const readingAsset = computed(() => readingIcon.value || readingReadmeImage.value)
const markdownImageIssue = ref("")
const expanded = ref<Field>()
const editors = useTemplateRef<HTMLElement>("editors")
const tmdlEditors = useTemplateRef<InstanceType<typeof CodeEditor>[]>("tmdlEditors")
const markdownEditors = useTemplateRef<InstanceType<typeof CodeEditor>[]>("markdownEditors")
let initialDefinition = ""
let editorSession = 0
watch(
    editor,
    (open) => {
        editorSession++
        active.value = "tmdl"
        readingIcon.value = false
        readingReadmeImage.value = false
        markdownImageIssue.value = ""
        expanded.value = undefined
        if (open) {
            initialDefinition = JSON.stringify(definition)
            serverIssue.value = undefined
        }
    },
    { immediate: true, flush: "sync" },
)
// form 依目标 ID 重新挂载, 版本之间不共享撤销历史和字段错误.
watch(
    target,
    () => {
        if (editor.value) {
            initialDefinition = JSON.stringify(definition)
            serverIssue.value = undefined
        }
    },
    { flush: "sync" },
)
useConnectionDraft("localFunction", () => (editor.value && JSON.stringify(definition) !== initialDefinition ? definition : undefined))
const { save, remove } = props.actions
const { t } = useI18n()
// 与宿主的 UdfValidation.LocalDefinition 对齐, 保留随输入的原始身份和版本.
const digest = /^[a-f0-9]{64}$/u
const customSourceId = /^source:[a-f0-9]{32}$/u
const localPackageId = /^[a-fA-F0-9]{32}$/u
const exampleName = computed(() => (isUdfPackageIdentifier(definition.name) ? definition.name : "Local.Example"))
const fullscreenLabel = computed(() => t(expanded.value ? "scaffold.exitFullscreen" : "scaffold.enterFullscreen"))
/** 把字段形状校验绑定到表单项. rule 只返回当前字段的翻译错误, 不改写用户输入. */
function textRule(check: (value: string) => boolean, message: string, required = true): FormItemRule {
    return {
        required,
        validator: (_rule, value: string | null) => check(value ?? "") || new Error(t(message)),
    }
}
const versionRule = textRule(isExactUdfVersion, "scaffold.localVersionFormat")
const definitionRules = {
    name: textRule(isUdfPackageIdentifier, "scaffold.localNameFormat"),
    version: [versionRule, textRule((value) => !forking.value || value !== target.value?.definition.version, "scaffold.localForkVersionDifferent", false)],
    description: textRule((value) => value.length <= 8192, "scaffold.localDescriptionSize", false),
    tmdl: [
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
        : textRule(isUdfPackageIdentifier, "scaffold.localDependencyPackage")
}
watch([() => definition.name, () => definition.version], () => {
    serverIssue.value = undefined
    if (markdownImageIssue.value === "scaffold.localReadmeImageIdentity" && isUdfPackageIdentifier(definition.name) && isExactUdfVersion(definition.version))
        markdownImageIssue.value = ""
})
watch(
    () => definition.tmdl,
    () => {
        if (serverIssue.value === "tmdl") serverIssue.value = undefined
    },
)
/** 校验失败时先显示字段所在页, 等布局更新后再定位. 名称与版本在所有常规页都可见. */
async function revealIssue(form: FormInstance, field: string): Promise<void> {
    if (!editor.value || form !== definitionForm.value || expanded.value) return
    if (field.startsWith("metadata.")) active.value = "metadata"
    else if (field === "description") active.value = "description"
    else if (field === "tmdl" || field.startsWith("dependencies.")) active.value = "tmdl"
    await nextTick()
    if (canScrollToField && editor.value && form === definitionForm.value) form.scrollToField(field)
}
/** 在同一表单中派生版本, 保持页签和编辑历史. 主动清空版本时不抢先报错, 下一次输入和保存仍走完整校验. */
async function forkVersion(): Promise<void> {
    const form = definitionForm.value
    if (!form || !editor.value || !target.value || forking.value || busy.value || readingAsset.value || expanded.value || switchingVersion.value) return
    switchingVersion.value = true
    try {
        props.actions.fork()
        await nextTick()
        if (!editor.value || !forking.value || form !== definitionForm.value) return
        form.clearValidate("version")
    } finally {
        switchingVersion.value = false
        await nextTick()
        if (editor.value && forking.value && form === definitionForm.value) versionInput.value?.focus()
    }
}
/** 切换前只在有变更时询问. 取消时受控选择、草稿和编辑目标均保持. */
async function chooseVersion(id: string): Promise<void> {
    const previous = target.value
    if (!editor.value || !previous || previous.id === id || forking.value || busy.value || expanded.value || readingAsset.value || switchingVersion.value)
        return
    if (!editVersions.value.some((item) => item.id === id)) return
    switchingVersion.value = true
    try {
        if (JSON.stringify(definition) !== initialDefinition) {
            try {
                await ElMessageBox.confirm(t("scaffold.localVersionDiscard"), t("scaffold.confirmVersionSwitch"), {
                    confirmButtonText: t("scaffold.confirmVersionSwitch"),
                    cancelButtonText: t("scaffold.cancel"),
                    type: "warning",
                    closeOnClickModal: false,
                })
            } catch {
                return
            }
        }
        if (editor.value && target.value === previous && !forking.value && !busy.value) await props.actions.switchEditVersion(id)
    } finally {
        switchingVersion.value = false
        await nextTick()
        if (editor.value && !busy.value && !forking.value) versionSelect.value?.focus()
    }
}
/** 只提交全部字段通过验证的活跃草稿, 宿主字段错误留在表单中. */
async function submitDefinition(): Promise<void> {
    const form = definitionForm.value
    const wasForking = forking.value
    if (!form || !editor.value || expanded.value || busy.value || readingAsset.value || switchingVersion.value) return
    serverIssue.value = undefined
    const valid = await form.validate((ok, invalid) => {
        const first = invalid && Object.keys(invalid)[0]
        if (!ok && first) void revealIssue(form, first)
    })
    if (
        !valid ||
        !editor.value ||
        form !== definitionForm.value ||
        expanded.value ||
        busy.value ||
        readingAsset.value ||
        switchingVersion.value ||
        wasForking !== forking.value
    )
        return
    const issue = await save()
    if (!issue || !editor.value || form !== definitionForm.value) return
    serverIssue.value = issue
    await revealIssue(form, issue)
}
/** 在 TMDL 当前选区插入一段可撤销的函数示例, 由共享编辑器核验输入限制. */
function insertExample(): void {
    if (!editor.value || busy.value || switchingVersion.value || active.value !== "tmdl") return
    const code = tmdlEditors.value?.[0]
    code?.insertText(`function '${exampleName.value}' = () => 1`)
    code?.focus()
}
/** 仅接管 Markdown 编辑区中的图片粘贴. 宿主落盘后在本次选区插入可撤销的相对链接. */
async function pasteReadmeImage(event: ClipboardEvent): Promise<void> {
    if (
        active.value !== "description" ||
        !(event.target instanceof Element && event.target.closest(".cm-content")) ||
        !editor.value ||
        busy.value ||
        readingReadmeImage.value ||
        switchingVersion.value
    )
        return
    const file = clipboardImage(event.clipboardData)
    const code = markdownEditors.value?.[0]
    if (!file || !code) return
    event.preventDefault()
    const { name, version } = definition
    if (!isUdfPackageIdentifier(name) || !isExactUdfVersion(version)) {
        markdownImageIssue.value = "scaffold.localReadmeImageIdentity"
        return
    }
    const insert = code.prepareTextInsertion()
    const session = editorSession
    const source = target.value
    const current = () =>
        editor.value &&
        session === editorSession &&
        target.value === source &&
        code === markdownEditors.value?.[0] &&
        active.value === "description" &&
        definition.name === name &&
        definition.version === version
    readingReadmeImage.value = true
    markdownImageIssue.value = ""
    let path: string | undefined
    try {
        const data = await readReadmeImage(file)
        if (!current()) return
        if (data) path = await props.actions.saveReadmeImage(data)
        else markdownImageIssue.value = "scaffold.localReadmeImageInvalid"
    } catch {
        if (current()) markdownImageIssue.value = "scaffold.localReadmeImageInvalid"
    } finally {
        if (session === editorSession) readingReadmeImage.value = false
    }
    if (!path) return
    await nextTick()
    if (!current()) return
    if (!isLocalReadmeImagePath(path, name, version)) {
        markdownImageIssue.value = "scaffold.failed"
        return
    }
    if (!insert(`![](${path})`)) markdownImageIssue.value = "scaffold.localDescriptionSize"
    code.focus()
}
/** 在原弹窗中切换单字段布局, 保留编辑实例、选区和撤销历史. 关闭或卸载后不抢回焦点. */
async function toggleField(field: Field): Promise<void> {
    if (!editor.value || busy.value || readingReadmeImage.value || active.value !== field) return
    expanded.value = expanded.value === field ? undefined : field
    await nextTick()
    editors.value?.querySelector<HTMLElement>(`[data-field="${field}"] .cm-content`)?.focus()
}
/** Escape 和标题栏关闭优先退出全屏. 普通关闭等待宿主回收草稿; 失败时保留原表单. */
async function closeEditor(done?: () => void): Promise<void> {
    if (busy.value || readingReadmeImage.value || switchingVersion.value) return
    if (expanded.value) {
        await toggleField(expanded.value)
        return
    }
    if (!(await props.actions.discardImageDraft())) return
    if (done) done()
    else editor.value = false
}
/** 全屏时先于 CodeMirror 的 Escape 清选区快捷键退出. 搜索栏和组合输入自行处理, 不冒泡关闭草稿. */
function escapeEditor(event: KeyboardEvent): void {
    if (!expanded.value || event.isComposing || event.repeat || editors.value?.querySelector(`[data-field="${expanded.value}"] .cm-search`)) return
    event.preventDefault()
    event.stopPropagation()
    void toggleField(expanded.value)
}
/** 编辑器消费 Escape 后不再关闭弹窗, 长按或输入法取消也不应关闭草稿. */
function keepDraft(event: KeyboardEvent): void {
    if (expanded.value || event.defaultPrevented || event.isComposing || event.repeat) event.stopPropagation()
}
</script>
<template>
    <UiDialog
        v-model="editor"
        class="udf-definition-dialog"
        width="min(1280px, calc(100vw - 32px))"
        :fullscreen="!!expanded"
        :before-close="closeEditor"
        :title="forking ? t('scaffold.forkVersion') : target ? t('scaffold.edit') : t('scaffold.newFunction')"
        :busy="busy || readingReadmeImage || switchingVersion"
    >
        <template v-if="target && !forking && !expanded" #header-actions>
            <el-button
                data-test="udf-fork-local"
                :disabled="busy || readingAsset || switchingVersion"
                :class="{ 'operation-lock': busy && !readingIcon }"
                @click="forkVersion"
            >
                <UiIcon name="repo-forked" monochrome />{{ t("scaffold.forkVersion") }}
            </el-button>
        </template>
        <el-form
            v-if="editor"
            :key="target?.id"
            ref="definitionForm"
            class="scaffold-form"
            :model="definition"
            :rules="definitionRules"
            :disabled="busy || readingReadmeImage || switchingVersion"
            label-position="top"
            :scroll-into-view-options="{ block: 'nearest' }"
            @submit.prevent.stop="submitDefinition"
        >
            <div v-show="!expanded" class="udf-definition-name">
                <el-form-item :label="t('scaffold.name')" prop="name">
                    <el-input v-model="definition.name" :placeholder="t('model.functionNamePlaceholder')" :class="{ 'operation-lock': busy }" />
                </el-form-item>
                <el-form-item :label="t('scaffold.version')" prop="version" :error="serverIssue === 'version' ? t('scaffold.localVersionExists') : undefined">
                    <el-select
                        v-if="target && editVersions.length > 1"
                        ref="versionSelect"
                        data-test="udf-edit-version-selector"
                        :model-value="target.id"
                        :aria-label="t('scaffold.version')"
                        :disabled="busy || readingAsset || switchingVersion"
                        :class="{ 'operation-lock': busy }"
                        @update:model-value="chooseVersion"
                    >
                        <el-option v-for="item in editVersions" :key="item.id" :value="item.id" :label="item.definition.version" />
                    </el-select>
                    <el-input
                        v-else
                        ref="versionInput"
                        v-model="definition.version"
                        :readonly="!!target && !forking"
                        :validate-event="!switchingVersion"
                        :placeholder="t('scaffold.enterVersionPlaceholder')"
                        :class="{ 'operation-lock': busy }"
                    />
                </el-form-item>
            </div>
            <div ref="editors" class="udf-definition-editors" @keydown.esc.capture="escapeEditor" @keydown.esc="keepDraft">
                <UiTabs
                    v-show="!expanded"
                    v-model="active"
                    :disabled="busy || readingReadmeImage || switchingVersion"
                    :items="[
                        ['tmdl', t('scaffold.localTmdl')],
                        ['description', t('scaffold.localReadme')],
                        ['metadata', t('scaffold.localManifest')],
                    ]"
                />
                <div
                    v-for="field in fields"
                    v-show="active === field"
                    :key="field"
                    :data-field="field"
                    @paste.capture="field === 'description' && pasteReadmeImage($event)"
                >
                    <div class="udf-editor-tools">
                        <el-tooltip v-if="field === 'tmdl'" :content="t('scaffold.localInsertExample')" :disabled="busy || switchingVersion" placement="top">
                            <el-button
                                data-action="insert-example"
                                text
                                type="primary"
                                :disabled="busy || readingReadmeImage || switchingVersion"
                                :aria-label="t('scaffold.localInsertExample')"
                                @click="insertExample"
                            >
                                <UiIcon name="file-plus" monochrome />
                            </el-button>
                        </el-tooltip>
                        <el-tooltip :content="fullscreenLabel" :disabled="busy || switchingVersion" placement="top">
                            <el-button
                                data-action="fullscreen"
                                text
                                type="primary"
                                :disabled="busy || switchingVersion"
                                :aria-label="fullscreenLabel + ' ' + t(field === 'tmdl' ? 'scaffold.localTmdl' : 'scaffold.description')"
                                @click="toggleField(field)"
                            >
                                <UiIcon :name="expanded ? 'shrink-editor' : 'expand-editor'" monochrome />
                            </el-button>
                        </el-tooltip>
                    </div>
                    <el-form-item
                        :label="t(field === 'tmdl' ? 'scaffold.localTmdl' : 'scaffold.description')"
                        :prop="field"
                        :error="
                            field === 'description' && markdownImageIssue
                                ? t(markdownImageIssue)
                                : field === 'tmdl' && serverIssue === field
                                  ? t('scaffold.localExpressionInvalid')
                                  : undefined
                        "
                    >
                        <CodeEditor
                            :ref="field === 'tmdl' ? 'tmdlEditors' : 'markdownEditors'"
                            v-model="definition[field]"
                            :external-patch="field === 'description' ? actions.forkReadmePatch : undefined"
                            :placeholder="field === 'tmdl' ? t('scaffold.localTmdlHint', { name: exampleName }) : t('scaffold.markdownDescriptionPlaceholder')"
                            :language="field === 'tmdl' ? 'tmdl' : 'markdown'"
                            :label="t(field === 'tmdl' ? 'scaffold.localTmdl' : 'scaffold.description')"
                            :disabled="busy || readingReadmeImage || switchingVersion"
                            :rows="field === 'tmdl' ? 15 : 19"
                            :maxlength="field === 'tmdl' ? 32768 : 8192"
                            @update:model-value="definitionForm?.clearValidate(field)"
                        />
                    </el-form-item>
                </div>
            </div>
            <UdfLocalMetadata
                v-if="definition.metadata"
                v-show="active === 'metadata' && !expanded"
                :metadata="definition.metadata"
                :busy="busy || switchingVersion"
                @reading="readingIcon = $event"
            />
            <section v-show="!expanded && active === 'tmdl'" class="udf-definition-dependencies">
                <header>
                    <h3>{{ t("scaffold.declaredDependencies") }}</h3>
                    <el-button
                        :class="{ 'operation-lock': busy }"
                        :disabled="busy || definition.dependencies.length >= 128"
                        @click="definition.dependencies.push({ source: 'daxlib', packageId: '', version: '', function: '', baseline: null })"
                        >{{ t("scaffold.add") }}</el-button
                    >
                </header>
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
            </section>
        </el-form>
        <template v-if="!expanded" #footer
            ><el-button :class="{ 'operation-lock': busy }" :disabled="busy || readingReadmeImage || switchingVersion" @click="closeEditor()">{{
                t("scaffold.cancel")
            }}</el-button
            ><el-button type="primary" :class="{ 'operation-lock': busy }" :disabled="busy || readingAsset || switchingVersion" @click="submitDefinition">{{
                t("scaffold.save")
            }}</el-button></template
        ></UiDialog
    >
    <UiDialog
        prompt-icon="trash-2"
        :model-value="!!deleteTarget"
        :title="t('scaffold.deleteTitle')"
        :busy="busy"
        @update:model-value="deleteTarget = undefined"
    >
        <p v-if="deleteTarget" class="prompt-target">{{ deleteTarget.definition.name }} · {{ deleteTarget.definition.version }}</p>
        <p>{{ t("scaffold.deleteConfirm") }}</p>
        <template #footer
            ><el-button :class="{ 'operation-lock': busy }" :disabled="busy" @click="deleteTarget = undefined">{{ t("scaffold.cancel") }}</el-button
            ><el-button type="danger" :class="{ 'operation-lock': busy }" :disabled="busy" @click="remove">{{
                t("scaffold.confirmDelete")
            }}</el-button></template
        ></UiDialog
    >
</template>
