/**
 * FilePath    : pbi-utils\web\src\features\scaffold\mockThemeColors.ts
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 仅供显式浏览器模拟的主题色样例, 真实文件定位与合并由宿主执行.
 */
import type { Methods } from "@/bridge/methods"
type Theme = Methods["configuration.themeColors"]
const defaults = [
    "1E2F56",
    "C19220",
    "2D1F58",
    "154D4D",
    "C1401F",
    "188838",
    "AAAAAA",
    "333333",
    "188818",
    "DD8800",
    "BB1818",
    "276EDF",
    "7DA8EE",
    "DDEEFF",
    "DDEEFF",
]
const modern = ["118DFF", "12239E", "E66C37", "6B007B", "E044A7", "744EC2", "D9B300", "D64550", "9FD89F", "FDCFB4", "EEACB2"]
const samples = {
    fluent2: [...modern, "D4EDFC", "FAFAFA", "FCE4D6", "FF7F48"],
    classic2026: [...modern, "118DFF", "D9B300", "DEEFFF", "FF7F48"],
    classic2018: [
        "01B8AA",
        "374649",
        "FD625E",
        "F2C80F",
        "5F6B6D",
        "8AD4EB",
        "FE9666",
        "A66999",
        "3BB44A",
        "F2C811",
        "E81123",
        "01B8AA",
        "F5D33F",
        "FD625E",
        "FF7F48",
    ],
}
const keys = ["good", "neutral", "bad", "maximum", "center", "minimum", "null"]
const suffixes = ["1", "2", "3", "4", "5", "6", "7", "8", "较好", "一般", "较差", "最大值", "中间值", "最小值", "空值"]

/** 模拟默认色、示例报表和常见导出字段, 输入无效时显式拒绝, 不访问本机路径. */
export function mockThemeColors(params: Theme["params"]): Theme["result"] {
    const source = params.kind === "model" ? "report" : params.kind
    let raw: Record<string, unknown> = {}
    if (params.kind === "json") {
        try {
            raw = JSON.parse(params.json)
            if (!raw || Array.isArray(raw) || typeof raw !== "object") throw new Error("INVALID_THEME_JSON")
        } catch {
            throw new Error("INVALID_THEME_JSON")
        }
    }
    const baseTheme =
        params.kind === "json"
            ? (params.baseTheme ?? (typeof raw.baseTheme === "string" ? raw.baseTheme : null))
            : params.kind === "model"
              ? "Fluent2-CY26SU11"
              : null
    const sample =
        baseTheme === "fluent2" || baseTheme === "Fluent2-CY26SU11"
            ? samples.fluent2
            : baseTheme === "classic2026" || baseTheme === "CY26SU11"
              ? samples.classic2026
              : baseTheme === "classic2018" || baseTheme === "CY18SU07"
                ? samples.classic2018
                : undefined
    const missing: number[] = []
    const colors = suffixes.map((_, i) => {
        const key = keys[i - 8]
        const color = key ? raw[key] : Array.isArray(raw.dataColors) ? raw.dataColors[i] : undefined
        if (source === "json" && !sample && color === undefined) missing.push(i)
        const value = color === undefined ? "#" + (sample ?? defaults)[i] : color
        if (typeof value !== "string" || !/^#[0-9a-f]{3}(?:[0-9a-f]{3})?$/i.test(value)) throw new Error("INVALID_THEME_JSON")
        return (value.length === 4 ? value.replace(/[0-9a-f]/gi, "$&$&") : value).toUpperCase()
    })

    /** 用同一批模拟色值生成指定语言的模板, 两种语言均按固定槽位顺序返回. */
    function localized(english: boolean): Theme["result"]["measures"] {
        return suffixes.map((suffix, i) => {
            const key = keys[i - 8]
            const label = key ? key[0]!.toUpperCase() + key.slice(1) : suffix
            return {
                name: english ? "Color." + label : "颜色." + suffix,
                value: colors[i]!,
                isExpression: false,
                dataCategory: "Uncategorized",
                enabled: true,
                description: english ? (key ? label + " theme color" : "Theme color " + label) : key ? key + "，" + suffix : "主题颜色" + suffix,
                displayFolder: english ? "Theme" : "主题",
            }
        })
    }

    const english = params.namingLanguage === "en"
    const measures = localized(english)
    return { source, baseTheme, measures, alternateMeasures: localized(!english), defaulted: missing.map((i) => measures[i]!.name) }
}
