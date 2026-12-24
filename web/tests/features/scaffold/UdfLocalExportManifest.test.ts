/**
 * FilePath    : pbi-utils\web\tests\features\scaffold\UdfLocalExportManifest.test.ts
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 验证空目录清单表单、预览及确认写入边界.
 */
import { expect, it, vi } from "vitest"
import { DOMWrapper, flushPromises } from "@vue/test-utils"
import { ElSelect } from "element-plus"
import { setLocale } from "@/i18n"
import { LocalUdfExportMock } from "@/features/scaffold/udfLocalExportMock"
import UdfLocalExportPackage from "@/features/scaffold/UdfLocalExportPackage.vue"
import { action, button, ExportTransport, fixture, plan, preview } from "./udfLocalExportFixture"

const manifest = { id: "Acme.Text", version: "2.0.0", authors: "A, B", description: "文本处理" }
const empty = { ...plan, needsManifest: true, suggestedPackageIds: ["Acme.Text", "Acme.Color"], files: [], packages: [] }
const generated = { ...plan, digest: "b".repeat(64), suggestedPackageIds: empty.suggestedPackageIds, files: [...plan.files, "src/manifest.daxlib"] }

/** 读取当前弹窗内的真实输入与操作, 区分填写和导出两个阶段. */
function fields() {
    const form = new DOMWrapper(document.querySelector<HTMLFormElement>("[data-test=udf-local-export-manifest]")!)
    const values = form.findAll<HTMLInputElement>("input")
    const next = new DOMWrapper(document.querySelector<HTMLButtonElement>("[data-test=udf-local-export-next]")!)
    return { form, id: values[0]!, version: values[1]!, authors: values[2]!, description: form.get<HTMLTextAreaElement>("textarea"), next }
}

it("空目录先填写包信息, 预览及版本调整携带绑定的清单, 确认仅回送最终摘要与授权", async () => {
    const transport = new ExportTransport()
    const { wrapper } = await fixture(transport)
    await wrapper.get(button).trigger("click")
    await transport.reply(undefined, empty)
    document.querySelector<HTMLInputElement>('[data-test=udf-local-export-layout] input[value="single"]')!.click()
    await flushPromises()
    const { form, id, version, authors, description, next } = fields()
    expect(document.querySelector(preview)).toBeNull()
    expect(document.querySelector("[data-test=udf-local-export-confirm]")).toBeNull()
    expect(next.element.disabled).toBe(true)
    expect(id.element.value).toBe("")
    expect(version.element.value).toBe("1.0.0")
    expect(form.findAll("label").map((item) => item.text())).toEqual(["包 ID", "包版本", "作者", "包说明"])
    await id.setValue("Acme..Text")
    await version.setValue("1.02.0")
    await authors.setValue(" A, B ")
    await description.setValue(manifest.description)
    await form.trigger("submit")
    expect(transport.exports).toHaveLength(1)
    expect(next.element.disabled).toBe(true)
    await vi.waitFor(() => {
        expect(form.text()).toContain("用英文字母或下划线开头")
        expect(form.text()).toContain("1.0.0-beta")
    })
    await id.setValue(manifest.id)
    await version.setValue(manifest.version)
    expect(next.element.disabled).toBe(false)
    await next.trigger("click")
    expect(next.element.disabled).toBe(true)
    expect(transport.exports.at(-1)).toMatchObject({ method: "udf.localExportPreview", params: { digest: empty.digest, options: { manifest } } })
    await transport.reply(undefined, generated)
    expect(document.querySelector(preview)?.textContent).toContain("src/manifest.daxlib")
    await wrapper.getComponent(UdfLocalExportPackage).getComponent(ElSelect).setValue("1.2.0")
    await flushPromises()
    expect(transport.exports.at(-1)!.params).toEqual({
        digest: generated.digest,
        options: { manifest, choices: [{ packageId: manifest.id, name: "Acme.Text.Trim", version: "1.2.0" }] },
    })
    await transport.reply(undefined, { ...generated, digest: "c".repeat(64) })
    document.querySelector<HTMLButtonElement>("[data-test=udf-local-export-stable]")!.click()
    await flushPromises()
    expect(transport.exports.at(-1)!.params).toEqual({ digest: "c".repeat(64), options: { manifest, upgradeStable: true } })
    const digest = "d".repeat(64)
    await transport.reply(undefined, { ...generated, digest })
    await action("confirm").trigger("click")
    expect(transport.exports.at(-1)!.params).toEqual({ digest, allowRemoval: false, allowOverwrite: false })
    await transport.reply(undefined, generated)
})

