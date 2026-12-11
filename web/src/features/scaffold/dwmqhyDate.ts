/**
 * FilePath    : pbi-utils\web\src\features\scaffold\dwmqhyDate.ts
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 从权威模板或模型元数据解析 DWMQHY 日期角色与生成日期字段.
 */
import { calendarColumnName, calendarColumnOutputName, calendarDateColumn, calendarFields, selectedCalendarFields } from "./calendarFields"
import type { DwmqhyDate, ScaffoldCalendarOptions, TemplateDetails } from "./contracts"
import { nameKey, objectName } from "./validationRules"

export interface DwmqhyDateTable {
    name: string
    columns: string[]
}

/** 仅公开 DateTime 列; 新建开启日期生成时, 同名表使用本轮实际生成字段而非原模板列. */
export function dwmqhyDateTables(details?: TemplateDetails, calendar?: ScaffoldCalendarOptions, selectedHelpers: readonly string[] = []): DwmqhyDateTable[] {
    if (!details) return []
    const excluded = new Set(selectedHelpers.map(nameKey))
    const tables = details.tables
        .filter((table) => !table.excludeFromDateSelection && !excluded.has(nameKey(table.name)))
        .map(({ name, columns }) => ({
            name,
            columns: columns.filter(({ dataType }) => dataType === "DateTime").map((column) => column.name),
        }))
    if (!calendar || !objectName(calendar.tableName) || excluded.has(nameKey(calendar.tableName))) return tables.filter(({ columns }) => columns.length > 0)
    const wanted = nameKey(calendar.tableName)
    const capability = details.calendarCapabilities?.find(({ tableName }) => nameKey(tableName) === wanted)
    const selected = new Set(selectedCalendarFields(calendar))
    const dates = (details.calendarFields ?? calendarFields).filter(({ id, dataType }) => id !== "Dates" && selected.has(id) && dataType === "DateTime")
    const columns = [
        calendarDateColumn(calendar, capability),
        ...dates.map(({ id }) => {
            const currentName = capability?.mode === "existing" ? capability.columns.find((column) => column.field === id)?.name : undefined
            return currentName
                ? calendarColumnOutputName(id, currentName, calendar.numberedColumns === true)
                : calendarColumnName(id, calendar.numberedColumns === true)
        }),
    ]
    const previous = tables.find(({ name }) => nameKey(name) === wanted)
    if (previous) previous.columns = [...new Set(columns)]
    else tables.push({ name: calendar.tableName, columns: [...new Set(columns)] })
    return tables.filter((table) => table.columns.length > 0)
}

/** 仅未编辑的草稿使用常规默认; 已选项失效时留空待用户处理, 不改写草稿或切换目标. */
export function resolveDwmqhyDate(tables: readonly DwmqhyDateTable[], draft?: DwmqhyDate): DwmqhyDate {
    const table = tables.find(({ name }) => nameKey(name) === nameKey(draft?.table ?? "Calendar"))
    const column = table?.columns.find((name) => nameKey(name) === nameKey(draft?.column ?? "Dates"))
    return { table: (draft || column) && table ? table.name : "", column: column ?? "" }
}

/** 模拟桥接核对与宿主相同的输入形状, 实际名称仍依赖本次模板或模型元数据. */
export function validDwmqhyDate(value: unknown): value is DwmqhyDate {
    if (typeof value !== "object" || value === null || Object.keys(value).length !== 2) return false
    const { table, column } = value as Partial<DwmqhyDate>
    return objectName(table) && objectName(column)
}
