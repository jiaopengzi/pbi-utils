/**
 * FilePath    : pbi-utils\web\src\features\scaffold\contracts.ts
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 精确映射共享脚手架与函数包 DTO, 不提供任意文件路径能力.
 */
import type { ProjectSnapshot, SampleDataOptions } from "@/bridge/client"
/** 选择模板存储模式; 公式在两种模式中均直接写入度量正文. */
export type TemplateMeasureMode = "tmdl" | "config"
export interface TemplateMeasureDefinition {
    name: string
    value: string
    /** true 将 value 直接写入模型的 DAX 正文, 省略或 false 表示文本. */
    isExpression?: boolean
    dataCategory: string
    enabled: boolean
    description: string
    displayFolder: string
}
export interface PbipTemplateInfo {
    id: string
    name: string
    source: string
    baseline: string
    description: string
    warnings: string[]
}
export interface ScaffoldPeriodTemplate {
    id: string
    group: string
    label: string
    description: string
}

/** 权威模型已核验的时间智能输出及其基础度量归属. */
export interface ScaffoldPeriodMeasureInfo {
    baseMeasure: string
    templateId: string
    name: string
}
/** 固定业务状态值, 仅展示标签随界面语言变化. */
export const calendarStatuses = ["工作日", "周末", "补班", "调休", "假期"] as const
export type CalendarStatus = (typeof calendarStatuses)[number]
export interface WorkdayOverride {
    date: string
    status: CalendarStatus
    description: string
}
export interface ScaffoldCalendarOptions {
    kind: string
    startYear: number
    endYear: number
    tableName: string
    overrides: WorkdayOverride[]
    fields?: string[]
    numberedColumns?: boolean
    workdays?: number[]
}
/** 宿主权威字段目录, 序号与稳定语义永不随筛选或语言变化. */
export interface CalendarFieldDefinition {
    id: string
    number: number
    dataType: string
    group: string
    description: string
    sortBy?: string | null
    requiresLunar: boolean
}
/** 只展示宿主核验的原列映射和必需字段, 不根据列名前缀推断归属. */
export interface CalendarCapability {
    tableName: string
    mode: "new" | "existing" | "replace"
    fields: string[]
    columns: { field: string; name: string }[]
    lockedFields: { field: string; reason: string }[]
    dateColumn?: string | null
    warning?: string | null
    options?: ScaffoldCalendarOptions | null
}
/** 预览上下文只引用宿主已有目标或精确模板基线, 不携带路径及列映射权限. */
export type CalendarPreviewContext =
    | { kind: "template"; templateId: string; templateBaseline: string }
    | { kind: "model"; targetId: string; baselineId: string }
