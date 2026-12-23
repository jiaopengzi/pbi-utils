/**
 * FilePath    : pbi-utils\web\tests\features\scaffold\UdfLocalExportVersions.test.ts
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 验证导出候选选择、原目录重算、风险确认和冲突阻断.
 */
import { expect, it } from "vitest"
import { DOMWrapper, flushPromises } from "@vue/test-utils"
import { ElSelect } from "element-plus"
import { MockTransport } from "@/bridge/mock"
import UdfLocalExportPackage from "@/features/scaffold/UdfLocalExportPackage.vue"
import { setLocale } from "@/i18n"
import { action, button, ExportTransport, fixture, plan, preview } from "./udfLocalExportFixture"

/** 在实际弹窗的控件上操作, 让组件和请求状态更新后再断言. */
async function click(selector: string): Promise<void> {
    document.querySelector<HTMLElement>(selector)!.click()
    await flushPromises()
}

it("跨包依赖按精确版本阻断, 选预发、切换索引位置、升级和恢复时保留原目录并逐次核验摘要", async () => {
    const { wrapper, request } = await fixture(new MockTransport(false, false), true)
    await click(button)
    const dialog = new DOMWrapper(document.querySelector<HTMLElement>(preview)!)
    const text = wrapper.findAllComponents(UdfLocalExportPackage).find((c) => c.props("pkg").packageId === "Acme.Text")!
    const digest = async () => (await request.mock.results.at(-1)!.value.promise).digest
    const initial = await digest()
    expect(dialog.text()).toContain("上次导出")
    expect(dialog.text()).toContain("最新稳定版")
    expect(dialog.text()).toContain("本次导出")
    expect(dialog.findAll("details pre").map((pre) => pre.text())).toEqual(["- Acme.Color.Name @ 1.1.0", "- Acme.Text.Trim @ 1.1.0"])
    await text.getComponent(ElSelect).setValue("2.0.0-beta")
    await flushPromises()
    const choices = [{ packageId: "Acme.Text", name: "Acme.Text.Trim", version: "2.0.0-beta" }]
    expect(request.mock.calls.at(-1)?.slice(0, 2)).toEqual(["udf.localExportPreview", { digest: initial, options: { choices } }])
    const beta = await digest()
    expect(beta).not.toBe(initial)
    expect(dialog.get("[role=alert]").text()).toContain("依赖版本冲突")
    expect(dialog.get("[role=alert]").text()).toContain("Acme.Text.Trim @ 1.1.0")
    expect(action("confirm").element.disabled).toBe(true)
    await action("confirm").trigger("click")
    expect(request.mock.calls).toHaveLength(2)
    await click('.udf-export-placement input[value="prepend"]')
    expect(request.mock.calls.at(-1)?.[1]).toEqual({ digest: beta, options: { choices, indexPosition: "prepend" } })
    expect(dialog.get("summary").text()).toContain("插入到文首")
    const prepend = await digest()
    await click("[data-test=udf-local-export-stable]")
    expect(request.mock.calls.at(-1)?.[1]).toEqual({ digest: prepend, options: { upgradeStable: true, indexPosition: "prepend" } })
    expect(dialog.find("[role=alert]").exists()).toBe(false)
    expect(action("confirm").element.disabled).toBe(false)
    const stable = await digest()
    await click("[data-test=udf-local-export-reset]")
    expect(request.mock.calls.at(-1)?.[1]).toEqual({ digest: stable, options: { indexPosition: "prepend" } })
    await action("confirm").trigger("click")
    await flushPromises()
    await click(button)
    expect(dialog.element.isConnected).toBe(false)
    expect(document.querySelector(".udf-export-review")?.textContent).toContain("文件无变化")
    expect(document.querySelector(".udf-export-placement")).toBeNull()
    expect(action("confirm").element.disabled).toBe(true)
})

