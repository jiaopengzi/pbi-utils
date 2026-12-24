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

it("简化列表仍按精确版本阻断跨包冲突, 选预发、切换索引位置和升级时保留原目录并逐次核验摘要", async () => {
    const { wrapper, request } = await fixture(new MockTransport(false, false), true)
    await click(button)
    const dialog = new DOMWrapper(document.querySelector<HTMLElement>(preview)!)
    const text = wrapper.findAllComponents(UdfLocalExportPackage).find((c) => c.props("pkg").packageId === "Acme.Text")!
    const digest = async () => (await request.mock.results.at(-1)!.value.promise).digest
    const initial = await digest()
    expect(
        dialog
            .get("thead")
            .findAll("th")
            .map((th) => th.text()),
    ).toEqual(["完整函数名", "本次导出", "声明依赖"])
    expect(dialog.get("tbody tr").findAll("td")).toHaveLength(3)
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
    await action("confirm").trigger("click")
    await flushPromises()
    expect(request.mock.calls.at(-1)?.[1]).toMatchObject({ digest: stable })
    await click(button)
    expect(dialog.element.isConnected).toBe(false)
    expect(document.querySelector(".udf-export-unchanged")?.textContent).toContain("文件无变化，确认后将覆盖全部导出文件")
    expect(document.querySelector(".udf-export-placement")).toBeNull()
    expect(action("confirm").element.disabled).toBe(false)
    const repeated = await digest()
    await click("[data-test=udf-local-export-confirm]")
    expect(request.mock.calls.at(-1)?.slice(0, 2)).toEqual(["udf.localExport", { digest: repeated, allowOverwrite: true, allowRemoval: false }])
})

it("手动排除依赖后可单独恢复自动补齐, 不覆盖原有选择或把补齐的条目回传为手选", async () => {
    const { request } = await fixture(new MockTransport(false, false), true)
    await click(button)
    const dialog = new DOMWrapper(document.querySelector<HTMLElement>(preview)!)
    const row = '[data-function="Acme.Text.Trim"]'
    await click('.udf-export-placement input[value="prepend"]')
    expect(request.mock.calls.at(-1)?.[1]).toMatchObject({ options: { indexPosition: "prepend" } })
    expect(request.mock.calls.at(-1)?.[1]).not.toHaveProperty("options.choices")
    await click(`${row} input[type=checkbox]`)
    expect(dialog.get("[role=alert]").text()).toContain("已排除所需依赖")
    expect(action("confirm").element.disabled).toBe(true)
    expect(request.mock.calls.at(-1)?.[1]).toMatchObject({ options: { choices: [{ packageId: "Acme.Text", name: "Acme.Text.Trim", version: "" }] } })
    await click(`${row} [aria-label="为 Acme.Text.Trim 恢复自动选择"]`)
    expect(request.mock.calls.at(-1)?.[1]).toMatchObject({ options: { indexPosition: "prepend", choices: [] } })
    expect(dialog.find("[role=alert]").exists()).toBe(false)
    expect(dialog.get(row).get<HTMLInputElement>("input[type=checkbox]").element.checked).toBe(true)
    expect(dialog.get(row).find(".udf-export-restore").exists()).toBe(false)
    expect(action("confirm").element.disabled).toBe(false)
})

/** 模拟确认首次导出的目录, 后续通过同一客户端新增独立函数或版本. 桥接失败直接使测试失败. */
async function exportedFixture() {
    const { bridge, request } = await fixture(new MockTransport(false, false), true)
    const first = await bridge.request("udf.localExportPreview", {}).promise
    await bridge.request("udf.localExport", { digest: first.digest, allowOverwrite: true, allowRemoval: false }).promise
    const save = (name: string, version: string) =>
        bridge.request("udf.localSave", {
            definition: { schemaVersion: 1, name, version, tmdl: `function '${name}' = () => 2`, description: "", dependencies: [] },
        }).promise
    return { bridge, request, save }
}

/** 每次按当前行重新找复选框, 避免在关闭和重开弹窗后操作先前的元素. */
function checkbox(name: string) {
    return document.querySelector<HTMLInputElement>(`[data-function="Acme.Color.${name}"] input[type=checkbox]`)!
}

it("导出过的包默认纳入新函数的最新稳定版, 保留原版本, 批量升级仍服从精确依赖", async () => {
    const { bridge, save } = await exportedFixture()
    await save("Acme.Text.Trim", "1.2.0")
    await save("Acme.Text.New", "1.0.0")
    await save("Acme.Text.New", "1.1.0")
    await save("Acme.Text.New", "2.0.0-beta")
    await save("Acme.Text.Preview", "2.0.0-beta")
    const pinned = await bridge.request("udf.localExportPreview", {}).promise
    expect(pinned.packages[1]!.candidates).toMatchObject([
        { name: "Acme.Text.New", version: "1.1.0", previousVersion: "", status: "added" },
        { name: "Acme.Text.Preview", version: "", status: "available" },
        { name: "Acme.Text.Trim", version: "1.1.0", latestStable: "1.2.0", status: "kept" },
    ])
    expect(pinned.overwriteFiles).toContain("Acme.Text/functions.lock.json")
    const upgraded = await bridge.request("udf.localExportPreview", { digest: pinned.digest, options: { upgradeStable: true } }).promise
    expect(upgraded.packages[1]!.candidates.map((row) => row.version)).toEqual(["1.1.0", "", "1.1.0"])
    expect(upgraded.packages[1]!.candidates[2]).toMatchObject({ autoIncluded: true, latestStable: "1.2.0" })
    expect(upgraded.issues).toEqual([])
    const newDoc = "Acme.Text/docs/functions/Acme.Text.New.md"
    expect(upgraded.files).toContain(newDoc)
    expect(upgraded.overwriteFiles).not.toContain(newDoc)
    expect(upgraded.overwriteFiles).toContain("Acme.Text/functions.lock.json")
    expect(upgraded.unchangedFiles).toContain("Acme.Color/src/README.md")
})

