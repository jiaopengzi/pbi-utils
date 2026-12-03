/**
 * FilePath    : pbi-utils\web\src\features\scaffold\udfLocalIcon.ts
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 本地图标选取及预览的字节和静态内容校验.
 */
/** 两种本地图标的原始文件预算, 与宿主保持一致. */
export const localIconMaxBytes = 16 * 1024
const pngHeader = [137, 80, 78, 71, 13, 10, 26, 10, 0, 0, 0, 13, 73, 72, 68, 82]
const svgNamespace = "http://www.w3.org/2000/svg"
const svgElements = new Set("g defs title desc path rect circle ellipse line polygon polyline linearGradient radialGradient stop".split(" "))
const localPaint = /^url\(#[A-Za-z_][\w.-]*\)$/u

/** 屏蔽明显不安全的 SVG, 不将解析得到的原始节点加入页面. 宿主保存时另作完整验证. */
function isSvg(bytes: ArrayBuffer): boolean {
    const text = new TextDecoder("utf-8", { fatal: true }).decode(bytes)
    if (/<!DOCTYPE|<!ENTITY|<\?(?!xml\s)/iu.test(text)) return false
    const root = new DOMParser().parseFromString(text, "image/svg+xml").documentElement
    if (root.namespaceURI !== svgNamespace || root.localName !== "svg") return false
    const viewBox = root
        .getAttribute("viewBox")
        ?.trim()
        .split(/[\s,]+/u)
        .map(Number)
    if (
        viewBox &&
        (viewBox.length !== 4 || viewBox.some((value) => !Number.isFinite(value) || Math.abs(value) > 1000000) || viewBox[2]! <= 0 || viewBox[3]! <= 0)
    )
        return false
    const sides = ["width", "height"].map((name) => root.getAttribute(name))
    if ((sides[0] === null) !== (sides[1] === null) || (!viewBox && sides[0] === null)) return false
    if (
        sides.some(
            (value) => value !== null && (!/^(?:\d+(?:\.\d*)?|\.\d+)(?:px)?$/u.test(value) || Number.parseFloat(value) <= 0 || Number.parseFloat(value) > 512),
        )
    )
        return false
    const children = Array.from(root.querySelectorAll("*"))
    return (
        children.length <= 511 &&
        [root, ...children].every(
            (element) =>
                element.namespaceURI === svgNamespace &&
                (element === root || svgElements.has(element.localName)) &&
                Array.from(element.attributes).every((attr) => {
                    if (attr.name === "xmlns") return attr.value === svgNamespace
                    if (attr.name === "xmlns:xlink") return attr.value === "http://www.w3.org/1999/xlink"
                    if (attr.namespaceURI || /^(?:style|href|src|on)/iu.test(attr.name)) return false
                    return !/url\s*\(/iu.test(attr.value) || ((attr.name === "fill" || attr.name === "stroke") && localPaint.test(attr.value))
                }),
        )
    )
}

/** 确认文件字节与尺寸匹配后才生成 img 预览地址. 损坏、超量或不支持的输入抛错. */
export function localIconDataUrl(buffer: ArrayBuffer): string {
    if (!buffer.byteLength || buffer.byteLength > localIconMaxBytes) throw new Error()
    const bytes = new Uint8Array(buffer)
    let mime: string
    if (bytes.length >= 33 && pngHeader.every((byte, index) => byte === bytes[index])) {
        const view = new DataView(buffer)
        if ([view.getUint32(16), view.getUint32(20)].some((size) => size < 1 || size > 512)) throw new Error()
        mime = "image/png"
    } else if (isSvg(buffer)) mime = "image/svg+xml"
    else throw new Error()
    return "data:" + mime + ";base64," + btoa(String.fromCharCode(...bytes))
}

/** 图标预览仅允许两种受支持的本地 data URL. */
export function isLocalIconDataUrl(url?: string | null): boolean {
    return !!url && /^data:image\/(?:png|svg\+xml);base64,/u.test(url)
}
