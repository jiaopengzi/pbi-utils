/**
 * FilePath    : pbi-utils\web\tests\features\scaffold\udfLocalIcon.test.ts
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 验证本地 UDF PNG 图标预览的真实文件类型.
 */
import { expect, it } from "vitest"
import { isLocalIconDataUrl, localIconDataUrl } from "@/features/scaffold/udfLocalIcon"

const png = "data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII="
const svg = btoa('<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 16 16"><rect width="16" height="16"/></svg>')

it("通过文件头校验的 PNG 原样交给浏览器解码", () => {
    expect(localIconDataUrl(png)).toBe(png)
    expect(isLocalIconDataUrl(png)).toBe(true)
})

it.each([
    ["SVG", "data:image/svg+xml;base64," + svg],
    ["伪装成 PNG 的 SVG", "data:image/png;base64," + svg],
    ["截断的 PNG 头", "data:image/png;base64,iVBORw0KGgo="],
    ["无效的 Base64", "data:image/png;base64,@@@@"],
    ["远端图片", "https://example.org/icon.png"],
    ["未读取结果", null],
    ["非文本结果", new ArrayBuffer(32)],
])("拒绝%s", (_name, data) => {
    expect(() => localIconDataUrl(data)).toThrow()
})

it("已有 SVG 和外部地址无法进入本地图标预览", () => {
    expect(isLocalIconDataUrl("data:image/svg+xml;base64," + svg)).toBe(false)
    expect(isLocalIconDataUrl("https://example.org/icon.png")).toBe(false)
})
