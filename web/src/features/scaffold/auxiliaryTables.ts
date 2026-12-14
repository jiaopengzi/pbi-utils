/**
 * FilePath    : pbi-utils\web\src\features\scaffold\auxiliaryTables.ts
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 从两个入口的相同目录与草稿生成辅助表请求及计算组标记预览.
 */
import type { CalculationGroupId, DwmqhyDate, DwmqhyMarkers, TemplateQueryDefinition } from "./contracts"
import type { ConfigurationDraft } from "../configuration/draft"
import { resolveDwmqhyDate, type DwmqhyDateTable } from "./dwmqhyDate"
import { issue, validUnitMarker } from "./validationRules"
import { resolveCalculationGroupPrecedences, type CalculationGroupPriorityTable } from "./calculationGroupPriorities"

export const tooltipMeasures = ["工具提示.指标", "工具提示.开始日期", "工具提示.结束日期", "工具提示.指标说明"] as const
export const defaultUnitMarker = ".单位"
export const defaultDwmqhyMarkers: Readonly<DwmqhyMarkers> = { period: ".D", startDate: ".开始日期", endDate: ".结束日期" }
export const dwmqhyMarkerFields = [
    { key: "period", field: "dwmqhyPeriodMarker" },
    { key: "startDate", field: "dwmqhyStartDateMarker" },
    { key: "endDate", field: "dwmqhyEndDateMarker" },
] as const

/** 按原始标记检查区分大小写的包含关系, 返回所有冲突字段. 空白和非法字符由单字段校验处理. */
export function conflictingDwmqhyMarkers(markers: DwmqhyMarkers) {
    return dwmqhyMarkerFields.filter(({ key }) => {
        const value = markers[key]
        if (!validUnitMarker(value)) return false
        return dwmqhyMarkerFields.some(({ key: other }) => {
            if (other === key || !validUnitMarker(markers[other])) return false
            const candidate = markers[other]
            return value.includes(candidate) || candidate.includes(value)
        })
    })
}

/** 分行展示的期间和日期标记共用冲突提示, 每个输入关联自己的错误. 未勾选时保留草稿. */
export function dwmqhyMarkerProblem(markers: DwmqhyMarkers, field: (typeof dwmqhyMarkerFields)[number]["field"], row: number, selected: boolean) {
    return selected && conflictingDwmqhyMarkers(markers).some((item) => item.field === field)
        ? issue("template", field, "DwmqhyMarkerConflict", row)
        : undefined
}

/** 模拟桥接使用与宿主相同的三个必填标记, 拒绝非对象、未知字段和非法文本. */
export function validDwmqhyMarkers(value: unknown): value is DwmqhyMarkers {
    return (
        typeof value === "object" &&
        value !== null &&
        Object.keys(value).length === dwmqhyMarkerFields.length &&
        dwmqhyMarkerFields.every(({ key }) => validUnitMarker((value as Partial<DwmqhyMarkers>)[key])) &&
        conflictingDwmqhyMarkers(value as DwmqhyMarkers).length === 0
    )
}

/** 左侧有点但未写尾点时要求完整分段, 已带尾点或无前导点的标记保留字面匹配. */
function needsMarkerBoundary(marker: string): boolean {
    return marker.startsWith(".") && !marker.endsWith(".")
}

/** 按计算组 FIND 规则识别完整标记, 同前缀的业务词不阻止后续匹配. */
export function hasMeasureMarker(name: string, marker: string): boolean {
    if (!marker) return false
    return needsMarkerBoundary(marker) ? name.endsWith(marker) || name.includes(marker + ".") : name.includes(marker)
}

/** 只拼接受信模板里的变量或函数名. 搜索两侧补点时保留配置原文以便模型回读. */
function markerSearch(marker: string, name: string): string {
    const suffix = needsMarkerBoundary(marker) ? ' & "."' : ""
    return `FIND ( "${marker.replaceAll('"', '""')}"${suffix}, ${name}${suffix}, 1, 0 )`
}

/** 只替换固定 Unit 模板的完整搜索调用, 避免解释标记中的美元符号. */
export function unitPreview(template: string, marker: string): string {
    return template.replaceAll(markerSearch(defaultUnitMarker, "MeasureName"), () => markerSearch(marker, "MeasureName"))
}

