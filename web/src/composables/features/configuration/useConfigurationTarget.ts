/**
 * FilePath    : pbi-utils\web\src\composables\features\configuration\useConfigurationTarget.ts
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 管理当前配置目标、目录与按宿主句柄隔离的草稿, 依据工作区快照决定复用和回填.
 */
import { computed, ref, shallowRef } from "vue"
import type { BridgeClient, ConfigurationContext, Methods, ProjectSnapshot } from "@/bridge/client"
import { hasPendingModelUpdate } from "@/bridge/modelAccess"
import { useI18n } from "@/composables/i18n/useI18n"
import { saveStateKey } from "@/features/configuration/context"
import {
    bindModelCalendar,
    createConfigurationDraft,
    initializeConfigurationCatalog,
    type ConfigurationDraft,
    type ConfigurationOperation,
} from "@/features/configuration/draft"
import { generatedPeriodNameKeys, ownedPeriodIds, periodsByBase, samePeriodSelection, selectedBasePeriods } from "@/features/configuration/periodSelections"
import { configurationDrafts, bindRecoveryDraft } from "@/features/configuration/session"
import { bindTemplateMeasureDraft } from "@/features/configuration/templateMeasureDraft"
import { modelReadCache } from "@/features/model/modelReadCache"
import { sameModelTarget } from "@/features/model/modelTarget"
import { reconcileProjectSnapshot } from "@/features/model/reconcileProjectSnapshot"
import type {
    CalendarPreviewContext,
    ScaffoldPeriodMeasureInfo,
    ScaffoldPeriodTemplate,
    TemplateMeasureDefinition,
    TemplateMeasureMode,
    TemplateQueryDefinition,
} from "@/features/scaffold/contracts"
import { nameKey } from "@/features/scaffold/validationRules"

const periodInventory = new WeakMap<ConfigurationDraft, readonly ScaffoldPeriodMeasureInfo[]>()

/** 按权威生成清单清理过期基础度量并返回是否移除. 完整回填和选中基础度量改变时按模型期间重置选择. */
function bindPeriods(draft: ConfigurationDraft, entries: readonly ScaffoldPeriodMeasureInfo[], replaceSelection: boolean): boolean {
    const previous = periodInventory.get(draft)
    periodInventory.set(draft, entries)
    const { baseMeasures: selected, templates } = draft.periods
    const generated = generatedPeriodNameKeys(entries)
    const baseMeasures = selected.filter((name) => !generated.has(nameKey(name)))
    const removed = baseMeasures.length !== selected.length
    if (removed) draft.periods.baseMeasures = baseMeasures
    if (
        !replaceSelection &&
        !removed &&
        (!previous || baseMeasures.length !== 1 || !samePeriodSelection(templates, ownedPeriodIds(selectedBasePeriods(baseMeasures, periodsByBase(previous)))))
    )
        return false
    const next = ownedPeriodIds(selectedBasePeriods(baseMeasures, periodsByBase(entries)))
    if (!samePeriodSelection(templates, next)) draft.periods.templates = next
    return removed
}

type ConfigurationTargetEmit = {
    (event: "updated", value: ProjectSnapshot): void
    (event: "capability", value: boolean): void
}