it("允许修改建议前缀, 重算失败和切换语言保留输入, 改包 ID 后不带原包版本, 取消丢弃迟到预览", async () => {
    const transport = new ExportTransport()
    const { wrapper, feedback } = await fixture(transport)
    await wrapper.get(button).trigger("click")
    await transport.reply(undefined, { ...empty, suggestedPackageIds: [manifest.id] })
    const { id, authors, description, next } = fields()
    expect(id.element.value).toBe(manifest.id)
    await authors.setValue(manifest.authors)
    await description.setValue("   ")
    expect(next.element.disabled).toBe(true)
    await description.setValue(manifest.description)
    await next.trigger("click")
    await transport.reply({ code: "UDF_EXPORT_MANIFEST", message: "请核对 DAX Lib 清单字段、包目录名、/README.md 和可选的 /icon.png" })
    expect(feedback).toHaveBeenCalledWith(expect.stringContaining("请核对"), "error")
    setLocale("en-us")
    await flushPromises()
    expect(next.text()).toBe("Preview export")
    expect(description.element.value).toBe(manifest.description)
    await next.trigger("click")
    await transport.reply(undefined, generated)
    await wrapper.getComponent(UdfLocalExportPackage).getComponent(ElSelect).setValue("1.2.0")
    await transport.reply(undefined, generated)
    document.querySelector<HTMLButtonElement>("[data-test=udf-local-export-edit]")!.click()
    await flushPromises()
    const edit = fields()
    expect(edit.id.element.value).toBe(manifest.id)
    expect(edit.authors.element.value).toBe(manifest.authors)
    await edit.id.setValue("Acme")
    await edit.next.trigger("click")
    expect(transport.exports.at(-1)!.params).toEqual({ digest: generated.digest, options: { manifest: { ...manifest, id: "Acme", version: "1.0.0" } } })
    await action("cancel").trigger("click")
    expect(transport.cancelled).toEqual([{ requestId: transport.exports.at(-1)!.id }])
    await transport.reply(undefined, generated)
    expect(document.querySelector(preview)).toBeNull()
    await wrapper.get(button).trigger("click")
    await transport.reply(undefined, empty)
    document.querySelector<HTMLInputElement>('[data-test=udf-local-export-layout] input[value="single"]')!.click()
    await flushPromises()
    expect(fields().authors.element.value).toBe("")
    await action("cancel").trigger("click")
    expect(transport.exports.every((item) => item.method === "udf.localExportPreview")).toBe(true)
})

it("空目录模拟拒绝未填写的清单, 确认后再次选择已初始化的包直接进入预览", async () => {
    const { bridge } = await fixture(new ExportTransport())
    const { items: locals } = await bridge.request("udf.localList", {}).promise
    const mock = new LocalUdfExportMock(true)
    const first = mock.preview(locals, {})
    expect(first.needsManifest).toBe(true)
    expect(() => mock.confirm(locals, { digest: first.digest, allowOverwrite: false, allowRemoval: false })).toThrow("UDF_EXPORT_MANIFEST")
    const second = mock.preview(locals, {})
    const mismatched = mock.preview(locals, { digest: second.digest, options: { manifest: { ...manifest, id: "Nonexistent" } } })
    expect(mismatched.issues[0]!.code).toBe("noMatchingFunctions")
    const ready = mock.preview(locals, { digest: mismatched.digest, options: { manifest } })
    expect(ready.packages.map((item) => item.packageId)).toEqual([manifest.id])
    expect(ready.files).toContain("src/manifest.daxlib")
    mock.confirm(locals, { digest: ready.digest, allowOverwrite: false, allowRemoval: false })
    const reopened = mock.preview(locals, {})
    expect(reopened.needsManifest).toBe(false)
    expect(reopened.suggestedPackageIds).toEqual([])
    expect(reopened.unchangedFiles).toContain("src/manifest.daxlib")
    expect(reopened.unchangedFiles).toContain("manifest.lock.json")
    expect(reopened.packages[0]?.manifestChanges).toEqual([])
    expect(reopened.packages[0]?.version).toBe(manifest.version)
})

