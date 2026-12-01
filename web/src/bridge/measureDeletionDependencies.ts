/**
 * FilePath    : pbi-utils\web\src\bridge\measureDeletionDependencies.ts
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 核验宿主拒绝删除时提供的有界度量值引用明细.
 */
import type { MeasureDeletionDependencies, MeasureDeletionReference } from "./modelContracts"

const referenceFields = ["targetTable", "targetName", "referencingTable", "referencingName"] as const

/** 核验一条模型引用行; 两端各含长度有效的表名和度量值名. */
function isReference(value: unknown): value is MeasureDeletionReference {
    if (!value || typeof value !== "object" || Array.isArray(value)) return false
    const row = value as Record<string, unknown>
    return (
        Object.keys(row).length === referenceFields.length &&
        referenceFields.every((field) => {
            const name = row[field]
            return typeof name === "string" && name.length >= 1 && name.length <= 512
        })
    )
}

/** 读取当前删除失败的结构化数据; 数据缺失或畸形时保留原桥接错误消息. */
export function parseMeasureDeletionDependencies(value: unknown): MeasureDeletionDependencies | undefined {
    if (!value || typeof value !== "object" || Array.isArray(value)) return
    const { references, hasOtherBlockers, truncated } = value as Record<string, unknown>
    if (
        Object.keys(value).length !== 3 ||
        typeof hasOtherBlockers !== "boolean" ||
        typeof truncated !== "boolean" ||
        !Array.isArray(references) ||
        references.length < 1 ||
        references.length > 128 ||
        !references.every(isReference)
    )
        return
    return { references, hasOtherBlockers, truncated }
}
