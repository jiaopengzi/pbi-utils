/**
 * FilePath    : pbi-utils\web\src\features\scaffold\udfMock.ts
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 显式浏览器模拟的来源登记、目录与本地函数状态机.
 */
import type { UdfCatalogStatus, UdfPackage, LocalUdfDefinition, LocalUdfEntry, UdfSourceEntry } from "./contracts"
import { copy } from "./mockValue"
import { isUdfPackageIdentifier } from "./udfLocalPackages"
import { LocalUdfExportMock } from "./udfLocalExportMock"
import { localReadmeImagePrefix, localReadmeImageReferences } from "./udfReadmeImage"
import { matchUdfFunction, matchUdfName } from "./udfSearch"
import { normalizeUdfRepositoryUrl, validateUdfRepositoryReference, validateUdfSourceName } from "./udfSourceRepository"
import { isExactUdfVersion } from "./udfVersions"
/** 显式模拟的精确 tag 提交者时间, 不读取网络或伪称真实 Git 日期. */
const mockCommittedAt: Record<string, string> = {
    "0.9.0": "2026-08-20T03:28:40+08:00",
    "1.0.0": "2026-09-20T03:28:40+08:00",
    "1.1.0-beta": "2026-10-05T03:28:40+08:00",
    "1.2.0": "2026-10-01T03:28:40+08:00",
    "1.10.0": "2026-10-20T03:28:40+08:00",
}
type MockImages = { sequence: number; files: Map<string, string> }
type MockImageDraft = MockImages & { sourceId?: string; baseline?: string }
/** 模拟UDF身份和基线, 不执行真实来源请求或持久化. */
export class UdfMock {
    private catalogs: Record<string, UdfCatalogStatus> = {}
    private locals: LocalUdfEntry[] = []
    private readonly localExport = new LocalUdfExportMock()
    private images = new Map<string, MockImages>()
    private imageDrafts = new Map<string, MockImageDraft>()
    private preferGitHub = false
    private sources: UdfSourceEntry[] = [
        { id: "daxlib", name: "DAXLib", baseUrl: "https://github.com/daxlib/daxlib", baseline: null, kind: "builtin", protocol: "git" },
        { id: "local", name: "Local", baseUrl: null, baseline: null, kind: "local", protocol: "git" },
    ]
    /** 在准确的暂存目标下分配新序号. 取消草稿内的图片不出现在已保存版本. */
    private stageImage(params: Record<string, unknown>): { path: string } {
        const { dataUrl, draftId, name, version, id, baseline, requireExistingDraft } = params
        if (typeof dataUrl !== "string" || !dataUrl.startsWith("data:image/png;base64,iVBORw0KGgo")) throw new Error("UDF_LOCAL_IMAGE_INVALID")
        if (typeof draftId !== "string" || !/^[a-f0-9]{32}$/u.test(draftId) || (id === undefined) !== (baseline === undefined))
            throw new Error("INVALID_ARGUMENT")
        if (typeof name !== "string" || !isUdfPackageIdentifier(name) || typeof version !== "string" || !isExactUdfVersion(version))
            throw new Error("INVALID_ARGUMENT")
        const source = this.locals.find((entry) => entry.id === id)
        if (id !== undefined && !source) throw new Error("UDF_LOCAL_NOT_FOUND")
        if (source && source.baseline !== baseline) throw new Error("UDF_BASELINE_CHANGED")
        const existing = this.imageDrafts.get(draftId)
        if (requireExistingDraft === true && !existing) throw new Error("UDF_LOCAL_IMAGE_DRAFT_INVALID")
        const draft = existing ?? {
            sourceId: source?.id,
            baseline: source?.baseline,
            sequence: source ? (this.images.get(source.id)?.sequence ?? 0) : 0,
            files: new Map<string, string>(),
        }
        if (draft.sourceId !== source?.id || draft.baseline !== source?.baseline) throw new Error("UDF_BASELINE_CHANGED")
        if (draft.sequence >= 2_147_483_647) throw new Error("UDF_LOCAL_IMAGE_INVALID")
        const path = localReadmeImagePrefix(name, version) + String(++draft.sequence).padStart(3, "0") + ".png"
        draft.files.set(path, dataUrl)
        this.imageDrafts.set(draftId, draft)
        return { path }
    }
    /** 按最初上传时的归属丢弃模拟草稿. 归属改变不会回收其他客户端的内容. */
    private discardImageDraft(params: Record<string, unknown>): { discarded: boolean } {
        const { draftId, id, baseline } = params
        if (typeof draftId !== "string" || !/^[a-f0-9]{32}$/u.test(draftId) || (id === undefined) !== (baseline === undefined))
            throw new Error("UDF_LOCAL_IMAGE_DRAFT_INVALID")
        const draft = this.imageDrafts.get(draftId)
        if (!draft) return { discarded: false }
        if (draft.sourceId !== id || draft.baseline !== baseline) throw new Error("UDF_LOCAL_IMAGE_DRAFT_INVALID")
        return { discarded: this.imageDrafts.delete(draftId) }
    }
    /** 仅发布目标版本正文引用的图片, 将已拥有引用归到最终名称和版本, 保持序号. */
    private publishImages(entry: LocalUdfEntry, source?: LocalUdfEntry, draftId?: string): void {
        const draft = draftId ? this.imageDrafts.get(draftId) : undefined
        if (draftId && (!draft || draft.sourceId !== source?.id || draft.baseline !== source?.baseline)) throw new Error("UDF_BASELINE_CHANGED")
        const previous = source ? this.images.get(source.id) : undefined
        const files = new Map<string, string>()
        const { name, version } = entry.definition
        const prefix = localReadmeImagePrefix(name, version)
        const sourcesByFile = new Map<string, string>()
        for (const collection of [previous?.files, draft?.files])
            for (const [path, data] of collection ?? []) sourcesByFile.set(path.slice(path.lastIndexOf("/") + 1), data)
        let description = entry.definition.description
        const references = [...localReadmeImageReferences(description)].toSorted((left, right) => right.from - left.from)
        for (const { path, from, to } of references) {
            const data =
                draft?.files.get(path) ?? previous?.files.get(path) ?? (path.startsWith(prefix) ? sourcesByFile.get(path.slice(prefix.length)) : undefined)
            if (!data) continue
            const target = prefix + path.slice(path.lastIndexOf("/") + 1)
            files.set(target, data)
            if (target !== path) description = description.slice(0, from) + target + description.slice(to)
        }
        entry.definition.description = description
        const sequence = Math.max(previous?.sequence ?? 0, draft?.sequence ?? 0)
        if (sequence || files.size) this.images.set(entry.id, { sequence, files })
        if (draftId) this.imageDrafts.delete(draftId)
    }
    /** 只返回内存模拟结果, 失效基线和未知方法保持原错误. */
    handle(method: string, params: Record<string, unknown>): unknown {
        if (method === "udf.sources") return { items: copy(this.sources), preferGitHub: this.preferGitHub }
        if (method === "udf.daxlibPolicySave") {
            if (Object.keys(params).length !== 1 || typeof params.preferGitHub !== "boolean") throw new Error("VALIDATION_ERROR")
            this.preferGitHub = params.preferGitHub
            return { preferGitHub: this.preferGitHub }
        }
        if (method === "udf.sourceSave") {
            if ((params.id === undefined || params.id === null) !== (params.baseline === undefined || params.baseline === null))
                throw new Error("UDF_SOURCE_BASELINE_CHANGED")
            const previous = this.sources.find((entry) => entry.id === params.id)
            if (params.id && (!previous || previous.kind !== "custom" || previous.baseline !== params.baseline)) throw new Error("UDF_SOURCE_BASELINE_CHANGED")
            if (params.protocol !== undefined && params.protocol !== "git") throw new Error("UDF_SOURCE_PROTOCOL_INVALID")
            const baseUrl = normalizeUdfRepositoryUrl(String(params.baseUrl))
            const gitRef = validateUdfRepositoryReference(params.gitRef === undefined || params.gitRef === null ? null : String(params.gitRef))
            const entry: UdfSourceEntry = {
                id: previous?.id ?? `source:${crypto.randomUUID().replaceAll("-", "")}`,
                name: validateUdfSourceName(String(params.name).trim()),
                baseUrl,
                baseline: `${crypto.randomUUID().replaceAll("-", "")}${crypto.randomUUID().replaceAll("-", "")}`,
                kind: "custom",
                protocol: "git",
                gitRef,
            }
            if (
                this.sources.some(
                    (item) =>
                        item.id !== entry.id &&
                        (item.name.toLowerCase() === entry.name.toLowerCase() || (item.baseUrl === entry.baseUrl && (item.gitRef ?? null) === gitRef)),
                )
            )
                throw new Error("UDF_SOURCE_DUPLICATE")
            this.sources = [...this.sources.filter((item) => item.id !== entry.id), entry]
            return copy(entry)
        }
        if (method === "udf.sourceDelete") {
            const item = this.sources.find((entry) => entry.id === params.id)
            if (!item || item.kind !== "custom" || item.baseline !== params.baseline || params.confirm !== true) throw new Error("UDF_SOURCE_BASELINE_CHANGED")
            this.sources = this.sources.filter((entry) => entry.id !== item.id)
            return { deleted: true }
        }
        if (method === "udf.catalog" || method === "udf.catalogRefresh") {
            const source = this.sources.find((entry) => entry.id === (params.source ?? "daxlib"))
            if (!source || source.kind === "local") throw new Error("UDF_SOURCE_NOT_FOUND")
            if (source.kind === "custom" && source.baseline !== params.sourceBaseline) throw new Error("UDF_SOURCE_BASELINE_CHANGED")
            const status = this.catalogs[source.id] ?? {
                initialized: false,
                baseline: null,
                retrievedAt: null,
                packageCount: 0,
                versionCount: 0,
                functionCount: 0,
            }
            if (method === "udf.catalogRefresh") {
                this.catalogs[source.id] = {
                    initialized: true,
                    baseline: crypto.randomUUID().replaceAll("-", "").repeat(2),
                    retrievedAt: new Date().toISOString(),
                    packageCount: 1,
                    versionCount: 5,
                    functionCount: 2,
                    usedMirror: source.id === "daxlib" && !this.preferGitHub,
                }
                return copy(this.catalogs[source.id])
            }
            if (params.action === "status") return { status: copy(status) }
            if (!status.initialized) throw new Error("UDF_CATALOG_UNINITIALIZED")
            if (params.catalogBaseline && params.catalogBaseline !== status.baseline) throw new Error("UDF_CATALOG_CHANGED")
            if (params.action === "search")
                return {
                    packages: [{ id: "mock.sample", version: "1.0.0", description: "Browser simulation" }],
                    fromCache: true,
                    total: 1,
                    nextOffset: null,
                    status: copy(status),
                    retrievedAt: status.retrievedAt,
                }
            const versions = ["1.0.0", "0.9.0", "1.1.0-beta", "1.10.0", "1.2.0"]
            if (params.action === "versions") return { versions }
            const pkg: UdfPackage = {
                id: String(params.packageId),
                ...(source.id === "daxlib" ? { officialDocumentationUrl: `https://daxlib.org/package/${encodeURIComponent(String(params.packageId))}/` } : {}),
                version: String(params.version),
                hash: "c".repeat(64),
                description: "Browser simulation",
                readme: "# Browser simulation\n\nThis package contains all sample functions.",
                metadata: { authors: "Mock author", tags: ["Simulation"], releaseNotes: "", projectUrl: null, repositoryUrl: null },
                licenseFiles: { LICENSE: "Mock license" },
                dependencies: params.packageId === "mock.dependency" ? [] : [{ id: "mock.dependency", version: "1.0.0" }],
                functions: (params.packageId === "mock.dependency"
                    ? [source.kind === "custom" ? "Team.Dependency" : "Mock.Dependency"]
                    : [`${source.kind === "custom" ? "Team" : "Mock"}.Sample.First`, `${source.kind === "custom" ? "Team" : "Mock"}.Sample.Second`]
                ).map((name) => ({ name, expression: "() => 1", description: "Returns one.", annotations: {} })),
                retrievedAt: new Date().toISOString(),
                fromCache: true,
                committedAt: mockCommittedAt[String(params.version)] ?? null,
            }
            if (params.action === "dependencyOptions") {
                const query = String(params.query ?? "")
                    .trim()
                    .toLowerCase()
                const all = pkg.functions
                    .filter((fn) => fn.name.toLowerCase().includes(query))
                    .flatMap((fn) => versions.map((version) => ({ packageId: "mock.sample", version, function: fn.name, baseline: pkg.hash })))
                const offset = Number(params.offset ?? 0)
                const items = all.slice(offset, offset + Number(params.limit ?? 50))
                const next = offset + items.length
                return { dependencyPage: { items, total: all.length, nextOffset: next < all.length ? next : null, status: copy(status) } }
            }
            if (params.action === "packages") {
                const id = "mock.sample",
                    version = (params.packageVersions as Record<string, string> | undefined)?.[id] ?? "1.10.0"
                const item = {
                    id,
                    version,
                    hash: "c".repeat(64),
                    description: "Browser simulation",
                    authors: "Mock author",
                    tags: ["Simulation"],
                    committedAt: mockCommittedAt[version] ?? null,
                    iconKey: null,
                    functionCount: 2,
                }
                const searchTexts = [item.id, item.description, item.authors, ...item.tags]
                const needle = String(params.query ?? "")
                const items =
                    pkg.functions.some((fn) => matchUdfFunction(fn, needle)) || searchTexts.some((text) => matchUdfName(text, needle) !== null) ? [item] : []
                const offset = Number(params.offset ?? 0),
                    limit = Number(params.limit ?? 50),
                    visible = items.slice(offset, offset + limit)
                return {
                    packagePage: {
                        items: visible,
                        total: items.length,
                        nextOffset: offset + visible.length < items.length ? offset + visible.length : null,
                        status: copy(status),
                    },
                }
            }
            if (params.action === "icon") return { icon: { key: String(params.iconKey), dataUrl: null } }
            if (params.action === "tmdl")
                return {
                    id: pkg.id,
                    version: pkg.version,
                    hash: pkg.hash,
                    tmdl: "createOrReplace\n" + pkg.functions.map((fn) => `\t/// ${fn.description}\n\tfunction '${fn.name}' = ${fn.expression}\n`).join("\n"),
                }
            return { package: pkg }
        }
        if (method === "udf.localList") return { items: copy(this.locals) }
        if (method === "udf.localExportPreview") return this.localExport.preview(this.locals, params)
        if (method === "udf.localExport") return this.localExport.confirm(this.locals, params)
        if (method === "udf.localImageSave") return this.stageImage(params)
        if (method === "udf.localImageDiscard") return this.discardImageDraft(params)
        if (method === "udf.localGet") {
            const item = this.locals.find((entry) => entry.id === params.id)
            if (!item) throw new Error("UDF_LOCAL_NOT_FOUND")
            const result = copy(item)
            if (params.includeInstallTmdl)
                result.installTmdl =
                    "createOrReplace\n" +
                    item.definition.tmdl
                        .split("\n")
                        .map((line) => "\t" + line)
                        .join("\n")
            const images = this.images.get(item.id)?.files
            if ((params.includeReadmeImages || params.imageOffset !== undefined) && images?.size) {
                const offset = Number(params.imageOffset ?? 0)
                const page = [...images].slice(offset, offset + 32)
                if (page.length) result.readmeImages = Object.fromEntries(page)
                if (offset + page.length < images.size) result.readmeImageNextOffset = offset + page.length
            }
            if (params.includeReadmeImagePaths && images?.size)
                result.readmeImagePaths = Object.fromEntries([...images.keys()].map((path) => [path, path.slice(path.lastIndexOf("/") + 1)]))
            return result
        }
        if (method === "udf.localSave") {
            if (params.fork === true && (!params.id || !params.baseline)) throw new Error("INVALID_ARGUMENT")
            const previous = this.locals.find((entry) => entry.id === params.id)
            if (params.id && !previous) throw new Error("UDF_LOCAL_NOT_FOUND")
            if (previous && previous.baseline !== params.baseline) throw new Error("UDF_BASELINE_CHANGED")
            const definition = params.definition as LocalUdfDefinition
            const fork = params.fork === true
            if (previous) {
                const sameVersion = previous.definition.version === definition.version
                if (fork && sameVersion) throw new Error("UDF_LOCAL_FORK_VERSION_REQUIRED")
                if (!fork && !sameVersion) throw new Error("UDF_LOCAL_VERSION_IMMUTABLE")
            }
            if (
                this.locals.some(
                    (entry) =>
                        (fork || entry.id !== previous?.id) &&
                        entry.definition.name.toLowerCase() === definition.name.toLowerCase() &&
                        entry.definition.version === definition.version,
                )
            )
                throw new Error("UDF_LOCAL_VERSION_EXISTS")
            const { imageDraftId, ...savedDefinition } = definition
            const item: LocalUdfEntry = {
                id: !fork && previous ? previous.id : crypto.randomUUID().replaceAll("-", ""),
                baseline: `${crypto.randomUUID().replaceAll("-", "")}${crypto.randomUUID().replaceAll("-", "")}`,
                definition: copy(savedDefinition),
                updatedAt: new Date().toISOString(),
            }
            this.publishImages(item, previous, imageDraftId)
            this.localExport.invalidate()
            this.locals = [...this.locals.filter((entry) => entry.id !== item.id), item]
            return copy(item)
        }
        if (method === "udf.localDelete") {
            const previous = this.locals.find((entry) => entry.id === params.id)
            if (params.confirm !== true) throw new Error("INVALID_ARGUMENT")
            if (!previous) throw new Error("UDF_LOCAL_NOT_FOUND")
            if (previous.baseline !== params.baseline) throw new Error("UDF_BASELINE_CHANGED")
            this.locals = this.locals.filter((entry) => entry.id !== previous.id)
            this.localExport.invalidate()
            this.images.delete(previous.id)
            for (const [id, draft] of this.imageDrafts) if (draft.sourceId === previous.id) this.imageDrafts.delete(id)
            return { deleted: true }
        }
        throw new Error("UNKNOWN_METHOD")
    }
}
