/**
 * FilePath    : pbi-utils\web\src\features\scaffold\udfLocalExportMock.ts
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 在浏览器中模拟本地函数版本选择和一次确认. 不访问目录、Git 或模型.
 */
import type { LocalUdfEntry, LocalUdfExport, LocalUdfExportCandidate, LocalUdfExportOptions, LocalUdfExportPackage } from "./contracts"
import { copy } from "./mockValue"
import { groupLocalUdfPackages } from "./udfLocalPackages"
import { latestStableUdfVersion, sortUdfVersions } from "./udfVersions"

/** 模拟目录仅按函数名前缀分组, 真实包身份来自宿主读取的清单. */
function mockPackageId(name: string): string {
    return name.split(".").slice(0, -1).join(".") || "Local"
}

/** 以模拟的上次导出版本、当前精确版本和本地基线生成状态标签. */
function mockVersionStatus(previous: LocalUdfEntry | undefined, current: LocalUdfEntry | undefined, version: string): LocalUdfExportCandidate["status"] {
    if (!version) return previous ? "removed" : "available"
    if (!current) return "missing"
    if (!previous) return "added"
    if (previous.definition.version === version) return previous.baseline === current.baseline ? "kept" : "changed"
    return sortUdfVersions([previous.definition.version, version])[0] === version ? "upgraded" : "downgraded"
}

/** 仅由显式 mock 传输持有. 模拟上次导出选择, 包文件和冲突只作交互演示. */
export class LocalUdfExportMock {
    private plan?: LocalUdfExport
    private saved = new Map<string, LocalUdfEntry>()

    /** 修改本地定义后旧预览不可确认. */
    invalidate(): void {
        this.plan = undefined
    }
    /** 在固定的模拟目录生成候选, 重算必须引用当前摘要, 不接受客户端路径. */
    preview(locals: LocalUdfEntry[], params: Record<string, unknown>): LocalUdfExport {
        if (Object.keys(params).length && (!this.plan || params.digest !== this.plan.digest || !params.options || Object.keys(params).length !== 2))
            throw new Error("UDF_EXPORT_CHANGED")
        const options = (params.options ?? {}) as LocalUdfExportOptions
        const groups = new Map<string, LocalUdfExportCandidate[]>()
        const locked = new Set([...this.saved.values()].map((entry) => mockPackageId(entry.definition.name)))
        const entries = groupLocalUdfPackages(locals)
        for (const [key, value] of this.saved) {
            if (!entries.some((entry) => entry.key === key)) entries.push({ key, name: value.definition.name, versions: [] })
        }
        for (const group of entries) {
            const name = group.name
            const packageId = mockPackageId(name)
            const rows = groups.get(packageId) ?? []
            const versions = group.versions.map((item) => item.definition.version)
            const previous = this.saved.get(group.key)
            const previousVersion = previous?.definition.version ?? ""
            const latestStable = latestStableUdfVersion(versions)
            const choice = options.choices?.find((item) => item.name === name && item.packageId === packageId)
            const version = choice?.version ?? (((options.upgradeStable || !locked.has(packageId)) && latestStable) || previousVersion)
            const current = group.versions.find((item) => item.definition.version === version)
            const dependencies = current?.definition.dependencies.map((dep) => ({ name: dep.function, version: dep.version })) ?? []
            rows.push({ name, versions, version, previousVersion, latestStable, dependencies, status: mockVersionStatus(previous, current, version) })
            groups.set(packageId, rows)
        }
        const packages: LocalUdfExportPackage[] = [...groups].map(([packageId, candidates]) => {
            const functions = candidates.filter((row) => row.version && row.status !== "missing").map(({ name, version }) => ({ name, version }))
            return {
                packageId,
                version: "1.0.0",
                functions,
                candidates,
                prerequisites: candidates.flatMap((row) => row.dependencies.filter((dep) => !dep.name.startsWith(packageId + "."))),
                indexMode: candidates.some((row) => row.previousVersion) ? "update" : (options.indexPosition ?? "append"),
                indexMarkdown: functions.map(({ name, version }) => `- ${name} @ ${version}`).join("\n"),
            }
        })
        if (!packages.length) throw new Error("UDF_EXPORT_EMPTY")
        const issues: LocalUdfExport["issues"] = []
        const all = packages.flatMap((pkg) => pkg.candidates)
        for (const { packageId, candidates } of packages) {
            if (!candidates.some((row) => row.version)) issues.push({ code: "empty", packageId, name: "", detail: "" })
            for (const { name, status, previousVersion, dependencies } of candidates) {
                if (status === "missing") issues.push({ code: "missing", packageId, name, detail: previousVersion })
                for (const dep of dependencies) {
                    const target = all.find((item) => item.name === dep.name)
                    if (target && target.version !== dep.version)
                        issues.push({ code: target.version ? "conflict" : "dependency", packageId, name, detail: `${dep.name} @ ${dep.version}` })
                }
            }
        }
        const files: string[] = []
        const overwriteFiles: string[] = []
        const unchangedFiles: string[] = []
        const removedFiles: string[] = []
        // 冲突时只展示候选和问题. 模拟每个模板原有 README 和 TMDL, 首次写入时才创建锁和函数文档.
        if (!issues.length) {
            for (const { packageId, candidates } of packages) {
                const shared = [`${packageId}/src/lib/functions.tmdl`, `${packageId}/src/README.md`]
                const lock = `${packageId}/functions.lock.json`
                files.push(...shared, lock)
                if (locked.has(packageId)) shared.push(lock)
                if (candidates.some((item) => item.status !== "kept" && item.status !== "available")) overwriteFiles.push(...shared)
                else unchangedFiles.push(...shared)
                for (const row of candidates) {
                    const path = `${packageId}/docs/functions/${row.name}.md`
                    if (row.status === "removed") removedFiles.push(path)
                    if (!row.version) continue
                    files.push(path)
                    if (row.status === "kept") unchangedFiles.push(path)
                    else if (row.previousVersion) overwriteFiles.push(path)
                }
            }
        }
        this.plan = {
            directory: "C:\\Mock\\DaxLib",
            packages,
            files,
            removedFiles,
            issues,
            overwriteFiles,
            unchangedFiles,
            digest: crypto.randomUUID().replaceAll("-", "").repeat(2),
            isSimulation: true,
        }
        return copy(this.plan)
    }
    /** 仅确认当前无冲突的完整预览. 保存模拟选择供下次展示, 不创建真实文件. */
    confirm(locals: LocalUdfEntry[], params: Record<string, unknown>): LocalUdfExport {
        const plan = this.plan
        this.invalidate()
        if (!plan || params.digest !== plan.digest) throw new Error("UDF_EXPORT_CHANGED")
        if (plan.issues.length || Object.keys(params).length !== 3) throw new Error("UDF_EXPORT_SELECTION")
        if (plan.overwriteFiles.length && params.allowOverwrite !== true) throw new Error("UDF_EXPORT_OVERWRITE_REQUIRED")
        if (plan.removedFiles.length && params.allowRemoval !== true) throw new Error("UDF_EXPORT_REMOVAL_REQUIRED")
        this.saved.clear()
        for (const item of plan.packages.flatMap((pkg) => pkg.functions)) {
            const local = locals.find((entry) => entry.definition.name === item.name && entry.definition.version === item.version)
            if (local) this.saved.set(item.name.toLowerCase(), local)
        }
        return copy(plan)
    }
}
