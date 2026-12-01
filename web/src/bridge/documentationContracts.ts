/**
 * FilePath    : pbi-utils\web\src\bridge\documentationContracts.ts
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 定义随包文档的分页读取及语言投影.
 */
export interface DocumentationQuery {
    language?: "dax" | "m"
    view?: "category" | "alpha"
    locale?: "zh-cn" | "en-us"
    group?: string
    search?: string
    offset?: number
    limit?: number
}
export interface DocumentationPage {
    version: string
    attribution: string
    total: number
    groups: { key: string; label: string; count: number }[]
    rows: { name: string; category: string; summary: string; chineseUrl: string; englishUrl: string; guideUrl: string | null }[]
}