it("按选中的精确版本补充清单字段、图标和受管记录, 仅图标内容变化时不改清单正文", async () => {
    const { bridge } = await fixture(new ExportTransport())
    const { items } = await bridge.request("udf.localList", {}).promise
    const local = items.find((item) => item.definition.name === "Acme.Text.Trim" && item.definition.version === "1.1.0")!
    const metadata = {
        authors: "A",
        tags: "Text, DAX",
        description: "说明",
        releaseNotes: "更新",
        repositoryUrl: "https://example.com/repo",
        iconDataUrl: "data:image/png;base64,AA==",
    }
    local.definition.metadata = metadata
    const mock = new LocalUdfExportMock(true)
    const initial = mock.preview(items, {})
    const first = mock.preview(items, { digest: initial.digest, options: { manifest } })
    expect(first.packages[0]!.manifestChanges).toEqual([
        "$schema",
        "id",
        "version",
        "authors",
        "description",
        "tags",
        "releaseNotes",
        "projectUrl",
        "repositoryUrl",
        "icon",
        "readme",
    ])
    expect(first.files).toEqual(expect.arrayContaining(["src/manifest.daxlib", "src/icon.png", "manifest.lock.json", "CHANGELOG.md"]))
    mock.confirm(items, { digest: first.digest, allowOverwrite: false, allowRemoval: false })
    const next = mock.preview(items, {})
    expect(next.unchangedFiles).toEqual(next.files)
    expect(next.files).not.toContain("CHANGELOG.md")
    expect(next.overwriteFiles).toEqual([])
    expect(() => mock.confirm(items, { digest: next.digest, allowOverwrite: false, allowRemoval: false })).toThrow("UDF_EXPORT_OVERWRITE_REQUIRED")
    local.definition.metadata = { ...metadata, iconDataUrl: "data:image/png;base64,AQ==" }
    const updated = mock.preview(items, {})
    expect(updated.packages[0]!.manifestChanges).toEqual(["icon"])
    expect(updated.unchangedFiles).toContain("src/manifest.daxlib")
    expect(updated.overwriteFiles).toEqual(expect.arrayContaining(["src/icon.png", "manifest.lock.json"]))
    local.definition.metadata = { ...metadata, iconDataUrl: "" }
    const cleared = mock.preview(items, {})
    expect(cleared.packages[0]!.manifestChanges).toEqual(["icon"])
    expect(cleared.overwriteFiles).toContain("src/manifest.daxlib")
    expect(cleared.removedFiles).not.toContain("src/icon.png")
})

it("仅在存在差异的包显示清单变更, 混合新增和未变文件不授予覆盖, 空输出仍禁止提交", async () => {
    const transport = new ExportTransport()
    const { wrapper } = await fixture(transport)
    await wrapper.get(button).trigger("click")
    const result = structuredClone(plan)
    result.packages[0]!.manifestChanges = ["tags", "projectUrl", "icon"]
    result.packages.push({ ...result.packages[0]!, packageId: "Acme.Color", manifestChanges: [] })
    result.unchangedFiles = [result.files[0]!]
    await transport.reply(undefined, result)
    expect(document.querySelectorAll(".udf-export-manifest-changes")).toHaveLength(1)
    const text = document.querySelector(".udf-export-manifest-changes")!
    expect(text.textContent).toContain("清单字段变更")
    expect(text.textContent).toContain("tags, projectUrl, icon")
    expect(document.querySelector(".udf-export-unchanged")).toBeNull()
    setLocale("en-us")
    await flushPromises()
    expect(text.textContent).toContain("Manifest field changes")
    await action("confirm").trigger("click")
    expect(transport.exports.at(-1)!.params).toEqual({ digest: result.digest, allowOverwrite: false, allowRemoval: false })
    await transport.reply(undefined, result)
    await wrapper.get(button).trigger("click")
    await transport.reply(undefined, { ...plan, files: [] })
    expect(action("confirm").element.disabled).toBe(true)
    expect(document.querySelector(".udf-export-unchanged")).toBeNull()
    await action("cancel").trigger("click")
})
