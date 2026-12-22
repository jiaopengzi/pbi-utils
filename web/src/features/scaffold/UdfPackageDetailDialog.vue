<!--
 * FilePath    : pbi-utils\web\src\features\scaffold\UdfPackageDetailDialog.vue
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 展示精确包的元数据和文档, 并从文档前的入口查看整包安装脚本.
-->
<script setup lang="ts">
import { computed, ref, watch } from "vue"
import UdfDetailDialog from "./UdfDetailDialog.vue"
import UdfPackageInstallDialog from "./UdfPackageInstallDialog.vue"
import UdfMarkdown from "./UdfMarkdown.vue"
import UdfVersionButton from "./UdfVersionButton.vue"
import { localUdfTags } from "./udfLocalPackages"
import UiIcon from "@/ui/UiIcon.vue"
import { formatLocalDateTime } from "@/ui/localDateTime"
import { useI18n } from "@/composables/i18n/useI18n"
import type { LocalUdfEntry, UdfPackage } from "./contracts"
/** 远端包与本地函数共用详情和精确版本安装脚本预览. */
const props = defineProps<{
    details?: UdfPackage
    readmeImages?: UdfPackage["readmeImages"]
    local?: LocalUdfEntry
    busy?: boolean
    versionLocked?: boolean
    chooseVersion?: () => void
    loadingMoreImages?: boolean
    readInstallTmdl?: (pkg: UdfPackage) => Promise<string | undefined>
    readLocalInstallTmdl?: (entry: LocalUdfEntry) => Promise<string | undefined>
}>()
const emit = defineEmits<{ moreImages: [] }>()
const info = computed(() => {
    if (!props.local) return props.details
    const { id, baseline, definition, updatedAt } = props.local
    const meta = definition.metadata
    const tags = localUdfTags(meta?.tags)
    return {
        id: definition.name,
        version: definition.version,
        hash: JSON.stringify([id, baseline]),
        description: meta?.description ?? "",
        readme: definition.description,
        committedAt: updatedAt ?? null,
        metadata: { authors: meta?.authors ?? "", tags, iconDataUrl: meta?.iconDataUrl, releaseNotes: meta?.releaseNotes },
        dependencies: definition.dependencies.map((item) => ({ id: item.function, version: item.version })),
        functions: [definition.name],
    }
})
/** 只读预览由当前精确本地条目或远端包读取. */
async function loadInstallTmdl(): Promise<string | undefined> {
    if (props.local) return props.readLocalInstallTmdl?.(props.local)
    if (props.details) return props.readInstallTmdl?.(props.details)
}
const model = defineModel<boolean>({ required: true })
const identity = computed(() => info.value && JSON.stringify([info.value.id, info.value.version, info.value.hash]))
const installOpen = ref(false)
watch([model, identity], () => {
    installOpen.value = false
})
const { t } = useI18n()
</script>

<template>
    <UdfDetailDialog
        v-model="model"
        :title="info?.id ?? t('scaffold.packageDetails')"
        :identity="identity"
        :busy="busy"
        :icon="info?.metadata?.iconDataUrl"
        :intro="info?.description"
        :version="info?.version"
        :count="info?.functions.length"
    >
        <template v-if="info && chooseVersion" #version>
            <UdfVersionButton :name="info.id" :version="info.version" :disabled="busy || versionLocked" @choose="chooseVersion" />
        </template>
        <template v-if="info" #actions>
            <div class="udf-package-actions">
                <el-button type="primary" class="udf-install-action" :disabled="busy" @click="!busy && (installOpen = true)">
                    {{ t("scaffold.addToPowerBi") }}
                </el-button>
                <a
                    v-if="!local && details?.officialDocumentationUrl"
                    class="el-button udf-documentation-link"
                    :class="{ 'is-disabled': busy }"
                    :href="busy ? undefined : details.officialDocumentationUrl"
                    :aria-disabled="busy"
                    target="_blank"
                    rel="noopener noreferrer"
                >
                    <UiIcon name="external-link" monochrome />{{ t("scaffold.officialDocumentation") }}
                </a>
                <slot name="local-actions" />
            </div>
        </template>
        <template v-if="info" #metadata>
            <div class="udf-detail-meta-item">
                <dt>{{ t("scaffold.committedAt") }}</dt>
                <dd>{{ formatLocalDateTime(info.committedAt) }}</dd>
            </div>
            <div class="udf-detail-meta-item">
                <dt>{{ t("scaffold.authors") }}</dt>
                <dd>{{ info.metadata?.authors || "-" }}</dd>
            </div>
            <div class="udf-detail-meta-item">
                <dt>{{ t("scaffold.categoryTags") }}</dt>
                <dd class="udf-detail-tags">
                    <template v-if="info.metadata?.tags.length"><el-tag v-for="tag in info.metadata.tags" :key="tag" effect="plain">{{ tag }}</el-tag></template
                    ><template v-else>-</template>
                </dd>
            </div>
        </template>
        <template v-if="info" #default>
            <UdfMarkdown
                :source="info.readme?.trim() ? info.readme : info.description || '-'"
                :images="readmeImages ?? (local ? local.readmeImages : (details?.readmeImages ?? {}))"
                :paged-images="!!local"
            />
            <el-button
                v-if="local?.readmeImageNextOffset !== undefined"
                data-test="udf-readme-more-images"
                :disabled="busy || loadingMoreImages"
                :loading="loadingMoreImages"
                @click="emit('moreImages')"
                >{{ t("scaffold.loadMoreReadmeImages") }}</el-button
            >
            <section v-if="info.metadata?.releaseNotes?.trim()" class="udf-release-notes" :aria-label="t('scaffold.releaseNotes')">
                <h3>{{ t("scaffold.releaseNotes") }}</h3>
                <UdfMarkdown :source="info.metadata.releaseNotes" heading-prefix="udf-notes-" />
            </section>
            <UdfPackageInstallDialog v-if="installOpen" v-model="installOpen" :pkg="info" :read-install-tmdl="loadInstallTmdl" />
        </template>
    </UdfDetailDialog>
</template>
