/**
 * FilePath    : pbi-utils\web\scripts\frontend-licenses.ts
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 从 Vite 最终产物记录前端第三方包身份和文件哈希, 供离线许可打包核验.
 */

import { createHash } from "node:crypto"
import { readFileSync, realpathSync, writeFileSync } from "node:fs"
import { createRequire } from "node:module"
import path from "node:path"
import { fileURLToPath } from "node:url"
import type { Plugin } from "vite"

type PackageIdentity = { name: string; version: string }

const manifestName = "frontend-licenses.json"
const packageSegment = /^(?:@[a-z0-9._-]+\/)?[a-z0-9._-]+$/i
const toolRequire = createRequire(import.meta.url)

/** 从实际解析到的包元数据读取精确名称和版本, 供产物清单与锁定来源核验. */
function readPackage(metadataPath: string): PackageIdentity {
    const metadata = JSON.parse(readFileSync(metadataPath, "utf8")) as Partial<PackageIdentity>
    if (typeof metadata.name !== "string" || !packageSegment.test(metadata.name) || typeof metadata.version !== "string" || !metadata.version)
        throw new Error(`无效的前端包身份: ${metadataPath}`)
    return { name: metadata.name, version: metadata.version }
}

/** 把 Vite 已解析的文件、资源原路径或样式来源转为宿主文件路径. */
function sourceFile(source: string, base: string): string {
    const cleaned = source.split("?", 1)[0]
    return cleaned.startsWith("file://") ? fileURLToPath(cleaned) : path.resolve(base, cleaned)
}

/** Vite、Vue 插件和 Rolldown 的生成辅助模块有独立虚拟标识, 版本来自构建实际工具链. */
function helperPackage(source: string): string | undefined {
    switch (source) {
        case "\0vite/preload-helper.js":
        case "\0vite/modulepreload-polyfill.js":
            return toolRequire.resolve("vite/package.json")
        case "\0plugin-vue:export-helper":
            return toolRequire.resolve("@vitejs/plugin-vue/package.json")
        case "\0rolldown/runtime.js": {
            const viteRequire = createRequire(toolRequire.resolve("vite/package.json"))
            return path.join(path.dirname(viteRequire.resolve("rolldown")), "../package.json")
        }
        default:
            return undefined
    }
}

/**
 * 在打包器移除纯 CSS 块前记录样式归属, 写盘后从实际输出生成许可输入清单.
 * Sass 和 CSS 引用通过编译过程的来源映射归属, 发布不启用源码映射文件.
 * 缺失包元数据、路径越界或已报告产物缺失时直接让构建失败.
 */
export function createFrontendLicenseManifest(): Plugin {
    const identities = new Map<string, PackageIdentity>()
    const readIdentities = new Map<string, PackageIdentity>()
    const styles = new Map<string, string[]>()
    let root: string
    let nodeModules: string | undefined

    /** 归并引用同一名称和精确版本的模块、样式和资产, pnpm 的包身份按实体元数据确定. */
    function addSource(source: string, base = root): void {
        let metadataPath: string | undefined
        if (source.startsWith("\0")) metadataPath = helperPackage(source)
        else {
            const resolved = sourceFile(source, base).replaceAll("\\", "/")
            const marker = "/node_modules/"
            const index = resolved.lastIndexOf(marker)
            if (index < 0) return
            const start = index + marker.length
            const parts = resolved.slice(start).split("/")
            const name = parts[0].startsWith("@") ? parts.slice(0, 2).join("/") : parts[0]
            if (!packageSegment.test(name)) throw new Error(`无法识别前端依赖来源: ${source}`)
            metadataPath = path.join(resolved.slice(0, start), name, "package.json")
            nodeModules ??= realpathSync(path.join(root, "node_modules"))
            const relative = path.relative(nodeModules, realpathSync(metadataPath))
            if (relative === ".." || relative.startsWith(`..${path.sep}`) || path.isAbsolute(relative)) throw new Error(`前端依赖来源越界: ${source}`)
        }
        if (!metadataPath) return
        let identity = readIdentities.get(metadataPath)
        if (!identity) {
            identity = readPackage(metadataPath)
            readIdentities.set(metadataPath, identity)
        }
        identities.set(`${identity.name}/${identity.version}`, identity)
    }

    return {
        name: "production-frontend-licenses",
        apply: "build",
        configResolved(config) {
            root = config.root
            nodeModules = undefined
            // Rolldown 的合并映射会把样式重新归到入口. 读取锁定版 Vite 的 CSS 转换原始映射, 保留嵌套 CSS 和 Sass 来源.
            const hook = config.plugins.find(({ name }) => name === "vite:css")?.transform
            if (!hook || typeof hook === "function") throw new Error("无法识别 Vite 的 CSS 来源映射, 请核对当前构建工具版本")
            const transform = hook.handler
            hook.handler = async function (code, id, details) {
                const result = await transform.call(this, code, id, details)
                if (result && typeof result !== "string" && result.code?.trim() && !id.startsWith("\0")) {
                    const source = sourceFile(id, root)
                    const map = typeof result.map === "string" ? (JSON.parse(result.map) as { sources?: string[] }) : result.map
                    const origins = map && "sources" in map ? (map.sources ?? []) : []
                    styles.set(id, [
                        source,
                        ...origins.filter((origin) => typeof origin === "string").map((origin) => sourceFile(origin, path.dirname(source))),
                    ])
                }
                return result
            }
        },
        buildStart() {
            identities.clear()
            readIdentities.clear()
            styles.clear()
        },
        renderChunk: {
            order: "post",
            handler(_code, chunk, _options, meta) {
                const contributesCss = (chunk.viteMetadata?.importedCss.size ?? 0) > 0
                for (const id of Object.keys(chunk.modules)) {
                    const origins = styles.get(id)
                    if (!origins) continue
                    const scope = this.getModuleInfo(id)?.meta?.vite?.cssScopeTo as [string, string | undefined] | undefined
                    const emitted = contributesCss && !/[?&](?:raw|transform-only|url)\b/.test(id)
                    if (!emitted && chunk.modules[id].renderedLength === 0) continue
                    if (
                        scope &&
                        !Object.values(meta.chunks).some(
                            ({ modules }) => modules[scope[0]] && (!scope[1] || modules[scope[0]].renderedExports.includes(scope[1])),
                        )
                    )
                        continue
                    for (const origin of origins) addSource(origin)
                }
            },
        },
        writeBundle: {
            order: "post",
            sequential: true,
            handler(options, bundle) {
                if (!options.dir) this.error("前端许可归属要求目录输出")
                const output = path.resolve(root, options.dir)
                const filenames = new Set<string>()
                for (const item of Object.values(bundle)) {
                    filenames.add(item.fileName)
                    if (item.type === "asset") {
                        for (const origin of item.originalFileNames) addSource(origin)
                    } else {
                        for (const [id, module] of Object.entries(item.modules)) if (module.renderedLength > 0) addSource(id)
                        if (item.sourcemapFileName) filenames.add(item.sourcemapFileName)
                    }
                }
                const assets = [...filenames].toSorted().map((file) => {
                    const data = readFileSync(path.join(output, file))
                    return { path: file, sha256: createHash("sha256").update(data).digest("hex") }
                })
                const packages = [...identities.keys()].toSorted().map((name) => identities.get(name)!)
                writeFileSync(path.join(output, manifestName), JSON.stringify({ schemaVersion: 1, packages, assets }, null, 2) + "\n", "utf8")
            },
        },
    }
}