/** 函数和调用均为宿主生成的完整原文, 摘要只对应此次输入而非写入授权. */
export interface CalendarCodeProgram {
    relationshipConflicts?: CalendarRelationshipConflict[]
    functionName: string
    functionExpression: string
    invocationExpression: string
    inputDigest: string
    contextBaseline: string
    generatorVersion: string
    isSimulation?: boolean
}
/** 仅失去端点的一侧提供完整目录中的实际输出名. */
export interface CalendarRelationshipEndpoint {
    table: string
    column: string
    candidates?: string[] | null
}
export interface CalendarRelationshipConflict {
    name: string
    from: CalendarRelationshipEndpoint
    to: CalendarRelationshipEndpoint
    definitionTmdl: string
}
export interface CalendarRelationshipResolution {
    name: string
    action: "remove" | "replace"
    fromColumn?: string
    toColumn?: string
}
export interface ScaffoldPeriodOptions {
    dateTable: string
    dateColumn: string
    measureTable: string
    baseMeasures: string[]
    templates: string[]
    folder: string
    numberDigits: number
    percentDigits: number
}
export interface UdfSelection {
    source: string
    packageId: string
    version: string | null
    functions: string[]
    baseline: string | null
    sourceBaseline?: string | null
    catalogBaseline?: string | null
}
/** 完整本地目录的宿主状态, 时间只表示最后成功更新. */
export interface UdfCatalogStatus {
    initialized: boolean
    baseline: string | null
    retrievedAt: string | null
    packageCount: number
    versionCount: number
    functionCount: number
    usedMirror?: boolean
}
export interface UdfSourceEntry {
    id: string
    name: string
    baseUrl: string | null
    baseline: string | null
    kind: "builtin" | "local" | "custom"
    protocol: "git"
    gitRef?: string | null
}
export interface ScaffoldRequest {
    schemaVersion: number
    templateId: string
    templateBaseline: string
    projectName: string
    locale: string
    gitInitialize: boolean
    measures: TemplateMeasureDefinition[] | null
    measuresMode?: TemplateMeasureMode
    sample: SampleDataOptions | null
    calendar: ScaffoldCalendarOptions | null
    periods: ScaffoldPeriodOptions | null
    udfs: UdfSelection[] | null
    templateQueries?: string[] | null
    templateQueryGroups?: Record<string, string> | null
    unitMarker?: string | null
    dwmqhyMarkers?: DwmqhyMarkers | null
    dwmqhyDate?: DwmqhyDate | null
    calculationGroupPrecedences?: CalculationGroupPrecedences | null
}
export type CalculationGroupId = "Unit" | "DWMQHY"
/** 可选的计算组优先级覆盖, 只随实际选择提交. */
export type CalculationGroupPrecedences = Partial<Record<CalculationGroupId, number>>
/** DWMQHY 计算项引用的实际日期表及其日期列. */
export interface DwmqhyDate {
    table: string
    column: string
}
/** 计算组按字面匹配度量值名称的三个标记. */
export interface DwmqhyMarkers {
    period: string
    startDate: string
    endDate: string
}
/** 宿主固定查询目录, 原文供预览复制与创建共用, 不接受网页编辑代码. */
export interface TemplateQueryDefinition {
    id: string
    kind: "table" | "query" | "calculationGroup"
    queryGroup: string
    expression: string
    precedence?: number
}
export interface ScaffoldTableResult {
    name: string
    rowCount: number
    bytes: number
    state: string
}
export interface ScaffoldPlan {
    id: string
    digest: string
    expiresAt: string
    outputPath: string
    request: ScaffoldRequest
    entryFile: string
    files: { path: string; sha256: string; bytes: number; before?: string | null; after?: string | null }[]
    tables: ScaffoldTableResult[]
    warnings: string[]
    compatibilityLevel: number
    udfFunctions?: { name: string; source: string; packageId: string; version: string; isDependency: boolean }[] | null
    isSimulation?: boolean
}
export interface ScaffoldResult {
    planId: string
    state: string
    projectCreated: boolean
    verified: boolean
    gitInitialized: boolean
    projectPath: string
    baselineId: string | null
    tables: ScaffoldTableResult[]
    warnings: string[]
    errorCode?: string | null
    isSimulation?: boolean
}
export interface ModelConfigurationCatalog {
    tables: {
        name: string
        columns: { name: string; dataType: string }[]
        measures: string[]
        isDate: boolean
        excludeFromDateSelection?: boolean
        calculationGroupPrecedence?: number | null
    }[]
    defaultDateTable: string | null
    defaultDateColumn: string | null
    defaultMeasureTable: string | null
    calendarFields?: CalendarFieldDefinition[]
    calendarCapabilities?: CalendarCapability[]
    periods?: ScaffoldPeriodOptions | null
}
/** 模板与当前模型共用中性目录形状, 保留原类型名兼容已有桥接. */
export type TemplateDetails = ModelConfigurationCatalog
export interface UdfPackageSummary {
    id: string
    version: string
    description: string
}
export interface UdfPackage {
    id: string
    /** 仅内置 DAXLib 详情由宿主提供固定官网地址. */
    officialDocumentationUrl?: string
    readmeImages?: Record<string, string>
    version: string
    hash: string
    description: string
    readme: string
    licenseFiles: Record<string, string>
    dependencies: { id: string; version: string }[]
    functions: { name: string; expression: string; description: string; annotations: Record<string, string> }[]
    retrievedAt: string
    fromCache: boolean
    /** 精确版本目录最后修改 Git commit 的 committer 时间; 无法证明时为 null, 不借用缓存时间. */
    committedAt: string | null
    metadata?: UdfPackageMetadata | null
}
/** 包内作者/分类与可选安全本地图标; 旧完整缓存可以没有此元数据. */
export interface UdfPackageMetadata {
    authors: string
    tags: string[]
    releaseNotes: string
    projectUrl: string | null
    repositoryUrl: string | null
    iconDataUrl?: string | null
}
/** 当前页以精确包为最小单元, 不携 README、许可或表达式. */
export interface UdfCatalogPackage {
    id: string
    version: string
    hash: string
    description: string
    authors: string
    tags: string[]
    /** 精确版本目录最后修改 Git commit 的 committer 时间; 无法证明时为 null, 不借用缓存时间. */
    committedAt: string | null
    iconKey: string | null
    functionCount: number
}
/** 单个有界传输页; nextOffset 按实际包数量前进, 前端补足当前显示页. */
export interface UdfPackagePage {
    items: UdfCatalogPackage[]
    total: number
    nextOffset: number | null
    status: UdfCatalogStatus
}
/** 图标只接受宿主返回的身份及包内PNG数据, 不接受网页URL或路径. */
export interface UdfCatalogIcon {
    key: string
    dataUrl: string | null
}
/** 本地函数依赖绑定精确来源、版本及内容基线. */
export interface LocalUdfDependency {
    source: string
    packageId: string
    version: string
    function: string
    baseline: string | null
    sourceBaseline?: string | null
}
export interface LocalUdfDefinition {
    schemaVersion: 1
    name: string
    version: string
    tmdl: string
    description: string
    dependencies: LocalUdfDependency[]
    metadata?: LocalUdfMetadata
    imageDraftId?: string
}
export interface LocalUdfMetadata {
    authors: string
    description: string
    tags: string
    releaseNotes?: string
    projectUrl?: string
    repositoryUrl?: string
    iconDataUrl?: string
    icon?: "/icon.png"
}
export interface LocalUdfEntry {
    id: string
    baseline: string
    definition: LocalUdfDefinition
    updatedAt?: string | null
    installTmdl?: string
    readmeImages?: Record<string, string>
    readmeImageNextOffset?: number
    readmeImagePaths?: Record<string, string>
}
/** 本地函数与跨包前置函数都保留宿主选定的精确版本. */
export interface LocalUdfExportFunction {
    name: string
    version: string
}
/** 宿主按版本清单和本地库交集计算的候选. 空版本表示未选取或无对应记录. */
export interface LocalUdfExportCandidate extends LocalUdfExportFunction {
    previousVersion: string
    latestStable: string
    versions: string[]
    status: "added" | "kept" | "upgraded" | "downgraded" | "changed" | "removed" | "available" | "missing"
    autoIncluded: boolean
    dependencies: LocalUdfExportFunction[]
}
/** 宿主按依赖顺序返回的包或包外本地函数. 未确定本地包归属时只展示函数名和函数版本. */
export interface LocalUdfInstallStep {
    source: "local" | "daxlib" | "custom"
    packageId: string | null
    version: string
    functions: string[]
}
export interface LocalUdfExportPackage {
    packageId: string
    version: string
    /** 清单内本轮新增或变更的字段. 图标文件内容变化也会列出 icon. */
    manifestChanges: string[]
    functions: LocalUdfExportFunction[]
    prerequisites: LocalUdfExportFunction[]
    installationOrder: LocalUdfInstallStep[]
    candidates: LocalUdfExportCandidate[]
    indexMode: "create" | "update" | "append" | "prepend"
    indexMarkdown: string
}
export interface LocalUdfExportIssue {
    code:
        | "empty"
        | "noMatchingFunctions"
        | "missing"
        | "dependency"
        | "cycle"
        | "conflict"
        | "excluded"
        | "versionConflict"
        | "unknownReference"
        | "sourceConflict"
        | "packageCycle"
        | "missingDependency"
        | "dependencyChanged"
        | "externalChanged"
        | "externalMissing"
        | "catalogMissing"
        | "catalogChanged"
    packageId: string
    name: string
    detail: string
}
/** 新建包清单所需的公开字段. 客户端不能指定输出文件名、路径或覆盖已有清单. */
export interface LocalUdfExportManifest {
    id: string
    version: string
    authors: string
    description: string
}
/** 仅提交用户对默认选择的修改. 未列出沿用默认, 显式空版本代表排除. */
export interface LocalUdfExportOptions {
    /** 在选中的根目录创建一个包. 与 manifests 互斥. */
    manifest?: LocalUdfExportManifest
    /** 仅包含已勾选的精确命名空间. 即使只选择一个包也使用独立子目录. */
    manifests?: LocalUdfExportManifest[]
    upgradeStable?: boolean
    choices?: (LocalUdfExportFunction & { packageId: string })[]
    indexPosition?: "append" | "prepend"
}
/** 宿主选择的仓库及复核后的导出范围. 页面仅以 digest 确认本次选择, 不提交路径或函数定义. */
export interface LocalUdfExport {
    directory: string
    /** 空目录必须先填清单. 已识别包时允许只导出原有包. */
    needsManifest: boolean
    /** 仅含可新增的命名空间. 既有子包从首次预览的 packages 读取. */
    suggestedPackageIds: string[]
    /** 按可新增的命名空间提供可编辑的作者建议. 无作者的命名空间不返回键. */
    suggestedPackageAuthors: Record<string, string>
    /** 仅当命名空间只含一个函数且其首选版本有摘要时, 按包 ID 提供可编辑的单行包说明. */
    suggestedPackageDescriptions: Record<string, string>
    packages: LocalUdfExportPackage[]
    files: string[]
    overwriteFiles: string[]
    removedFiles: string[]
    unchangedFiles: string[]
    issues: LocalUdfExportIssue[]
    digest: string
    isSimulation?: boolean
}
export interface DraftIdentity {
    draftId: string
    revision: number
}
export interface ScaffoldMethods {
    "calendar.preview": {
        params: { context: CalendarPreviewContext; calendar: ScaffoldCalendarOptions; locale: "zh-cn" | "en-us" }
        result: CalendarCodeProgram
    }
    "calendar.parseWorkdays": {
        params: { text: string; delimiter: "csv" | "tsv"; startYear: number; endYear: number }
        result: { overrides: WorkdayOverride[] }
    }
    "scaffold.templates": {
        params: Record<string, never>
        result: {
            templates: PbipTemplateInfo[]
            defaultMeasures: TemplateMeasureDefinition[]
            projectOnlyMeasureNames: string[]
            templateQueries: TemplateQueryDefinition[]
            measurePreferencesWarning?: string | null
            periods: ScaffoldPeriodTemplate[]
            calendarFields?: CalendarFieldDefinition[]
            templateDirectory: string
            git?: { available: boolean; reason?: string | null }
            isSimulation?: boolean
        }
    }
    "scaffold.templateDetails": { params: { templateId: string; templateBaseline: string }; result: TemplateDetails }
    "scaffold.chooseOutput": { params: Record<string, never>; result: { directory: string; selectionId: string; isSimulation?: boolean } }
    "scaffold.openTemplates": { params: Record<string, never>; result: { opened: boolean; isSimulation?: boolean } }
    "scaffold.openDirectory": { params: Record<string, never>; result: { opened: boolean; isSimulation?: boolean } }
    "scaffold.openDesktop": { params: Record<string, never>; result: { opened: boolean; project: ProjectSnapshot; isSimulation?: boolean } }
    "scaffold.updateDraft": { params: { draftId?: string; revision?: number; section: string; value: unknown }; result: DraftIdentity }
    "scaffold.preview": { params: DraftIdentity & { projectOnlyMeasureIndexes?: number[] }; result: ScaffoldPlan }
    "scaffold.create": { params: DraftIdentity & { digest: string }; result: ScaffoldResult }
    "scaffold.discard": { params: { digest: string }; result: { discarded: boolean } }
    "udf.catalog": {
        params: {
            action: "status" | "search" | "dependencyOptions" | "versions" | "package" | "packages" | "icon" | "tmdl"
            catalogBaseline?: string | null
            offset?: number
            limit?: number
            source?: string
            sourceBaseline?: string | null
            query?: string
            includeReadmeImages?: boolean
            packageId?: string
            version?: string
            packageVersions?: Record<string, string>
            iconKey?: string
        }
        result: {
            total?: number
            nextOffset?: number | null
            status?: UdfCatalogStatus
            packages?: UdfPackageSummary[]
            versions?: string[]
            package?: UdfPackage
            fromCache?: boolean
            retrievedAt?: string | null
            packagePage?: UdfPackagePage
            dependencyPage?: {
                items: Pick<LocalUdfDependency, "function" | "version" | "packageId" | "baseline">[]
                total: number
                nextOffset: number | null
                status: UdfCatalogStatus
            }
            icon?: UdfCatalogIcon
            id?: string
            version?: string
            hash?: string
            tmdl?: string
        }
    }
    "udf.catalogRefresh": { params: { source?: string; sourceBaseline?: string | null }; result: UdfCatalogStatus & { fellBackToMirror?: boolean } }

