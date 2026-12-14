/**
 * FilePath    : pbi-utils\web\src\features\configuration\draft.ts
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 两个配置入口共用草稿, 可选段请求与中性目录默认绑定, 不保存路径授权.
 */
import { reactive } from "vue"
import type { AppLocale } from "@/i18n"
import type { ModelConfigurationRequest } from "@/bridge/client"
import { defaultOptions } from "@/features/sample/presentation"
import { effectiveFields, recommendedFields } from "../scaffold/calendarFields"
import { defaultDwmqhyMarkers, defaultUnitMarker } from "../scaffold/auxiliaryTables"
import type { CalculationGroupPrecedenceDraft } from "../scaffold/calculationGroupPriorities"
import type {
    CalculationGroupId,
    DwmqhyDate,
    DwmqhyMarkers,
    ScaffoldCalendarOptions,
    ScaffoldPeriodOptions,
    TemplateMeasureDefinition,
    TemplateMeasureMode,
    UdfSelection,
    ModelConfigurationCatalog,
} from "../scaffold/contracts"
export type ConfigurationSection = "auxiliary" | "sample" | "measures" | "calendar" | "udfs"
export type ConfigurationOperation = ConfigurationSection | "periods"
export interface ConfigurationDraft {
    templateQueries: string[]
    templateQueryGroups: Record<string, string>
    unitMarker: string
    dwmqhyMarkers: DwmqhyMarkers
    dwmqhyDate?: DwmqhyDate
    calculationGroupPrecedences: CalculationGroupPrecedenceDraft
    calculationGroupBaseMeasures: Record<CalculationGroupId, string[]>
    /** 当前基线已明确选择的目标标记. 输入再次变化时重新核对. */
    markerDecisions: Partial<Record<CalculationGroupId, string>>
    dwmqhyFolder: string
    /** 记录已回填的模型基线, 同一基线下保留用户手动勾选和取消. */
    auxiliaryBaselineId?: string
    measuresEnabled: boolean
    measuresMode: TemplateMeasureMode
    /** 模型配置草稿绑定的文件修订; 新建草稿不持有宿主文件事实. */
    measureConfigurationRevision?: string | null
    sampleEnabled: boolean
    calendarEnabled: boolean
    periodsEnabled: boolean
    udfsEnabled: boolean
    measures: TemplateMeasureDefinition[]
    sample: ReturnType<typeof defaultOptions>
    calendar: ScaffoldCalendarOptions
    periods: ScaffoldPeriodOptions
    udfs: UdfSelection[]
}
const initializedPeriods = new WeakSet<ConfigurationDraft>()
const calendarBaselines = new WeakMap<ConfigurationDraft, string>()

/** 返回独立日期默认值, 年份以打开配置时的本地年份为准. */
function defaultCalendar(): ScaffoldCalendarOptions {
    const year = new Date().getFullYear()
    return {
        kind: "simple",
        startYear: year - 4,
        endYear: year,
        tableName: "Calendar",
        overrides: [],
        fields: [...recommendedFields],
        numberedColumns: false,
        workdays: [0, 1, 2, 3, 4],
    }
}

