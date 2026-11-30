/**
 * FilePath    : pbi-utils\web\src\features\configuration\periodSelections.ts
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 按基础度量值读取权威期间集合, 管理同目标刷新与移除确认使用的选择.
 */
import type { ScaffoldPeriodMeasureInfo, ScaffoldPeriodOptions } from "../scaffold/contracts"
import { nameKey } from "../scaffold/validationRules"

/** 返回已核验生成项的完整名称比较键, 供筛选基础度量和拒绝过期选择. */
export function generatedPeriodNameKeys(entries: readonly ScaffoldPeriodMeasureInfo[]): ReadonlySet<string> {
    return new Set(entries.map(({ name }) => nameKey(name)))
}

/** 在已核验模型输出中按基础度量值分组, 用同一比较规则匹配选项和请求. */
export function periodsByBase(entries: readonly ScaffoldPeriodMeasureInfo[]): Map<string, ScaffoldPeriodMeasureInfo[]> {
    const grouped = new Map<string, ScaffoldPeriodMeasureInfo[]>()
    for (const entry of entries) {
        const key = nameKey(entry.baseMeasure)
        const outputs = grouped.get(key)
        if (outputs) outputs.push(entry)
        else grouped.set(key, [entry])
    }
    return grouped
}

/** 返回单选基础度量值的实际输出, 零选和多选从空的期间集合开始. */
export function selectedBasePeriods(bases: string[], grouped: ReadonlyMap<string, ScaffoldPeriodMeasureInfo[]>): readonly ScaffoldPeriodMeasureInfo[] {
    return bases.length === 1 ? (grouped.get(nameKey(bases[0]!)) ?? []) : []
}

/** 将实际输出转换为唯一的可选期间 ID, 保留宿主目录顺序. */
export function ownedPeriodIds(entries: readonly ScaffoldPeriodMeasureInfo[]): string[] {
    return [...new Set(entries.map(({ templateId }) => templateId))]
}

/** 对比两个已验证的选择集合, 忽略同一成员的展示顺序. */
export function samePeriodSelection(previous: string[], next: string[]): boolean {
    return previous.length === next.length && previous.every((id) => next.includes(id))
}

/** 确认当前模型仅选中合格基础度量且存在可执行操作, 单选有现存期间时允许申请清空. */
export function canApplyPeriods(options: ScaffoldPeriodOptions, entries: readonly ScaffoldPeriodMeasureInfo[]): boolean {
    const bases = options.baseMeasures
    const generated = generatedPeriodNameKeys(entries)
    return (
        bases.length > 0 &&
        bases.every((name) => !generated.has(nameKey(name))) &&
        (options.templates.length > 0 || (bases.length === 1 && entries.some(({ baseMeasure }) => nameKey(baseMeasure) === nameKey(bases[0]!))))
    )
}

/** 返回所选基础度量下未勾选的实际度量值名称, 供冻结后的一次删除确认使用. */
export function deselectedPeriodNames(options: ScaffoldPeriodOptions | null | undefined, entries: readonly ScaffoldPeriodMeasureInfo[]): string[] {
    if (!options) return []
    const bases = new Set(options.baseMeasures.map(nameKey))
    const templates = new Set(options.templates)
    return entries.filter(({ baseMeasure, templateId }) => bases.has(nameKey(baseMeasure)) && !templates.has(templateId)).map(({ name }) => name)
}
