<!--
 * FilePath    : pbi-utils\web\src\features\sample\SampleDirectoryControls.vue
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 示例生成页面共用的只读宿主目录及本机选择和打开按钮.
-->
<script setup lang="ts">
import { useI18n } from "@/composables/i18n/useI18n"
import UiIcon from "@/ui/UiIcon.vue"

/** 展示宿主回传的目录, 仅发出选择和打开意图, 在途锁及空路径禁止对应操作. */
defineProps<{ outputPath?: string; disabled: boolean; choosing: boolean }>()
const emit = defineEmits<{ choose: []; open: [] }>()
const { t } = useI18n()
</script>
<template>
    <div class="sample-directory-row">
        <el-input :model-value="outputPath ?? ''" :placeholder="t('sample.choose')" :aria-label="t('sample.output')" readonly />
        <el-button :loading="choosing" :disabled="disabled" @click="emit('choose')"> <UiIcon name="folder" monochrome />{{ t("sample.choose") }} </el-button>
        <el-button :disabled="disabled || !outputPath" @click="emit('open')"> <UiIcon name="folder-open" monochrome />{{ t("sample.open") }} </el-button>
    </div>
</template>
<style lang="scss" scoped>
.sample-directory-row {
    display: flex;
    flex-wrap: wrap;
    gap: 10px;
    width: 100%;
    min-width: 0;
}
.sample-directory-row :deep(.el-input) {
    flex: 1 1 220px;
    min-width: 0;
}
.sample-directory-row :deep(.el-button) {
    margin-left: 0;
}
</style>
