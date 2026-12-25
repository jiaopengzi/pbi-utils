/**
 * FilePath    : pbi-utils\web\src\features\scaffold\scaffoldMock.ts
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 显式浏览器模拟的脚手架草稿、冻结与创建, 不进行网络或磁盘操作.
 */
import type { ScaffoldPlan, ScaffoldRequest, TemplateMeasureDefinition, UdfSelection } from "./contracts"
import { calendarColumnName, calendarFields, recommendedFields } from "./calendarFields"
import { copy } from "./mockValue"
import { mockThemeColors } from "./mockThemeColors"
import { CalendarMock } from "./calendarMock"
import { UdfMock } from "./udfMock"
import { mockTemplateQueries as templateQueries } from "./mockTemplateQueries"
import { absent, validUnitMarker } from "./validationRules"
import { validDwmqhyMarkers } from "./auxiliaryTables"
import { validDwmqhyDate } from "./dwmqhyDate"
import { validCalculationGroupPrecedences } from "./calculationGroupPriorities"
import brandSvg from "../../../public/branding/logo.svg?raw"

/** 用名称、文本、说明和数据分类构建独立的浏览器模拟默认行. */
function defaultMeasure(name: string, value: string, description: string, dataCategory = "Uncategorized"): TemplateMeasureDefinition {
    return { name, value, description, dataCategory, enabled: true, displayFolder: "模板" }
}
/** 用模拟预览生成与宿主目录相同的项目专用名称, 包含旧中文名称. */
function projectOnlyMeasureNames(): string[] {
    const theme = mockThemeColors({ kind: "defaults" })
    return [...theme.measures.flatMap((row) => [row.name, row.name.replace("颜色.", "主题颜色")]), ...theme.alternateMeasures.map((row) => row.name)]
}

