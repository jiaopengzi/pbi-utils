/**
 * FilePath    : pbi-utils\web\tests\features\scaffold\UdfLocalExportAuthors.test.ts
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 验证按命名空间建议作者和包说明、超长修正以及编辑草稿的隔离.
 */
import { expect, it } from "vitest"
import { DOMWrapper, flushPromises } from "@vue/test-utils"
import type { LocalUdfEntry } from "@/features/scaffold/contracts"
import { createManifestDraft } from "@/features/scaffold/udfExportManifest"
import { LocalUdfExportMock } from "@/features/scaffold/udfLocalExportMock"
import { setLocale } from "@/i18n"
import { action, button, ExportTransport, fixture, plan } from "./udfLocalExportFixture"

/** 提供带精确版本和可选摘要元数据的只读模拟函数, 不在本地目录中写文件. */
function entry(name: string, version: string, authors?: string, summary = ""): LocalUdfEntry {
    return {
        id: name + version,
        baseline: version,
        definition: {
            schemaVersion: 1,
            name,
            version,
            description: "函数文档不能代替包摘要",
            tmdl: `function '${name}' = () => 1`,
            dependencies: [],
            metadata: authors === undefined ? undefined : { authors, description: summary, tags: "" },
        },
    }
}

it("每个完整函数名只采纳首选版本的作者, 按名称排序并在精确命名空间内忽略大小写去重", () => {
    const mock = new LocalUdfExportMock(true)
    const initial = mock.preview(
        [
            entry("JPZ.Color.Sentiment", "1.0.0", " alex, , KIM , Alex"),
            entry("JPZ.Color.Contrast", "1.9.0", "Old"),
            entry("JPZ.Color.Contrast", "1.10.0", " Sam , Alex , sam,"),
            entry("JPZ.Color.Contrast", "3.0.0-beta", "Preview"),
            entry("jpz.color.Alpha", "1.2.0-rc.2", "Later"),
            entry("jpz.color.Alpha", "1.2.0-rc.1", "Earlier"),
            entry("JPZ.Color.Light.Level", "1.0.0", "Sam"),
            entry("JPZ.Str.Unquote", "1.0.0", "Sam,Lee"),
            entry("JPZ.Date.Year", "1.0.0", "Previous"),
            entry("JPZ.Date.Year", "2.0.0"),
            entry("JPZ.Empty.Value", "1.0.0", " , , "),
        ],
        {},
    )
    expect(initial.suggestedPackageAuthors).toEqual({
        "JPZ.Color": "Later,Sam,Alex,KIM",
        "JPZ.Color.Light": "Sam",
        "JPZ.Str": "Sam,Lee",
    })
})

it("单函数包使用首选版本摘要, 同名多版本只算一个函数, 子命名空间独立, 多函数和缺少摘要都留空", () => {
    const mock = new LocalUdfExportMock(true)
    const initial = mock.preview(
        [
            entry("JPZ.Color.Sentiment", "1.9.0", "Older", "旧版"),
            entry("jpz.color.sentiment", "1.10.0", "Stable", " \t**色彩**  说明  \r\n  \t  \n\r首选\f版本\u0085 示例\u2028\u2029  `#188818`  "),
            entry("JPZ.Color.Sentiment", "3.0.0-beta", "Beta", "新版预发"),
            entry("JPZ.Color.Light.Level", "1.0.0-beta.9", "Early", "旧预发"),
            entry("JPZ.Color.Light.Level", "1.0.0-beta.10", "Later", "亮度"),
            entry("JPZ.Str.Unquote", "1.0.0", "Sam", "文本"),
            entry("JPZ.Str.Trim", "1.0.0"),
            entry("JPZ.Date.Year", "1.0.0", "Previous", "历史说明"),
            entry("JPZ.Date.Year", "2.0.0", "Current", " \n\t "),
            entry("JPZ.Other.Empty", "1.0.0"),
        ],
        {},
    )
    expect(initial.suggestedPackageDescriptions).toEqual({ "JPZ.Color": "**色彩**  说明 首选 版本 示例 `#188818`", "JPZ.Color.Light": "亮度" })
    expect(initial.suggestedPackageAuthors).toMatchObject({ "JPZ.Color": "Stable", "JPZ.Color.Light": "Later", "JPZ.Str": "Sam" })
})

