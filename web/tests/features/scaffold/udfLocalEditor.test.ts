/**
 * FilePath    : pbi-utils\web\tests\features\scaffold\udfLocalEditor.test.ts
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 验证本地 UDF 两种编辑器的全屏切换、关闭边界和原始编辑历史.
 */
import { expect, it, vi } from "vitest"
import { reactive, ref, shallowRef } from "vue"
import { DOMWrapper, flushPromises, mount } from "@vue/test-utils"
import { EditorView } from "@codemirror/view"
import { undo } from "@codemirror/commands"
import UdfLocalManager from "@/features/scaffold/UdfLocalManager.vue"
import type { LocalUdfDefinition } from "@/features/scaffold/contracts"
import { t } from "@/i18n"
import { expectConsoleWarnings } from "../../support/testDiagnostics"

/** 挂载真实表单和两个编辑器, 仅替换宿主保存与删除. */
function openEditor(overrides: Partial<LocalUdfDefinition> = {}) {
    const definition = reactive<LocalUdfDefinition>({
        schemaVersion: 1,
        name: "Local.Draft",
        version: "1.0.0",
        tmdl: "function 'Local.Draft' = () => 1",
        description: "# Draft",
        dependencies: [],
        metadata: { authors: "", description: "", tags: "" },
        ...overrides,
    })
    const editor = ref(true)
    const save = vi.fn(async () => undefined)
    const wrapper = mount(UdfLocalManager, {
        attachTo: document.body,
        props: {
            state: {
                editor,
                definition,
                busy: ref(false),
                forking: ref(false),
                target: shallowRef(),
                deleteTarget: shallowRef(),
                sources: ref([]),
                locals: ref([]),
            },
            actions: { save, remove: vi.fn(), fork: vi.fn(), switchEditVersion: vi.fn(async () => false) },
            sourceLabel: (id: string) => id,
        },
    })
    return { wrapper, definition, editor, save }
}

it.each(["tmdl", "description"] as const)("%s 可独立全屏, 退出和 Escape 保留原表单、光标及撤销历史, 不提交草稿", async (field) => {
    const { wrapper, definition, editor, save } = openEditor()
    try {
        await flushPromises()
        const dialog = new DOMWrapper(document.querySelector<HTMLElement>(".udf-definition-dialog")!)
        const tabs = dialog.findAll('[role="tab"]')
        expect(tabs.map((tab) => tab.text())).toEqual([t("scaffold.localTmdl"), t("scaffold.localReadme"), t("scaffold.localManifest")])
        expect(dialog.get('[data-field="description"]').isVisible()).toBe(false)
        if (field === "description") await tabs[1]!.trigger("click")
        await flushPromises()
        const panel = dialog.get(`[data-field="${field}"]`)
        expect(panel.isVisible()).toBe(true)
        expect(panel.get(".code-editor__surface").attributes("data-lang")).toBe(field === "tmdl" ? "tmdl" : "markdown")
        const toggle = panel.get("button")
        const view = EditorView.findFromDOM(panel.get(".cm-editor").element as HTMLElement)!
        const original = definition[field]
        expect(toggle.text()).toBe(t("scaffold.enterFullscreen"))
        await toggle.trigger("click")
        expect(dialog.classes()).toContain("is-fullscreen")
        expect(toggle.text()).toBe(t("scaffold.exitFullscreen"))
        expect(dialog.find(".el-dialog__footer").exists()).toBe(false)
        expect(dialog.get(`[data-field="${field === "tmdl" ? "description" : "tmdl"}"]`).isVisible()).toBe(false)
        view.dispatch({ changes: { from: 0, insert: "abc" }, selection: { anchor: 1, head: 3 } })
        if (field === "tmdl") await toggle.trigger("click")
        else view.contentDOM.dispatchEvent(new KeyboardEvent("keydown", { key: "Escape", code: "Escape", bubbles: true }))
        await flushPromises()
        expect(editor.value).toBe(true)
        expect(dialog.classes()).not.toContain("is-fullscreen")
        expect(dialog.get(".el-dialog__footer").text()).toContain(t("scaffold.save"))
        await tabs[2]!.trigger("click")
        await flushPromises()
        expect(panel.isVisible()).toBe(false)
        await tabs[field === "tmdl" ? 0 : 1]!.trigger("click")
        await flushPromises()
        expect(panel.isVisible()).toBe(true)
        expect(EditorView.findFromDOM(panel.get(".cm-editor").element as HTMLElement)).toBe(view)
        expect(view.state.selection.main, field).toMatchObject({ anchor: 1, head: 3 })
        expect(definition[field]).toBe("abc" + original)
        expect(undo(view)).toBe(true)
        expect(definition[field]).toBe(original)
        expect(save).not.toHaveBeenCalled()
    } finally {
        wrapper.unmount()
    }
})

