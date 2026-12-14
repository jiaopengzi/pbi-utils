/**
 * FilePath    : pbi-utils\web\src\bridge\configurationMock.ts
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 显式浏览器模拟配置上下文, 隔离新建与当前目标, 不声明真实文件或引擎写入.
 */
import type { ConfigurationContext, Methods, ProjectSnapshot } from "./client"
import type { ScaffoldPeriodOptions, ScaffoldResult, TemplateMeasureDefinition } from "@/features/scaffold/contracts"
import { deselectedPeriodNames, generatedPeriodNameKeys } from "@/features/configuration/periodSelections"
import { mockTemplateQueries } from "@/features/scaffold/mockTemplateQueries"
import { absent, nameKey, queryGroupName, validUnitMarker } from "@/features/scaffold/validationRules"
import { defaultDwmqhyMarkers, defaultUnitMarker, tooltipMeasures, validDwmqhyMarkers } from "@/features/scaffold/auxiliaryTables"
import { validDwmqhyDate } from "@/features/scaffold/dwmqhyDate"
import { isCalculationGroupId, resolveCalculationGroupPrecedences, validCalculationGroupPrecedences } from "@/features/scaffold/calculationGroupPriorities"
import { mockCalculationGroupName } from "./mockCalculationGroupName"
import { previewProject } from "./preview"

/** 提交前冻结的模拟冲突清单, 供交互预览展示与宿主相同的一次性确认. */
export class MockAuxiliaryCollision extends Error {
    constructor(readonly names: string[]) {
        super("CONFIGURATION_AUXILIARY_REPLACEMENT_APPROVAL_REQUIRED")
    }
}

/** 仅在显式 MockTransport 内使用, 所有结果都标记模拟. */
export class ConfigurationMock {
    private created?: ProjectSnapshot
    private createdId = ""
    private currentId = ""
    private currentIdentity = ""
    private measureFiles = new Map<string, { measures: TemplateMeasureDefinition[]; revision: string }>()

    /** 用模拟创建回执建立独立目标, 不替换传输的当前模型. */
    bind(result: ScaffoldResult): void {
        if (!result.projectCreated || !result.verified) return
        this.created = structuredClone(previewProject)
        this.created.projectPath = result.projectPath
        this.created.projectId = crypto.randomUUID()
        this.created.baselineId = result.baselineId ?? crypto.randomUUID()
        this.created.connection = { kind: "pbip", label: "PBIP" }
        this.createdId = crypto.randomUUID()
    }

    /** 返回 target 对应的模拟配置上下文; current 为模拟当前模型, 无新建目标时抛错, 不读取或创建磁盘目录. */
    context(target: "created" | "current", current: ProjectSnapshot): ConfigurationContext {
        const project = target === "created" ? this.created : current
        if (!project) throw new Error("CREATED_PROJECT_NOT_AVAILABLE")
        if (target === "current" && this.currentIdentity !== `${project.projectId}|${project.projectPath}`) {
            this.currentIdentity = `${project.projectId}|${project.projectPath}`
            this.currentId = crypto.randomUUID()
        }
        const tables = project.model.tables.map((table) => ({
            name: table.name,
            columns: table.columns.map((column) => ({ name: column.name, dataType: column.dataType })),
            measures: project.model.measures.filter((measure) => measure.table === table.name).map((measure) => measure.name),
            isDate: table.columns.some((column) => column.dataType === "DateTime"),
            ...(typeof table.calculationGroupPrecedence === "number"
                ? { calculationGroupPrecedence: table.calculationGroupPrecedence, excludeFromDateSelection: true }
                : {}),
        }))
        const date = tables.find((table) => table.isDate)
        const canWrite = !project.connection || ["pbip", "desktop"].includes(project.connection.kind)
        // 显式模拟把内置 Desktop 目标视为已绑定本机文件, model:// 只表示模拟引擎; 真实能力仍完全由宿主核验并发放.
        const canUseMeasureConfig = canWrite && (project.connection?.kind === "desktop" || /\.(pbip|pbix)$/i.test(project.projectPath))
        const targetId = target === "created" ? this.createdId : this.currentId
        const file = this.measureFiles.get(targetId)
        const engine = project.model.templateMeasureConfiguration
        const effective = engine && {
            mode: engine.mode === "config" && canUseMeasureConfig && file ? ("config" as const) : ("tmdl" as const),
            measures: structuredClone(engine.mode === "config" && canUseMeasureConfig && file ? file.measures : engine.measures),
        }
        return {
            targetId,
            project: structuredClone(project),
            details: {
                tables,
                defaultDateTable: date?.name ?? null,
                defaultDateColumn: date?.columns.find((column) => column.dataType === "DateTime")?.name ?? null,
                defaultMeasureTable: tables.find((table) => table.measures.length)?.name ?? null,
                periods: project.model.periods ?? null,
            },
            canWrite,
            canGenerateSample: canWrite && project.projectPath.toLowerCase().endsWith(".pbip"),
            canUseMeasureConfig,
            measureConfiguration: effective ?? null,
            measureConfigurationRevision: canUseMeasureConfig ? (file?.revision ?? "missing") : null,
            configMeasures: canUseMeasureConfig && file ? structuredClone(file.measures) : null,
            measureConfigUnavailableReason: canUseMeasureConfig ? null : "layout",
            isCreatedTarget: target === "created",
            isSimulation: true,
        }
    }

