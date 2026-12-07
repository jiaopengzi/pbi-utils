/**
 * FilePath    : pbi-utils\web\src\features\scaffold\udfLocalIcon.ts
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 本地 PNG 包图标的选择器和预览类型核验.
 */
const pngPrefix = "data:image/png;base64,"
const pngHeader = [137, 80, 78, 71, 13, 10, 26, 10, 0, 0, 0, 13, 73, 72, 68, 82]

/** 预览只接受宿主保存的 PNG 数据地址. */
export function isLocalIconDataUrl(url?: string | null): boolean {
    return !!url?.startsWith(pngPrefix)
}

/** 检查 FileReader 返回值的真实 PNG 文件头. 不支持的格式抛错, 调用方继续用浏览器解码确认. */
export function localIconDataUrl(data: FileReader["result"]): string {
    if (typeof data !== "string" || !isLocalIconDataUrl(data)) throw new Error()
    const header = atob(data.slice(pngPrefix.length, pngPrefix.length + 24))
    if (!pngHeader.every((byte, index) => byte === header.charCodeAt(index))) throw new Error()
    return data
}