    "udf.sources": { params: Record<string, never>; result: { items: UdfSourceEntry[]; preferGitHub: boolean } }
    "udf.daxlibPolicySave": { params: { preferGitHub: boolean }; result: { preferGitHub: boolean } }
    "udf.sourceSave": {
        params: { name: string; baseUrl: string; id?: string; baseline?: string; protocol?: "git"; gitRef?: string | null }
        result: UdfSourceEntry
    }
    "udf.sourceDelete": { params: { id: string; baseline: string; confirm: true }; result: { deleted: boolean } }
    "udf.localList": { params: Record<string, never>; result: { items: LocalUdfEntry[] } }
    "udf.localExportPreview": { params: Record<string, never> | { digest: string; options: LocalUdfExportOptions }; result: LocalUdfExport }
    "udf.localExport": { params: { digest: string; allowOverwrite: boolean; allowRemoval: boolean }; result: LocalUdfExport }
    "udf.localGet": {
        params: { id: string; includeInstallTmdl?: boolean; includeReadmeImages?: boolean; imageOffset?: number; includeReadmeImagePaths?: boolean }
        result: LocalUdfEntry
    }
    "udf.localSave": { params: { id?: string; baseline?: string; fork?: boolean; definition: LocalUdfDefinition }; result: LocalUdfEntry }
    "udf.localImageSave": {
        params: { dataUrl: string; draftId: string; name: string; version: string; id?: string; baseline?: string; requireExistingDraft?: boolean }
        result: { path: string }
    }
    "udf.localImageDiscard": { params: { draftId: string; id?: string; baseline?: string }; result: { discarded: boolean } }
    "udf.localDelete": { params: { id: string; baseline: string; confirm: true }; result: { deleted: boolean } }
}
