/**
 * FilePath    : pbi-utils\web\src\features\scaffold\udfExportManifest.ts
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : DAX Lib 源包清单的编辑草稿、格式校验与只读预览选项.
 */
import type { LocalUdfExport, LocalUdfExportManifest, LocalUdfExportOptions } from "./contracts"
import { isUdfPackageIdentifier } from "./udfLocalPackages"
import { isExactUdfVersion } from "./udfVersions"

export const maxExportManifests = 1024
export const maxManifestAuthorsLength = 128
export const maxManifestDescriptionLength = 300
/** 两种布局各自保存输入. 命名空间行来自宿主建议, 包名和相对目录不可由页面指定. */
export interface ExportManifestDraft {
    mode: "single" | "namespaces"
    existingIds: string[]
    single: LocalUdfExportManifest
    rows: (LocalUdfExportManifest & { selected: boolean })[]
}

/** 仅从选目录后的首次快照识别已有包, 避免把后续预览的待建包当作已有包. 已有子包时固定在子目录新增. */
export function createManifestDraft(plan: LocalUdfExport): ExportManifestDraft {
    const ids = plan.suggestedPackageIds
    const existingIds = plan.needsManifest ? [] : plan.packages.map((pkg) => pkg.packageId)
    const version = "1.0.0"
    return {
        mode: existingIds.length || ids.length > 1 ? "namespaces" : "single",
        existingIds,
        single: { id: ids.length === 1 ? ids[0]! : "", version, authors: "", description: "" },
        // 仅首次打开时采纳建议, 后续切换布局、重算或返回编辑都沿用草稿, 包括用户主动清空的作者和说明.
        rows: ids.map((id) => ({
            id,
            version,
            authors: Object.hasOwn(plan.suggestedPackageAuthors, id) ? plan.suggestedPackageAuthors[id]! : "",
            description: Object.hasOwn(plan.suggestedPackageDescriptions, id) ? plan.suggestedPackageDescriptions[id]! : "",
            selected: true,
        })),
    }
}

/** 只提示已输入的清单包名格式. 函数匹配和最终校验由宿主完成. */
export function invalidManifestId(value: string): boolean {
    const id = value.trim()
    return !!id && (!isUdfPackageIdentifier(id) || /[.-](?:[.-]|$)/u.test(id))
}

/** 版本须同时满足精确 SemVer 和 DAX Lib 清单允许的格式. 空值由必填校验处理. */
export function invalidManifestVersion(value: string): boolean {
    const version = value.trim()
    return !!version && (version.length > 64 || !isExactUdfVersion(version) || !/^\d+\.\d+\.\d+(?:-[a-zA-Z0-9]+)?$/u.test(version))
}

/** 只取四个公开字段, 去掉输入首尾空白, 不传勾选状态或路径. */
function normalize(row: LocalUdfExportManifest): LocalUdfExportManifest {
    return { id: row.id.trim(), version: row.version.trim(), authors: row.authors.trim(), description: row.description.trim() }
}
/** 必填信息与大小边界对两种布局一致. */
function complete(row: LocalUdfExportManifest): boolean {
    return !!(
        row.id &&
        row.version &&
        row.authors &&
        row.description &&
        row.authors.length <= maxManifestAuthorsLength &&
        row.description.length <= maxManifestDescriptionLength &&
        !invalidManifestId(row.id) &&
        !invalidManifestVersion(row.version)
    )
}

/** 从当前编辑内容生成精确预览选项. 仅保留布局和包归属均未改变的手动版本, 信息不完整时禁止请求. */
export function manifestOptions(draft: ExportManifestDraft, previous: LocalUdfExportOptions): LocalUdfExportOptions | undefined {
    if (draft.mode === "single") {
        if (draft.existingIds.length) return
        const manifest = normalize(draft.single)
        if (!complete(manifest)) return
        return previous.manifest?.id === manifest.id ? { ...previous, manifest } : { manifest }
    }
    const selected = draft.rows.filter((row) => row.selected)
    if ((!selected.length && !draft.existingIds.length) || selected.length > maxExportManifests) return
    const manifests = selected.map(normalize)
    if (!manifests.every(complete)) return
    // 从根目录单包切回按命名空间建包时不继承单包选项. 跳过所有新增包时仍允许只预览原有包.
    const result: LocalUdfExportOptions = previous.manifest ? {} : { ...previous }
    if (manifests.length) result.manifests = manifests
    else delete result.manifests
    if (result.choices) {
        const ids = new Set([...draft.existingIds, ...manifests.map((item) => item.id)])
        result.choices = result.choices.filter((item) => ids.has(item.packageId))
    }
    return result
}
