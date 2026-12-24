/**
 * FilePath    : pbi-utils\web\tests\features\scaffold\UdfLocalExportNamespaces.test.ts
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 验证多命名空间分别建包的清单编辑、选项保留和单批确认.
 */
import { expect, it } from "vitest"
import { DOMWrapper, flushPromises } from "@vue/test-utils"
import { ElSelect } from "element-plus"
import { setLocale } from "@/i18n"
import { LocalUdfExportMock } from "@/features/scaffold/udfLocalExportMock"
import UdfLocalExportPackage from "@/features/scaffold/UdfLocalExportPackage.vue"
import { action, button, ExportTransport, fixture, plan, preview } from "./udfLocalExportFixture"

const color = { id: "Acme.Color", version: "1.0.0", authors: "A", description: "条件格式" }
const text = { id: "Acme.Text", version: "2.0.0-beta", authors: "B", description: "字符串处理" }
const multi = "[data-test=udf-local-export-namespaces]"
const layout = "[data-test=udf-local-export-layout]"
const next = "[data-test=udf-local-export-next]"
const edit = "[data-test=udf-local-export-edit]"

/** 返回可操作的真实 DOM, 打开或返回清单时重新读取节点. */
function control(selector: string) {
    return new DOMWrapper(document.querySelector<HTMLInputElement>(selector)!)
}
/** 使用真实勾选、按钮及选择控件, 等待 Vue 更新请求和布局. */
async function click(selector: string) {
    control(selector).element.click()
    await flushPromises()
}
/** 通过只读命名空间定位同一个包的基本信息和说明, 避免依赖字典顺序. */
function row(id: string) {
    const prefix = `${multi} [data-package="${id}"]`
    return {
        select: prefix + " input[type=checkbox]",
        version: control(prefix + " td:nth-child(2) input"),
        authors: control(prefix + " td:nth-child(3) input"),
        description: control(prefix + " tr:nth-child(2) textarea"),
    }
}
/** 同一包的输入事件按顺序派发, 让各包独立通过字段校验. */
async function fill(pkg: typeof color): Promise<void> {
    const fields = row(pkg.id)
    await fields.authors.setValue(" " + pkg.authors + " ")
    await fields.description.setValue(pkg.description)
    await fields.version.setValue(pkg.version)
}
/** 独立模拟无清单目录, 通过真实 UDF 窗口发请求, 由测试控制宿主回复时机. */
async function emptyFolder() {
    const transport = new ExportTransport()
    const { bridge, wrapper, feedback } = await fixture(transport)
    const { items: locals } = await bridge.request("udf.localList", {}).promise
    const mock = new LocalUdfExportMock(true)
    await wrapper.get(button).trigger("click")
    const initial = mock.preview(locals, {})
    await transport.reply(undefined, initial)
    async function reply() {
        const result = mock.preview(locals, transport.exports.at(-1)!.params)
        await transport.reply(undefined, result)
        return result
    }
    return { transport, initial, wrapper, feedback, reply }
}