/** 创建独立配置草稿, 同目标刷新由调用方保留此对象, 目标切换不得复用其身份. */
export function createConfigurationDraft(locale: AppLocale): ConfigurationDraft {
    const draft = reactive({
        templateQueries: [],
        templateQueryGroups: {},
        unitMarker: defaultUnitMarker,
        dwmqhyMarkers: { ...defaultDwmqhyMarkers },
        calculationGroupPrecedences: {},
        calculationGroupBaseMeasures: { Unit: [], DWMQHY: [] },
        markerDecisions: {},
        dwmqhyFolder: "DWMQHY",

        measuresEnabled: false,
        measuresMode: "tmdl" as TemplateMeasureMode,
        sampleEnabled: false,
        calendarEnabled: false,
        periodsEnabled: false,
        udfsEnabled: false,
        measures: [],
        sample: defaultOptions(),
        calendar: defaultCalendar(),
        periods: {
            dateTable: "",
            dateColumn: "",
            measureTable: "",
            baseMeasures: [],
            templates: [],
            folder: locale === "en-us" ? "Time intelligence" : "时间智能",
            numberDigits: 2,
            percentDigits: 2,
        },
        udfs: [],
    })
    calendarBaselines.set(draft, JSON.stringify(draft.calendar))
    return draft
}
/** 关闭段返回 null; 模型指定动作仅提交日期或时间智能其中一段, 不传动作的新建请求保留组合生成, 原草稿不变. */
export function configurationRequest(draft: ConfigurationDraft, locale: AppLocale, section?: ConfigurationOperation): ModelConfigurationRequest {
    return { locale, ...configurationSections(draft, locale, section) }
}
/** 新建冻结组合开启段, 现有模型按 section 动作隔离提交; 只读返回请求段数据, 不修改其他段和路径授权. */
export function configurationSections(draft: ConfigurationDraft, locale: AppLocale, section?: ConfigurationOperation) {
    const includeMeasures = (!section || section === "measures") && draft.measuresEnabled
    return {
        measures: includeMeasures ? draft.measures : null,
        ...(includeMeasures
            ? {
                  measuresMode: draft.measuresMode,
                  ...(draft.measureConfigurationRevision !== undefined ? { measureConfigurationRevision: draft.measureConfigurationRevision } : {}),
              }
            : {}),
        sample: (!section || section === "sample") && draft.sampleEnabled ? { ...draft.sample, locale } : null,
        calendar: (!section || section === "calendar") && draft.calendarEnabled ? draft.calendar : null,
        periods:
            (!section || section === "periods") && draft.periodsEnabled
                ? {
                      ...draft.periods,
                      baseMeasures: [...draft.periods.baseMeasures],
                      templates: [...draft.periods.templates],
                  }
                : null,
        udfs: (!section || section === "udfs") && draft.udfsEnabled ? draft.udfs : null,
    }
}
/** 初始化期间角色, 新建模板同时合并必需日期字段并保留草稿选择. */
export function initializeConfigurationCatalog(draft: ConfigurationDraft, catalog: ModelConfigurationCatalog, entry: "template" | "model" = "template"): void {
    if (!initializedPeriods.has(draft)) {
        if (catalog.periods) {
            draft.periods = { ...catalog.periods, baseMeasures: [...catalog.periods.baseMeasures], templates: [...catalog.periods.templates] }
            draft.periodsEnabled = true
        } else {
            draft.periods.dateTable = catalog.defaultDateTable ?? ""
            draft.periods.dateColumn = catalog.defaultDateColumn ?? ""
            draft.periods.measureTable = catalog.defaultMeasureTable ?? ""
        }
        // 只有当前模型目录带有已配置事实; 新建模板仍按每次模板目录初始化绑定.
        if ("periods" in catalog) initializedPeriods.add(draft)
    }
    if (entry === "model") return
    const capability = catalog.calendarCapabilities?.find((item) => item.tableName === draft.calendar.tableName)
    const pristine = calendarBaselines.get(draft) === JSON.stringify(draft.calendar)
    if (capability && (pristine || capability.mode !== "existing"))
        draft.calendar.fields = effectiveFields(
            capability.mode === "existing" ? capability.fields : (draft.calendar.fields ?? recommendedFields),
            capability.lockedFields,
        )
    if (pristine) calendarBaselines.set(draft, JSON.stringify(draft.calendar))
}

/** 同目标回读仅替换未编辑的日期配置; 已确认应用的草稿成为新的比较基线. */
export function bindModelCalendar(draft: ConfigurationDraft, catalog: ModelConfigurationCatalog, applied: boolean): void {
    const before = JSON.stringify(draft.calendar)
    if (applied) {
        calendarBaselines.set(draft, before)
        return
    }
    if (calendarBaselines.get(draft) !== before) return
    const capabilities = catalog.calendarCapabilities
    const existing = capabilities?.find((item) => item.tableName === draft.calendar.tableName && item.options) ?? capabilities?.find((item) => item.options)
    const options = existing?.options
    const next = defaultCalendar()
    if (existing && options) {
        Object.assign(next, {
            ...options,
            fields: effectiveFields(options.fields ?? existing.fields, existing.lockedFields),
            numberedColumns: options.numberedColumns === true,
            workdays: options.workdays ? [...options.workdays] : next.workdays,
            overrides: options.overrides?.map(({ date, status, description }) => ({ date, status, description })) ?? [],
        })
    }
    const fingerprint = JSON.stringify(next)
    if (before !== fingerprint) Object.assign(draft.calendar, next)
    calendarBaselines.set(draft, fingerprint)
}

/** 当前功能存在开启段才显示可执行动作; 关闭仅表示本次不提交. */
export function sectionEnabled(draft: ConfigurationDraft, section: ConfigurationOperation): boolean {
    if (section === "auxiliary") return draft.templateQueries.length > 0
    return section === "sample"
        ? draft.sampleEnabled
        : section === "measures"
          ? draft.measuresEnabled
          : section === "calendar"
            ? draft.calendarEnabled
            : section === "periods"
              ? draft.periodsEnabled
              : section === "udfs" && draft.udfsEnabled
}