/** 一次扫描替换固定 TMDL 的标记及日期引用, 跳过其他字符串和注释, 不重新扫描任何替换值. */
export function dwmqhyPreview(template: string, markers: DwmqhyMarkers, date: DwmqhyDate): string {
    const replacements = new Map(dwmqhyMarkerFields.map(({ key }) => [defaultDwmqhyMarkers[key], markers[key]]))
    const table = `'${date.table.replaceAll("'", "''")}'`
    const column = `[${date.column.replaceAll("]", "]]")}]`
    return template.replaceAll(
        /\bFIND\s*\(\s*"(\.D|\.开始日期|\.结束日期)"(?:\s*&\s*"\.")?\s*,\s*(MeasureName|SELECTEDMEASURENAME\s*\(\s*\))(?:\s*&\s*"\.")?\s*,\s*1\s*,\s*0\s*\)|'Calendar'(\[Dates\])?|"(?:[^"\r\n]|"")*"|\/\/[^\r\n]*|\/\*[\s\S]*?\*\//gu,
        (match: string, literal?: string, name?: string, dateColumn?: string) => {
            if (literal && name) {
                const marker = replacements.get(literal)
                return marker === undefined || marker === literal ? match : markerSearch(marker, name)
            }
            if (match === "'Calendar'" || dateColumn) return table + (dateColumn ? column : "")
            return match
        },
    )
}

/** 冻结所选 ID、M 分组和计算组参数. 保留显式空分组, 未选项不携带专属参数. */
export function auxiliaryTableRequest(
    queries: TemplateQueryDefinition[],
    draft: Pick<ConfigurationDraft, "templateQueries" | "templateQueryGroups" | "unitMarker" | "dwmqhyMarkers" | "dwmqhyDate" | "calculationGroupPrecedences"> &
        Partial<Pick<ConfigurationDraft, "calculationGroupBaseMeasures" | "dwmqhyFolder" | "markerDecisions">>,
    dates: readonly DwmqhyDateTable[],
    tables: readonly CalculationGroupPriorityTable[],
) {
    const { templateQueries: selected, templateQueryGroups: groups, unitMarker, dwmqhyMarkers } = draft
    const date = selected.includes("DWMQHY") ? resolveDwmqhyDate(dates, draft.dwmqhyDate) : undefined
    const calculationGroupBaseMeasures: Partial<Record<CalculationGroupId, string[]>> = {}
    for (const id of ["Unit", "DWMQHY"] as const) {
        const bases = draft.calculationGroupBaseMeasures?.[id]
        if (selected.includes(id) && bases?.length) calculationGroupBaseMeasures[id] = [...bases]
    }
    const reconcileMarkerGroups = (["Unit", "DWMQHY"] as const).filter(
        (id) => calculationGroupBaseMeasures[id]?.length && draft.markerDecisions?.[id] === (id === "Unit" ? unitMarker : dwmqhyMarkers.period),
    )
    const { explicit } = resolveCalculationGroupPrecedences(queries, selected, draft.calculationGroupPrecedences, tables)
    return {
        ...(reconcileMarkerGroups.length ? { reconcileMarkerGroups } : {}),
        ...(Object.keys(calculationGroupBaseMeasures).length ? { calculationGroupBaseMeasures } : {}),
        ...(selected.includes("DWMQHY") && draft.dwmqhyFolder && draft.dwmqhyFolder !== "DWMQHY" ? { dwmqhyFolder: draft.dwmqhyFolder } : {}),
        ...(selected.includes("Unit") ? { unitMarker } : {}),
        ...(selected.includes("DWMQHY") ? { dwmqhyMarkers: { ...dwmqhyMarkers } } : {}),
        ...(date?.table && date.column ? { dwmqhyDate: date } : {}),
        ...(Object.keys(explicit).length ? { calculationGroupPrecedences: explicit } : {}),
        templateQueries: [...selected],
        templateQueryGroups: Object.fromEntries(
            queries
                .filter((query) => query.kind !== "calculationGroup" && selected.includes(query.id))
                .map((query) => [query.id, groups[query.id] ?? query.queryGroup]),
        ),
    }
}
