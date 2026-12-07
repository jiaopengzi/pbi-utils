<!--
 * FilePath    : pbi-utils\web\src\features\scaffold\UdfDetailDialog.vue
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 远端包和本地函数共享详情弹窗、版本信息与文档布局.
-->
<script setup lang="ts">
import { ref, watch } from "vue"
import UiDialog from "@/ui/UiDialog.vue"
import UiIcon from "@/ui/UiIcon.vue"
import UdfMarkdown from "./UdfMarkdown.vue"
import { useI18n } from "@/composables/i18n/useI18n"
import "./udf-detail.scss"
/** 精确身份变化时重置滚动和图标错误, 调用方提供动作与补充元数据. */
const props = defineProps<{ title: string; identity?: string; busy?: boolean; icon?: string | null; intro?: string; version?: string; count?: number }>()
const model = defineModel<boolean>({ required: true })
const iconFailed = ref(false)
watch([model, () => props.identity], () => {
    iconFailed.value = false
})
const { t } = useI18n()
</script>
<template>
    <UiDialog v-model="model" :title="title" :busy="busy" :scroll-reset-key="identity" width="min(1200px, calc(100vw - 32px))" class="udf-detail-dialog">
        <template v-if="model && identity">
            <header class="udf-detail-hero">
                <slot name="actions" />
                <div class="udf-detail-intro">
                    <img v-if="icon && !iconFailed" :src="icon" class="udf-detail-icon" alt="" @error="iconFailed = true" />
                    <UiIcon v-else name="square-function" class="udf-detail-icon" />
                    <div>
                        <slot name="intro"><UdfMarkdown :source="intro || '-'" /></slot>
                    </div>
                </div>
                <dl class="udf-detail-metadata">
                    <div class="udf-detail-meta-item">
                        <dt>{{ t("scaffold.packageVersion") }}</dt>
                        <dd>
                            <slot name="version"><el-tag effect="plain">{{ version }}</el-tag></slot>
                            <span class="muted">{{ t("scaffold.packageFunctionCount", { count: count ?? 0 }) }}</span>
                        </dd>
                    </div>

                    <slot name="metadata" />
                </dl>
            </header>
            <section class="udf-detail-document" :aria-label="t('scaffold.packageDocumentation')"><slot /></section>
        </template>
    </UiDialog>
</template>