it("上次导出后新增的函数默认不选, 升级稳定版不会自动加入纯预发函数, 新文档与原文件分开列示", async () => {
    const { bridge } = await fixture(new MockTransport(false, false), true)
    const first = await bridge.request("udf.localExportPreview", {}).promise
    await bridge.request("udf.localExport", { digest: first.digest, allowOverwrite: true, allowRemoval: false }).promise
    // 同一客户端依次加入新版、全新函数和纯预发函数.
    const save = (name: string, version: string) =>
        bridge.request("udf.localSave", {
            definition: { schemaVersion: 1, name, version, tmdl: `function '${name}' = () => 2`, description: "", dependencies: [] },
        }).promise
    await save("Acme.Text.Trim", "1.2.0")
    await save("Acme.Text.New", "1.1.0")
    await save("Acme.Text.Preview", "2.0.0-beta")
    const pinned = await bridge.request("udf.localExportPreview", {}).promise
    expect(pinned.packages[1]!.candidates).toMatchObject([
        { name: "Acme.Text.New", version: "", status: "available" },
        { name: "Acme.Text.Preview", version: "", status: "available" },
        { name: "Acme.Text.Trim", version: "1.1.0", latestStable: "1.2.0", status: "kept" },
    ])
    expect(pinned.unchangedFiles).toEqual(pinned.files)
    const upgraded = await bridge.request("udf.localExportPreview", { digest: pinned.digest, options: { upgradeStable: true } }).promise
    expect(upgraded.packages[1]!.candidates.map((row) => row.version)).toEqual(["1.1.0", "", "1.2.0"])
    expect(upgraded.issues).toHaveLength(1)
    expect(upgraded.files).toEqual([])
    const corrected = await bridge.request("udf.localExportPreview", {
        digest: upgraded.digest,
        options: { upgradeStable: true, choices: [{ packageId: "Acme.Text", name: "Acme.Text.Trim", version: "1.1.0" }] },
    }).promise
    expect(corrected.issues).toEqual([])
    const newDoc = "Acme.Text/docs/functions/Acme.Text.New.md"
    expect(corrected.files).toContain(newDoc)
    expect(corrected.overwriteFiles).not.toContain(newDoc)
    expect(corrected.overwriteFiles).toContain("Acme.Text/functions.lock.json")
    expect(corrected.unchangedFiles).toContain("Acme.Color/src/README.md")
})

it("缺失的上次版本可以取消勾选, 未选的预发行版必须明确指定, 移除记录即使没有文档也要确认", async () => {
    const transport = new ExportTransport()
    const { wrapper } = await fixture(transport)
    await wrapper.get(button).trigger("click")
    const missing = structuredClone(plan)
    const pkg = missing.packages[0]!
    const old = pkg.candidates[0]!
    Object.assign(old, { status: "missing", versions: [], latestStable: "" })
    const name = "Acme.Text.Preview"
    pkg.candidates.push({ ...old, name, status: "available", version: "", previousVersion: "", versions: ["0.1.0-rc.1"] })
    missing.issues.push({ code: "missing", packageId: pkg.packageId, name: old.name, detail: old.previousVersion })
    await transport.reply(undefined, missing)
    const dialog = new DOMWrapper(document.querySelector<HTMLElement>(preview)!)
    expect(dialog.get("[role=alert]").text()).toContain("上次版本缺失")
    expect(action("confirm").element.disabled).toBe(true)
    const [first, second] = dialog.findAll<HTMLInputElement>("tr input[type=checkbox]")
    expect(first!.element.checked).toBe(true)
    expect(second!.element.disabled).toBe(true)
    first!.element.click()
    await flushPromises()
    const excluded = { packageId: pkg.packageId, name: old.name, version: "" }
    expect(transport.exports.at(-1)!.params).toEqual({ digest: plan.digest, options: { choices: [excluded] } })
    const empty = structuredClone(missing)
    empty.digest = "b".repeat(64)
    const emptyPkg = empty.packages[0]!
    Object.assign(emptyPkg.candidates[0]!, { status: "removed", version: "" })
    emptyPkg.functions = []
    empty.issues = [{ code: "empty", packageId: pkg.packageId, name: "", detail: "" }]
    await transport.reply(undefined, empty)
    expect(dialog.get("[role=alert]").text()).toContain("请至少选择一个函数")
    await wrapper.getComponent(UdfLocalExportPackage).findAllComponents(ElSelect)[1]!.setValue("0.1.0-rc.1")
    await flushPromises()
    expect(transport.exports.at(-1)!.params).toEqual({
        digest: empty.digest,
        options: { choices: [excluded, { packageId: pkg.packageId, name, version: "0.1.0-rc.1" }] },
    })
    const corrected = structuredClone(empty)
    corrected.digest = "c".repeat(64)
    corrected.issues = []
    corrected.packages[0]!.functions.push({ name, version: "0.1.0-rc.1" })
    Object.assign(corrected.packages[0]!.candidates[1]!, { status: "added", version: "0.1.0-rc.1" })
    corrected.overwriteFiles = [plan.files[0]!]
    await transport.reply(undefined, corrected)
    expect(action("confirm").element.disabled).toBe(true)
    await click("[data-test=udf-local-export-removal] input")
    await action("confirm").trigger("click")
    expect(transport.exports.at(-1)!.params).toEqual({ digest: corrected.digest, allowOverwrite: true, allowRemoval: true })
    await transport.reply(undefined, corrected)
})

