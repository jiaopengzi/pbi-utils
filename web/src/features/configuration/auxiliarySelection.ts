/**
 * FilePath    : pbi-utils\web\src\features\configuration\auxiliarySelection.ts
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 从当前模型快照恢复辅助表、查询分组与计算组的基础度量选择.
 */
import type { ProjectSnapshot } from "@/bridge/client"
import type { ConfigurationDraft } from "./draft"
import type { CalculationGroupId, TemplateQueryDefinition } from "../scaffold/contracts"
import { defaultDwmqhyMarkers, defaultUnitMarker, hasMeasureMarker, tooltipMeasures } from "../scaffold/auxiliaryTables"
import { nameKey } from "../scaffold/validationRules"

/** 选择器和模型回填共用数值型候选, 排除随选中辅助表一起被替换的成员. */
export function auxiliaryBases(model: ProjectSnapshot["model"], selected: readonly string[]) {
    const excluded = new Set(selected.map(nameKey))
    return model.measures.filter((item) => item.isCalculationGroupBase && !excluded.has(nameKey(item.table)))
}

/** 仅在新基线或应用回读时按固定目录顺序回填, 不写入模型. 缺少参数时沿用当前草稿, 缺少对象时不勾选. */
export function bindAuxiliaryTables(draft: ConfigurationDraft, { model, baselineId }: ProjectSnapshot, queries: readonly TemplateQueryDefinition[]): void {
    const present = new Set([...(model.existingAuxiliaryIds ?? []), ...model.tables.map(({ name }) => name)].map(nameKey))
    const selected = queries.map(({ id }) => id).filter((id) => present.has(nameKey(id)))
    const settings = model.auxiliarySettings
    draft.markerDecisions = {}
    draft.templateQueries = selected
    for (const id of selected) {
        const group = settings?.templateQueryGroups[id]
        if (group !== undefined) draft.templateQueryGroups[id] = group
    }
    if (selected.includes("Unit")) draft.unitMarker = settings?.unitMarker ?? defaultUnitMarker
    if (selected.includes("DWMQHY")) {
        draft.dwmqhyMarkers = { ...(settings?.dwmqhyMarkers ?? defaultDwmqhyMarkers) }
        draft.dwmqhyDate = settings?.dwmqhyDate ? { ...settings.dwmqhyDate } : undefined
        draft.dwmqhyFolder = model.measures.find(({ name }) => nameKey(name) === nameKey(tooltipMeasures[0]))?.displayFolder || "DWMQHY"
    }
    const candidates = auxiliaryBases(model, selected)
    // 使用与生成器相同的标记边界, 两个计算组独立判断, 不将日期提示当作期间标记.
    function tagged(id: "Unit" | "DWMQHY", marker: string): string[] {
        if (!selected.includes(id) || !marker) return []
        const uncertain = new Set(settings?.markerDifferences?.filter(({ group }) => group === id).flatMap(({ measures }) => measures))
        return candidates.filter(({ name }) => !uncertain.has(name) && hasMeasureMarker(name, marker)).map(({ name }) => name)
    }
    draft.calculationGroupBaseMeasures = { Unit: tagged("Unit", draft.unitMarker), DWMQHY: tagged("DWMQHY", draft.dwmqhyMarkers.period) }
    draft.auxiliaryBaselineId = baselineId
}

/** 仅所选组有未核对的命名差异时阻止本次应用, 不阻断其他配置段. */
export function pendingMarkerReview(draft: ConfigurationDraft, model?: ProjectSnapshot["model"]): boolean {
    return !!model?.auxiliarySettings?.markerDifferences?.some(
        ({ group }) =>
            draft.templateQueries.includes(group) && draft.markerDecisions[group] !== (group === "Unit" ? draft.unitMarker : draft.dwmqhyMarkers.period),
    )
}

/** 将用户选定的标记和候选名称放入当前草稿, 不在确认前写模型. 同组重新选择时尊重已手动移除的度量. */
export function reviewMarker(draft: ConfigurationDraft, model: ProjectSnapshot["model"], group: CalculationGroupId, marker: string): void {
    const settings = model.auxiliarySettings
    const matches = settings?.markerDifferences?.filter((item) => item.group === group) ?? []
    if (!draft.templateQueries.includes(group) || !matches.length) return
    if (draft.markerDecisions[group] === undefined) {
        const names = new Set(matches.flatMap((item) => item.measures))
        const selected = new Set(draft.calculationGroupBaseMeasures[group])
        draft.calculationGroupBaseMeasures[group] = auxiliaryBases(model, draft.templateQueries)
            .filter((item) => selected.has(item.name) || names.has(item.name))
            .map((item) => item.name)
    }
    if (group === "Unit") draft.unitMarker = marker
    else draft.dwmqhyMarkers.period = marker
    draft.markerDecisions[group] = marker
}