it("默认全选命名空间, 分别填写版本和说明并一次确认, 批量升级仍按清单分包且沿用精确依赖", async () => {
    const { transport, initial, reply } = await emptyFolder()
    expect(initial.suggestedPackageIds).toEqual([color.id, text.id])
    expect(control(layout + ' input[value="namespaces"]').element.checked).toBe(true)
    expect(control(next).element.disabled).toBe(true)
    for (const pkg of [color, text]) {
        const fields = row(pkg.id)
        expect(control(fields.select).element.checked).toBe(true)
        expect(fields.version.element.value).toBe("1.0.0")
        expect(fields.description.element.type).toBe("textarea")
        expect(fields.description.attributes("rows")).toBe("3")
        expect(fields.description.element.style.resize).toBe("vertical")
        expect(fields.description.element.maxLength).toBe(300)
        const cell = fields.description.element.closest("td")!
        expect(cell.colSpan).toBe(3)
        expect(cell.querySelector("label")?.control).toBe(fields.description.element)
        expect(cell.querySelector(".el-input__count:not(.is-outside)")?.textContent).toMatch(/0\s*\/\s*300/)
        expect(control(multi).text()).toContain(pkg.id + "/src/manifest.daxlib")
    }
    await fill(color)
    await fill(text)
    await row(text.id).version.setValue("01.0.0")
    expect(control(next).element.disabled).toBe(true)
    expect(control(multi + " [role=alert]").text()).toContain("1.0.0-beta")
    await row(text.id).version.setValue(text.version)
    await click(next)
    const manifests = [color, text]
    expect(transport.exports.at(-1)!.params).toEqual({ digest: initial.digest, options: { manifests } })
    expect(row(text.id).version.element.disabled).toBe(true)
    const prepared = await reply()
    expect(prepared.files.filter((path) => path.endsWith("manifest.daxlib"))).toEqual(["Acme.Color/src/manifest.daxlib", "Acme.Text/src/manifest.daxlib"])
    expect(prepared.packages[0]!.installationOrder.map((pkg) => pkg.packageId)).toEqual([text.id, color.id])
    expect(control(preview).text()).toContain(text.id + "@" + text.version)
    expect(control(preview).get("ol").get("li").text()).toBe("Acme.Text.Trim@1.1.0")
    await click("[data-test=udf-local-export-stable]")
    expect(transport.exports.at(-1)!.params).toEqual({ digest: prepared.digest, options: { manifests, upgradeStable: true } })
    const final = await reply()
    await action("confirm").trigger("click")
    expect(transport.exports.filter((item) => item.method === "udf.localExport").map((item) => item.params)).toEqual([
        { digest: final.digest, allowOverwrite: false, allowRemoval: false },
    ])
    await transport.reply(undefined, final)
})

it("取消勾选后仍按子目录导出, 返回编辑保留未选草稿并清除已退出包的手动版本, 失败可重试", async () => {
    const { wrapper, transport, feedback, reply } = await emptyFolder()
    await click(multi + " thead input")
    expect(control(next).element.disabled).toBe(true)
    await click(multi + " thead input")
    await fill(color)
    await fill(text)
    await click(next)
    await reply()
    await click('[data-function="Acme.Color.Name"] input[type=checkbox]')
    await reply()
    const stringPackage = wrapper.findAllComponents(UdfLocalExportPackage).find((item) => item.props("pkg").packageId === text.id)!
    await stringPackage.getComponent(ElSelect).setValue("2.0.0-beta")
    await flushPromises()
    await reply()
    await click(edit)
    await click(row(color.id).select)
    expect(row(color.id).authors.element.disabled).toBe(true)
    setLocale("en-us")
    await flushPromises()
    expect(control(multi).text()).toContain("1 of 2 packages selected")
    await click(next)
    const choices = [{ packageId: text.id, name: "Acme.Text.Trim", version: "2.0.0-beta" }]
    expect(transport.exports.at(-1)!.params.options).toEqual({ manifests: [text], choices })
    await transport.reply({ code: "UDF_EXPORT_OPTIONS", message: "请选择 1 至 1024 个不重复的本地命名空间, 不可同时指定单包清单" })
    expect(feedback).toHaveBeenCalledWith(expect.stringContaining("Choose 1 to 1024 distinct local namespaces"), "error")
    expect(row(color.id).description.element.value).toBe(color.description)
    await click(next)
    const only = await reply()
    expect(only.files).toContain("Acme.Text/src/manifest.daxlib")
    expect(only.files.every((path) => path.startsWith("Acme.Text/"))).toBe(true)
    await click(edit)
    await click(row(color.id).select)
    expect(row(color.id).authors.element.value.trim()).toBe(color.authors)
    await click(next)
    expect(transport.exports.at(-1)!.params.options).toEqual({ manifests: [color, text], choices })
    await action("cancel").trigger("click")
    await reply()
    expect(document.querySelector(preview)).toBeNull()
    expect(transport.exports.every((item) => item.method === "udf.localExportPreview")).toBe(true)
})

