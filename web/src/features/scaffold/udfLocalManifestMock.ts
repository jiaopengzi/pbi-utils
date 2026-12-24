/**
 * FilePath    : pbi-utils\web\src\features\scaffold\udfLocalManifestMock.ts
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 为浏览器演示生成 DAX Lib 清单差异, 不访问文件或解析图片.
 */
import type { LocalUdfEntry, LocalUdfExport, LocalUdfExportPackage, LocalUdfMetadata } from "./contracts"

/** 同一字段只接受唯一非空值. 多个不同值时保留上次模拟导出的值. */
function unique(values: (string | undefined)[], previous?: string): string | undefined {
    const distinct = new Set(values.map((value) => value?.trim()).filter(Boolean))
    return distinct.size > 1 ? previous : distinct.values().next().value
}

/** 按当前选中版本汇总可选字段. 模拟已有模板包含必填字段和 README, 自动补充项跟随已确认的来源. */
function optionalFields(metadata: LocalUdfMetadata[], previous?: Map<string, string>) {
    const tags = new Map<string, string>()
    for (const item of metadata) {
        for (const tag of item.tags.split(",")) {
            const value = tag.trim()
            if (value && !tags.has(value.toLowerCase())) tags.set(value.toLowerCase(), value)
        }
    }
    const repositoryUrl = unique(
        metadata.map((item) => item.repositoryUrl),
        previous?.get("repositoryUrl"),
    )
    const projects = metadata.map((item) => item.projectUrl)
    const mergedTags = [...tags.values()].join(",")
    return {
        tags: mergedTags.length <= 128 ? mergedTags : previous?.get("tags"),
        releaseNotes: unique(
            metadata.map((item) => item.releaseNotes),
            previous?.get("releaseNotes"),
        ),
        projectUrl: projects.some((item) => item?.trim()) ? unique(projects, previous?.get("projectUrl")) : repositoryUrl,
        repositoryUrl,
        icon: unique(
            metadata.map((item) => item.iconDataUrl),
            previous?.get("icon"),
        ),
    }
}

/** 只更新本次模拟快照, 列出清单字段、图标和记录文件的差异. 手工清单保留及图标字节核验由真实宿主负责. */
export function mockManifestFiles(
    pkg: LocalUdfExportPackage,
    locals: LocalUdfEntry[],
    prefix: string,
    manifests: Map<string, Map<string, string>>,
    output: Pick<LocalUdfExport, "files" | "unchangedFiles" | "overwriteFiles">,
): void {
    const metadata = pkg.functions.flatMap(
        ({ name, version }) => locals.find((item) => item.definition.name === name && item.definition.version === version)?.definition.metadata ?? [],
    )
    const fresh = pkg.indexMode === "create"
    const previous = manifests.get(pkg.packageId)
    const fields = new Map<string, string>()
    if (fresh) pkg.manifestChanges.push("$schema", "id", "version", "authors", "description")
    for (const [key, value] of Object.entries(optionalFields(metadata, previous))) {
        if (value) fields.set(key, value)
        if (fields.get(key) !== previous?.get(key)) pkg.manifestChanges.push(key)
    }
    if (fresh) pkg.manifestChanges.push("readme")
    manifests.set(pkg.packageId, fields)
    const manifest = prefix + "src/manifest.daxlib"
    const lock = prefix + "manifest.lock.json"
    output.files.push(manifest, lock)
    const iconChanged = fields.get("icon") !== previous?.get("icon")
    const manifestChanged = pkg.manifestChanges.some((key) => key !== "icon" || fields.has("icon") !== previous?.has("icon"))
    if (fresh) output.files.push(prefix + "CHANGELOG.md")
    else (manifestChanged ? output.overwriteFiles : output.unchangedFiles).push(manifest)
    if (previous) (manifestChanged || iconChanged ? output.overwriteFiles : output.unchangedFiles).push(lock)
    if (fields.has("icon")) {
        const icon = prefix + "src/icon.png"
        output.files.push(icon)
        if (previous?.has("icon")) (iconChanged ? output.overwriteFiles : output.unchangedFiles).push(icon)
    }
}