it("同版本修改和清理文档分别确认，重新预览后两项确认均失效", async () => {
    setLocale("en-us")
    const transport = new ExportTransport()
    const { wrapper } = await fixture(transport)
    await wrapper.get(button).trigger("click")
    const changing = structuredClone(plan)
    changing.packages[0]!.candidates[0]!.status = "changed"
    changing.removedFiles = ["docs/functions/Acme.Text.Old.md"]
    changing.overwriteFiles = [plan.files[0]!]
    changing.unchangedFiles = [plan.files[1]!]
    await transport.reply(undefined, changing)
    const dialog = new DOMWrapper(document.querySelector<HTMLElement>(preview)!)
    expect(dialog.text()).toContain("Content changed at same version")
    expect(dialog.text()).toContain(changing.removedFiles[0])
    expect(dialog.findAll("dt").map((item) => item.text())).toEqual(["Remove", "Overwrite", "Unchanged"])
    const acknowledge = "[data-test=udf-local-export-change] input"
    const remove = "[data-test=udf-local-export-removal] input"
    await click(acknowledge)
    expect(action("confirm").element.disabled).toBe(true)
    await click(remove)
    expect(action("confirm").element.disabled).toBe(false)
    await click("[data-test=udf-local-export-reset]")
    expect(action("confirm").element.disabled).toBe(true)
    await transport.reply(undefined, changing)
    expect(document.querySelector<HTMLInputElement>(acknowledge)!.checked).toBe(false)
    expect(document.querySelector<HTMLInputElement>(remove)!.checked).toBe(false)
    await click(remove)
    expect(action("confirm").element.disabled).toBe(true)
    await click(acknowledge)
    await action("confirm").trigger("click")
    expect(transport.exports.at(-1)!.params).toEqual({ digest: changing.digest, allowOverwrite: true, allowRemoval: true })
    await transport.reply(undefined, changing)
})

it("重预览遇到异目录回包或校验失败时禁止提交旧摘要，取消重算只排空当前请求", async () => {
    const transport = new ExportTransport()
    const { wrapper, feedback } = await fixture(transport)
    await wrapper.get(button).trigger("click")
    await transport.reply()
    const revise = "[data-test=udf-local-export-stable]"
    await click(revise)
    await transport.reply(undefined, { ...plan, directory: "D:\\Other", digest: "b".repeat(64) })
    expect(feedback).toHaveBeenCalledWith(expect.stringContaining("导出目录已改变"), "error")
    expect(document.querySelector(preview)!.textContent).toContain(plan.directory)
    expect(action("confirm").element.disabled).toBe(true)
    setLocale("en-us")
    await click(revise)
    await transport.reply({ code: "UDF_EXPORT_LOCK", message: "函数版本清单无效, 请检查 functions.lock.json" })
    expect(feedback).toHaveBeenCalledWith("The function version list is invalid. Check functions.lock.json.", "error")
    expect(action("confirm").element.disabled).toBe(true)
    await click(revise)
    await action("cancel").trigger("click")
    expect(transport.cancelled).toEqual([{ requestId: transport.exports.at(-1)!.id }])
    expect(wrapper.get(button).attributes("disabled")).toBeDefined()
    await transport.reply()
    expect(document.querySelector(preview)).toBeNull()
    expect(wrapper.get(button).attributes("disabled")).toBeUndefined()
    expect(transport.exports.every((item) => item.method === "udf.localExportPreview")).toBe(true)
})