/** 提供显式模拟专用状态机, 不作为缺失宿主时的回退. */
export class ScaffoldMock {
    private calendar = new CalendarMock()
    private udf = new UdfMock()
    private draft = { id: "", revision: 0, value: {} as Record<string, unknown> }
    private plan?: ScaffoldPlan
    private output = ""
    private created = false
    /**
     * 分发脚手架、日历与 UDF 的模拟请求.
     * @param method 模拟桥接方法名.
     * @param params 该方法接收的请求参数.
     * @returns 模拟结果, 或 undefined 以交还原分发器.
     * @throws 脚手架方法未知、草稿过期或不满足操作前置条件时抛出对应错误.
     */
    handle(method: string, params: Record<string, unknown>): unknown {
        if (method.startsWith("calendar.")) return this.calendar.handle(method, params)
        if (method.startsWith("udf.")) return this.udf.handle(method, params)
        if (!method.startsWith("scaffold.")) return undefined
        if (method === "scaffold.templates")
            return {
                isSimulation: true,
                calendarFields: copy(calendarFields),
                templateQueries: copy(templateQueries),
                templateDirectory: "C:/Mock/Templates",
                templates: ["blank"].map((id, index) => ({
                    id,
                    name: id,
                    source: "builtin",
                    baseline: String(index + 1).repeat(64),
                    description: `PBIP · ${id}`,
                    warnings: [],
                })),
                projectOnlyMeasureNames: projectOnlyMeasureNames(),
                defaultMeasures: [
                    defaultMeasure("refresh.time", "", "数据刷新时间"),
                    defaultMeasure("version", "v1.0.0", "项目版本"),
                    defaultMeasure("author", "", "项目作者"),
                    defaultMeasure("logo", brandSvg.replace(/\r\n?/g, "\n"), "品牌标识", "ImageUrl"),
                    defaultMeasure("weburl", "https://jiaopengzi.com", "网站链接", "WebUrl"),
                    defaultMeasure("weburl.text", "焦棚子", "网站文字"),
                    defaultMeasure("weburl.tip", "https://jiaopengzi.com", "网站提示"),
                ],
                periods: [7, 10, 10, 10, 10, 4].flatMap((count, group) =>
                    Array.from({ length: count }, (_, index) => ({
                        id: `${["D", "W", "M", "Q", "H", "Y"][group]}${index + 1}`,
                        group: ["日/当前值", "周", "月", "季度", "半年", "年度"][group],
                        label: `${["日", "周", "月", "季度", "半年", "年度"][group]} ${index + 1}`,
                        description: "",
                    })),
                ),
            }
        if (method === "scaffold.templateDetails")
            return {
                calendarFields: copy(calendarFields),
                calendarCapabilities: [
                    {
                        tableName: "Calendar",
                        mode: "new",
                        fields: [...recommendedFields],
                        columns: [],
                        lockedFields: [{ field: "Dates", reason: "templateReference" }],
                    },
                ],
                tables: [
                    {
                        name: "Calendar",
                        columns: [
                            { name: "Dates", dataType: "DateTime" },
                            ...recommendedFields.map((field) => ({
                                name: calendarColumnName(field, true),
                                dataType: calendarFields.find((item) => item.id === field)!.dataType,
                            })),
                        ],
                        measures: [],
                        isDate: true,
                    },
                    { name: "Measures", columns: [], measures: ["Revenue", "Quantity"], isDate: false },
                ],
                defaultDateTable: "Calendar",
                defaultDateColumn: "C01_Dates",
                defaultMeasureTable: "Measures",
            }
        if (method === "scaffold.openTemplates") return { opened: true, isSimulation: true }
        if (method === "scaffold.openDirectory" || method === "scaffold.openDesktop") {
            if (Object.keys(params).length) throw new Error("INVALID_SCAFFOLD_INPUT")
            if (!this.created) throw new Error("SCAFFOLD_PROJECT_NOT_CREATED")
            return { opened: true, isSimulation: true }
        }
        if (method === "scaffold.chooseOutput") {
            this.output = "C:/Mock/MyPowerBIProject"
            this.plan = undefined
            this.created = false
            return { directory: this.output, selectionId: "mock-selection", isSimulation: true }
        }
        if (method === "scaffold.updateDraft") {
            if (!params.draftId) this.draft = { id: crypto.randomUUID(), revision: 0, value: {} }
            else if (params.draftId !== this.draft.id || params.revision !== this.draft.revision) throw new Error("SCAFFOLD_DRAFT_STALE")
            const section = String(params.section),
                value = copy(params.value)
            if (section === "base") {
                const { unitMarker, dwmqhyMarkers, dwmqhyDate, calculationGroupPrecedences } = value as Partial<ScaffoldRequest>
                if (
                    (!absent(unitMarker) && !validUnitMarker(unitMarker)) ||
                    (!absent(dwmqhyMarkers) && !validDwmqhyMarkers(dwmqhyMarkers)) ||
                    (!absent(dwmqhyDate) && !validDwmqhyDate(dwmqhyDate)) ||
                    (!absent(calculationGroupPrecedences) && !validCalculationGroupPrecedences(calculationGroupPrecedences))
                )
                    throw new Error("INVALID_SCAFFOLD_REQUEST")
                delete this.draft.value.unitMarker
                delete this.draft.value.dwmqhyMarkers
                delete this.draft.value.dwmqhyDate
                delete this.draft.value.calculationGroupPrecedences
                Object.assign(this.draft.value, value)
            } else if (section === "measure") {
                const item = value as { index: number; item: TemplateMeasureDefinition | null }
                const items = this.draft.value.measures as TemplateMeasureDefinition[]
                if (item.item) items[item.index] = item.item
                else items.splice(item.index, 1)
            } else if (section === "workday") (this.draft.value.calendar as { overrides: unknown[] }).overrides.push(value)
            else if (section === "udfFunction") {
                const item = value as UdfSelection & { functionName: string }
                const list = this.draft.value.udfs as UdfSelection[]
                let target = list.find((entry) => entry.source === item.source && entry.packageId === item.packageId)
                if (!target) {
                    target = { ...item, functions: [] }
                    list.push(target)
                }
                target.functions.push(item.functionName)
            } else this.draft.value[section] = value
            this.plan = undefined
            this.draft.revision++
            return { draftId: this.draft.id, revision: this.draft.revision }
        }
        if (method === "scaffold.preview") {
            this.checkDraft(params)
            if (!this.output) throw new Error("SCAFFOLD_OUTPUT_REQUIRED")
            const request = { schemaVersion: 1, ...copy(this.draft.value) } as unknown as ScaffoldRequest
            if (!request.templateQueries?.includes("DWMQHY")) {
                delete request.dwmqhyMarkers
                delete request.dwmqhyDate
            }
            if (request.calculationGroupPrecedences) {
                const priorities = Object.fromEntries(
                    Object.entries(request.calculationGroupPrecedences).filter(([id]) => request.templateQueries?.includes(id)),
                )
                if (Object.keys(priorities).length) request.calculationGroupPrecedences = priorities
                else delete request.calculationGroupPrecedences
            }
            this.plan = {
                id: crypto.randomUUID(),
                digest: "a".repeat(64),
                expiresAt: new Date(Date.now() + 900000).toISOString(),
                outputPath: this.output,
                request,
                entryFile: `pbip/${request.projectName}.pbip`,
                compatibilityLevel: request.sample || request.udfs?.length ? 1702 : 1606,
                files: [
                    {
                        path: "Model/definition/model.tmdl",
                        sha256: "b".repeat(64),
                        bytes: 123,
                        before: "model Template",
                        after: `model ${request.projectName}`,
                    },
                ],
                tables: [{ name: "Calendar", rowCount: 0, bytes: 12, state: "empty" }],
                warnings: [],
                udfFunctions:
                    request.udfs?.flatMap((item) =>
                        item.functions.map((name) => ({
                            name,
                            source: item.source,
                            packageId: item.packageId,
                            version: item.version ?? "1.0.0",
                            isDependency: false,
                        })),
                    ) ?? [],
                isSimulation: true,
            }
            return copy(this.plan)
        }
        if (method === "scaffold.create") {
            this.checkDraft(params)
            const plan = this.plan
            if (!plan || plan.digest !== params.digest) throw new Error("INVALID_SCAFFOLD_PLAN")
            this.plan = undefined
            this.created = true
            return {
                planId: plan.id,
                state: "published",
                projectCreated: true,
                verified: true,
                gitInitialized: plan.request.gitInitialize,
                projectPath: `${plan.outputPath.replace(/[\\/]+$/, "")}/${plan.entryFile}`,
                baselineId: "mock-baseline",
                tables: plan.tables,
                warnings: [],
                isSimulation: true,
            }
        }
        if (method === "scaffold.discard") {
            const discarded = this.plan?.digest === params.digest
            if (discarded) this.plan = undefined
            return { discarded }
        }
        throw new Error("UNKNOWN_METHOD")
    }
    /** 读取和提交始终复核相同草稿身份和版本. */
    private checkDraft(params: Record<string, unknown>): void {
        if (params.draftId !== this.draft.id || params.revision !== this.draft.revision) throw new Error("SCAFFOLD_DRAFT_STALE")
    }
}
