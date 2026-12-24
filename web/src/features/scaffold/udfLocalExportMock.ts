/**
 * FilePath    : pbi-utils\web\src\features\scaffold\udfLocalExportMock.ts
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 在浏览器中模拟本地函数版本选择和一次确认. 不访问目录、Git 或模型.
 */
import type { LocalUdfEntry, LocalUdfExport, LocalUdfExportCandidate, LocalUdfExportOptions, LocalUdfExportPackage, LocalUdfInstallStep } from "./contracts"
import { copy } from "./mockValue"
import { invalidManifestId, maxExportManifests } from "./udfExportManifest"
import { groupLocalUdfPackages, localUdfPackageKey, preferredLocalUdfEntry, type LocalUdfPackage } from "./udfLocalPackages"
import { mockManifestFiles } from "./udfLocalManifestMock"
import { latestStableUdfVersion, sortUdfVersions } from "./udfVersions"

/** 模拟目录仅按函数名前缀分组, 真实包身份来自宿主读取的清单. */
function mockPackageId(name: string): string {
    return name.split(".").slice(0, -1).join(".") || "Local"
}

/** 按完整函数名顺序读取各函数的首选版本. 同一命名空间保留首个作者拼写, 仅单函数包建议摘要, 空值省略键. */
function mockPackageSuggestions(
    groups: LocalUdfPackage[],
    suggestedIds: string[],
): Pick<LocalUdfExport, "suggestedPackageAuthors" | "suggestedPackageDescriptions"> {
    const packages = new Map(suggestedIds.map((id) => [id.toLowerCase(), { id, authors: new Map<string, string>(), count: 0, description: "" }]))
    for (const group of groups) {
        if (!group.name.includes(".")) continue
        const pkg = packages.get(mockPackageId(group.name).toLowerCase())
        if (!pkg) continue
        const metadata = preferredLocalUdfEntry(group).definition.metadata
        // 每个分组恰好是一个完整函数名, 即使没有元数据也参与计数. 保留行内 Markdown 和原有间隔.
        pkg.count++
        if (pkg.count === 1 && metadata?.description) {
            pkg.description = metadata.description
                .split(/[\r\n\f\u0085\u2028\u2029]+/u)
                .map((line) => line.trim())
                .filter(Boolean)
                .join(" ")
        }
        for (const item of metadata?.authors.split(",") ?? []) {
            const name = item.trim()
            if (name && !pkg.authors.has(name.toLowerCase())) pkg.authors.set(name.toLowerCase(), name)
        }
    }
    const suggestions = [...packages.values()]
    return {
        suggestedPackageAuthors: Object.fromEntries(suggestions.filter((pkg) => pkg.authors.size).map((pkg) => [pkg.id, [...pkg.authors.values()].join(",")])),
        suggestedPackageDescriptions: Object.fromEntries(
            suggestions.filter((pkg) => pkg.count === 1 && pkg.description).map((pkg) => [pkg.id, pkg.description]),
        ),
    }
}

/** 以模拟的上次导出版本、当前精确版本和本地基线生成状态标签. */
function mockVersionStatus(previous: LocalUdfEntry | undefined, current: LocalUdfEntry | undefined, version: string): LocalUdfExportCandidate["status"] {
    if (!version) return previous ? "removed" : "available"
    if (!current) return "missing"
    if (!previous) return "added"
    if (previous.definition.version === version) return previous.baseline === current.baseline ? "kept" : "changed"
    return sortUdfVersions([previous.definition.version, version])[0] === version ? "upgraded" : "downgraded"
}

