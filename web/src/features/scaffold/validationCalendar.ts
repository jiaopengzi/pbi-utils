/**
 * FilePath    : pbi-utils\web\src\features\scaffold\validationCalendar.ts
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 日期表和时间智能的纯参数、字段映射与预算校验.
 */
import type { ScaffoldCalendarOptions } from "./contracts"
import type { ScaffoldValidationInput, ScaffoldValidationIssue } from "./validationTypes"
import { defaultUnitMarker } from "./auxiliaryTables"
import { calendarColumnOutputName, calendarDateColumn, calendarFields, calendarNeedsLunar, selectedCalendarFields } from "./calendarFields"
import { isCalendarStatus, workdayBudget } from "./workdayImport"
import { absent, blank, controls, date, integer, issue, nameKey, objectName, text, validUnitMarker } from "./validationRules"

const percentMarker = ".%"
/** 日期配置与覆盖按当前启用类型检查, 所有列表错误使用一开始的行号定位. */
export function calendarIssue(calendar: ScaffoldCalendarOptions | null): ScaffoldValidationIssue | undefined {
    if (absent(calendar)) return undefined
    if (calendar.kind !== "simple" && calendar.kind !== "full") return issue("calendar", "kind", "CalendarKind")
    if (!objectName(calendar.tableName)) return issue("calendar", "tableName", "Name")
    if (
        calendar.fields !== undefined &&
        (!Array.isArray(calendar.fields) ||
            !calendar.fields.includes("Dates") ||
            new Set(calendar.fields).size !== calendar.fields.length ||
            calendar.fields.some((id) => !calendarFields.some((field) => field.id === id)))
    )
        return issue("calendar", "fields", "CalendarFields")
    if (calendar.numberedColumns !== undefined && typeof calendar.numberedColumns !== "boolean") return issue("calendar", "fields", "Boolean")
    if (
        calendar.workdays !== undefined &&
        (!Array.isArray(calendar.workdays) ||
            calendar.workdays.length > 7 ||
            new Set(calendar.workdays).size !== calendar.workdays.length ||
            calendar.workdays.some((day) => !integer(day, 0, 6)))
    )
        return issue("calendar", "workdays", "CalendarWorkdays")
    const lunar = calendar.fields ? calendarNeedsLunar(calendar.fields) : calendar.kind === "full"
    const min = lunar ? 2000 : 1900,
        max = lunar ? 2099 : 2100
    if (!integer(calendar.startYear, min, max)) return issue("calendar", "startYear", "Range", undefined, { min, max })
    if (!integer(calendar.endYear, min, max)) return issue("calendar", "endYear", "Range", undefined, { min, max })
    if (calendar.startYear > calendar.endYear) return issue("calendar", "endYear", "YearOrder")
    if (absent(calendar.overrides)) return undefined
    if (!Array.isArray(calendar.overrides)) return issue("calendar", "overrides", "Count", undefined, { min: 0, max: 10000 })
    if (calendar.overrides.length > 10000) return issue("calendar", "overrides", "CalendarBudget")
    const dates = new Set<string>()
    for (const [index, item] of calendar.overrides.entries()) {
        const row = index + 1
        if (!item || !Number.isFinite(date(item.date))) return issue("calendar", "overrideDate", "Date", row)
        const year = Number(item.date.slice(0, 4))
        if (year < calendar.startYear || year > calendar.endYear) return issue("calendar", "overrideDate", "OverrideRange", row)
        if (dates.has(item.date)) return issue("calendar", "overrideDate", "Duplicate", row)
        dates.add(item.date)
        if (!isCalendarStatus(item.status)) return issue("calendar", "overrideStatus", "OverrideStatus", row)
        if (
            typeof item.description !== "string" ||
            item.description.length > 200 ||
            controls.test(item.description) ||
            item.description.includes("\uFEFF") ||
            /[\uD800-\uDBFF](?![\uDC00-\uDFFF])|(?<![\uD800-\uDBFF])[\uDC00-\uDFFF]/u.test(item.description)
        )
            return issue("calendar", "overrideDescription", "OverrideDescription", row)
    }
    if (workdayBudget(calendar.overrides)) return issue("calendar", "overrides", "CalendarBudget")
    return undefined
}

/**
 * 校验时间智能选择和实际生成名称的长度, 只从已读元数据及启用的新增配置判断失效绑定.
 * @param input 本次实际启用的配置、已读模板元数据及模板目录.
 * @returns 首个能确定的字段问题, 或 undefined.
 */