/** 按响应式工作区输入提供当前目标、预览能力及草稿绑定, 通过 emit 发布权威变化. 请求和错误归配置操作所有. */
export function useConfigurationTarget(props: { bridge: BridgeClient; project: ProjectSnapshot }, emit: ConfigurationTargetEmit) {
    const { locale } = useI18n()
    const context = shallowRef<ConfigurationContext>()
    const cache = modelReadCache(props.bridge)
    let contextRevision = cache.revision.value
    const draft = shallowRef(createConfigurationDraft(locale.value))
    const drafts = configurationDrafts(props.bridge)
    const auxiliaryQueries = shallowRef<TemplateQueryDefinition[]>([])
    const definitions = ref<ScaffoldPeriodTemplate[]>([])
    const defaults = ref<TemplateMeasureDefinition[]>([])
    // 目录刷新后的失效选择仅能重新核验, 不能借模型最终动作静默解析新稳定版本.
    const udfValid = ref(false)
    const canWrite = computed(() => context.value?.canWrite === true && !hasPendingModelUpdate(context.value.project) && !hasPendingModelUpdate(props.project))
    /** 判定宿主上下文是否仍对应当前模型和保存事实, 不把模型基线相同推定为配置文件未变化. */
    function hasCurrentContext(): boolean {
        return (
            !!context.value &&
            contextRevision === cache.revision.value &&
            sameModelTarget(context.value.project, props.project) &&
            context.value.project.baselineId === props.project.baselineId &&
            saveStateKey(context.value.project) === saveStateKey(props.project)
        )
    }
    /** 仅当前宿主上下文发放预览目标, 未核验或待保存时撤销旧基线. */
    const previewContext = computed<CalendarPreviewContext | undefined>(() => {
        const target = context.value
        return target && !hasPendingModelUpdate(target.project) && !hasPendingModelUpdate(props.project)
            ? { kind: "model", targetId: target.targetId, baselineId: target.project.baselineId }
            : undefined
    })
    /** value 为宿主最新上下文, 仅 Config 需要文件能力; TMDL 回退仍由后端核验完整模型归属. */
    function canApplyMeasureMode(value: ConfigurationContext | undefined): boolean {
        return draft.value.measuresMode === "tmdl" || value?.canUseMeasureConfig === true
    }
    /** 按宿主目标隔离输入并返回是否撤销已生成的基础度量选择; replaceMeasures 仅供显式重读, submittedMode 仅供已核同目标的成功回执. */
    function bind(value: ConfigurationContext, replaceMeasures = false, submittedMode?: TemplateMeasureMode, applied?: ConfigurationOperation): boolean {
        if (context.value?.targetId !== value.targetId) udfValid.value = false
        context.value = value
        contextRevision = cache.revision.value
        let saved = drafts.get(value.targetId)
        const initial = !saved
        if (!saved) {
            saved = createConfigurationDraft(locale.value)
            initializeConfigurationCatalog(saved, value.details, "model")
            drafts.set(value.targetId, saved)
        }
        const remember = bindRecoveryDraft(props.bridge, value.project, saved, replaceMeasures ? "measures" : applied)
        bindModelCalendar(saved, value.details, applied === "calendar")
        const periodBaseRemoved = bindPeriods(saved, value.project.model.periodMeasures ?? [], initial || applied === "periods")
        if (saved.auxiliaryBaselineId !== value.project.baselineId) {
            saved.templateQueries = []
            saved.auxiliaryBaselineId = value.project.baselineId
        }
        bindTemplateMeasureDraft(saved, value, defaults.value, replaceMeasures, submittedMode)
        saved.measuresEnabled = true
        saved.calendarEnabled = true
        saved.periodsEnabled = true
        saved.udfsEnabled = true
        remember()
        draft.value = saved
        emit("capability", value.canGenerateSample)
        return periodBaseRemoved
    }
    /** 重新读取前立即撤销旧目标的可写能力, 即使后续取消或失败也不会继续使用旧上下文. */
    function clearForLoad(): void {
        context.value = undefined
        emit("capability", false)
    }
    /** 记录当前操作成功读到的三个模板目录, 不发布配置目标或写入模型. */
    function setCatalog(values: Methods["scaffold.templates"]["result"]): void {
        auxiliaryQueries.value = values.templateQueries
        definitions.value = values.periods
        defaults.value = values.defaultMeasures
    }
    /** 自动回读保留当前已知的待处理事实, 显式重读可替换模板编辑. 同基线先绑定再同步父级, 避免重复读取或自取消. */
    function bindRead(value: ConfigurationContext, replaceMeasures = false): void {
        // 使用终态时的 props 核对迟到状态, 保留恢复入口并撤销新写能力.
        const current = hasPendingModelUpdate(props.project) ? { ...value, project: props.project, canWrite: false } : value
        bind(current, replaceMeasures)
        const snapshot = reconcileProjectSnapshot(props.project, current.project)
        if (snapshot !== props.project) emit("updated", snapshot)
    }

    return {
        context,
        draft,
        auxiliaryQueries,
        definitions,
        udfValid,
        canWrite,
        previewContext,
        revision: cache.revision,
        hasCurrentContext,
        canApplyMeasureMode,
        bind,
        bindRead,
        clearForLoad,
        setCatalog,
    }
}
