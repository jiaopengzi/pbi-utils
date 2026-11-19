/**
 * FilePath    : pbi-utils\web\src\features\scaffold\auxiliaryTables.ts
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 从两个入口的相同目录与草稿生成辅助表请求及 Unit 标记预览.
 */
import type { TemplateQueryDefinition } from "./contracts"
import type { ConfigurationDraft } from "../configuration/draft"

export const defaultUnitMarker = ".unit"

/** 替换固定 Unit 模板的 SEARCH 参数, 仅转义已校验标记的字面通配符与 DAX 双引号, 不解释替换值中的美元符号. */
export function unitPreview(template: string, marker: string): string {
    const escaped = marker.replaceAll("~", "~~").replaceAll("*", "~*").replaceAll("?", "~?").replaceAll('"', '""')
    return template.replaceAll(`SEARCH ( "${defaultUnitMarker}", MeasureName, 1, 0 )`, () => `SEARCH ( "${escaped}", MeasureName, 1, 0 )`)
}

/** 冻结所选 ID、M 项的有效分组和 Unit 的原始标记. 保留显式空分组, 未选项不携带专属参数. */
export function auxiliaryTableRequest(
    queries: TemplateQueryDefinition[],
    draft: Pick<ConfigurationDraft, "templateQueries" | "templateQueryGroups" | "unitMarker">,
) {
    const { templateQueries: selected, templateQueryGroups: groups, unitMarker } = draft
    return {
        ...(selected.includes("Unit") ? { unitMarker } : {}),
        templateQueries: [...selected],
        templateQueryGroups: Object.fromEntries(
            queries
                .filter((query) => query.kind !== "calculationGroup" && selected.includes(query.id))
                .map((query) => [query.id, groups[query.id] ?? query.queryGroup]),
        ),
    }
}