it.each([
    { field: "description", overrides: { description: "a".repeat(8193) }, error: "localDescriptionSize", selector: '[data-field="description"]' },
    { field: "tmdl", overrides: { tmdl: " " }, error: "localExpressionRequired", selector: '[data-field="tmdl"]' },
    {
        field: "dependencies",
        overrides: { dependencies: [{ source: "daxlib", packageId: "Example", version: "1.0.0", function: "Example.Test", baseline: "invalid" }] },
        error: "localDependencyBaseline",
        selector: ".udf-definition-dependencies",
    },
])("保存同时检查隐藏页的 $field, 定位错误并保留草稿", async ({ overrides, error, selector }) => {
    const { wrapper, definition, save, editor } = openEditor(overrides)
    try {
        await flushPromises()
        const dialog = new DOMWrapper(document.querySelector<HTMLElement>(".udf-definition-dialog")!)
        await dialog.findAll('[role="tab"]')[2]!.trigger("click")
        expect(dialog.get(selector).isVisible()).toBe(false)
        const message = t(`scaffold.${error}`)
        await expectConsoleWarnings([["async-validator:", [message]]], async () => {
            await dialog.get(".el-dialog__footer .el-button--primary").trigger("click")
            await flushPromises()
        })
        expect(save).not.toHaveBeenCalled()
        expect(editor.value).toBe(true)
        expect(definition).toMatchObject(overrides)
        await vi.waitFor(() => expect(dialog.get(selector).text()).toContain(message))
        expect(dialog.get(selector).isVisible()).toBe(true)
    } finally {
        wrapper.unmount()
    }
})

it("包清单独立于 Markdown, 隐藏页地址有误时展示该页并阻止提交", async () => {
    const { wrapper, definition, save } = openEditor()
    try {
        await flushPromises()
        const dialog = new DOMWrapper(document.querySelector<HTMLElement>(".udf-definition-dialog")!)
        const tabs = dialog.findAll('[role="tab"]')
        await tabs[2]!.trigger("click")
        await flushPromises()
        const manifest = dialog.get(".udf-manifest")
        expect(manifest.isVisible()).toBe(true)
        const [authors, tags, project, repository] = manifest.findAll("input.el-input__inner")
        const [summary, notes] = manifest.findAll("textarea")
        expect([authors, tags, summary, notes, project, repository].map((field) => field!.attributes("maxlength"))).toEqual([
            "128",
            "128",
            "300",
            "1000",
            "256",
            "256",
        ])
        await authors!.setValue("Lee, Chen")
        await tags!.setValue("Date, Test")
        await summary!.setValue("Package summary")
        await notes!.setValue("Version one")
        await repository!.setValue("https://example.org/repository")
        await expectConsoleWarnings([["async-validator:", [t("scaffold.localUrlFormat")]]], () => project!.setValue("file:///example"))
        await tabs[0]!.trigger("click")
        await flushPromises()
        expect(manifest.isVisible()).toBe(false)
        const submit = dialog.get(".el-dialog__footer .el-button--primary")
        await expectConsoleWarnings([["async-validator:", [t("scaffold.localUrlFormat")]]], async () => {
            await submit.trigger("click")
            await flushPromises()
        })
        expect(save).not.toHaveBeenCalled()
        expect(manifest.isVisible()).toBe(true)
        await vi.waitFor(() => expect(manifest.text()).toContain(t("scaffold.localUrlFormat")))
        await project!.setValue("https://example.org/")
        await submit.trigger("click")
        await flushPromises()
        expect(save).toHaveBeenCalledOnce()
        expect(definition.description).toBe("# Draft")
        expect(definition.metadata).toMatchObject({
            authors: "Lee, Chen",
            tags: "Date, Test",
            description: "Package summary",
            releaseNotes: "Version one",
            projectUrl: "https://example.org/",
            repositoryUrl: "https://example.org/repository",
        })
    } finally {
        wrapper.unmount()
    }
})

