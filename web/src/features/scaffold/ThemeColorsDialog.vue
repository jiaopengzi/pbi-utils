<!--
 * FilePath    : pbi-utils\web\src\features\scaffold\ThemeColorsDialog.vue
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 预览宿主解析的报表、导出文件或默认颜色, 确认后一次合并到当前模板草稿.
-->
<script setup lang="ts">
import { computed, onBeforeUnmount, ref, shallowRef, useTemplateRef, watch } from "vue"
import { BridgeError, type BridgeClient } from "@/bridge/client"
import type { Methods } from "@/bridge/methods"
import { useI18n } from "@/composables/i18n/useI18n"
import UiDialog from "@/ui/UiDialog.vue"
import type { TemplateMeasureDefinition } from "./contracts"
import { nameKey } from "./validationRules"
import { markThemeMeasure } from "./themeMeasureOrigin"

type Theme = Methods["configuration.themeColors"]
type Base = NonNullable<Extract<Theme["params"], { kind: "json" }>["baseTheme"]>
const props = defineProps<{
    bridge: BridgeClient
    context?: Extract<Theme["params"], { kind: "model" }>
    measures: TemplateMeasureDefinition[]
    disabled: boolean
}>()
const open = defineModel<boolean>({ required: true })
const { t, hostText } = useI18n()
const picker = useTemplateRef<HTMLInputElement>("picker")
const file = shallowRef<File>()
const base = ref<Base | "defaults">("defaults")
const bases = ["defaults", "fluent2", "classic2026", "classic2018"] as const
const english = ref(false)
const preview = shallowRef<Theme["result"]>()
const busy = ref(false)
const problem = ref("")
const detail = ref("")
const limit = 524288
let generation = 0
let requestId: string | undefined

let loadingTimer: ReturnType<typeof setTimeout> | undefined
const showLoading = ref(false)
/** 关闭、重选和卸载均使旧文件读取及桥接应答失效. 退出动画保留原内容, 下次打开再初始化. */
function invalidate(): void {
    generation++
    if (requestId) void props.bridge.request("request.cancel", { requestId }).promise.catch(() => undefined)
    requestId = undefined
    clearTimeout(loadingTimer)
}
watch(
    open,
    (visible) => {
        invalidate()
        if (!visible) return
        preview.value = undefined
        file.value = undefined
        base.value = "defaults"
        english.value = false
        void load(props.context ? "model" : "defaults")
    },
    { flush: "sync", immediate: true },
)
onBeforeUnmount(invalidate)

/** 只读取用户明确选择的 UTF-8 文件. 清空控件以支持修正文件后再次选择同一路径. */
function choose(event: Event): void {
    const input = event.target as HTMLInputElement
    const selected = input.files?.[0]
    input.value = ""
    if (!selected || props.disabled) return
    base.value = "defaults"
    file.value = selected
    void load("json")
}
/** 切换来源时原位保留上一次色板直至结果确定, 期间禁止应用. 失败清除旧值, 不静默改用默认值. */
async function load(kind: Theme["params"]["kind"]): Promise<void> {
    if (!open.value || props.disabled) return
    invalidate()
    problem.value = ""
    detail.value = ""
    showLoading.value = false
    // 短请求不闪现加载文案, 慢请求在固定状态区反馈.
    loadingTimer = setTimeout(() => {
        showLoading.value = true
    }, 200)
    const current = generation
    busy.value = true
    try {
        let params: Theme["params"]
        if (kind === "json") {
            const selected = file.value
            if (!selected) return
            if (selected.size > limit * 3 + 3) {
                problem.value = "themeSize"
                return
            }
            const json = new TextDecoder("utf-8", { fatal: true }).decode(await selected.arrayBuffer())
            if (current !== generation) return
            if (json.length > limit) {
                problem.value = "themeSize"
                return
            }
            params = base.value === "defaults" ? { kind, json } : { kind, json, baseTheme: base.value }
        } else {
            file.value = undefined
            if (kind === "model") {
                if (!props.context) return
                params = props.context
            } else params = { kind }
        }
        const request = props.bridge.request("configuration.themeColors", { ...params, namingLanguage: "zh" })
        requestId = request.id
        const result = await request.promise
        if (current === generation) preview.value = result
    } catch (error) {
        if (current !== generation) return
        if (error instanceof BridgeError) {
            problem.value = error.code === "THEME_UNAVAILABLE" ? "themeUnavailable" : error.code === "INVALID_THEME_JSON" ? "themeInvalid" : "themeFailed"
            if (problem.value === "themeFailed") detail.value = error.message
        } else problem.value = kind === "json" ? "themeInvalid" : "themeFailed"
    } finally {
        if (current === generation) {
            clearTimeout(loadingTimer)
            showLoading.value = false
            if (problem.value) preview.value = undefined
            busy.value = false
            requestId = undefined
        }
    }
}

