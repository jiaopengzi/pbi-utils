/**
 * FilePath    : pbi-utils\web\src\features\scaffold\mockTemplateQueries.ts
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 显式模拟与测试复用后端 M 目录和 Unit 模板, 保持预览原文一致.
 */
import type { TemplateQueryDefinition } from "./contracts"
import queries from "../../../../src/PbiUtils.Application/Scaffolding/Templates/templateQueries.json"

/** 校验 JSON 目录的 M 对象种类, 将后端 Unit 模板追加为与宿主一致的计算组. */
export const mockTemplateQueries: TemplateQueryDefinition[] = [
    ...queries.map(({ id, kind, queryGroup, expression }): TemplateQueryDefinition => {
        if (kind !== "table" && kind !== "query") throw new Error("Invalid template query kind")
        return { id, kind, queryGroup, expression }
    }),
    { id: "Unit", kind: "calculationGroup", queryGroup: "", expression: import.meta.env.MOCK_UNIT_TMDL },
]