/** 只为浏览器示例生成已知本地包的安装次序. 远端展示模拟声明, 不调用实际来源. */
function mockInstallationOrder(root: LocalUdfExportPackage, packages: LocalUdfExportPackage[], locals: LocalUdfEntry[]): LocalUdfInstallStep[] {
    const steps: LocalUdfInstallStep[] = []
    const seen = new Set<string>()
    function add(pkg: LocalUdfExportPackage) {
        if (seen.has(pkg.packageId)) return
        seen.add(pkg.packageId)
        for (const { name, version } of pkg.functions) {
            const entry = locals.find((item) => item.definition.name === name && item.definition.version === version)
            for (const dep of entry?.definition.dependencies ?? []) {
                if (dep.source === "local") {
                    const target = packages.find((item) => item.functions.some((fn) => fn.name === dep.function))
                    if (target) add(target)
                    else if (!steps.some((step) => step.source === "local" && step.functions.includes(dep.function)))
                        steps.push({ source: "local", packageId: null, version: dep.version, functions: [dep.function] })
                } else {
                    const source = dep.source === "daxlib" ? "daxlib" : "custom"
                    const step = steps.find((item) => item.source === source && item.packageId === dep.packageId)
                    if (!step) steps.push({ source, packageId: dep.packageId, version: dep.version, functions: [dep.function] })
                    else if (!step.functions.includes(dep.function)) step.functions.push(dep.function)
                }
            }
        }
        steps.push({ source: "local", packageId: pkg.packageId, version: pkg.version, functions: pkg.functions.map((fn) => fn.name) })
    }
    add(root)
    return steps
}

/** 仅由显式 mock 传输持有. 模拟上次导出选择, 包文件和冲突只作交互演示. */
export class LocalUdfExportMock {
    private plan?: { result: LocalUdfExport; excluded: Set<string>; manifests: Map<string, Map<string, string>> }
    private manifests = new Map<string, Map<string, string>>()
    private saved = new Map<string, LocalUdfEntry>()
    private excluded = new Set<string>()
    private created?: { single?: string; versions: Map<string, string> }

    /** 模拟原生目录选择结果, 默认使用已配置的多包目录. */
    constructor(private readonly emptyDirectory = false) {}

