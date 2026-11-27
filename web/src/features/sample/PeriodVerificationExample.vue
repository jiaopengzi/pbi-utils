<!--
 * FilePath    : pbi-utils\web\src\features\sample\PeriodVerificationExample.vue
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 在宿主绑定的目录中生成独立的时间智能验证工程.
-->
<script setup lang="ts">
import { computed, onBeforeUnmount, ref } from "vue"
import { BridgeError, type BridgeClient } from "@/bridge/client"
import { useI18n } from "@/composables/i18n/useI18n"
import { useFeedback, useOperationMessage } from "@/composables/ui/useFeedback"
import UiIcon from "@/ui/UiIcon.vue"
import SampleDirectoryControls from "./SampleDirectoryControls.vue"

/** 独立示例只使用选择器绑定的目录, 不读取期间草稿或模型连接. */
const props = defineProps<{ bridge: BridgeClient; disabled: boolean }>()
const emit = defineEmits<{ busy: [value: boolean] }>()
const { t, hostText } = useI18n()
const { showFeedback } = useFeedback()
const outputPath = ref(""),
    projectPath = ref("")
const action = ref<"choose" | "open" | "generate">()
const locked = computed(() => props.disabled || !!action.value)
const requestId = ref(""),
    committing = ref(false),
    cancelling = ref(false)
let disposed = false

/** 关联当前生成请求的取消回执; 发出取消后仍等待原请求终态, 提交后只排空. */
async function cancel(): Promise<void> {
    const id = requestId.value
    if (!id || committing.value || cancelling.value) return
    cancelling.value = true
    try {
        const result = await props.bridge.request("request.cancel", { requestId: id }).promise
        if (requestId.value === id && !result.accepted) cancelling.value = false
    } catch (cause) {
        if (requestId.value === id) {
            cancelling.value = false
            showFeedback({ type: "error", message: cause instanceof Error ? hostText(cause.message) : t("sample.operationError") })
        }
    }
}
useOperationMessage(() =>
    action.value === "generate"
        ? {
              message: t(committing.value ? "scaffold.committing" : "sample.verificationGenerating"),
              cancel,
              cancelLabel: t("sample.cancel"),
              cancelDisabled: committing.value || cancelling.value,
          }
        : action.value
          ? { message: t(`sample.${action.value}`) }
          : undefined,
)

/** 选择和打开目录均不传网页路径; 生成只展示宿主返回的工程路径, 已占用或取消保留现有产物. */
async function run(operation: "choose" | "open" | "generate"): Promise<void> {
    if (disposed || locked.value || (operation !== "choose" && !outputPath.value)) return
    action.value = operation
    emit("busy", true)
    try {
        if (operation === "choose") {
            const result = await props.bridge.request("sample.chooseDirectory", { purpose: "timeIntelligence" }).promise
            if (disposed) return
            if (outputPath.value !== result.outputPath) projectPath.value = ""
            outputPath.value = result.outputPath
        } else if (operation === "open") {
            const result = await props.bridge.request("sample.openDirectory", { purpose: "timeIntelligence" }).promise
            if (result.isSimulation) showFeedback({ type: "info", message: t("sample.simulation") })
        } else {
            const request = props.bridge.request("sample.verifyTimeIntelligence", {}, undefined, (phase) => {
                if (phase === "committing") committing.value = true
                if (phase === "canceling") cancelling.value = true
            })
            requestId.value = request.id
            const result = await request.promise
            if (disposed) return
            if (result.isSimulation) showFeedback({ type: "info", message: t("sample.simulation") })
            else {
                projectPath.value = result.projectPath
                showFeedback({ message: t("sample.verificationCreated") })
            }
        }
    } catch (cause) {
        if (cause instanceof BridgeError && cause.code === "CANCELLED") return
        const message =
            cause instanceof BridgeError && cause.code === "OUTPUT_EXISTS"
                ? t("sample.verificationExists")
                : cause instanceof Error
                  ? hostText(cause.message)
                  : t("sample.operationError")
        showFeedback({ type: "error", message })
    } finally {
        requestId.value = ""
        cancelling.value = committing.value = false
        action.value = undefined
        if (!disposed) emit("busy", false)
    }
}
onBeforeUnmount(() => {
    disposed = true
    void cancel()
})
</script>
<template>
    <section class="period-verification-example" :aria-label="t('sample.verificationTitle')" :aria-busy="!!action">
        <h3>{{ t("sample.verificationTitle") }}</h3>
        <p class="muted">{{ t("sample.verificationHint") }}</p>
        <SampleDirectoryControls :output-path="outputPath" :disabled="locked" :choosing="action === 'choose'" @choose="run('choose')" @open="run('open')" />
        <div class="scaffold-toolbar">
            <el-button :loading="action === 'generate'" :disabled="locked || !outputPath" @click="run('generate')">
                <UiIcon name="database" monochrome />{{ t("sample.verificationGenerate") }}
            </el-button>
            <span v-if="projectPath" class="scaffold-path">{{ projectPath }}</span>
        </div>
    </section>
</template>
<style scoped lang="scss">
.period-verification-example {
    margin-top: 24px;
    padding-top: 16px;
    border-top: 1px solid var(--border);

    h3 {
        margin-top: 0;
    }
}
</style>