    /** 按 input 的目标、基线、来源修订模拟修改 current 或新建目标, 返回模拟新上下文; 失效或只读输入抛错, 不执行公式或磁盘写入. */
    apply(input: Methods["configuration.apply"]["params"], current: ProjectSnapshot, confirmed = false): ConfigurationContext {
        const target = input.targetId === this.createdId ? "created" : "current"
        const context = this.context(target, current)
        if (context.targetId !== input.targetId) throw new Error("STALE_CONFIGURATION_TARGET")
        if (!context.canWrite) throw new Error("READ_ONLY_MODEL")
        if (context.project.baselineId !== input.baselineId) throw new Error("STALE_BASELINE")
        if (input.section === "sample" && !context.canGenerateSample) throw new Error("PBIP_REQUIRED")
        if (input.request.measures && input.request.measuresMode === "config" && !context.canUseMeasureConfig) throw new Error("PBIP_REQUIRED")
        if (input.request.measures && input.request.measureConfigurationRevision !== context.measureConfigurationRevision)
            throw new Error("STALE_CONFIGURATION_SOURCE")
        const project = target === "created" ? this.created! : current
        const request = input.request
        if (
            input.section !== "auxiliary" &&
            (!absent(request.calculationGroupPrecedences) ||
                !absent(request.calculationGroupBaseMeasures) ||
                !absent(request.reconcileMarkerGroups) ||
                !absent(request.dwmqhyFolder))
        )
            throw new Error("VALIDATION_ERROR")
        if (request.allowPeriodRemoval && !request.periods) throw new Error("VALIDATION_ERROR")
        const periodModel = request.periods ? this.periodModel(project.model, request.periods, request.allowPeriodRemoval === true) : undefined
        if (input.section === "auxiliary") {
            if (request.measures || request.calendar || request.periods || request.udfs || request.sample) throw new Error("VALIDATION_ERROR")
            this.applyAuxiliary(project, request, confirmed)
        }
        if (periodModel) Object.assign(project.model, periodModel)
        if (request.measures) {
            if (request.measuresMode === "config")
                this.measureFiles.set(context.targetId, {
                    measures: structuredClone(request.measures),
                    // 模拟修订仅遵守宿主数据形状, 不宣称对磁盘内容计算过哈希.
                    revision: (crypto.randomUUID() + crypto.randomUUID()).replaceAll("-", ""),
                })
            else this.measureFiles.delete(context.targetId)
            // 模拟只保留模式和参数供上下文回读, 不导入真实配置表或刷新外部文件.
            project.model.templateMeasureConfiguration = { mode: request.measuresMode ?? "tmdl", measures: structuredClone(request.measures) }
            for (const item of request.measures.filter((candidate) => candidate.enabled)) {
                const old = project.model.measures.find((measure) => measure.name === item.name)
                const next = {
                    table: old?.table ?? "Measure",
                    name: item.name,
                    expression: item.isExpression ? item.value : JSON.stringify(item.value),
                    description: item.description,
                    formatString: "",
                    displayFolder: item.displayFolder,
                    isHidden: false,
                }
                if (old) Object.assign(old, next)
                else project.model.measures.push(next)
            }
        }
        project.baselineId = crypto.randomUUID()
        return this.context(target, current)
    }

    /** 计算模拟模型的分度量期间集合, 仅供界面回填及确认验收, 不计算 DAX 或修改真实模型. */
    private periodModel(model: ProjectSnapshot["model"], options: ScaffoldPeriodOptions, allowRemoval: boolean): Partial<ProjectSnapshot["model"]> {
        const { baseMeasures, templates, measureTable } = options
        const inventory = model.periodMeasures ?? []
        const generated = generatedPeriodNameKeys(inventory)
        if (!baseMeasures.length || (baseMeasures.length > 1 && !templates.length) || baseMeasures.some((name) => generated.has(nameKey(name))))
            throw new Error("VALIDATION_ERROR")
        const removed = new Set(deselectedPeriodNames(options, inventory))
        if (removed.size && !allowRemoval) throw new Error("CONFIGURATION_PERIOD_REMOVAL_REQUIRED")
        const periodMeasures = inventory.filter(({ name }) => !removed.has(name))
        const measures = model.measures.filter(({ name }) => !removed.has(name))
        for (const baseMeasure of baseMeasures) {
            for (const templateId of templates) {
                const previous = periodMeasures.find((entry) => nameKey(entry.baseMeasure) === nameKey(baseMeasure) && entry.templateId === templateId)
                if (previous) continue
                const name = `${baseMeasure} ${templateId}`
                if (measures.some((measure) => nameKey(measure.name) === nameKey(name))) throw new Error("CONFIGURATION_OBJECT_CONFLICT")
                periodMeasures.push({ baseMeasure, templateId, name })
                measures.push({
                    table: measureTable,
                    name,
                    expression: "BLANK ()",
                    description: null,
                    formatString: null,
                    displayFolder: options.folder,
                    isHidden: false,
                })
            }
        }
        return { periods: structuredClone(options), periodMeasures, measures }
    }

