/**
 * FilePath    : pbi-utils\web\tests\features\scaffold\udfLocalIcon.test.ts
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 本地 UDF 静态 SVG 预览的内容、尺寸和字节边界.
 */
import { expect, it } from "vitest"
import { localIconDataUrl } from "@/features/scaffold/udfLocalIcon"

/** 按用户文件的 UTF-8 字节调用预览, 不向页面插入文件中的节点. */
function preview(svg: string): string {
    return localIconDataUrl(new TextEncoder().encode(svg).buffer)
}

it("静态 SVG 保留中文、内部渐变和未使用的标准命名空间, 16 KiB 按原始字节判断", () => {
    const svg =
        '<svg xmlns="http://www.w3.org/2000/svg" xmlns:xlink="http://www.w3.org/1999/xlink" width="512px" height="512"><title>函数</title><defs><linearGradient id="g"><stop offset="0" stop-color="#123456"/></linearGradient></defs><rect width="16" height="16" fill="url(#g)"/></svg>'
    const exact = svg + " ".repeat(16384 - new TextEncoder().encode(svg).length)
    const url = preview(exact)
    expect(url).toMatch(/^data:image\/svg\+xml;base64,/u)
    expect(new TextDecoder().decode(Uint8Array.from(atob(url.split(",")[1]!), (char) => char.charCodeAt(0)))).toBe(exact)
    expect(() => preview(exact + " ")).toThrow()
})

it.each([
    ['width="16"', ""],
    ['width="513" height="16"', ""],
    ['viewBox="0 0 0 16"', ""],
    ['viewBox="0 0 16 16"', '<image href="https://example.org/icon.png"/>'],
    ['viewBox="0 0 16 16"', '<animate attributeName="width"/>'],
])("拒绝不完整尺寸、越界、外部图片和动画 (%s %s)", (attributes, content) => {
    const svg = `<svg xmlns="http://www.w3.org/2000/svg" ${attributes}>${content}</svg>`
    expect(() => preview(svg)).toThrow()
})