    /** 修改本地定义后旧预览不可确认. */
    invalidate(): void {
        this.plan = undefined
    }
    /** 在固定的模拟目录生成候选, 重算必须引用当前摘要, 不接受客户端路径. */
    preview(locals: LocalUdfEntry[], params: Record<string, unknown>): LocalUdfExport {
        if (Object.keys(params).length && (!this.plan || params.digest !== this.plan.result.digest || !params.options || Object.keys(params).length !== 2))
            throw new Error("UDF_EXPORT_CHANGED")
        const options = (params.options ?? {}) as LocalUdfExportOptions
        const empty = this.emptyDirectory && !this.created
        if ((!empty && options.manifest) || (this.created?.single && options.manifests)) throw new Error("UDF_EXPORT_CHANGED")
        const existing = new Map<string, string>()
        for (const id of this.created?.versions.keys() ?? []) existing.set(id.toLowerCase(), id)
        const known = new Map<string, string>()
        for (const { definition } of locals) {
            const id = mockPackageId(definition.name)
            const key = id.toLowerCase()
            if (definition.name.includes(".") && !invalidManifestId(id) && !known.has(key)) known.set(key, existing.get(key) ?? id)
        }
        const suggestedPackageIds =
            empty || (this.created && !this.created.single) ? [...known.values()].filter((id) => !existing.has(id.toLowerCase())).toSorted() : []
        // 待建清单只参与本轮预览, 提交前不得改变模拟目录的包名和版本.
        const versionsById = new Map(this.created?.versions)
        const additions = new Set<string>()
        if (options.manifests) {
            if (options.manifest || !options.manifests.length || options.manifests.length > maxExportManifests) throw new Error("UDF_EXPORT_OPTIONS")
            for (const item of options.manifests) {
                if (existing.has(item.id.toLowerCase())) throw new Error("UDF_EXPORT_CHANGED")
                if (!suggestedPackageIds.includes(item.id) || versionsById.has(item.id)) throw new Error("UDF_EXPORT_OPTIONS")
                additions.add(item.id)
                versionsById.set(item.id, item.version)
            }
        }
        if (options.manifest) additions.add(options.manifest.id)
        const entries = groupLocalUdfPackages(locals)
        const scope = {
            directory: "C:\\Mock\\DaxLib",
            needsManifest: empty && !options.manifest && !options.manifests,
            suggestedPackageIds,
            ...mockPackageSuggestions(entries, suggestedPackageIds),
            digest: crypto.randomUUID().replaceAll("-", "").repeat(2),
            isSimulation: true,
        }
        // 每次重算从已确认的排除记录开始. 取消、拒绝覆盖或撤销手动选择不改变下次预览.
        const excluded = new Set(this.excluded)
        const manifests = new Map(this.manifests)
        if (scope.needsManifest) {
            const result = { ...scope, packages: [], files: [], overwriteFiles: [], unchangedFiles: [], removedFiles: [], issues: [] }
            this.plan = { result, excluded, manifests }
            return copy(result)
        }
        const single = options.manifest?.id ?? this.created?.single
        const groups = new Map<string, LocalUdfExportCandidate[]>()
        if (single) groups.set(single, [])
        else for (const id of [...versionsById.keys()].toSorted((a, b) => a.toLowerCase().localeCompare(b.toLowerCase(), "en"))) groups.set(id, [])
        const locked = new Set([...this.saved.values()].map((entry) => single ?? mockPackageId(entry.definition.name)))
        for (const [key, value] of this.saved) {
            if (!entries.some((entry) => entry.key === key)) entries.push({ key, name: value.definition.name, versions: [] })
        }
        for (const group of entries) {
            const name = group.name
            if (single && !name.toLowerCase().startsWith(single.toLowerCase() + ".")) continue
            const prefix = mockPackageId(name)
            const packageId = single ?? known.get(prefix.toLowerCase()) ?? prefix
            if (versionsById.size && !versionsById.has(packageId)) continue
            const rows = groups.get(packageId) ?? []
            const versions = group.versions.map((item) => item.definition.version)
            const previous = this.saved.get(group.key)
            const previousVersion = previous?.definition.version ?? ""
            const latestStable = latestStableUdfVersion(versions)
            const choice = options.choices?.find((item) => item.name === name && item.packageId === packageId)
            // 逐函数沿用锁定版本. 只记显式排除, 纯预发函数首次有稳定版时也能默认加入.
            if (choice?.version === "") excluded.add(group.key)
            const version = choice?.version ?? ((options.upgradeStable && latestStable) || previousVersion || (excluded.has(group.key) ? "" : latestStable))
            const current = group.versions.find((item) => item.definition.version === version)
            const dependencies = current?.definition.dependencies.map((dep) => ({ name: dep.function, version: dep.version })) ?? []
            rows.push({
                name,
                versions,
                version,
                previousVersion,
                latestStable,
                dependencies,
                status: mockVersionStatus(previous, current, version),
                autoIncluded: false,
            })
            groups.set(packageId, rows)
        }
        // 演示精确依赖可以覆盖批量默认值, 显式选择或排除则保留在冲突列表供用户处理.
        const all = [...groups.values()].flat()
        const manual = new Set(options.choices?.map((item) => item.name))
        const queue = [...all]
        for (const row of queue) {
            const current = locals.find((item) => item.definition.name === row.name && item.definition.version === row.version)
            for (const dep of current?.definition.dependencies ?? []) {
                if (dep.source !== "local" || manual.has(dep.function)) continue
                const target = all.find((item) => item.name === dep.function)
                const entry = locals.find((item) => item.id === dep.packageId && item.definition.version === dep.version)
                if (!entry || !target || target.autoIncluded) continue
                target.autoIncluded = true
                target.version = dep.version
                target.status = mockVersionStatus(this.saved.get(target.name.toLowerCase()), entry, dep.version)
                target.dependencies = entry.definition.dependencies.map((nested) => ({ name: nested.function, version: nested.version }))
                queue.push(target)
            }
        }
        const packages: LocalUdfExportPackage[] = [...groups].map(([packageId, candidates]) => {
            const functions = candidates.filter((row) => row.version && row.status !== "missing").map(({ name, version }) => ({ name, version }))
            return {
                packageId,
                version: options.manifest?.version ?? versionsById.get(packageId) ?? "1.0.0",
                manifestChanges: [],
                functions,
                candidates,
                installationOrder: [],
                prerequisites: candidates.flatMap((row) => row.dependencies.filter((dep) => !functions.some((fn) => fn.name === dep.name))),
                indexMode: additions.has(packageId) ? "create" : candidates.some((row) => row.previousVersion) ? "update" : (options.indexPosition ?? "append"),
                indexMarkdown: functions.map(({ name, version }) => `- ${name} @ ${version}`).join("\n"),
            }
        })
        if (!packages.length) throw new Error("UDF_EXPORT_EMPTY")
        const issues: LocalUdfExport["issues"] = []
        for (const { packageId, candidates } of packages) {
            if (additions.has(packageId) && !candidates.length) issues.push({ code: "noMatchingFunctions", packageId, name: "", detail: "" })
            else if (!candidates.some((row) => row.version)) issues.push({ code: "empty", packageId, name: "", detail: "" })
            for (const { name, status, previousVersion, dependencies } of candidates) {
                if (status === "missing") issues.push({ code: "missing", packageId, name, detail: previousVersion })
                for (const dep of dependencies) {
                    const target = all.find((item) => item.name === dep.name)
                    if (target && target.version !== dep.version)
                        issues.push({ code: target.version ? "versionConflict" : "excluded", packageId, name, detail: `${dep.name} @ ${dep.version}` })
                }
            }
        }
        const files: string[] = []
        const overwriteFiles: string[] = []
        const unchangedFiles: string[] = []
        const removedFiles: string[] = []
        // 冲突时只展示候选和问题. 模拟每个模板原有 README 和 TMDL, 首次写入时才创建锁和函数文档.
        if (!issues.length) {
            for (const pkg of packages) {
                pkg.installationOrder = mockInstallationOrder(pkg, packages, locals)
                const { packageId, candidates } = pkg
                const prefix = single ? "" : packageId + "/"
                mockManifestFiles(pkg, locals, prefix, manifests, { files, unchangedFiles, overwriteFiles })
                const shared = [prefix + "src/lib/functions.tmdl", prefix + "src/README.md"]
                const lock = prefix + "functions.lock.json"
                files.push(...shared, lock)
                // 依赖补齐和主动选回都能解除上次排除. 只排除新函数时也要更新锁, 不改 README 和 TMDL.
                let lockChanged = false
                for (const row of candidates) {
                    const key = localUdfPackageKey(row.name)
                    if (row.version) excluded.delete(key)
                    if (this.excluded.has(key) !== excluded.has(key)) lockChanged = true
                }
                if (locked.has(packageId)) {
                    if (lockChanged) overwriteFiles.push(lock)
                    else shared.push(lock)
                }
                if (!additions.has(packageId)) {
                    if (candidates.some((item) => item.status !== "kept" && item.status !== "available")) overwriteFiles.push(...shared)
                    else unchangedFiles.push(...shared)
                }
                for (const row of candidates) {
                    const path = `${prefix}docs/functions/${row.name}.md`
                    if (row.status === "removed") removedFiles.push(path)
                    if (!row.version) continue
                    files.push(path)
                    if (row.status === "kept") unchangedFiles.push(path)
                    else if (row.previousVersion) overwriteFiles.push(path)
                }
            }
        }
        const result = {
            ...scope,
            packages,
            files,
            removedFiles,
            issues,
            overwriteFiles,
            unchangedFiles,
        }
        this.plan = { result, excluded, manifests }
        return copy(result)
    }
    /** 仅确认当前无冲突的完整预览. 保存模拟选择供下次展示, 不创建真实文件. */
    confirm(locals: LocalUdfEntry[], params: Record<string, unknown>): LocalUdfExport {
        const pending = this.plan
        this.invalidate()
        if (!pending || params.digest !== pending.result.digest) throw new Error("UDF_EXPORT_CHANGED")
        const plan = pending.result
        if (plan.needsManifest) throw new Error("UDF_EXPORT_MANIFEST")
        if (plan.issues.length || Object.keys(params).length !== 3) throw new Error("UDF_EXPORT_SELECTION")
        const allUnchanged = plan.files.length > 0 && !plan.removedFiles.length && plan.files.length === plan.unchangedFiles.length
        if ((plan.overwriteFiles.length || allUnchanged) && params.allowOverwrite !== true) throw new Error("UDF_EXPORT_OVERWRITE_REQUIRED")
        if (plan.removedFiles.length && params.allowRemoval !== true) throw new Error("UDF_EXPORT_REMOVAL_REQUIRED")
        this.created = {
            single: this.created?.single ?? (plan.files.includes("src/manifest.daxlib") ? plan.packages[0]!.packageId : undefined),
            versions: new Map(plan.packages.map((pkg) => [pkg.packageId, pkg.version])),
        }
        this.excluded = pending.excluded
        this.manifests = pending.manifests
        this.saved.clear()
        for (const item of plan.packages.flatMap((pkg) => pkg.functions)) {
            const local = locals.find((entry) => entry.definition.name === item.name && entry.definition.version === item.version)
            if (local) this.saved.set(item.name.toLowerCase(), local)
        }
        return copy(plan)
    }
}
