/**
 * FilePath    : pbi-utils\web\src\features\scaffold\validation.ts
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 新建与模型配置纯校验入口, 按流程顺序返回首个问题.
 */
import type { ScaffoldValidationInput, ScaffoldValidationIssue } from "./validationTypes"
export type { ScaffoldValidationFields, ScaffoldValidationStep, ScaffoldValidationIssue, ScaffoldValidationInput } from "./validationTypes"
import { blank, boundarySpace, controls, digest, issue, objectName, queryGroupName, validUnitMarker } from "./validationRules"
import { conflictingDwmqhyMarkers, defaultDwmqhyMarkers, defaultUnitMarker, dwmqhyMarkerFields } from "./auxiliaryTables"
import { resolveDwmqhyDate } from "./dwmqhyDate"
import { resolveCalculationGroupPrecedences } from "./calculationGroupPriorities"
import { calendarIssue, periodsIssue } from "./validationCalendar"
import { sampleIssue, measuresIssue, udfIssue } from "./validationSections"
/** 校验基础模板、单目录名称、宿主目录及已选辅助表分组, 不触碰文件系统或未选草稿. */
export function validateScaffoldBase(
    input: Pick<ScaffoldValidationInput, "template" | "projectName" | "output"> & AuxiliaryValidationInput,
): Extract<ScaffoldValidationIssue, { step: "template" }> | undefined {
    const { template, projectName, output } = input
    if (!template || !objectName(template.id) || !digest(template.baseline)) return issue("template", "templateId", "Template")
    if (
        blank(projectName) ||
        projectName.length > 100 ||
        boundarySpace.test(projectName) ||
        projectName.endsWith(".") ||
        controls.test(projectName) ||
        /[<>:"/\\|?*]/.test(projectName) ||
        projectName === "." ||
        projectName === ".." ||
        /^(?:CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])$/i.test(projectName.split(".")[0]!)
    )
        return issue("template", "projectName", "ProjectName")
    if (blank(output)) return issue("template", "output", "Output")
    return auxiliaryTableIssue(input)
}
type AuxiliaryValidationInput = Pick<
    ScaffoldValidationInput,
    | "templateQueries"
    | "templateQueryGroups"
    | "templateQueryDefinitions"
    | "unitMarker"
    | "dwmqhyMarkers"
    | "dwmqhyFolder"
    | "dwmqhyDate"
    | "dwmqhyDates"
    | "calculationGroupPrecedences"
    | "calculationGroupTables"
>

/** 按目录顺序校验已选项的分组、计算组标记及日期绑定, 让错误定位到相应输入, 未选项只保留草稿. */
export function auxiliaryTableIssue(input: AuxiliaryValidationInput): Extract<ScaffoldValidationIssue, { step: "template" }> | undefined {
    const queries = input.templateQueryDefinitions ?? []
    const priorities = resolveCalculationGroupPrecedences(
        queries,
        input.templateQueries ?? [],
        input.calculationGroupPrecedences ?? {},
        input.calculationGroupTables ?? [],
    )
    for (const [index, query] of queries.entries()) {
        if (!input.templateQueries?.includes(query.id)) continue
        if (query.kind === "calculationGroup") {
            const priorityIssue = priorities.issues.find(({ group }) => group === query.id)
            if (priorityIssue?.kind === "invalid") return issue("template", "calculationGroupPrecedence", priorityIssue.message, index + 1)
            if (priorityIssue?.kind === "collision")
                return issue("template", "calculationGroupPrecedence", "CalculationGroupPrecedenceCollision", index + 1, priorityIssue)
            if (query.id === "Unit" && !validUnitMarker(input.unitMarker ?? defaultUnitMarker)) return issue("template", "unitMarker", "UnitMarker", index + 1)
            if (query.id === "DWMQHY") {
                if (input.dwmqhyFolder !== undefined && (blank(input.dwmqhyFolder) || !queryGroupName(input.dwmqhyFolder)))
                    return issue("template", "dwmqhyFolder", "Name", index + 1)
                const markers = input.dwmqhyMarkers ?? defaultDwmqhyMarkers
                const invalid = dwmqhyMarkerFields.find(({ key }) => !validUnitMarker(markers[key]))
                if (invalid) return issue("template", invalid.field, "UnitMarker", index + 1)
                const [conflict] = conflictingDwmqhyMarkers(markers)
                if (conflict) return issue("template", conflict.field, "DwmqhyMarkerConflict", index + 1)
                const date = resolveDwmqhyDate(input.dwmqhyDates ?? [], input.dwmqhyDate)
                if (!date.column) return issue("template", "dwmqhyDateColumn", "DwmqhyDateColumn", index + 1)
            }
            continue
        }
        const value = input.templateQueryGroups && Object.hasOwn(input.templateQueryGroups, query.id) ? input.templateQueryGroups[query.id] : query.queryGroup
        if (!queryGroupName(value)) return issue("template", "templateQueryGroups", "QueryGroup", index + 1)
    }
    return undefined
}
/** 按可见流程顺序返回首个确定输入错误; null 表示关闭配置, 不推断宿主安全或网络错误. */
export function validateScaffold(input: ScaffoldValidationInput): ScaffoldValidationIssue | undefined {
    return validateScaffoldBase(input) ?? validateConfiguration(input)
}

/** 对现有模型与新建共用可选段校验, 目标授权和基线完全由宿主负责. */
export function validateConfiguration(
    input: Pick<ScaffoldValidationInput, "sample" | "measures" | "calendar" | "periods" | "udfs" | "details" | "periodDefinitions">,
): ScaffoldValidationIssue | undefined {
    return sampleIssue(input.sample) ?? measuresIssue(input.measures) ?? calendarIssue(input.calendar) ?? periodsIssue(input) ?? udfIssue(input.udfs)
}
