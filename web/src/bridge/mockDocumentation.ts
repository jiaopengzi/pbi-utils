/**
 * FilePath    : pbi-utils\web\src\bridge\mockDocumentation.ts
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 为显式浏览器预览提供双语文档样本, 不联网、不写入目录或模拟成功回执.
 */
import type { DocumentationQuery, DocumentationPage } from "./documentationContracts"

const samples = [
    {
        language: "dax",
        name: "SUM",
        slug: "sum-function-dax",
        category: "Aggregation",
        zhCategory: "聚合",
        summary: "Adds the values of a column.",
        zhSummary: "汇总列中的数值。",
        guide: "https://dax.guide/sum/",
    },
    {
        language: "dax",
        name: "SUMX",
        slug: "sumx-function-dax",
        category: "Aggregation",
        zhCategory: "聚合",
        summary: "Evaluates an expression for each row and sums its values.",
        zhSummary: "对每一行计算表达式并求和。",
        guide: "https://dax.guide/sumx/",
    },
    {
        language: "dax",
        name: "ABS",
        slug: "abs-function-dax",
        category: "Math and trigonometry",
        zhCategory: "数学和三角",
        summary: "Returns the absolute value of a number.",
        zhSummary: "返回数值的绝对值。",
        guide: "https://dax.guide/abs/",
    },
    {
        language: "m",
        name: "#table",
        slug: "sharptable",
        category: "Table",
        zhCategory: "表",
        summary: "Creates a table from columns and rows.",
        zhSummary: "用列和行创建表。",
        guide: null,
    },
    {
        language: "m",
        name: "Table.SelectRows",
        slug: "table-selectrows",
        category: "Table",
        zhCategory: "表",
        summary: "Keeps the rows that match a condition.",
        zhSummary: "保留满足条件的行。",
        guide: null,
    },
    {
        language: "m",
        name: "List.Count",
        slug: "list-count",
        category: "List",
        zhCategory: "列表",
        summary: "Counts the items in a list.",
        zhSummary: "计算列表中的项数。",
        guide: null,
    },
]
/** 根据预览查询参数投影固定样本, 分组计数仅受搜索词影响. 真实版本由宿主获取与校验. */
export function mockDocumentationQuery(params: DocumentationQuery): DocumentationPage {
    const zh = params.locale !== "en-us"
    const term = params.search?.trim().toLowerCase() ?? ""
    const groups = new Map<string, DocumentationPage["groups"][number]>()
    const rows: DocumentationPage["rows"] = []
    for (const sample of samples.filter((item) => item.language === (params.language ?? "dax")).toSorted((a, b) => a.name.localeCompare(b.name))) {
        const category = zh ? sample.zhCategory : sample.category
        const summary = zh ? sample.zhSummary : sample.summary
        if (!`${sample.name} ${summary}`.toLowerCase().includes(term)) continue
        const key = params.view === "alpha" ? sample.name.charAt(0) : sample.category
        const group = groups.get(key) ?? { key, label: params.view === "alpha" ? key : category, count: 0 }
        group.count++
        groups.set(key, group)
        if (params.group && params.group !== key) continue
        const path = (sample.language === "dax" ? "dax/" : "powerquery-m/") + sample.slug
        rows.push({
            name: sample.name,
            category,
            summary,
            chineseUrl: "https://learn.microsoft.com/zh-cn/" + path,
            englishUrl: "https://learn.microsoft.com/en-us/" + path,
            guideUrl: sample.guide,
        })
    }
    const offset = params.offset ?? 0
    return {
        version: "2026-12-01T00:00:00Z",
        attribution: zh ? "预览文档目录，双语简介由 pbi-utils 编写" : "Preview function catalog. Bilingual summaries by pbi-utils.",
        total: rows.length,
        groups: [...groups.values()],
        rows: rows.slice(offset, offset + (params.limit ?? 40)),
    }
}
