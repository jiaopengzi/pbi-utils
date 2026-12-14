/**
 * FilePath    : pbi-utils\web\src\bridge\mockCalculationGroupName.ts
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 浏览器模拟应用后按计算组配置更新示例度量值名称.
 */
import { defaultDwmqhyMarkers, defaultUnitMarker, hasMeasureMarker } from "@/features/scaffold/auxiliaryTables"

/** 保留匹配到的原始大小写, 只在标记交界处理句点. */
function append(text: string, found?: string, requested?: string): string {
    const keep = !requested || requested === found
    const marker = keep ? found : requested
    if (!marker || (!keep && hasMeasureMarker(text, marker))) return text
    return text + (text.endsWith(".") && marker.startsWith(".") ? marker.slice(1) : marker)
}

/** 仅模拟宿主的可识别后缀处理. 未选组保留原标记, 真实模型改名、冲突及引用校验由宿主负责. */
export function mockCalculationGroupName(
    name: string,
    oldUnit: string | null | undefined,
    oldPeriod: string | undefined,
    unit?: string,
    period?: string,
): string {
    const currentUnit = oldUnit ?? unit
    const currentPeriod = oldPeriod ?? period
    let stem = name
    const ends = (suffix: string) => stem.endsWith(suffix)
    const defaultPeriodWithDot = defaultDwmqhyMarkers.period + "."
    if (period && oldPeriod?.startsWith(".") && ends(defaultPeriodWithDot + oldPeriod))
        stem = stem.slice(0, -defaultPeriodWithDot.length - oldPeriod.length) + oldPeriod
    if (unit && oldUnit?.startsWith(".") && currentPeriod?.endsWith(".") && ends(defaultUnitMarker + currentPeriod + oldUnit))
        stem = stem.slice(0, -defaultUnitMarker.length - currentPeriod.length - oldUnit.length) + oldUnit + currentPeriod

    /** 后一个标记若以点起始, 前一个标记可和它共享分隔点. */
    function match(marker?: string, following?: string): number {
        if (!marker) return 0
        if (ends(marker)) return marker.length
        return following?.startsWith(".") && marker.endsWith(".") && ends(marker.slice(0, -1)) ? marker.length - 1 : 0
    }
    let unitLast = false
    let foundUnit: string | undefined
    let foundPeriod: string | undefined
    for (let index = 0; index < 2; index++) {
        const u = foundUnit ? 0 : match(currentUnit, foundPeriod)
        const p = foundPeriod ? 0 : match(currentPeriod, foundUnit)
        const length = Math.max(u, p)
        if (!length || length === stem.length) break
        const suffix = stem.slice(-length)
        stem = stem.slice(0, -length)
        if (u >= p) {
            unitLast = index === 0 && !(stem.endsWith(".") && suffix.startsWith("."))
            foundUnit = suffix.length === currentUnit?.length ? suffix : suffix + "."
        } else foundPeriod = suffix.length === currentPeriod?.length ? suffix : suffix + "."
    }
    /** 仅改动完整的内部段, 右侧已有分隔点留给后面的标记或业务后缀. */
    function interior(original?: string | null, found?: string, requested?: string) {
        if (found || !requested || !original?.startsWith(".") || original.length < 2 || original === requested) return []
        const index = stem.lastIndexOf(original.endsWith(".") ? original : original + ".")
        return index < 0 ? [] : [{ index, original, requested }]
    }
    const units = interior(oldUnit, foundUnit, unit)
    const periods = interior(oldPeriod, foundPeriod, period)
    let limit = stem.length
    for (const { index, original, requested } of [...units, ...periods].toSorted((a, b) => b.index - a.index)) {
        const length = original.endsWith(".") ? original.length - 1 : original.length
        if (index + length > limit) throw new Error("CONFIGURATION_AUXILIARY_CONFLICT")
        limit = index
        stem = stem.slice(0, index) + (requested.endsWith(".") ? requested.slice(0, -1) : requested) + stem.slice(index + length)
    }
    if (unitLast && foundPeriod) return append(append(stem, foundPeriod, period), foundUnit, unit)
    return append(append(stem, foundUnit, units.length ? undefined : unit), foundPeriod, periods.length ? undefined : period)
}