/** 按模板校验规则匹配原行, 仅标记本批目标的后续同名行. 先据去重后的总数判断容量. */
function compare() {
    const byName = new Map<string, number[]>()
    props.measures.forEach((row, index) => {
        const key = nameKey(row.name)
        const matches = byName.get(key)
        if (matches) matches.push(index)
        else byName.set(key, [index])
    })
    // 两种命名共用同序颜色槽位, 补缺名称始终按请求的中文结果定位.
    const result = preview.value
    const rows =
        result?.measures.map((original, index) => {
            const item = english.value ? result.alternateMeasures[index]! : original
            return { item, defaulted: result.defaulted.includes(original.name), matches: byName.get(nameKey(item.name)) ?? [] }
        }) ?? []
    const conflicts = rows.filter((row) => row.matches.length).length
    const duplicates = rows.flatMap((row) => row.matches.slice(1)).toSorted((a, b) => b - a)
    const overLimit = props.measures.length - duplicates.length + rows.length - conflicts > 128
    return { rows, conflicts, duplicates, overLimit }
}
// 关闭动画期间固定合并前的提示, 避免刚新增的行瞬间被标成同名冲突.
const merge = computed<ReturnType<typeof compare>>((previous) => (!open.value && previous ? previous : compare()))
const canApply = computed(() => !props.disabled && !busy.value && !problem.value && !!preview.value && !merge.value.overLimit)
/** 确认后更新首行文本值并保留其余设置. 最后按原下标倒序移除已披露的同名行, 不影响无关行和不同用途的相同色值. */
function apply(): void {
    if (!open.value || !canApply.value) return
    const { rows, duplicates } = merge.value
    for (const { item, matches } of rows) {
        const existing = matches.length ? props.measures[matches[0]!] : undefined
        const row = existing ?? { ...item }
        if (existing) Object.assign(existing, { value: item.value, isExpression: false })
        else props.measures.push(row)
        markThemeMeasure(row)
    }
    for (const index of duplicates) props.measures.splice(index, 1)
    open.value = false
}
</script>
<template>
    <UiDialog v-model="open" :title="t('scaffold.addThemeColors')" :width="context ? 'min(840px, calc(100vw - 32px))' : 'min(760px, calc(100vw - 32px))'">
        <div class="theme-actions">
            <el-button v-if="context" :disabled="disabled || busy" :class="{ 'operation-lock': busy && !disabled }" @click="load('model')">{{
                t("scaffold.themeReport")
            }}</el-button>
            <el-button :disabled="disabled || busy" :class="{ 'operation-lock': busy && !disabled }" @click="picker?.click()">{{
                t("scaffold.themeFile")
            }}</el-button>
            <input ref="picker" type="file" hidden accept=".json,application/json" :disabled="disabled || busy" @change="choose" />
            <el-button :disabled="disabled || busy" :class="{ 'operation-lock': busy && !disabled }" @click="load('defaults')">{{
                t("scaffold.themeDefaults")
            }}</el-button>
            <div class="theme-naming">
                <span>{{ t("scaffold.themeNaming") }}</span>
                <el-switch
                    :model-value="english"
                    @update:model-value="english = $event === true"
                    inline-prompt
                    :width="58"
                    :inactive-text="t('scaffold.themeLanguagezh')"
                    :active-text="t('scaffold.themeLanguageen')"
                    :aria-label="t('scaffold.themeEnglishNaming')"
                    :disabled="disabled"
                />
                <span class="theme-folder">{{ t("scaffold.folder") }} · <strong>{{ merge.rows[0]?.item.displayFolder ?? "-" }}</strong></span>
            </div>
        </div>
        <div class="theme-source">
            <template v-if="file">
                <span class="theme-filename" :title="file.name"
                    >{{ file.name
                    }}<template v-if="preview?.source === 'json' && base === 'defaults' && preview.baseTheme"> · {{ preview.baseTheme }}</template></span
                >
                <span>{{ t("scaffold.themeFill") }}</span>
                <el-select
                    v-model="base"
                    :aria-label="t('scaffold.themeFill')"
                    :disabled="disabled || busy"
                    :class="{ 'operation-lock': busy && !disabled }"
                    @change="load('json')"
                >
                    <el-option v-for="option in bases" :key="option" :value="option" :label="t('scaffold.themeBase' + option)" />
                </el-select>
            </template>
            <span v-else-if="preview"
                >{{ t("scaffold.themeSource" + preview.source) }}<template v-if="preview.baseTheme"> · {{ preview.baseTheme }}</template></span
            >
            <span v-if="showLoading" role="status">{{ t("scaffold.themeLoading") }}</span>
        </div>
        <div class="theme-content" :aria-busy="busy">
            <p v-if="problem" role="alert">{{ t("scaffold." + problem) }} {{ hostText(detail) }}</p>
            <ul v-else class="theme-preview">
                <li v-for="({ item, matches, defaulted }, slot) in merge.rows" :key="slot">
                    <span class="theme-swatch" :style="{ backgroundColor: item.value }" aria-hidden="true"></span>
                    <span>{{ item.name }}</span>
                    <code>{{ item.value }}</code>
                    <span class="theme-flags">
                        <small v-if="defaulted">{{ t("scaffold.themeDefaulted") }}</small>
                        <small v-if="matches.length > 1">{{ t("scaffold.themeMergeRow", { count: matches.length }) }}</small>
                        <small v-else-if="matches.length && merge.conflicts < merge.rows.length">{{ t("scaffold.themeMatch") }}</small>
                    </span>
                </li>
            </ul>
        </div>
        <div class="theme-notes">
            <span class="muted">{{ t("scaffold.themeDraft") }}</span>
            <span v-if="merge.conflicts">{{ t("scaffold.themeConflicts", { count: merge.conflicts }) }}</span>
            <span v-if="merge.duplicates.length" role="alert">{{ t("scaffold.themeDuplicate", { count: merge.duplicates.length }) }}</span>
            <span v-if="merge.overLimit" role="alert">{{ t("scaffold.themeLimit") }}</span>
        </div>
        <template #footer>
            <el-button @click="open = false">{{ t("scaffold.cancel") }}</el-button>
            <el-button
                class="theme-apply"
                type="primary"
                :disabled="!canApply"
                :class="{ 'operation-lock': busy && !!preview && !disabled && !merge.overLimit }"
                @click="apply"
                >{{ t(merge.duplicates.length ? "scaffold.themeMerge" : merge.conflicts ? "scaffold.themeUpdate" : "scaffold.themeAddAll") }}</el-button
            >
        </template>
    </UiDialog>
