/**
 * FilePath    : pbi-utils\web\src\features\scaffold\udfReadmeImage.ts
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 从剪贴板提取栅格图片, 供本地 UDF 文档使用.
 */
import { markdownLanguage } from "@codemirror/lang-markdown"
import type { EditorTextPatch } from "@/features/code/editorText"

const maxBytes = 2 * 1024 * 1024
const maxDimension = 4096
const raster = /^image\/(?:png|jpe?g|webp|gif|bmp|x-ms-bmp|avif|tiff)$/iu
const numberedPng = /^([0-9]{3,10})\.png$/u
const htmlImage = /<img\b[^<>]{1,4096}>/giu
const htmlAttribute = /\s([\w:-]+)\s*=\s*(?:"([^"]*)"|'([^']*)')/dgu
type ImageReference = { path: string; from: number; to: number }

/** 从浏览器的剪贴板项目或文件列表读取首张图片. 普通文字粘贴自行处理. */
export function clipboardImage(clipboard: DataTransfer | null): File | undefined {
    if (!clipboard) return
    for (const item of Array.from(clipboard.items)) {
        if (item.kind === "file" && item.type.startsWith("image/")) {
            const file = item.getAsFile()
            if (file) return file
        }
    }
    return Array.from(clipboard.files).find((file) => file.type.startsWith("image/"))
}

/** 按 Markdown 引用标签的大小写和空白约定匹配定义. */
function labelKey(value: string): string {
    return value.trim().replace(/\s+/gu, " ").toLowerCase()
}

/** 核验本地相对 PNG 路径, 保留原始 URL 范围供只改写路径. */
function reference(markdown: string, from: number, to: number, markdownUrl = false): ImageReference | undefined {
    const raw = markdown.slice(from, to)
    const path = markdownUrl ? raw.replace(/\\([.+_/-])/gu, "$1") : raw
    const relative = path.replace(/^\.\//u, "")
    if (relative.length > 1024 || !/\.png$/iu.test(relative) || /[:\\?#\s<>]/u.test(relative)) return
    if (relative.split("/").every((part) => part && part !== "." && part !== "..")) return { path, from, to }
}

/** 用编辑器的 Markdown 语法树定位图片 URL, 只改实际图片或其首个定义, 跳过代码示例. */
export function localReadmeImageReferences(markdown: string): ImageReference[] {
    const paths: ImageReference[] = []
    const labels = new Set<string>()
    const definitions = new Map<string, ImageReference | undefined>()
    const readUrl = (from: number, to: number) =>
        markdown[from] === "<" && markdown[to - 1] === ">" ? reference(markdown, from + 1, to - 1, true) : reference(markdown, from, to, true)
    markdownLanguage.parser.parse(markdown).iterate({
        enter({ name, from, to, node }) {
            if (name === "Image") {
                const url = node.getChild("URL")
                if (url) {
                    const path = readUrl(url.from, url.to)
                    if (path) paths.push(path)
                } else {
                    const label = node.getChild("LinkLabel")
                    const [start, end] = node.getChildren("LinkMark")
                    const text =
                        label && label.to - label.from > 2
                            ? markdown.slice(label.from + 1, label.to - 1)
                            : markdown.slice(start?.to ?? from + 2, end?.from ?? to - 1)
                    labels.add(labelKey(text))
                }
            } else if (name === "LinkReference") {
                const label = node.getChild("LinkLabel")
                const url = node.getChild("URL")
                if (!label || !url) return
                const key = labelKey(markdown.slice(label.from + 1, label.to - 1))
                if (!definitions.has(key)) definitions.set(key, readUrl(url.from, url.to))
            } else if (name === "HTMLTag" || name === "HTMLBlock") {
                for (const image of markdown.slice(from, to).matchAll(htmlImage)) {
                    const source = [...image[0].matchAll(htmlAttribute)].findLast((attribute) => attribute[1]!.toLowerCase() === "src")
                    const range = source?.indices?.[2] ?? source?.indices?.[3]
                    if (!range) continue
                    const offset = from + image.index
                    const path = reference(markdown, offset + range[0], offset + range[1])
                    if (path) paths.push(path)
                }
            }
        },
    })
    for (const label of labels) {
        const path = definitions.get(label)
        if (path) paths.push(path)
    }
    return paths.toSorted((left, right) => left.from - right.from)
}

/** 新编号及旧相对图片均可按需读取, 普通说明不触发额外宿主请求. */
export function hasLocalReadmeImage(markdown: string): boolean {
    return localReadmeImageReferences(markdown).length > 0
}

/** 为经过格式核验的函数名和精确版本生成约定路径前缀. */
export function localReadmeImagePrefix(name: string, version: string): string {
    return "images/" + name + "-" + version + "/"
}

/** 新粘贴只接受对应当前函数名、精确版本的规范编号, 排除多余前导零. */
export function isLocalReadmeImagePath(path: string, name: string, version: string): boolean {
    const prefix = localReadmeImagePrefix(name, version)
    return path.startsWith(prefix) && isLocalReadmeImageFile(path.slice(prefix.length))
}

/** 核验宿主签发的规范数字 PNG 文件名. */
export function isLocalReadmeImageFile(file: string): boolean {
    const match = numberedPng.exec(file)
    if (!match || match[0] !== file) return false
    const sequence = Number(match[1])
    return sequence > 0 && sequence <= 2_147_483_647 && sequence.toString().padStart(3, "0") === match[1]
}

/** 生成仅修改已知附件路径的编辑批次, 未关联路径及其余同一行文本保持原样. */
export function rebaseLocalReadmeImages(markdown: string, prefix: string, fileForPath: (path: string) => string | undefined): EditorTextPatch | undefined {
    const changes: EditorTextPatch["changes"][number][] = []
    let next = ""
    let end = 0
    for (const { path, from, to } of localReadmeImageReferences(markdown)) {
        const file = fileForPath(path)
        if (!file || !isLocalReadmeImageFile(file) || path === prefix + file) continue
        const insert = prefix + file
        changes.push({ from, to, insert })
        next += markdown.slice(end, from) + insert
        end = to
    }
    return changes.length ? { source: markdown, target: next + markdown.slice(end), changes } : undefined
}

/** 静态 PNG 保留原始字节; 其他常见栅格图片在浏览器内转换为 PNG. 容量或解码失败返回空. */
export async function readReadmeImage(file: File): Promise<string | undefined> {
    if (!raster.test(file.type) || !file.size) return
    let png: Blob = file
    if (file.type !== "image/png") {
        const bitmap = await createImageBitmap(file)
        try {
            if (bitmap.width > maxDimension || bitmap.height > maxDimension) return
            const canvas = document.createElement("canvas")
            canvas.width = bitmap.width
            canvas.height = bitmap.height
            const context = canvas.getContext("2d")
            if (!context) return
            context.drawImage(bitmap, 0, 0)
            const converted = await new Promise<Blob | null>((resolve) => canvas.toBlob(resolve, "image/png"))
            if (!converted) return
            png = converted
        } finally {
            bitmap.close()
        }
    }
    if (png.size > maxBytes) return
    return new Promise<string | undefined>((resolve) => {
        const reader = new FileReader()
        reader.addEventListener("load", () => resolve(typeof reader.result === "string" ? reader.result : undefined), { once: true })
        reader.addEventListener("error", () => resolve(undefined), { once: true })
        reader.readAsDataURL(png)
    })
}