it("只采纳建议映射自身的键, 原型属性不作为建议, 自定义单包仍为空白作者和包说明", () => {
    const draft = createManifestDraft({ ...plan, needsManifest: true, suggestedPackageIds: ["constructor", "toString", "__proto__"] })
    expect(draft.rows.map((row) => row.authors)).toEqual(["", "", ""])
    expect(draft.rows.map((row) => row.description)).toEqual(["", "", ""])
    const single = createManifestDraft({
        ...plan,
        needsManifest: true,
        suggestedPackageIds: ["JPZ"],
        suggestedPackageAuthors: { JPZ: "Sam" },
        suggestedPackageDescriptions: { JPZ: "说明" },
    })
    expect(single.single).toMatchObject({ authors: "", description: "" })
    expect(single.rows[0]).toMatchObject({ authors: "Sam", description: "说明" })
})

/** 始终读取当前布局里的实际控件, 避免对已卸载的表单派发事件. */
function input(selector: string) {
    return new DOMWrapper(document.querySelector<HTMLInputElement>(selector)!)
}

it("完整保留超过 128 字符的建议直至用户修正, 切换布局和返回编辑时不重填作者", async () => {
    const transport = new ExportTransport()
    const { wrapper } = await fixture(transport)
    const mock = new LocalUdfExportMock(true)
    const a = "A".repeat(64)
    const b = "B".repeat(64)
    const locals = [
        entry("JPZ.Color.Contrast", "1.0.0", a, "对比度"),
        entry("JPZ.Color.Sentiment", "1.0.0", b, "配色"),
        entry("JPZ.Str.Unquote", "1.0.0", "Lee", "去掉引号"),
    ]
    const initial = mock.preview(locals, {})
    await wrapper.get(button).trigger("click")
    await transport.reply(undefined, initial)
    const color = '[data-package="JPZ.Color"]'
    const str = '[data-package="JPZ.Str"]'
    const authors = " td:nth-child(3) input"
    const description = " textarea"
    const layout = "[data-test=udf-local-export-layout]"
    const next = "[data-test=udf-local-export-next]"
    expect(input(color + authors).element.value).toBe(a + "," + b)
    expect(input(str + authors).element.value).toBe("Lee")
    expect(input(color + description).element.value).toBe("")
    expect(input(str + description).element.value).toBe("去掉引号")
    expect(input(color + " [role=alert]").text()).toContain("128")
    const text = "色".repeat(300)
    await input(color + description).setValue(text)
    await input(str + description).setValue("文本")
    expect(input(color + description).element.closest("td")!.textContent).toMatch(/300\s*\/\s*300/)
    expect(input(next).element.disabled).toBe(true)
    setLocale("en-us")
    await flushPromises()
    expect(input(color + " [role=alert]").text()).toContain("128 characters")
    const corrected = a + "," + b.slice(1)
    await input(color + authors).setValue(corrected)
    expect(input(next).element.disabled).toBe(false)
    await input(str + authors).setValue("")
    await input(str + description).setValue("")
    input(layout + ' input[value="single"]').element.click()
    await flushPromises()
    expect(input("[data-test=udf-local-export-manifest] .el-form-item:nth-child(3) input").element.value).toBe("")
    input(layout + ' input[value="namespaces"]').element.click()
    await flushPromises()
    expect(input(str + authors).element.value).toBe("")
    expect(input(str + description).element.value).toBe("")
    expect(input(next).element.disabled).toBe(true)
    await input(str + authors).setValue("Lee")
    expect(input(next).element.disabled).toBe(true)
    await input(str + description).setValue("文本")
    input(next).element.click()
    await flushPromises()
    const params = transport.exports.at(-1)!.params
    expect(params.options).toEqual({
        manifests: [
            { id: "JPZ.Color", version: "1.0.0", authors: corrected, description: text },
            { id: "JPZ.Str", version: "1.0.0", authors: "Lee", description: "文本" },
        ],
    })
    await transport.reply(undefined, mock.preview(locals, params))
    input("[data-test=udf-local-export-edit]").element.click()
    await flushPromises()
    expect(input(color + authors).element.value).toBe(corrected)
    expect(input(str + authors).element.value).toBe("Lee")
    expect(input(str + description).element.value).toBe("文本")
    await action("cancel").trigger("click")
})