it("PNG 与静态 SVG 均可预览, 格式错误及超限保留原图, 可移除, 关闭后丢弃迟到解码", async () => {
    const { wrapper, definition, editor } = openEditor()
    const png = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII="
    // jsdom 不解码图片, 此处只替换浏览器的最终解码步骤.
    const decode = vi.fn(async (): Promise<void> => {})
    vi.stubGlobal(
        "Image",
        class {
            decode = decode
        },
    )
    try {
        await flushPromises()
        const dialog = new DOMWrapper(document.querySelector<HTMLElement>(".udf-definition-dialog")!)
        await dialog.findAll('[role="tab"]')[2]!.trigger("click")
        await flushPromises()
        const picker = dialog.get('input[type="file"]')
        const submit = dialog.get(".el-dialog__footer .el-button--primary")
        const bytes = Uint8Array.from(atob(png), (ch) => ch.charCodeAt(0))
        /** 模拟系统选择器提供不同格式的文件, 使用真实 FileReader 与表单锁. */
        async function choose(data: Uint8Array<ArrayBuffer> | string, name = "example.png", type = "image/png"): Promise<void> {
            Object.defineProperty(picker.element, "files", { configurable: true, value: [new File([data], name, { type })] })
            await picker.trigger("change")
        }
        await choose(bytes)
        expect(submit.attributes("disabled")).toBeDefined()
        await vi.waitFor(() => expect(definition.metadata?.iconDataUrl).toBe("data:image/png;base64," + png))
        expect(submit.attributes("disabled")).toBeUndefined()
        await choose(new Uint8Array(16385))
        expect(dialog.get('[role="alert"]').text()).toBe(t("scaffold.localIconInvalid"))
        const tooWide = bytes.slice()
        new DataView(tooWide.buffer).setUint32(16, 513)
        await choose(tooWide)
        await vi.waitFor(() => expect(submit.attributes("disabled")).toBeUndefined())
        expect(dialog.get('[role="alert"]').text()).toBe(t("scaffold.localIconInvalid"))
        expect(decode).toHaveBeenCalledOnce()
        expect(definition.metadata?.iconDataUrl).toBe("data:image/png;base64," + png)
        const svg = '<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 16 16"><path fill="currentColor" d="M1 1h14v14H1z"/></svg>'
        const svgUrl = "data:image/svg+xml;base64," + btoa(svg)
        await choose(svg, "sample.svg", "image/svg+xml")
        await vi.waitFor(() => expect(definition.metadata?.iconDataUrl).toBe(svgUrl))
        expect(dialog.get(".icon-row img").attributes("src")).toBe(svgUrl)
        expect(dialog.find('[role="alert"]').exists()).toBe(false)
        await choose("GIF89a".repeat(10), "sample.gif", "image/gif")
        await vi.waitFor(() => expect(dialog.get('[role="alert"]').text()).toBe(t("scaffold.localIconInvalid")))
        expect(definition.metadata?.iconDataUrl).toBe(svgUrl)
        expect(decode).toHaveBeenCalledTimes(2)
        await dialog
            .findAll(".icon-row button")
            .find((button) => button.text() === t("scaffold.localRemoveIcon"))!
            .trigger("click")
        expect(definition.metadata?.iconDataUrl).toBe("")
        expect(dialog.find(".icon-row img").exists()).toBe(false)
        let finish!: () => void
        decode.mockReturnValueOnce(
            new Promise<void>((resolve) => {
                finish = resolve
            }),
        )
        await choose(bytes)
        await vi.waitFor(() => expect(decode).toHaveBeenCalledTimes(3))
        editor.value = false
        await flushPromises()
        finish()
        await flushPromises()
        expect(definition.metadata?.iconDataUrl).toBe("")
    } finally {
        wrapper.unmount()
        vi.unstubAllGlobals()
    }
})
