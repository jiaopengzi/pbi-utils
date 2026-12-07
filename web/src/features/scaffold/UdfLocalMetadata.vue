<!--
 * FilePath    : pbi-utils\web\src\features\scaffold\UdfLocalMetadata.vue
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 本地函数清单字段与用户选取的 PNG 图标.
-->
<script setup lang="ts">
import { onBeforeUnmount, ref, useTemplateRef } from "vue"
import type { FormItemRule } from "element-plus"
import { useI18n } from "@/composables/i18n/useI18n"
import { isLocalIconDataUrl, localIconDataUrl } from "./udfLocalIcon"
import type { LocalUdfDefinition } from "./contracts"

/** 直接编辑当前表单草稿. 读取图标时通知父级暂缓提交, 失败保留原图. */
const props = defineProps<{ metadata: NonNullable<LocalUdfDefinition["metadata"]>; busy: boolean }>()
const emit = defineEmits<{ reading: [value: boolean] }>()
const { t } = useI18n()
const picker = useTemplateRef<HTMLInputElement>("picker")
const invalidIcon = ref(false)
const reading = ref(false)
let reader: FileReader | undefined

/** 分类标签使用英文逗号分隔, 提示用户修正全角逗号并保留草稿原文. */
const tagsRule: FormItemRule = {
    validator: (_rule, value: string | null) => !value?.includes("，") || new Error(t("scaffold.localTagsSeparator")),
}

/** 清单只接受可选的完整 HTTP(S) 地址, 不解析为可执行链接. */
const urlRule: FormItemRule = {
    validator: (_rule, value: string | null) => {
        if (!value) return true
        if (value.length <= 256 && /^https?:\/\/[^\s\\]+$/iu.test(value) && URL.canParse(value)) {
            const url = new URL(value)
            if (!url.username && !url.password) return true
        }
        return new Error(t("scaffold.localUrlFormat"))
    },
}

/** 只读取用户选中的图片字节. 核验后通过 img 解码, 不传文件名或路径. */
function chooseIcon(event: Event): void {
    const input = event.target as HTMLInputElement
    const file = input.files?.[0]
    input.value = ""
    if (!file || props.busy || reading.value) return
    invalidIcon.value = file.size === 0
    if (invalidIcon.value) return
    const current = new FileReader()
    reader = current
    reading.value = true
    emit("reading", true)
    current.onloadend = async () => {
        if (reader !== current) return
        try {
            const data = localIconDataUrl(current.result)
            const image = new Image()
            image.src = data
            await image.decode()
            if (reader === current && !props.busy) props.metadata.iconDataUrl = data
        } catch {
            if (reader === current) invalidIcon.value = true
        } finally {
            if (reader === current) {
                reader = undefined
                reading.value = false
                emit("reading", false)
            }
        }
    }
    current.readAsDataURL(new Blob([file], { type: "image/png" }))
}
onBeforeUnmount(() => {
    const pending = reader
    reader = undefined
    pending?.abort()
})
</script>

<template>
    <section class="udf-manifest" :aria-label="t('scaffold.localManifest')">
        <el-form-item :label="t('scaffold.authors')" prop="metadata.authors">
            <el-input v-model="metadata.authors" :maxlength="128" :placeholder="t('scaffold.localAuthorsHint')" show-word-limit />
        </el-form-item>
        <el-form-item :label="t('scaffold.categoryTags')" prop="metadata.tags" :rules="tagsRule">
            <el-input v-model="metadata.tags" :maxlength="128" :placeholder="t('scaffold.localTagsHint')" show-word-limit />
        </el-form-item>
        <el-form-item class="wide" :label="t('scaffold.localSummary')" prop="metadata.description">
            <el-input v-model="metadata.description" type="textarea" :rows="2" :maxlength="300" :placeholder="t('scaffold.localSummaryHint')" show-word-limit />
        </el-form-item>
        <el-form-item :label="t('scaffold.localProjectUrl')" prop="metadata.projectUrl" :rules="urlRule">
            <el-input v-model="metadata.projectUrl" :maxlength="256" placeholder="https://" />
        </el-form-item>
        <el-form-item :label="t('scaffold.localRepositoryUrl')" prop="metadata.repositoryUrl" :rules="urlRule">
            <el-input v-model="metadata.repositoryUrl" :maxlength="256" placeholder="https://" />
        </el-form-item>
        <el-form-item class="wide" :label="t('scaffold.releaseNotes')" prop="metadata.releaseNotes">
            <el-input v-model="metadata.releaseNotes" type="textarea" :rows="3" :maxlength="1000" :placeholder="t('scaffold.localNotesHint')" show-word-limit />
        </el-form-item>
        <div class="wide">
            <div class="icon-row">
                <span>{{ t("scaffold.localIcon") }}</span>
                <img v-if="isLocalIconDataUrl(metadata.iconDataUrl)" :src="metadata.iconDataUrl" alt="" width="40" height="40" />
                <input ref="picker" type="file" hidden accept="image/png,.png" :disabled="busy || reading" @change="chooseIcon" />
                <el-button :disabled="busy || reading" @click="picker?.click()">{{ t("scaffold.localChooseIcon") }}</el-button>
                <el-button
                    v-if="metadata.iconDataUrl"
                    :disabled="busy || reading"
                    @click="
                        metadata.iconDataUrl = '';
                        invalidIcon = false
                    "
                    >{{ t("scaffold.localRemoveIcon") }}</el-button
                >
                <span class="muted">{{ t("scaffold.localIconHint") }}</span>
            </div>
            <p v-if="invalidIcon" role="alert">{{ t("scaffold.localIconInvalid") }}</p>
        </div>
    </section>
</template>

<style scoped lang="scss">
.udf-manifest {
    display: grid;
    grid-template-columns: repeat(2, minmax(0, 1fr));
    @media (max-width: 880px) {
        grid-template-columns: minmax(0, 1fr);
    }
    gap: 16px;
    .wide {
        grid-column: 1 / -1;
    }
    .icon-row {
        display: flex;
        flex-wrap: wrap;
        align-items: center;
        gap: 12px;
        img {
            object-fit: contain;
        }
        .el-button + .el-button {
            margin-left: 0;
        }
    }
    [role="alert"] {
        color: var(--el-color-danger);
    }
}
</style>
