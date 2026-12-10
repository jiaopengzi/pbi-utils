<!--
 * FilePath    : pbi-utils\web\src\app\FormatPanel.vue
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 独立源码格式化工作区, 分语言保留编辑器、草稿及撤销历史.
-->
<script setup lang="ts">
import { computed, onBeforeUnmount, reactive, ref } from "vue"
import type { BridgeClient } from "@/bridge/client"
import { useI18n } from "@/composables/i18n/useI18n"
import { useFeedback } from "@/composables/ui/useFeedback"
import CodeEditor from "@/features/code/CodeEditor.vue"
import UiIcon from "@/ui/UiIcon.vue"
import UiPanel from "@/ui/UiPanel.vue"
import UiTabs from "@/ui/UiTabs.vue"

/** 使用当前宿主的只读格式化操作; 外部锁阻止提交, 三份原文仅在当前窗口存活. */
const props = defineProps<{ bridge: BridgeClient; disabled?: boolean }>()
const { t, hostText } = useI18n()
const { showFeedback } = useFeedback()
const limit = 16000
const languages = [
    { id: "dax", name: "DAX" },
    { id: "m", name: "Power Query (M)" },
    { id: "tmdl", name: "TMDL" },
] as const
const tabs = languages.map(({ id, name }) => [id, name])
const drafts = reactive(languages.map(({ id, name }) => ({ id, name, text: "", pending: false })))
const selected = ref<string>("dax")
const current = computed(() => drafts.find((draft) => draft.id === selected.value)!)
const hasContent = computed(() => current.value.text.trim().length > 0)
const validation = computed(() => {
    const { text } = current.value
    if (text.length > limit) return t("format.limit", { limit })
    return hasContent.value ? "" : t("format.blank")
})
let mounted = true
onBeforeUnmount(() => (mounted = false))

/** 捕获发起请求的语言和原文, 只将完整结果交还同一草稿. 重复提交、失败或失效回包保留原文. */
async function format(): Promise<void> {
    const draft = current.value
    if (props.disabled || draft.pending) return
    if (validation.value) {
        showFeedback({ type: "warning", message: validation.value })
        return
    }
    if (__MOCK_BRIDGE__) {
        showFeedback({ type: "info", message: t("model.simulationFormat") })
        return
    }
    const text = draft.text
    draft.pending = true
    try {
        const result = await props.bridge.request(`format_${draft.id}`, { text }).promise
        if (!mounted || draft.text !== text) return
        if (result?.language !== draft.id || result.executed !== false || typeof result.text !== "string" || !result.text.trim() || result.text.length > limit)
            throw new Error(t("model.formatFailed"))
        draft.text = result.text
        showFeedback({
            message: t(result.text === text ? "format.unchanged" : "format.done", { language: draft.name }),
            type: "success",
        })
    } catch (error) {
        if (mounted) showFeedback({ type: "error", message: `${draft.name} · ${error instanceof Error ? hostText(error.message) : t("model.formatFailed")}` })
    } finally {
        if (mounted) draft.pending = false
    }
}

/** 复制当前页签的完整原文. 空白草稿直接返回, 剪贴板不可用时提示手动复制. */
async function copyDraft(): Promise<void> {
    if (props.disabled || !hasContent.value) return
    const text = current.value.text
    try {
        await navigator.clipboard.writeText(text)
        showFeedback({ message: t("model.copied") })
    } catch {
        showFeedback({ type: "error", message: t("model.copyFailed") })
    }
}
</script>
<template>
    <section class="format-workspace" :aria-label="t('app.format')">
        <UiTabs v-model="selected" :items="tabs" :disabled="disabled" />
        <UiPanel class="format-card" :aria-busy="current.pending">
            <div class="format-heading">
                <h2>{{ t("format.source", { language: current.name }) }}</h2>
                <div class="format-actions">
                    <el-button :disabled="disabled || !hasContent" @click="copyDraft"> <UiIcon name="copy" monochrome />{{ t("model.copy") }} </el-button>
                    <el-button
                        :disabled="disabled || current.pending || !!validation"
                        :class="{ 'operation-lock': current.pending && !disabled && !validation }"
                        @click="format"
                    >
                        <UiIcon name="braces" monochrome />{{ t("model.formatLocal") }}
                    </el-button>
                </div>
            </div>
            <CodeEditor
                v-for="draft in drafts"
                v-show="selected === draft.id"
                :key="draft.id"
                v-model="draft.text"
                :language="draft.id"
                :label="t('format.source', { language: draft.name })"
                :placeholder="t('format.placeholder', { language: draft.name })"
                :readonly="draft.pending"
                :disabled="disabled"
                :maxlength="null"
                submit-mode="ctrl-enter"
                @submit="format"
            />
            <div class="format-footer">
                <span>{{ t("format.shortcut") }}</span>
                <span :class="{ 'over-limit': current.text.length > limit }">{{ current.text.length }} / {{ limit }}</span>
            </div>
            <p v-if="current.text && validation" class="format-validation" role="status">{{ validation }}</p>
        </UiPanel>
    </section>
</template>
<style scoped lang="scss">
:global(.content:has(> .format-workspace)) {
    --format-gap: clamp(24px, 3dvh, 40px);
    display: flex;
    flex-direction: column;
    padding-block: var(--format-gap);
}
.format-workspace {
    display: grid;
    flex: 1;
    grid-template-rows: auto 1fr;
    gap: var(--format-gap);
    min-width: 0;
    > .tabs,
    :deep(.el-tabs__header),
    :deep(.el-tabs__nav-wrap),
    > .format-card {
        margin-bottom: 0;
    }
}
.format-card :deep(.panel-body) {
    display: flex;
    flex-direction: column;
}
.format-card .code-editor {
    position: relative;
    flex: 1;
    min-height: 130px;
    :deep(.code-editor__surface) {
        position: absolute;
        inset: 0;
        height: auto;
        max-height: none;
        resize: none;
    }
}
.format-heading,
.format-footer {
    display: flex;
    flex-wrap: wrap;
    align-items: center;
    justify-content: space-between;
    gap: 8px 16px;
}
.format-heading {
    margin-bottom: 12px;
    h2 {
        margin: 0;
        font-size: 16px;
    }
}
.format-footer {
    margin-top: 10px;
    color: var(--muted);
    font-size: 13px;
    font-variant-numeric: tabular-nums;
}
.over-limit,
.format-validation {
    color: var(--el-color-danger);
}
.format-validation {
    margin: 8px 0 0;
}
</style>
