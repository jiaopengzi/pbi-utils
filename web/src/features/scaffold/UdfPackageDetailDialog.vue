<!--
 * FilePath    : pbi-utils\web\src\features\scaffold\UdfPackageDetailDialog.vue
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 展示精确包的元数据和文档, 并从文档前的入口查看整包安装脚本.
-->
<script setup lang="ts">
import { computed, ref, watch } from "vue"
import UiDialog from "@/ui/UiDialog.vue"
import UdfPackageInstallDialog from "./UdfPackageInstallDialog.vue"
import UdfMarkdown from "./UdfMarkdown.vue"
import UiIcon from "@/ui/UiIcon.vue"
import { formatLocalDateTime } from "@/ui/localDateTime"
import { useI18n } from "@/composables/i18n/useI18n"
import type { UdfPackage } from "./contracts"
import "./udf-detail.scss"
/** 展示宿主核验的完整包, README 缺失时使用说明; 只读和复制不改变选择. */
const props = defineProps<{ details?: UdfPackage; busy?: boolean; readInstallTmdl: (pkg: UdfPackage) => Promise<string | undefined> }>()
const model = defineModel<boolean>({ required: true })
const identity = computed(() => props.details && JSON.stringify([props.details.id, props.details.version, props.details.hash]))
const installOpen = ref(false)
const iconFailed = ref(false)
watch([model, identity], () => {
    iconFailed.value = false
    installOpen.value = false
})
const { t } = useI18n()
</script>
<template>
    <UiDialog
        v-model="model"
        :title="details?.id ?? t('scaffold.packageDetails')"
        :busy="busy"
        :scroll-reset-key="identity"
        width="min(1200px, calc(100vw - 32px))"
        class="udf-detail-dialog"
    >
        <template v-if="model && details">
            <header class="udf-detail-hero">
                <el-button type="primary" class="udf-install-action" :disabled="busy" @click="!busy && (installOpen = true)">
                    {{ t("scaffold.addToPowerBi") }}
                </el-button>
                <div class="udf-detail-intro">
                    <img
                        v-if="details.metadata?.iconDataUrl && !iconFailed"
                        :src="details.metadata.iconDataUrl"
                        class="udf-detail-icon"
                        alt=""
                        @error="iconFailed = true"
                    />
                    <UiIcon v-else name="square-function" class="udf-detail-icon" />
                    <div>
                        <UdfMarkdown :source="details.description || '-'" />
                    </div>
                </div>
                <dl class="udf-detail-metadata">
                    <div class="udf-detail-meta-item">
                        <dt>{{ t("scaffold.packageVersion") }}</dt>
                        <dd>
                            <el-tag effect="plain">{{ details.version }}</el-tag
                            ><span class="muted">{{ t("scaffold.packageFunctionCount", { count: details.functions.length }) }}</span>
                        </dd>
                    </div>
                    <div class="udf-detail-meta-item">
                        <dt>{{ t("scaffold.committedAt") }}</dt>
                        <dd>{{ formatLocalDateTime(details.committedAt) }}</dd>
                    </div>
                    <div class="udf-detail-meta-item">
                        <dt>{{ t("scaffold.authors") }}</dt>
                        <dd>{{ details.metadata?.authors || "-" }}</dd>
                    </div>
                    <div class="udf-detail-meta-item">
                        <dt>{{ t("scaffold.categoryTags") }}</dt>
                        <dd class="udf-detail-tags">
                            <template v-if="details.metadata?.tags.length"
                                ><el-tag v-for="tag in details.metadata.tags" :key="tag" effect="plain">{{ tag }}</el-tag></template
                            ><template v-else>-</template>
                        </dd>
                    </div>
                </dl>
            </header>
            <section class="udf-detail-document" :aria-label="t('scaffold.packageDocumentation')">
                <UdfMarkdown :source="details.readme?.trim() ? details.readme : details.description || '-'" />
            </section>
            <UdfPackageInstallDialog v-if="installOpen" v-model="installOpen" :pkg="details" :read-install-tmdl="readInstallTmdl" />
        </template>
    </UiDialog>
</template>