it("已有包直接勾选同包新函数, 取消预览不记排除, 确认后沿用并可逐行选回或全部升级", async () => {
    const { request, save } = await exportedFixture()
    await save("Acme.Color.Name", "2.0.0")
    await save("Acme.Color.Contrast", "1.2.0")
    await save("Acme.Color.Beta", "1.0.0-beta")
    const contrast = '[data-function="Acme.Color.Contrast"] input[type=checkbox]'
    const confirm = "[data-test=udf-local-export-confirm]"
    await click(button)
    expect(checkbox("Name").checked).toBe(true)
    expect(checkbox("Contrast").checked).toBe(true)
    expect(checkbox("Beta").checked).toBe(false)
    expect(checkbox("Beta").disabled).toBe(true)
    expect(document.querySelector("details pre")!.textContent).toContain("Acme.Color.Name @ 1.1.0")
    await click(contrast)
    expect((await request.mock.results.at(-1)!.value.promise).overwriteFiles).toEqual(["Acme.Color/functions.lock.json"])
    await click("[data-test=udf-local-export-cancel]")
    await click(button)
    expect(checkbox("Contrast").checked).toBe(true)
    await click(contrast)
    await click(confirm)
    expect(request.mock.calls.at(-1)?.[1]).toMatchObject({ allowOverwrite: true, allowRemoval: false })
    await click(button)
    expect(checkbox("Contrast").checked).toBe(false)
    expect(action("confirm").element.disabled).toBe(false)
    expect(action("confirm").text()).toBe("覆盖并导出")
    await click(contrast)
    expect(checkbox("Contrast").checked).toBe(true)
    await click("[data-test=udf-local-export-cancel]")
    await save("Acme.Color.Contrast", "1.3.0")
    await save("Acme.Color.Beta", "1.0.0")
    await click(button)
    expect(checkbox("Contrast").checked).toBe(false)
    expect(checkbox("Beta").checked).toBe(true)
    await click("[data-test=udf-local-export-stable]")
    expect(checkbox("Contrast").checked).toBe(true)
    expect(document.querySelector("details pre")!.textContent).toContain("Acme.Color.Contrast @ 1.3.0")
    expect(document.querySelector("details pre")!.textContent).toContain("Acme.Color.Name @ 2.0.0")
    await click(confirm)
    await click(button)
    expect(checkbox("Contrast").checked).toBe(true)
    expect(action("confirm").element.disabled).toBe(false)
    expect(action("confirm").text()).toBe("覆盖并导出")
})

it("移除旧函数后保持未选, 新函数的精确依赖可补回历史排除, 本次显式排除仍阻断", async () => {
    const { bridge, save } = await exportedFixture()
    const commit = (digest: string, allowRemoval = false) => bridge.request("udf.localExport", { digest, allowOverwrite: true, allowRemoval }).promise
    const name = "Acme.Color.Name"
    const locals = await bridge.request("udf.localList", {}).promise
    const previous = locals.items.find((item) => item.definition.name === name)!
    const contrast = await save("Acme.Color.Contrast", "1.1.0")
    const exclude = (digest: string) =>
        bridge.request("udf.localExportPreview", { digest, options: { choices: [{ packageId: "Acme.Color", name, version: "" }] } }).promise
    const removed = await exclude((await bridge.request("udf.localExportPreview", {}).promise).digest)
    expect(removed.removedFiles).toEqual(["Acme.Color/docs/functions/Acme.Color.Name.md"])
    await commit(removed.digest, true)
    const next = await bridge.request("udf.localExportPreview", {}).promise
    expect(next.packages[0]!.functions).toEqual([{ name: contrast.definition.name, version: contrast.definition.version }])
    await bridge.request("udf.localSave", {
        definition: {
            ...previous.definition,
            name: "Acme.Color.Palette",
            tmdl: "function 'Acme.Color.Palette' = () => Acme.Color.Name ()",
            dependencies: [{ source: "local", packageId: previous.id, function: name, version: previous.definition.version, baseline: previous.baseline }],
        },
    }).promise
    const added = await bridge.request("udf.localExportPreview", {}).promise
    expect(added.packages[0]!.candidates.find((row) => row.name === name)).toMatchObject({ version: "1.1.0", autoIncluded: true })
    expect((await exclude(added.digest)).issues).toMatchObject([{ code: "excluded", name: "Acme.Color.Palette" }])
    await commit((await bridge.request("udf.localExportPreview", {}).promise).digest)
    const again = await bridge.request("udf.localExportPreview", {}).promise
    expect(again.unchangedFiles).toEqual(again.files)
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
    expect(document.querySelector("[data-test=udf-local-export-change]")?.textContent).toContain("Confirm replacing content changed at the same version")
    expect(dialog.text()).toContain(changing.removedFiles[0])
    expect(dialog.findAll("dt").map((item) => item.text())).toEqual(["Remove", "Overwrite", "Unchanged"])
    const acknowledge = "[data-test=udf-local-export-change] input"
    const remove = "[data-test=udf-local-export-removal] input"
    await click(acknowledge)
    expect(action("confirm").element.disabled).toBe(true)
    await click(remove)
    expect(action("confirm").element.disabled).toBe(false)
    await click("[data-test=udf-local-export-stable]")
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
