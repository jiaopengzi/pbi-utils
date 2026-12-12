/**
 * FilePath    : pbi-utils\web\src\features\scaffold\calculationGroupPriorities.ts
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 计算组优先级输入、同批冲突检查与只读 TMDL 绑定.
 */
import type { CalculationGroupId, CalculationGroupPrecedences, TemplateQueryDefinition } from "./contracts"
import { nameKey } from "./validationRules"

export type CalculationGroupPrecedenceDraft = Partial<Record<CalculationGroupId, string>>
export const defaultCalculationGroupPrecedences = { Unit: 90, DWMQHY: 60 } as const
export interface CalculationGroupPriorityTable {
    name: string
    calculationGroupPrecedence?: number | null
}

type PrecedenceInputError = "CalculationGroupPrecedence" | "CalculationGroupPrecedenceNegative" | "CalculationGroupPrecedenceOverflow"
type PrecedenceIssue =
    | { group: CalculationGroupId; kind: "invalid"; message: PrecedenceInputError }
    | { group: CalculationGroupId; kind: "collision"; owner: string; priority: number }

export const maximumCalculationGroupPrecedence = 2147483647

/** 仅固定目录中的两个计算组允许编辑优先级. */
export function isCalculationGroupId(id: string): id is CalculationGroupId {
    return id === "Unit" || id === "DWMQHY"
}

/** 保留编辑中的原始文本, 只接受引擎支持的完整非负整数作为写入值. */
export function parseCalculationGroupPrecedence(raw: string): number | undefined {
    return calculationGroupPrecedenceError(raw) === undefined ? Number(raw) : undefined
}

/** 文本编辑过程中允许空值或单个前置正负号, 最终整数再由完整校验检查. */
export function isCalculationGroupPrecedenceEdit(value: string): boolean {
    return /^[+-]?[0-9]*$/u.test(value)
}

/** 宿主使用 int32; 不接受浮点数、字符串及超出边界的数字. */
function validPrecedence(value: unknown): value is number {
    return typeof value === "number" && Number.isInteger(value) && value >= 0 && value <= maximumCalculationGroupPrecedence
}

/** 区分未填完整、负数与超过 Int32 上限, 两个表单入口共用相同提示. */
export function calculationGroupPrecedenceError(raw: string): PrecedenceInputError | undefined {
    if (!raw || !isCalculationGroupPrecedenceEdit(raw) || raw === "-" || raw === "+") return "CalculationGroupPrecedence"
    const value = Number(raw)
    if (value < 0) return "CalculationGroupPrecedenceNegative"
    return value > maximumCalculationGroupPrecedence ? "CalculationGroupPrecedenceOverflow" : undefined
}

/** 模拟桥接按同一白名单验证优先级对象, 有选择时额外核对脚手架或当前模型的实际选集. */
export function validCalculationGroupPrecedences(value: unknown, selected?: readonly string[]): value is CalculationGroupPrecedences {
    if (typeof value !== "object" || value === null || Array.isArray(value)) return false
    return Object.entries(value).every(([id, precedence]) => isCalculationGroupId(id) && (!selected || selected.includes(id)) && validPrecedence(precedence))
}

/** 先保留外部与本批显式/已有优先级, 再为新计算组按目录顺序选择第一个可用默认值. */
export function resolveCalculationGroupPrecedences(
    queries: readonly TemplateQueryDefinition[],
    selected: readonly string[],
    draft: CalculationGroupPrecedenceDraft,
    tables: readonly CalculationGroupPriorityTable[],
): { effective: CalculationGroupPrecedences; explicit: CalculationGroupPrecedences; issues: PrecedenceIssue[] } {
    const existing = tables.filter(({ calculationGroupPrecedence }) => validPrecedence(calculationGroupPrecedence))
    const candidates = queries.filter(
        ({ id, kind }) => kind === "calculationGroup" && isCalculationGroupId(id) && selected.includes(id),
    ) as (TemplateQueryDefinition & { id: CalculationGroupId })[]
    const replaced = new Set(queries.filter(({ id }) => selected.includes(id)).map(({ id }) => nameKey(id)))
    const assigned = new Map(existing.filter(({ name }) => !replaced.has(nameKey(name))).map((table) => [table.calculationGroupPrecedence!, table.name]))
    const effective: CalculationGroupPrecedences = {}
    const explicit: CalculationGroupPrecedences = {}
    const issues: PrecedenceIssue[] = []
    const defaults: typeof candidates = []
    for (const candidate of candidates) {
        const { id } = candidate
        const raw = draft[id]
        const message = raw === undefined ? undefined : calculationGroupPrecedenceError(raw)
        if (message) {
            issues.push({ group: id, kind: "invalid", message })
            continue
        }
        const value = raw === undefined ? existing.find(({ name }) => nameKey(name) === nameKey(id))?.calculationGroupPrecedence : Number(raw)
        if (value === undefined || value === null) {
            defaults.push(candidate)
            continue
        }
        if (raw !== undefined) explicit[id] = value
        const owner = assigned.get(value)
        if (owner !== undefined) issues.push({ group: id, kind: "collision", owner, priority: value })
        else assigned.set(value, id)
        effective[id] = value
    }
    for (const { id, precedence } of defaults) {
        let value = precedence ?? defaultCalculationGroupPrecedences[id]
        while (assigned.has(value)) value++
        assigned.set(value, id)
        effective[id] = value
    }
    return { effective, explicit, issues }
}

/** 只改受信 TMDL 计算组声明的优先级, 应在插入用户标记及日期标识符之前调用. */
export function bindCalculationGroupPrecedence(template: string, precedence: number): string {
    return template.replace(/^(\t\tprecedence:[ \t]*)-?\d+$/m, (_, prefix: string) => `${prefix}${precedence}`)
}
