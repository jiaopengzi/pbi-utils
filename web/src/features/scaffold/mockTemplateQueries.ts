/**
 * FilePath    : pbi-utils\web\src\features\scaffold\mockTemplateQueries.ts
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 显式模拟与测试复用后端 M 目录和 Unit 模板, 并提供生成型计算组的模拟项.
 */
import type { TemplateQueryDefinition } from "./contracts"
import { defaultCalculationGroupPrecedences } from "./calculationGroupPriorities"
import queries from "../../../../src/PbiUtils.Application/Scaffolding/Templates/templateQueries.json"

/** 校验 JSON 目录的 M 对象种类, 提供与宿主相同的可选目录. */
export const mockTemplateQueries: TemplateQueryDefinition[] = [
    ...queries.map(({ id, kind, queryGroup, expression }): TemplateQueryDefinition => {
        if (kind !== "table" && kind !== "query") throw new Error("Invalid template query kind")
        return { id, kind, queryGroup, expression }
    }),
    {
        id: "Unit",
        kind: "calculationGroup",
        queryGroup: "",
        precedence: defaultCalculationGroupPrecedences.Unit,
        expression: import.meta.env.MOCK_UNIT_TMDL.replace(/(\tcalculationGroup\r?\n)/, `$1\t\tprecedence: ${defaultCalculationGroupPrecedences.Unit}\n`),
    },
    {
        id: "DWMQHY",
        kind: "calculationGroup",
        queryGroup: "",
        precedence: defaultCalculationGroupPrecedences.DWMQHY,
        expression: `// Browser fixture: the host generates the complete DWMQHY TMDL.
table DWMQHY
\tcalculationGroup
\t\tprecedence: ${defaultCalculationGroupPrecedences.DWMQHY}
\t\tcalculationItem AC =
\t\t\t\tVAR MeasureName = SELECTEDMEASURENAME ()
\t\t\t\tVAR HasPeriodMarker = FIND ( ".D" & ".", MeasureName & ".", 1, 0 ) > 0
\t\t\t\tVAR HasStartDateMarker = FIND ( ".开始日期" & ".", MeasureName & ".", 1, 0 ) > 0
\t\t\t\tVAR HasEndDateMarker = FIND ( ".结束日期" & ".", MeasureName & ".", 1, 0 ) > 0
\t\t\t\tVAR SelectedEndDate = LASTDATE ( 'Calendar'[Dates] )
\t\t\t\tRETURN CALCULATE ( SELECTEDMEASURE (), ALL ( 'Calendar' ), SelectedEndDate )
\t\tcalculationItem 'DOD%' = SELECTEDMEASURE ()
\t\t\tformatStringDefinition =
\t\t\t\tIF (
\t\t\t\t    FIND ( ".D" & ".", SELECTEDMEASURENAME () & ".", 1, 0 ) > 0,
\t\t\t\t    "0.0%",
\t\t\t\t    SELECTEDMEASUREFORMATSTRING ()
\t\t\t\t)
`,
    },
]