export function periodsIssue(
    input: Pick<ScaffoldValidationInput, "periods" | "calendar" | "measures" | "details" | "periodDefinitions">,
): ScaffoldValidationIssue | undefined {
    const { periods, calendar, measures, details, periodDefinitions } = input
    if (absent(periods)) return undefined
    for (const [value, field] of [
        [periods.dateTable, "periodDateTable"],
        [periods.dateColumn, "periodDateColumn"],
        [periods.measureTable, "periodMeasureTable"],
    ] as const)
        if (!objectName(value)) return issue("calendar", field, "Name")
    if (!Array.isArray(periods.baseMeasures) || periods.baseMeasures.length < 1 || periods.baseMeasures.length > 128)
        return issue("calendar", "periodBaseMeasures", "Count", undefined, { min: 1, max: 128 })
    const names = new Set<string>()
    for (const value of periods.baseMeasures) {
        if (!objectName(value)) return issue("calendar", "periodBaseMeasures", "Name")
        const key = nameKey(value)
        if (names.has(key)) return issue("calendar", "periodBaseMeasures", "Duplicate")
        names.add(key)
    }
    if (!Array.isArray(periods.templates) || periods.templates.length > 51) return issue("calendar", "periodTemplates", "Count", undefined, { min: 0, max: 51 })
    if (
        periods.templates.some(
            (value) =>
                typeof value !== "string" ||
                blank(value) ||
                value.length > 100 ||
                controls.test(value) ||
                (periodDefinitions !== undefined && !periodDefinitions.some((item) => item.id === value)),
        )
    )
        return issue("calendar", "periodTemplates", "PeriodTemplate")
    if (!objectName(periods.folder)) return issue("calendar", "periodFolder", "Name")
    if (!text(periods.folder, 200)) return issue("calendar", "periodFolder", "Text", undefined, { max: 200 })
    if (!integer(periods.numberDigits, 0, 8)) return issue("calendar", "periodNumberDigits", "Range", undefined, { min: 0, max: 8 })
    if (!integer(periods.percentDigits, 0, 8)) return issue("calendar", "periodPercentDigits", "Range", undefined, { min: 0, max: 8 })
    const includesPercentMarker = typeof periods.unitMarker === "string" && periods.unitMarker.includes(percentMarker)
    if (periods.enableUnitMarker && includesPercentMarker) return issue("calendar", "periodUnitMarker", "PeriodUnitPercentMarker")
    const configuredMarker = !includesPercentMarker && validUnitMarker(periods.unitMarker) ? periods.unitMarker : ""
    if (periods.enableUnitMarker && configuredMarker === "") return issue("calendar", "periodUnitMarker", "UnitMarker")
    if (periods.templates.length > 0) {
        const unitMarkers = [nameKey(configuredMarker), nameKey(defaultUnitMarker)].filter(Boolean).toSorted((a, b) => b.length - a.length)
        for (const name of periods.baseMeasures) {
            const { stem, unitLength, hasPercent } = periodBaseParts(name, unitMarkers)
            if (blank(stem)) return issue("calendar", "periodBaseMeasures", "Name")
            const numericUnitLength = unitLength || (periods.enableUnitMarker ? configuredMarker.length : 0)
            if (
                periods.templates.some((id) => {
                    const markerLength = id.endsWith(percentMarker) ? 0 : hasPercent ? percentMarker.length : numericUnitLength
                    return stem.length + 4 + id.length + markerLength > 200
                })
            )
                return issue("calendar", "periodBaseMeasures", "PeriodName")
        }
    }
    if (details) {
        const table = details.tables.find((item) => nameKey(item.name) === nameKey(periods.dateTable))
        const generated = !!calendar && nameKey(calendar.tableName) === nameKey(periods.dateTable)
        if (!table && !generated) return issue("calendar", "periodDateTable", "Binding")
        const capability = details.calendarCapabilities?.find((item) => nameKey(item.tableName) === nameKey(periods.dateTable))
        const actualColumn =
            (!generated || capability?.mode === "existing") &&
            table?.columns.some((column) => {
                const mapping = generated ? capability?.columns.find((item) => item.name === column.name) : undefined
                if (mapping && !selectedCalendarFields(calendar!).includes(mapping.field)) return false
                const output = mapping ? calendarColumnOutputName(mapping.field, column.name, calendar!.numberedColumns !== false) : column.name
                return nameKey(output) === nameKey(periods.dateColumn) && column.dataType === "DateTime"
            })
        const generatedColumn = generated && periods.dateColumn === calendarDateColumn(calendar!, capability)
        if (!actualColumn && !generatedColumn) return issue("calendar", "periodDateColumn", "Binding")
        if (
            !details.tables.some((item) => nameKey(item.name) === nameKey(periods.measureTable)) &&
            !(measures !== null && nameKey(periods.measureTable) === "MEASURE") &&
            !(calendar && nameKey(calendar.tableName) === nameKey(periods.measureTable))
        )
            return issue("calendar", "periodMeasureTable", "Binding")
        const available = new Set(
            [...details.tables.flatMap((item) => item.measures), ...(measures?.filter((item) => item.enabled).map((item) => item.name) ?? [])].map(nameKey),
        )
        if (periods.baseMeasures.some((name) => !available.has(nameKey(name)))) return issue("calendar", "periodBaseMeasures", "Binding")
    }
    return undefined
}

/**
 * 读取可继承的单位后缀和固定标记, 与宿主保持同一名称长度预算. 用户业务名称本身不在此改写.
 * @param name 已通过对象名称校验的基础度量值.
 * @param unitMarkers 按长度降序排列且已转换为忽略大小写比较键的非空单位标记.
 * @returns 用于生成长度检查的名称主体、紧邻主体的单位标记长度及内含百分比标记事实.
 */
function periodBaseParts(name: string, unitMarkers: string[]): { stem: string; unitLength: number; hasPercent: boolean } {
    let stem = nameKey(name).replaceAll(percentMarker, "")
    let unitLength = 0
    const hasPercent = name.includes(percentMarker)
    while (stem) {
        const marker = unitMarkers.find((candidate) => stem.endsWith(candidate))
        if (!marker) break
        unitLength = marker.length
        stem = stem.slice(0, -unitLength)
    }
    if (stem.includes(defaultUnitMarker)) {
        unitLength = defaultUnitMarker.length
        stem = stem.replaceAll(defaultUnitMarker, "")
    }
    return { stem, unitLength, hasPercent }
}