it("自定义单包与按命名空间分别建包互斥, 布局切换保留输入, 仅选择调用方时列出包外依赖", async () => {
    const { transport, reply } = await emptyFolder()
    await row(color.id).authors.setValue("Color author")
    await click(layout + ' input[value="single"]')
    const single = "[data-test=udf-local-export-manifest]"
    await control(single + " input").setValue("Acme")
    await control(single + " .el-form-item:nth-child(3) input").setValue("Common")
    await control(single + " textarea").setValue("Common package")
    await click(next)
    expect(transport.exports.at(-1)!.params.options).not.toHaveProperty("manifests")
    const one = await reply()
    expect(one.files).toContain("src/manifest.daxlib")
    await click(edit)
    await click(layout + ' input[value="namespaces"]')
    expect(row(color.id).authors.element.value).toBe("Color author")
    await row(color.id).description.setValue(color.description)
    await click(row(text.id).select)
    await click(next)
    expect(transport.exports.at(-1)!.params.options).toEqual({ manifests: [{ ...color, authors: "Color author" }] })
    const separate = await reply()
    expect(separate.files).toContain("Acme.Color/src/manifest.daxlib")
    expect(separate.packages[0]!.installationOrder[0]!.functions).toEqual(["Acme.Text.Trim"])
    await click(edit)
    await click(layout + ' input[value="single"]')
    expect(control(single + " input").element.value).toBe("Acme")
    await action("cancel").trigger("click")
})

it("翻页保留编辑且全选跨页生效, 只提交勾选的命名空间", async () => {
    const { transport, initial } = await emptyFolder()
    await action("cancel").trigger("click")
    await flushPromises()
    await click(button)
    const suggestedPackageIds = [color.id, ...Array.from({ length: 7 }, (_, index) => "Acme.Test" + index), text.id]
    await transport.reply(undefined, { ...initial, suggestedPackageIds })
    expect(document.querySelectorAll(multi + " tbody[data-package]")).toHaveLength(8)
    await click(multi + " thead input")
    await click(row(color.id).select)
    await fill(color)
    await click(multi + " .btn-next")
    expect(control(row(text.id).select).element.checked).toBe(false)
    await click(row(text.id).select)
    await fill(text)
    await click(multi + " .btn-prev")
    expect(row(color.id).description.element.value).toBe(color.description)
    await click(next)
    expect(transport.exports.at(-1)!.params.options).toEqual({ manifests: [color, text] })
    await transport.reply(undefined, initial)
    await action("cancel").trigger("click")
})

