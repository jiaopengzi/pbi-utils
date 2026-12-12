/**
 * FilePath    : pbi-utils\web\src\features\scaffold\auxiliaryTables.ts
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 从两个入口的相同目录与草稿生成辅助表请求及计算组标记预览.
 */
import type { DwmqhyDate, DwmqhyMarkers, TemplateQueryDefinition } from "./contracts"
import type { ConfigurationDraft } from "../configuration/draft"
import { resolveDwmqhyDate, type DwmqhyDateTable } from "./dwmqhyDate"
import { validUnitMarker } from "./validationRules"
import { resolveCalculationGroupPrecedences, type CalculationGroupPriorityTable } from "./calculationGroupPriorities"

export const defaultUnitMarker = ".单位"
export const defaultDwmqhyMarkers: Readonly<DwmqhyMarkers> = { period: ".D.", startDate: ".开始日期", endDate: ".结束日期" }
export const dwmqhyMarkerFields = [
    { key: "period", field: "dwmqhyPeriodMarker" },
    { key: "startDate", field: "dwmqhyStartDateMarker" },
    { key: "endDate", field: "dwmqhyEndDateMarker" },
] as const

/** 按原始标记检查大小写无关的包含关系, 返回所有冲突字段. 空白和非法字符由单字段校验处理. */
export function conflictingDwmqhyMarkers(markers: DwmqhyMarkers) {
    return dwmqhyMarkerFields.filter(({ key }) => {
        const value = markers[key]
        if (!validUnitMarker(value)) return false
        const text = value.toUpperCase()
        return dwmqhyMarkerFields.some(({ key: other }) => {
            if (other === key || !validUnitMarker(markers[other])) return false
            const candidate = markers[other].toUpperCase()
            return text.includes(candidate) || candidate.includes(text)
        })
    })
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

/** 转义 SEARCH 的通配字符及 DAX 文本的双引号, 保留原始输入的空格和标点. */
function escapedSearchMarker(marker: string): string {
    return marker.replaceAll("~", "~~").replaceAll("*", "~*").replaceAll("?", "~?").replaceAll('"', '""')
}

/** 替换固定 Unit 模板的 SEARCH 参数, 仅转义已校验标记的字面通配符与 DAX 双引号, 不解释替换值中的美元符号. */
export function unitPreview(template: string, marker: string): string {
    const escaped = escapedSearchMarker(marker)
    return template.replaceAll(`SEARCH ( "${defaultUnitMarker}", MeasureName, 1, 0 )`, () => `SEARCH ( "${escaped}", MeasureName, 1, 0 )`)
}

/** 一次扫描替换固定 TMDL 的标记及日期引用, 跳过其他字符串和注释, 不重新扫描任何替换值. */
export function dwmqhyPreview(template: string, markers: DwmqhyMarkers, date: DwmqhyDate): string {
    const replacements = new Map(dwmqhyMarkerFields.map(({ key }) => [defaultDwmqhyMarkers[key], escapedSearchMarker(markers[key])]))
    const table = `'${date.table.replaceAll("'", "''")}'`
    const column = `[${date.column.replaceAll("]", "]]")}]`
    return template.replaceAll(
        /(\bSEARCH\s*\(\s*")(\.D\.|\.开始日期|\.结束日期)("\s*,\s*(?:MeasureName|SELECTEDMEASURENAME\s*\(\s*\))\s*,\s*1\s*,\s*0\s*\))|'Calendar'(\[Dates\])?|"(?:[^"\r\n]|"")*"|\/\/[^\r\n]*|\/\*[\s\S]*?\*\//gu,
        (match: string, prefix?: string, literal?: string, suffix?: string, dateColumn?: string) => {
            if (literal) return `${prefix}${replacements.get(literal) ?? literal}${suffix}`
            if (match === "'Calendar'" || dateColumn) return table + (dateColumn ? column : "")
            return match
        },
    )
}

/** 冻结所选 ID、M 分组和计算组参数. 保留显式空分组, 未选项不携带专属参数. */
export function auxiliaryTableRequest(
    queries: TemplateQueryDefinition[],
    draft: Pick<ConfigurationDraft, "templateQueries" | "templateQueryGroups" | "unitMarker" | "dwmqhyMarkers" | "dwmqhyDate" | "calculationGroupPrecedences">,
    dates: readonly DwmqhyDateTable[],
    tables: readonly CalculationGroupPriorityTable[],
) {
    const { templateQueries: selected, templateQueryGroups: groups, unitMarker, dwmqhyMarkers } = draft
    const date = selected.includes("DWMQHY") ? resolveDwmqhyDate(dates, draft.dwmqhyDate) : undefined
    const { explicit } = resolveCalculationGroupPrecedences(queries, selected, draft.calculationGroupPrecedences, tables)
    return {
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