    /** 按固定目录模拟所选辅助项, 冲突时在任何修改前返回所需确认. 不执行或推断后台模板的数据. */
    private applyAuxiliary(project: ProjectSnapshot, request: Methods["configuration.apply"]["params"]["request"], confirmed: boolean): void {
        const selected = request.templateQueries
        const groups = request.templateQueryGroups ?? {}
        const queries = mockTemplateQueries.filter((query) => selected?.includes(query.id))
        if (
            !selected?.length ||
            selected.length !== queries.length ||
            (!absent(request.unitMarker) && (!selected.includes("Unit") || !validUnitMarker(request.unitMarker))) ||
            (!absent(request.dwmqhyMarkers) && (!selected.includes("DWMQHY") || !validDwmqhyMarkers(request.dwmqhyMarkers))) ||
            (!absent(request.dwmqhyDate) && (!selected.includes("DWMQHY") || !validDwmqhyDate(request.dwmqhyDate))) ||
            (!absent(request.calculationGroupPrecedences) && !validCalculationGroupPrecedences(request.calculationGroupPrecedences, selected)) ||
            Object.entries(groups).some(
                ([id, group]) => !queries.some((query) => query.id === id && query.kind !== "calculationGroup") || !queryGroupName(group),
            )
        )
            throw new Error("VALIDATION_ERROR")
        const priorities = resolveCalculationGroupPrecedences(
            mockTemplateQueries,
            selected,
            Object.fromEntries(Object.entries(request.calculationGroupPrecedences ?? {}).map(([id, value]) => [id, String(value)])),
            project.model.tables,
        )
        if (priorities.issues.length) throw new Error("VALIDATION_ERROR")
        const existing = new Set(project.model.existingAuxiliaryIds ?? [])
        const tables = new Map(project.model.tables.map((table) => [table.name.toLowerCase(), table]))
        const conflicts = selected.filter((id) => tables.has(id.toLowerCase()) || existing.has(id))
        const tips = selected.includes("DWMQHY") ? tooltipMeasures : []
        if (!absent(request.dwmqhyFolder) && (!tips.length || !request.dwmqhyFolder.trim() || !queryGroupName(request.dwmqhyFolder)))
            throw new Error("VALIDATION_ERROR")
        const measures = project.model.measures
        const byName = new Map(measures.map((item) => [nameKey(item.name), item]))
        for (const name of tips) if (byName.has(nameKey(name))) conflicts.push(name)
        const changes = new Map<string, string>()
        const bases = request.calculationGroupBaseMeasures ?? {}
        if (Object.keys(bases).some((key) => !isCalculationGroupId(key) || !selected.includes(key))) throw new Error("VALIDATION_ERROR")
        const priorSettings = project.model.auxiliarySettings
        const confirmedGroups = new Set(request.reconcileMarkerGroups ?? [])
        if (
            request.reconcileMarkerGroups &&
            (!confirmedGroups.size ||
                confirmedGroups.size !== request.reconcileMarkerGroups.length ||
                request.reconcileMarkerGroups.some((id) => !isCalculationGroupId(id) || !bases[id]?.length))
        )
            throw new Error("VALIDATION_ERROR")
        const differences = priorSettings?.markerDifferences ?? []
        const units = new Set(bases.Unit?.map(nameKey))
        const periods = new Set(bases.DWMQHY?.map(nameKey))
        for (const key of new Set([...units, ...periods])) {
            const item = byName.get(key)
            if (!item?.isCalculationGroupBase || selected.includes(item.table)) throw new Error("VALIDATION_ERROR")
            let oldUnit = priorSettings?.unitMarker
            let oldPeriod = priorSettings?.dwmqhyMarkers?.period
            for (const diff of differences) {
                if (!diff.measures.includes(item.name)) continue
                if ((diff.group === "Unit" ? units : periods).has(key) && !confirmedGroups.has(diff.group)) throw new Error("CONFIGURATION_AUXILIARY_CONFLICT")
                if (diff.group === "Unit") oldUnit = diff.marker
                else oldPeriod = diff.marker
            }
            changes.set(
                item.name,
                mockCalculationGroupName(
                    item.name,
                    oldUnit,
                    oldPeriod,
                    units.has(key) ? (request.unitMarker ?? defaultUnitMarker) : undefined,
                    periods.has(key) ? (request.dwmqhyMarkers ?? defaultDwmqhyMarkers).period : undefined,
                ),
            )
        }
        const finalNames = measures.map(({ name }) => nameKey(changes.get(name) ?? name))
        if (new Set(finalNames).size !== measures.length || finalNames.some((name) => name.length > 200)) throw new Error("CONFIGURATION_AUXILIARY_CONFLICT")
        if (conflicts.length && !confirmed) throw new MockAuxiliaryCollision(conflicts)
        for (const query of queries) {
            existing.add(query.id)
            const previous = tables.get(query.id.toLowerCase())
            const partition = query.kind === "calculationGroup" ? "CalculationGroupSource" : "MPartitionSource"
            const precedence = isCalculationGroupId(query.id) ? priorities.effective[query.id] : undefined
            if (previous && (query.kind === "query" || !previous.partitionKinds.includes(partition))) {
                // 明确跨类型覆盖时移除旧表的模拟元数据与度量值; 未建模的外部依赖仍由真实宿主裁决.
                project.model.tables = project.model.tables.filter((table) => table !== previous)
                project.model.measures = project.model.measures.filter((measure) => measure.table.toLowerCase() !== query.id.toLowerCase())
            } else if (previous) {
                if (precedence !== undefined) previous.calculationGroupPrecedence = precedence
                continue
            }
            if (query.kind !== "query") {
                project.model.tables.push({
                    name: query.id,
                    description: null,
                    isHidden: false,
                    columns: [],
                    partitionKinds: [partition],
                    ...(precedence !== undefined ? { calculationGroupPrecedence: precedence } : {}),
                })
            }
        }
        for (const [name, next] of changes) byName.get(nameKey(name))!.name = next
        const expressions = ["SELECTEDVALUE ( 'DWMQHY'[DWMQHY] )", '"开始日期"', '"结束日期"', "SELECTEDVALUE ( 'DWMQHY'[说明] )"]
        for (const [index, name] of tips.entries()) {
            const old = byName.get(nameKey(name))
            const fields = {
                displayFolder: request.dwmqhyFolder ?? "DWMQHY",
                expression: "\n" + expressions[index],
                isHidden: false,
                isCalculationGroupBase: false,
            }
            if (old) Object.assign(old, fields)
            else {
                if (!tables.has("measure") && !project.model.tables.some((table) => table.name === "Measure"))
                    project.model.tables.push({ name: "Measure", description: null, isHidden: false, columns: [], partitionKinds: ["MPartitionSource"] })
                project.model.measures.push({ name, table: "Measure", description: null, formatString: null, ...fields })
            }
        }
        project.model.auxiliarySettings ??= { templateQueryGroups: {} }
        const settings = project.model.auxiliarySettings
        for (const query of queries) {
            if (query.kind !== "calculationGroup") settings.templateQueryGroups[query.id] = request.templateQueryGroups?.[query.id] ?? query.queryGroup
        }
        if (selected.includes("Unit")) settings.unitMarker = request.unitMarker ?? defaultUnitMarker
        if (selected.includes("DWMQHY")) {
            settings.dwmqhyMarkers = { ...(request.dwmqhyMarkers ?? defaultDwmqhyMarkers) }
            settings.dwmqhyDate = request.dwmqhyDate
        }
        if (differences.length)
            settings.markerDifferences = differences
                .map((item) => ({
                    group: item.group,
                    marker: item.marker,
                    measures: item.measures
                        .filter((name) => !confirmedGroups.has(item.group) || !(item.group === "Unit" ? units : periods).has(nameKey(name)))
                        .map((name) => changes.get(name) ?? name),
                }))
                .filter((item) => item.measures.length)
        project.model.existingAuxiliaryIds = [...existing]
    }

    /** 仅模拟完成尾部保存, 不重新应用任何配置. */
    recover(input: Methods["configuration.complete"]["params"], current: ProjectSnapshot): ConfigurationContext {
        const target = input.targetId === this.createdId ? "created" : "current"
        const context = this.context(target, current)
        if (context.targetId !== input.targetId) throw new Error("STALE_CONFIGURATION_TARGET")
        if (context.project.baselineId !== input.baselineId) throw new Error("STALE_BASELINE")
        const project = target === "created" ? this.created! : current
        project.hasPendingChanges = false
        project.saveResult = null
        return this.context(target, current)
    }
}
