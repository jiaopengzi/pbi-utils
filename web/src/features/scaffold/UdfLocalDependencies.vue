<!--
 * FilePath    : pbi-utils\web\src\features\scaffold\UdfLocalDependencies.vue
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 按完整函数名和精确版本选择本地函数依赖.
-->
<script setup lang="ts">
import { nextTick, useTemplateRef } from "vue"
import type { FormItemRule } from "element-plus"
import { useI18n } from "@/composables/i18n/useI18n"
import { dependencyKey, useUdfDependencyOptions, validDependencyIdentity } from "@/composables/features/scaffold/useUdfDependencyOptions"
import type { DependencyState } from "@/composables/features/scaffold/useUdfDependencyOptions"
import type { UdfSources } from "@/composables/features/scaffold/useUdfSources"
import UiSearchSelect from "@/ui/UiSearchSelect.vue"
import UiSelectOptionLabel from "@/ui/UiSelectOptionLabel.vue"
import UiIcon from "@/ui/UiIcon.vue"
import type { LocalUdfDependency } from "./contracts"
import { isExactUdfVersion } from "./udfVersions"

/** 编辑父表单内的依赖行, 仅明确选择时更新绑定. 目录读取失败或普通搜索均保留原值. */
const props = defineProps<{ state: DependencyState; sourceLabel: UdfSources["sourceLabel"]; busy: boolean }>()
const { definition } = props.state
const { t } = useI18n()
const { groups, options, versions, loading, unavailable } = useUdfDependencyOptions(props.state, props.sourceLabel)
const section = useTemplateRef<HTMLElement>("section")
const rowKeys = new WeakMap<LocalUdfDependency, number>()
let nextRowKey = 0
/** 仅在主动新增后把末行滚入弹窗可视区, 不移动已有行的焦点或改写选择. */
async function addDependency() {
    if (props.busy || definition.dependencies.length >= 128) return
    definition.dependencies.push({ source: "", packageId: "", version: "", function: "", baseline: null })
    await nextTick()
    section.value?.lastElementChild?.scrollIntoView?.({ block: "nearest" })
}
/** 移除依赖时保留相邻行自己的输入状态和校验提示. */
function rowKey(item: LocalUdfDependency): number {
    if (!rowKeys.has(item)) rowKeys.set(item, nextRowKey++)
    return rowKeys.get(item)!
}
const functionRule: FormItemRule = {
    required: true,
    validator: (_rule, value: string) => (!!value?.trim() && value.length <= 128) || new Error(t("scaffold.localDependencyFunction")),
}
/** 校验精确身份. 展示时旧文件基线仅作为占位以便重选同一版本, 本地实现是否变化由宿主判断. */
function needsReselection(item: LocalUdfDependency, forDisplay = false): boolean {
    if (!item.version) return false
    if (!validDependencyIdentity(item)) return true
    const group = groups.value.get(dependencyKey(item))
    if (!group) return item.source === "local"
    const selected = group.get(item.version)
    return (
        !selected ||
        selected.packageId.toLowerCase() !== item.packageId.toLowerCase() ||
        (item.source === "local" && item.function !== selected.function) ||
        ((forDisplay || item.source !== "local") && item.baseline !== null && item.baseline !== selected.baseline) ||
        (item.sourceBaseline ?? null) !== (selected.sourceBaseline ?? null)
    )
}
/** 校验精确版本及其绑定, 旧身份失效时必须由用户重新选择, 不能由读取自动改写. */
function versionRule(item: LocalUdfDependency): FormItemRule {
    return {
        required: true,
        validator: () => {
            if (!isExactUdfVersion(item.version)) return new Error(t("scaffold.localDependencyVersion"))
            if (needsReselection(item)) return new Error(t("scaffold.localDependencyBaseline"))
            return true
        },
    }
}
/** 切换完整函数时清除上一版本的内容基线. 本地条目 ID 也必须随新版本重新取得. */
function chooseFunction(item: LocalUdfDependency, key: string) {
    const option = groups.value.get(key)?.values().next().value
    if (props.busy || !option || key === dependencyKey(item)) return
    Object.assign(item, {
        source: option.source,
        sourceBaseline: option.sourceBaseline,
        packageId: option.source === "local" ? "" : option.packageId,
        function: option.function,
        version: "",
        baseline: null,
    })
}
/** 只接受仍属于当前函数的精确候选, 同步替换版本、包 ID 及内容和来源基线. */
function chooseVersion(item: LocalUdfDependency, version: string) {
    const selected = groups.value.get(dependencyKey(item))?.get(version)
    if (!props.busy && selected) Object.assign(item, selected)
}
</script>

<template>
    <section ref="section" class="udf-definition-dependencies">
        <header>
            <h3>{{ t("scaffold.declaredDependencies") }}</h3>
            <el-button :class="{ 'operation-lock': busy }" :disabled="busy || definition.dependencies.length >= 128" @click="addDependency">{{
                t("scaffold.add")
            }}</el-button>
        </header>
        <p v-if="unavailable.length" role="alert">{{ t("scaffold.dependencyUnavailable", { sources: unavailable.map(sourceLabel).join(", ") }) }}</p>
        <p v-else-if="definition.dependencies.length && !loading && !groups.size">{{ t("scaffold.dependencyEmpty") }}</p>
        <div v-for="(item, index) in definition.dependencies" :key="rowKey(item)" class="udf-dependency-row">
            <el-form-item :label="t('scaffold.function')" :prop="`dependencies.${index}.function`" :rules="functionRule">
                <el-select-v2
                    :model-value="dependencyKey(item)"
                    :options="options"
                    :aria-label="t('scaffold.function')"
                    :placeholder="t('scaffold.query')"
                    :class="{ 'operation-lock': busy }"
                    :loading="loading && !options.length"
                    filterable
                    @update:model-value="chooseFunction(item, $event)"
                >
                    <template #prefix><UiIcon name="search" monochrome /></template>
                </el-select-v2>
            </el-form-item>
            <el-form-item :label="t('scaffold.version')" :prop="`dependencies.${index}.version`" :rules="versionRule(item)">
                <UiSearchSelect
                    :key="dependencyKey(item)"
                    :model-value="needsReselection(item, true) ? '' : item.version"
                    :aria-label="t('scaffold.version')"
                    :placeholder="item.version || t('scaffold.chooseVersion')"
                    :class="{ 'operation-lock': busy && !!item.function }"
                    :disabled="busy || !groups.has(dependencyKey(item))"
                    @update:model-value="chooseVersion(item, $event)"
                >
                    <el-option v-for="version in versions(item)" :key="version" :value="version" :label="version">
                        <UiSelectOptionLabel :text="version" />
                    </el-option>
                </UiSearchSelect>
            </el-form-item>
            <el-button :class="{ 'operation-lock': busy }" :disabled="busy" @click="definition.dependencies.splice(index, 1)">{{
                t("scaffold.remove")
            }}</el-button>
        </div>
    </section>
</template>

<style scoped lang="scss">
.udf-dependency-row {
    display: grid;
    grid-template-columns: minmax(0, 2fr) minmax(0, 1fr) auto;
    align-items: start;
    gap: 16px;
    margin-top: 12px;
    .el-button {
        margin-top: 30px;
    }
}
</style>