</template>
<style lang="scss" scoped>
.theme-naming,
.theme-actions,
.theme-source {
    display: flex;
    align-items: center;
    flex-wrap: wrap;
    gap: 12px;
}
.theme-actions .el-button {
    margin: 0;
}
.theme-naming {
    margin-inline-start: auto;
    // 两端都是可用的命名语言, 仅通过文字与滑块位置区分.
    .el-switch {
        --el-switch-off-color: var(--el-switch-on-color);
    }
}
.theme-folder {
    min-width: 10em;
}
.theme-source {
    min-height: var(--el-component-size);
    margin: 10px 0;
    .el-select {
        width: 160px;
    }
}
.theme-filename {
    max-width: 40%;
    overflow: hidden;
    text-overflow: ellipsis;
    white-space: nowrap;
}
// 首次读取和失败时也保留八行的空间, 不改变居中弹窗和操作按钮的位置.
.theme-content {
    min-height: calc(8 * 26px + 7 * 10px);
    p {
        margin: 0;
    }
}
.theme-preview {
    display: grid;
    grid-template-columns: repeat(2, minmax(0, 1fr));
    grid-template-rows: repeat(8, 26px);
    grid-auto-flow: column;
    gap: 10px 32px;
    margin: 0;
    padding: 0;
    list-style: none;
    background: linear-gradient(var(--el-border-color), var(--el-border-color)) center/1px 100% no-repeat;
    li {
        display: grid;
        grid-template-columns: 24px 8em 4.8em minmax(0, 1fr);
        align-items: center;
        gap: 8px;
    }
    li:nth-child(-n + 8) {
        grid-template-columns: 24px 5em 4.8em minmax(0, 1fr);
    }
    @media (max-width: 620px) {
        grid-template-columns: 1fr;
        grid-template-rows: none;
        grid-auto-flow: row;
        background: none;
    }
}
.theme-flags {
    display: flex;
    flex-wrap: wrap;
    gap: 0 6px;
    line-height: 1.15;
    color: var(--el-text-color-regular);
}
.theme-swatch {
    width: 24px;
    height: 24px;
    border: 1px solid var(--el-border-color);
    border-radius: var(--el-border-radius-base);
}
.theme-notes {
    margin-top: 12px;
    line-height: 20px;
    min-height: 60px;
    span + span {
        margin-inline-start: 0.5em;
    }
}
</style>
