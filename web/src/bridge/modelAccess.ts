/**
 * FilePath    : pbi-utils\web\src\bridge\modelAccess.ts
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 当前模型来源的统一显示能力判断, 后端仍独立验证写入权限.
 */
import type { ProjectSnapshot } from "./client"

export type DateRelationship = Pick<ProjectSnapshot["model"]["relationships"][number], "fromTable" | "fromColumn" | "toTable" | "toColumn" | "isActive">
export type ReportSkip = { table: string; status: "used" | "unknown"; references: string[] }

/** 前缀忽略大小写且后缀非空. 保留原名用于确认和精确提交. */
export function isLocalDateTable(name: string): boolean {
    const prefix = "localdatetable_"
    return name.slice(0, prefix.length).toLowerCase() === prefix && !!name.slice(prefix.length).trim()
}

/** 仅宿主标注且目标是唯一日期表端点的配套关系可随目标解除. 缺失、错配或两端均为日期表时保护整条关系. */
export function variationTarget(link: ProjectSnapshot["model"]["relationships"][number]): string | undefined {
    const target = link.localDateVariationTable?.toLowerCase()
    if (!target) return
    const endpoints = [link.fromTable, link.toTable].filter(isLocalDateTable)
    return endpoints.length === 1 && endpoints[0]?.toLowerCase() === target ? target : undefined
}

/** 同时列出独立关系和报表保护原因. 仅已核实当前报表无引用且没有独立关系的日期表可进入确认. */
export function localDateTables(project: ProjectSnapshot) {
    const { tables, relationships, relationshipCount } = project.model
    const links: DateRelationship[] = []
    const sources = new Map<string, string[]>()
    for (const link of relationships) {
        if (!isLocalDateTable(link.fromTable) && !isLocalDateTable(link.toTable)) continue
        const target = variationTarget(link)
        if (!target) {
            links.push(link)
            continue
        }
        // 配套关系的另一端只用于定位业务列, 不写回报表引用或参与核验状态判断.
        const fields = sources.get(target) ?? []
        fields.push(link.fromTable.toLowerCase() === target ? `${link.toTable}[${link.toColumn}]` : `${link.fromTable}[${link.fromColumn}]`)
        sources.set(target, fields)
    }
    const linked = new Set(links.flatMap((link) => [link.fromTable.toLowerCase(), link.toTable.toLowerCase()]))
    const complete = relationshipCount === relationships.length
    const removable: string[] = []
    const reportSkips: ReportSkip[] = []
    for (const { name, localDateReport: report } of tables) {
        if (!isLocalDateTable(name)) continue
        if (report?.status !== "clear" || !Array.isArray(report.references) || report.references.length) {
            const references = [...new Set([...(report?.references ?? []), ...(sources.get(name.toLowerCase()) ?? [])])]
            reportSkips.push({ table: name, status: report?.status === "used" ? "used" : "unknown", references })
        } else if (complete && !linked.has(name.toLowerCase())) removable.push(name)
    }
    return { complete, links, removable, reportSkips }
}

/** 本地 PBIP 和 Desktop 可编辑; 旧在线快照默认只读, 不推断远端写权限. */
export function isReadOnlyProject(project: ProjectSnapshot): boolean {
    return project.connection ? !["pbip", "desktop"].includes(project.connection.kind) : project.projectPath.startsWith("model://")
}

/** 仅宿主已绑定的本机 Desktop 在线模型采用直接提交语义, 不把旧在线或离线文件推断为 Desktop. */
export function isConnectedDesktopProject(project?: ProjectSnapshot): boolean {
    return project?.connection?.kind === "desktop" && project.projectPath.startsWith("model://")
}

/** 未知提交或 Desktop 提交后尚无完整引擎回读时保持待核验; 无错误码不等于已取得完成证据. */
export function requiresModelVerification(project?: ProjectSnapshot): boolean {
    return (
        project?.saveResult?.errorCode?.includes("NEEDS_VERIFICATION") === true ||
        (isConnectedDesktopProject(project) && project?.saveResult?.modelSaved === true && !project.saveResult.desktopSynchronized)
    )
}

/** 任一未完成草稿、权威保存错误或缺失的提交回读证据均阻止继续写入, 不把 Desktop 手动文件保存当作挂起. */
export function hasPendingModelUpdate(project?: ProjectSnapshot): boolean {
    return project?.hasPendingChanges === true || !!project?.saveResult?.errorCode || requiresModelVerification(project)
}

/** 按目标判断本轮权威修改完成; Desktop 仅要求模型提交, 文件保存仍保留真实布尔值, 待核验和未完成草稿一律拒绝. */
export function isModelUpdateComplete(project: ProjectSnapshot): boolean {
    const result = project.saveResult
    return (
        !hasPendingModelUpdate(project) &&
        (!result || (result.modelSaved && result.desktopSynchronized && (isConnectedDesktopProject(project) || result.fileSaved)))
    )
}
