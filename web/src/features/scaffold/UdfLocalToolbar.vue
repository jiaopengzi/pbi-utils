<!--
 * FilePath    : pbi-utils\web\src\features\scaffold\UdfLocalToolbar.vue
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 独立与嵌入的本地函数列表共用刷新、DAX Lib 导出及包和文件确认.
-->
<script setup lang="ts">
import { useI18n } from "@/composables/i18n/useI18n"
import type { LocalUdfLibrary } from "@/composables/features/scaffold/useLocalUdfLibrary"
import type { UdfState } from "@/composables/features/scaffold/useUdfState"
import UdfLocalExportDialog from "./UdfLocalExportDialog.vue"
import UiIcon from "@/ui/UiIcon.vue"

/** 本地操作共用当前函数库锁. 仅独立本地来源的导入入口通过插槽提供全选, 预览失败沿请求通道反馈. */
const props = defineProps<{
    state: Pick<UdfState, "busy" | "locked">
    local: Pick<LocalUdfLibrary, "listLocal" | "exportActions">
    operationLocked?: boolean
}>()
const { t } = useI18n()
const { busy, locked } = props.state
const { available, prepare } = props.local.exportActions
</script>
<template>
    <header class="udf-list-heading">
        <h4>{{ t("scaffold.local") }}</h4>
        <div class="scaffold-toolbar udf-list-actions">
            <el-button :class="{ 'operation-lock': operationLocked || busy }" :disabled="locked" @click="local.listLocal"
                ><UiIcon name="refresh-cw" monochrome />{{ t("scaffold.refresh") }}</el-button
            >
            <el-button
                data-test="udf-local-export"
                :title="t('scaffold.exportLocalHint')"
                :class="{ 'operation-lock': available && (operationLocked || busy) }"
                :disabled="locked || !available"
                @click="prepare"
                ><UiIcon name="download" monochrome />{{ t("scaffold.exportLocal") }}</el-button
            >
            <slot />
        </div>
    </header>
    <UdfLocalExportDialog :actions="local.exportActions" />
</template>