it("已有两个子包只收集新增包的清单, 重算不反复弹窗, 确认后再选目录直接预览三个包", async () => {
    const transport = new ExportTransport()
    const { bridge, wrapper } = await fixture(transport)
    const { items } = await bridge.request("udf.localList", {}).promise
    const mock = new LocalUdfExportMock(true)
    const initial = mock.preview(items, {})
    const existing = mock.preview(items, { digest: initial.digest, options: { manifests: [color, text] } })
    mock.confirm(items, { digest: existing.digest, allowRemoval: false, allowOverwrite: false })
    const date = { id: "Acme.Date", version: "1.0.0", authors: "C", description: "日期处理" }
    const entry = await bridge.request("udf.localSave", {
        definition: {
            schemaVersion: 1,
            name: "Acme.Date.Year",
            version: "1.0.0",
            metadata: { authors: date.authors, tags: "", description: date.description },
            tmdl: "function 'Acme.Date.Year' = () => 2026",
            description: "",
            dependencies: [],
        },
    }).promise
    const locals = [...items, entry]
    await wrapper.get(button).trigger("click")
    const result = mock.preview(locals, {})
    expect(result.needsManifest).toBe(false)
    expect(result.suggestedPackageIds).toEqual([date.id])
    expect(result.suggestedPackageAuthors).toEqual({ [date.id]: date.authors })
    expect(result.suggestedPackageDescriptions).toEqual({ [date.id]: date.description })
    await transport.reply(undefined, result)
    expect(document.querySelector(layout)).toBeNull()
    expect(document.querySelectorAll(multi + " [data-package]")).toHaveLength(1)
    expect(control(multi).element.parentElement!.textContent).toContain("已识别 Acme.Color、Acme.Text")
    expect(control(row(date.id).select).element.checked).toBe(true)
    expect(control(next).element.disabled).toBe(false)
    expect(row(date.id).authors.element.value).toBe(date.authors)
    expect(row(date.id).description.element.value).toBe(date.description)
    await click(next)
    expect(transport.exports.at(-1)!.params).toEqual({ digest: result.digest, options: { manifests: [date] } })
    const combined = mock.preview(locals, transport.exports.at(-1)!.params)
    expect(combined.suggestedPackageIds).toEqual([date.id])
    expect(combined.packages.map((pkg) => pkg.packageId)).toEqual([color.id, date.id, text.id])
    expect(combined.files.filter((file) => file.endsWith("/manifest.daxlib"))).toEqual([
        "Acme.Color/src/manifest.daxlib",
        "Acme.Date/src/manifest.daxlib",
        "Acme.Text/src/manifest.daxlib",
    ])
    expect(combined.packages.map((pkg) => pkg.manifestChanges.length > 0)).toEqual([false, true, false])
    expect(combined.overwriteFiles).toEqual([])
    expect(combined.unchangedFiles).toEqual(result.files)
    await transport.reply(undefined, combined)
    expect(document.querySelector(multi)).toBeNull()
    expect(document.querySelectorAll(preview + " table")).toHaveLength(3)
    await click(edit)
    expect(row(date.id).description.element.value).toBe(date.description)
    await click(row(date.id).select)
    await click(next)
    expect(transport.exports.at(-1)!.params).toEqual({ digest: combined.digest, options: {} })
    const skipped = mock.preview(locals, transport.exports.at(-1)!.params)
    await transport.reply(undefined, skipped)
    expect(document.querySelectorAll(preview + " table")).toHaveLength(2)
    expect(action("confirm").element.disabled).toBe(false)
    expect(action("confirm").text()).toBe("覆盖并导出")
    await click(edit)
    await click(row(date.id).select)
    await click(next)
    const final = mock.preview(locals, transport.exports.at(-1)!.params)
    await transport.reply(undefined, final)
    await action("confirm").trigger("click")
    expect(transport.exports.at(-1)!.params).toEqual({ digest: final.digest, allowRemoval: false, allowOverwrite: false })
    await transport.reply(undefined, mock.confirm(locals, transport.exports.at(-1)!.params))
    await click(button)
    await transport.reply(undefined, mock.preview(locals, {}))
    expect(document.querySelector(edit)).toBeNull()
    expect(document.querySelectorAll(preview + " table")).toHaveLength(3)
    expect(action("confirm").element.disabled).toBe(false)
    expect(document.querySelector(".udf-export-unchanged")?.textContent).toContain("覆盖全部导出文件")
    await action("cancel").trigger("click")
})

it("一个已有子包也能跳过全部新增包并保留原包改版、升级和索引选项", async () => {
    const transport = new ExportTransport()
    const { wrapper } = await fixture(transport)
    const suggestedPackageIds = [color.id, "Acme.Date"]
    const current = { ...plan, suggestedPackageIds }
    await wrapper.get(button).trigger("click")
    await transport.reply(undefined, current)
    expect(document.querySelector(layout)).toBeNull()
    setLocale("en-us")
    await flushPromises()
    expect(control(multi).element.parentElement!.textContent).toContain("The export will include Acme.Text")
    await click(multi + " thead input")
    await click(next)
    expect(transport.exports.at(-1)!.params.options).toEqual({})
    await transport.reply(undefined, current)
    await click("[data-test=udf-local-export-stable]")
    await transport.reply(undefined, current)
    await click('.udf-export-placement input[value="prepend"]')
    await transport.reply(undefined, current)
    await wrapper.getComponent(UdfLocalExportPackage).getComponent(ElSelect).setValue("1.2.0")
    await flushPromises()
    await transport.reply(undefined, current)
    await click(edit)
    await click(row(color.id).select)
    await fill(color)
    await click(next)
    expect(transport.exports.at(-1)!.params.options).toEqual({
        manifests: [color],
        upgradeStable: true,
        indexPosition: "prepend",
        choices: [{ packageId: text.id, name: "Acme.Text.Trim", version: "1.2.0" }],
    })
    await action("cancel").trigger("click")
    await transport.reply(undefined, current)
    expect(document.querySelector(preview)).toBeNull()
    expect(transport.exports.every((item) => item.method === "udf.localExportPreview")).toBe(true)
})
