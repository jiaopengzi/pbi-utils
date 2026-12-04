<!--
 * FilePath    : pbi-utils\web\src\features\scaffold\UdfPackageInstallDialog.vue
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 预览并复制单一精确版本的安装脚本, 由用户在 Desktop 中应用.
-->
<script setup lang="ts">
import { onBeforeUnmount, onMounted, ref } from "vue"
import CodeEditor from "@/features/code/CodeEditor.vue"
import UiDialog from "@/ui/UiDialog.vue"
import { useFeedback } from "@/composables/ui/useFeedback"
import { useI18n } from "@/composables/i18n/useI18n"
import type { UdfPackage } from "./contracts"

/** 通过调用方读取精确版本脚本, 展示手动应用步骤; 读取失败时禁用复制. */
const props = defineProps<{
    pkg: Pick<UdfPackage, "id" | "version" | "dependencies">
    readInstallTmdl: () => Promise<string | undefined>
}>()
const open = defineModel<boolean>({ required: true })
const { t } = useI18n()
const { showFeedback } = useFeedback()
const script = ref<string>(),
    loading = ref(true),
    showCode = ref(true)
let disposed = false
onBeforeUnmount(() => {
    disposed = true
})
onMounted(async () => {
    try {
        const result = await props.readInstallTmdl()
        if (!disposed) script.value = result
    } finally {
        if (!disposed) loading.value = false
    }
})
/** 复制与预览相同的完整 TMDL. 剪贴板被拒时显示提示并保留编辑器供手动复制. */
async function copy(): Promise<void> {
    if (!open.value || !script.value) return
    try {
        await navigator.clipboard.writeText(script.value)
        showFeedback({ message: t("model.copied") })
    } catch {
        showCode.value = true
        showFeedback({ message: t("model.copyFailed"), type: "error" })
    }
}
</script>
<template>
    <UiDialog v-model="open" :title="t('scaffold.addToPowerBi')" width="min(1000px, calc(100vw - 32px))" class="udf-install-dialog">
        <div class="udf-install-content" :class="{ 'with-code': showCode && script }">
            <section>
                <h3>{{ pkg.id }} <span class="muted">{{ pkg.version }}</span></h3>
                <ol>
                    <li>{{ t("scaffold.installCopyStep") }}</li>
                    <li>{{ t("scaffold.installPasteStep") }}</li>
                    <li>{{ t("scaffold.installApplyStep") }}</li>
                </ol>
                <template v-if="pkg.dependencies.length">
                    <p>{{ t("scaffold.installDependencies") }}</p>
                    <ul>
                        <li v-for="dep in pkg.dependencies" :key="dep.id">{{ dep.id }} {{ dep.version }}</li>
                    </ul>
                </template>
            </section>
            <p v-if="loading" role="status">{{ t("scaffold.working") }}</p>
            <p v-else-if="!script" role="alert">{{ t("scaffold.installUnavailable") }}</p>
            <CodeEditor v-else-if="showCode" :model-value="script" language="tmdl" readonly :rows="15" :maxlength="null" />
        </div>
        <template #footer>
            <el-button :disabled="!script" :aria-expanded="showCode" @click="showCode = !showCode">{{
                t(showCode ? "scaffold.hideInstallCode" : "scaffold.showInstallCode")
            }}</el-button>
            <el-button type="primary" :disabled="!script" @click="copy">{{ t("model.copyCode", { language: "TMDL" }) }}</el-button>
        </template>
    </UiDialog>
</template>
<style scoped lang="scss">
.udf-install-content {
    h3 {
        margin-top: 0;
        overflow-wrap: anywhere;
    }
    ol,
    ul {
        padding-inline-start: 24px;
        line-height: 1.7;
    }
    li + li {
        margin-top: 8px;
    }
    &.with-code {
        display: grid;
        grid-template-columns: minmax(220px, 1fr) minmax(0, 2fr);
        gap: 24px;
        @media (max-width: 760px) {
            grid-template-columns: minmax(0, 1fr);
        }
    }
}
</style>
