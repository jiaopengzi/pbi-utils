/**
 * FilePath    : pbi-utils\web\src\features\scaffold\validationRules.ts
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 配置校验的宿主兼容文本、数字和字段问题构造规则.
 */
import { dateMillis } from "@/features/sample/presentation"
import type { ScaffoldValidationFields, ScaffoldValidationIssue, ScaffoldValidationStep } from "./validationTypes"
type Message =
    | "Template"
    | "ProjectName"
    | "Output"
    | "Name"
    | "NameRequired"
    | "NameLength"
    | "NameInUse"
    | "TextRequired"
    | "ByteLimit"
    | "TextControl"
    | "Range"
    | "Text"
    | "Count"
    | "Duplicate"
    | "Category"
    | "Formula"
    | "BoundarySpace"
    | "FolderLineBreak"
    | "Date"
    | "DateGap"
    | "YearOrder"
    | "CalendarKind"
    | "OverrideRange"
    | "Boolean"
    | "Binding"
    | "PeriodTemplate"
    | "PeriodName"
    | "PeriodBaseGenerated"
    | "Source"
    | "SourceBaseline"
    | "Package"
    | "Version"
    | "Prerelease"
    | "Baseline"
    | "Seed"
    | "CalendarFields"
    | "CalendarWorkdays"
    | "CalendarBudget"
    | "OverrideDescription"
    | "OverrideStatus"
    | "QueryGroup"
    | "UnitMarker"
    | "DwmqhyMarkerConflict"
    | "DwmqhyDateColumn"
    | "CalculationGroupPrecedence"
    | "CalculationGroupPrecedenceNegative"
    | "CalculationGroupPrecedenceOverflow"
    | "CalculationGroupPrecedenceCollision"
export const controls = /\p{Cc}/u
// 与 .NET Char.IsWhiteSpace 对齐, 不把 JavaScript 额外 trim 的 BOM 当成宿主禁止的空白.
const whiteSpace = /^\p{White_Space}*$/u
export const boundarySpace = /^\p{White_Space}|\p{White_Space}$/u
export const semver = /^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)(-[0-9A-Za-z.-]+)?(\+[0-9A-Za-z.-]+)?$/

/** 生成步骤与字段受类型约束的固定消息, 不包含用户目录、表达式或来源身份. */
export function issue<Step extends ScaffoldValidationStep>(
    step: Step,
    field: ScaffoldValidationFields[Step],
    message: Message,
    row?: number,
    params?: Record<string, string | number>,
): Extract<ScaffoldValidationIssue, { step: Step }> {
    return { step, field, key: `scaffold.validation${message}`, ...(row === undefined ? {} : { row }), ...(params === undefined ? {} : { params }) } as Extract<
        ScaffoldValidationIssue,
        { step: Step }
    >
}
/** 按宿主空白定义检查文本, 非字符串也作为缺失处理. */
export function blank(value: unknown): boolean {
    return typeof value !== "string" || whiteSpace.test(value)
}
/** null 与省略字段沿用宿主可选参数默认值, 不将空字符串或零当成缺失. */
export function absent(value: unknown): value is null | undefined {
    return value === null || value === undefined
}
/** 返回名称的具体错误, 有效时返回 undefined. 长度沿用宿主的 UTF-16 计数. */
export function objectNameError(value: unknown) {
    if (typeof value !== "string" || blank(value)) return "NameRequired"
    if (value.length > 200) return "NameLength"
    if (controls.test(value)) return "TextControl"
    return undefined
}
/** 按模型对象名称边界检查 UTF-16 长度与控制字符, 不禁止已由 DAX 转义支持的标点. */
export function objectName(value: unknown): value is string {
    return objectNameError(value) === undefined
}
/** 分组允许显式空串, 非空值按宿主200个UTF-16字符、无控制字符及非全空白边界校验, 不裁剪业务空格. */
export function queryGroupName(value: unknown): value is string {
    return typeof value === "string" && value.length <= 200 && !controls.test(value) && (value === "" || !blank(value))
}
/** 与宿主共用单行标记边界, 禁止空白值、控制字符及 Unicode 行段分隔符, 保留其余输入. */
export function validUnitMarker(value: unknown): value is string {
    return typeof value === "string" && !blank(value) && !controls.test(value) && !/[\u2028\u2029]/u.test(value)
}
/** 返回缺失文本、超过字节预算或含非法控制字符的具体原因. 合法换行和制表符可通过. */
export function textError(value: unknown, maximum: number) {
    if (typeof value !== "string") return "TextRequired"
    if (new TextEncoder().encode(value).length > maximum) return "ByteLimit"
    if ([...value].some((character) => controls.test(character) && character !== "\r" && character !== "\n" && character !== "\t")) return "TextControl"
    return undefined
}
/** 按宿主 UTF-8 字节预算检查文本, 保留合法换行和制表符. */
export function text(value: unknown, maximum: number): value is string {
    return textError(value, maximum) === undefined
}
/** 输入数字须为有界整数, 不把 NaN、Infinity 或空值转换成零. */
export function integer(value: unknown, min: number, max: number): boolean {
    return typeof value === "number" && Number.isInteger(value) && value >= min && value <= max
}
/** 摘要只验证已读身份的形状, 不把它作为任何文件或来源授权. */
export function digest(value: unknown): boolean {
    return typeof value === "string" && /^[a-f0-9]{64}$/.test(value)
}
/** 返回与宿主序号忽略大小写比较对应的键, 避免 Unicode 大写展开及特殊字符合并. */
export function nameKey(value: string): string {
    return [...value]
        .map((character) => {
            const upper = character.toUpperCase()
            return upper.length === character.length && character !== "ı" && character !== "ſ" ? upper : character
        })
        .join("")
}
/** 读取真实日历日期, 非字符串与非法日期都返回 NaN. */
export function date(value: unknown): number {
    return typeof value === "string" ? dateMillis(value) : NaN
}
