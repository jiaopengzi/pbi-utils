/**
 * FilePath    : pbi-utils\web\tests\features\scaffold\udfLocalEditor.test.ts
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 验证本地 UDF 两种编辑器的全屏切换、关闭边界和原始编辑历史.
 */
import { expect, it, onTestFinished, vi } from "vitest"
import { reactive, ref, shallowRef } from "vue"
import { DOMWrapper, flushPromises, mount } from "@vue/test-utils"
import { EditorView } from "@codemirror/view"
import { undo } from "@codemirror/commands"
import { BridgeClient } from "@/bridge/client"
import { MockTransport } from "@/bridge/mock"
import UdfLocalManager from "@/features/scaffold/UdfLocalManager.vue"
import type { LocalUdfDefinition, LocalUdfEntry } from "@/features/scaffold/contracts"
import { setLocale, t } from "@/i18n"
import { expectConsoleWarnings } from "../../support/testDiagnostics"

/** 挂载真实表单和各字段编辑器, 仅替换宿主保存与删除. */
function openEditor(
    overrides: Partial<LocalUdfDefinition> = {},
    saveReadmeImage = vi.fn<(dataUrl: string) => Promise<string | undefined>>(),
    discardImageDraft = vi.fn(async () => true),
) {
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
    const bridge = new BridgeClient(new MockTransport())
    onTestFinished(() => bridge.dispose())
    const locals = ref<LocalUdfEntry[]>([])
    const wrapper = mount(UdfLocalManager, {
        attachTo: document.body,
        global: { stubs: { transition: false } },
        props: {
            state: {
                bridge,
                editor,
                definition,
                busy: ref(false),
                forking: ref(false),
                target: shallowRef(),
                deleteTarget: shallowRef(),
                sources: ref([]),
                locals,
            },
            actions: {
                save,
                remove: vi.fn(),
                fork: vi.fn(),
                forkReadmePatch: vi.fn(),
                switchEditVersion: vi.fn(async () => false),
                saveReadmeImage,
                discardImageDraft,
            },
            sourceLabel: (id: string) => id,
        },
    })
    return { wrapper, definition, editor, save, locals }
}

it("本地作者按姓名去重, 选取时保留前面的作者, 可继续输入自定义姓名且候选不能突破上限", async () => {
    const { wrapper, definition, locals } = openEditor()
    try {
        locals.value = ["Alice, Chen, ", "alice, 张三"].map((authors, index) => ({
            id: String(index).repeat(32),
            baseline: "a".repeat(64),
            definition: { ...definition, version: "1.0." + index, metadata: { authors, description: "", tags: "" } },
        }))
        await flushPromises()
        const dialog = new DOMWrapper(document.querySelector<HTMLElement>(".udf-definition-dialog")!)
        await dialog.findAll('[role="tab"]')[2]!.trigger("click")
        const field = dialog.get<HTMLInputElement>(".udf-manifest input")
        const options = () => [...field.element.ownerDocument.querySelectorAll<HTMLElement>(".el-autocomplete-suggestion li")]
        field.element.focus()
        await vi.waitFor(() => expect(options().map((option) => option.textContent)).toEqual(["Alice", "Chen", "张三"]))
        await field.setValue("Alice, hE")
        await vi.waitFor(() => expect(options().map((option) => option.textContent)).toEqual(["Chen"]))
        options()[0]!.click()
        await flushPromises()
        expect(definition.metadata?.authors).toBe("Alice, Chen")
        await field.setValue("Alice, Chen, Custom")
        expect(definition.metadata?.authors).toBe("Alice, Chen, Custom")
        await field.setValue("X".repeat(125) + ",")
        await vi.waitFor(() => expect(options().map((option) => option.textContent)).toEqual(["张三"]))
        options()[0]!.click()
        expect(definition.metadata?.authors).toHaveLength(128)
    } finally {
        wrapper.unmount()
    }
})

/** 向真实 Markdown 编辑区派发带图片的剪贴板事件. */
function pasteImage(view: EditorView): boolean {
    const file = new File([new Uint8Array([1, 2, 3])], "clipboard.png", { type: "image/png" })
    const paste = new Event("paste", { bubbles: true, cancelable: true })
    Object.defineProperty(paste, "clipboardData", { value: { items: [], files: [file], getData: () => "" } })
    return view.contentDOM.dispatchEvent(paste)
}

it("粘贴图片等待本机写入回执, 在 Markdown 原选区插入相对路径并支持撤销", async () => {
    const path = "images/Local.Draft-1.0.0/001.png"
    let finishUpload!: (path: string | undefined) => void
    const pending = new Promise<string | undefined>((resolve) => {
        finishUpload = resolve
    })
    const upload = vi.fn(() => pending)
    const { wrapper, definition, save } = openEditor({ description: "# Draft\nold" }, upload)
    try {
        await flushPromises()
        const dialog = new DOMWrapper(document.querySelector<HTMLElement>(".udf-definition-dialog")!)
        await dialog.findAll('[role="tab"]')[1]!.trigger("click")
        const view = EditorView.findFromDOM(dialog.get('[data-field="description"] .cm-editor').element as HTMLElement)!
        view.dispatch({ selection: { anchor: 8, head: 11 } })
        expect(pasteImage(view)).toBe(false)
        await vi.waitFor(() => expect(upload).toHaveBeenCalledExactlyOnceWith("data:image/png;base64,AQID"))
        expect(definition.description).toBe("# Draft\nold")
        expect(dialog.get(".el-dialog__footer .el-button--primary").attributes("disabled")).toBeDefined()
        view.dispatch({ selection: { anchor: 0 } })
        finishUpload(path)
        await vi.waitFor(() => expect(definition.description).toBe(`# Draft\n![](${path})`))
        expect(undo(view)).toBe(true)
        expect(definition.description).toBe("# Draft\nold")
        expect(save).not.toHaveBeenCalled()
    } finally {
        wrapper.unmount()
    }
})

it.each([{ name: "" }, { version: "latest" }])("函数身份无效时提示先填写名称及版本且不上传: %o", async (overrides) => {
    const upload = vi.fn<(dataUrl: string) => Promise<string | undefined>>()
    const { wrapper, definition } = openEditor(overrides, upload)
    try {
        await flushPromises()
        const dialog = new DOMWrapper(document.querySelector<HTMLElement>(".udf-definition-dialog")!)
        await dialog.findAll('[role="tab"]')[1]!.trigger("click")
        const view = EditorView.findFromDOM(dialog.get('[data-field="description"] .cm-editor').element as HTMLElement)!
        expect(pasteImage(view)).toBe(false)
        await vi.waitFor(() => expect(dialog.find('[data-field="description"] .el-form-item__error').exists()).toBe(true))
        expect(dialog.get('[data-field="description"] .el-form-item__error').text()).toBe("粘贴图片前，请填写有效的函数名称和精确版本。")
        expect(upload).not.toHaveBeenCalled()
        expect(definition.description).toBe("# Draft")
    } finally {
        wrapper.unmount()
    }
})

it.each(["取消", "标题栏", "Escape"] as const)("通过%s关闭时先等待草稿回收, 失败保留弹窗", async (entry) => {
    const discard = vi.fn<() => Promise<boolean>>().mockResolvedValueOnce(false).mockResolvedValueOnce(true)
    const { wrapper, editor, save } = openEditor({}, undefined, discard)
    try {
        await flushPromises()
        const dialog = new DOMWrapper(document.querySelector<HTMLElement>(".udf-definition-dialog")!)
        async function close(): Promise<void> {
            if (entry === "取消") await dialog.get(".el-dialog__footer .el-button:not(.el-button--primary)").trigger("click")
            else if (entry === "标题栏") await dialog.get(".el-dialog__headerbtn").trigger("click")
            else document.dispatchEvent(new KeyboardEvent("keydown", { key: "Escape", code: "Escape", bubbles: true }))
            await flushPromises()
        }
        await close()
        expect(discard).toHaveBeenCalledTimes(1)
        expect(editor.value).toBe(true)
        await close()
        expect(discard).toHaveBeenCalledTimes(2)
        await vi.waitFor(() => expect(editor.value).toBe(false))
        expect(save).not.toHaveBeenCalled()
    } finally {
        wrapper.unmount()
    }
})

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
        const toggle = panel.get('button[data-action="fullscreen"]')
        const view = EditorView.findFromDOM(panel.get(".cm-editor").element as HTMLElement)!
        const original = definition[field]
        const fieldLabel = t(field === "tmdl" ? "scaffold.localTmdl" : "scaffold.description")
        expect(toggle.text()).toBe("")
        expect(toggle.attributes("aria-label")).toBe(`${t("scaffold.enterFullscreen")} ${fieldLabel}`)
        await toggle.trigger("mouseenter")
        await vi.waitFor(() => expect(document.querySelector('[role="tooltip"]:not([aria-hidden="true"])')?.textContent).toBe(t("scaffold.enterFullscreen")))
        await toggle.trigger("mouseleave")
        await toggle.trigger("click")
        expect(dialog.classes()).toContain("is-fullscreen")
        expect(toggle.text()).toBe("")
        expect(toggle.attributes("aria-label")).toBe(`${t("scaffold.exitFullscreen")} ${fieldLabel}`)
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

it("插入函数示例沿用名称、CodeMirror 选区与撤销, 全屏仍可用", async () => {
    const { wrapper, definition, save } = openEditor({ tmdl: "/// Draft\nreplace here" })
    try {
        await flushPromises()
        const dialog = new DOMWrapper(document.querySelector<HTMLElement>(".udf-definition-dialog")!)
        const panel = dialog.get('[data-field="tmdl"]')
        const insert = panel.get('button[data-action="insert-example"]')
        const view = EditorView.findFromDOM(panel.get(".cm-editor").element as HTMLElement)!
        expect(insert.text()).toBe("")
        expect(insert.attributes("aria-label")).toBe("插入函数示例")
        setLocale("en-us")
        await flushPromises()
        expect(insert.attributes("aria-label")).toBe("Insert function example")
        await panel.get('button[data-action="fullscreen"]').trigger("click")
        view.dispatch({ selection: { anchor: 10, head: view.state.doc.length } })
        await insert.trigger("click")
        expect(definition.tmdl).toBe("/// Draft\nfunction 'Local.Draft' = () => 1")
        expect(view.hasFocus).toBe(true)
        expect(undo(view)).toBe(true)
        expect(definition.tmdl).toBe("/// Draft\nreplace here")
        expect(definition.description).toBe("# Draft")
        expect(save).not.toHaveBeenCalled()
    } finally {
        wrapper.unmount()
        setLocale("zh-cn")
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

it("摘要与变更说明独立编辑 Markdown, 保留长度限制和原文, 隐藏页地址有误时展示该页并阻止提交", async () => {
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
        expect([authors, tags, project, repository].map((field) => field!.attributes("maxlength"))).toEqual(["128", "128", "256", "256"])
        const summary = "**Package** `summary`"
        const notes = "## Updates\n\n- Version one"
        for (const [label, source, limit] of [
            [t("scaffold.localSummary"), summary, 300],
            [t("scaffold.releaseNotes"), notes, 1000],
        ] as const) {
            const field = manifest.get(`[data-lang="markdown"] .cm-content[aria-label="${label}"]`)
            const view = EditorView.findFromDOM(field.element as HTMLElement)!
            view.dispatch({ changes: { from: 0, insert: "x".repeat(limit) } })
            expect(view.state.doc.length).toBe(limit)
            view.dispatch({ changes: { from: limit, insert: "!" } })
            expect(view.state.doc.length).toBe(limit)
            expect(undo(view)).toBe(true)
            expect(view.state.doc.length).toBe(0)
            view.dispatch({ changes: { from: 0, insert: source } })
        }
        await authors!.setValue("Lee, Chen")
        await tags!.setValue("Date, Test")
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
            description: summary,
            releaseNotes: notes,
            projectUrl: "https://example.org/",
            repositoryUrl: "https://example.org/repository",
        })
    } finally {
        wrapper.unmount()
    }
})

it("分类标签含中文逗号时定位函数信息, 改用英文逗号后方可保存", async () => {
    const tags = "指标,分类，说明"
    const message = "请使用英文逗号 (,) 分隔分类标签。"
    const { wrapper, definition, save } = openEditor({ metadata: { authors: "", description: "", tags } })
    try {
        await flushPromises()
        const dialog = new DOMWrapper(document.querySelector<HTMLElement>(".udf-definition-dialog")!)
        const manifest = dialog.get(".udf-manifest")
        expect(manifest.isVisible()).toBe(false)
        const submit = dialog.get(".el-dialog__footer .el-button--primary")
        await expectConsoleWarnings([["async-validator:", [message]]], async () => {
            await submit.trigger("click")
            await flushPromises()
            expect(save).not.toHaveBeenCalled()
        })
        expect(manifest.isVisible()).toBe(true)
        const input = manifest.get<HTMLInputElement>(`input[placeholder="${t("scaffold.localTagsHint")}"]`)
        expect(input.element.value).toBe(tags)
        const item = input.element.closest(".el-form-item")!
        await vi.waitFor(() => expect(item.querySelector(".el-form-item__error")?.textContent).toBe(message))
        await input.setValue("指标,分类,说明")
        await vi.waitFor(() => expect(item.querySelector(".el-form-item__error")).toBeNull())
        await submit.trigger("click")
        await flushPromises()
        expect(save).toHaveBeenCalledOnce()
        expect(definition.metadata?.tags).toBe("指标,分类,说明")
    } finally {
        wrapper.unmount()
    }
})

it("宽幅大 PNG 可预览为默认 /icon.png, 伪装格式保留原图, 可移除, 关闭后丢弃迟到解码", async () => {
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
        const chooseButton = dialog.get(".icon-row button")
        expect(chooseButton.text()).toBe("选择 PNG")
        setLocale("en-us")
        await flushPromises()
        expect(chooseButton.text()).toBe("Choose PNG")
        setLocale("zh-cn")
        await flushPromises()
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
        const wide = new Uint8Array(32769)
        wide.set(bytes)
        new DataView(wide.buffer).setUint32(16, 2048)
        await choose(wide, "custom.png")
        await vi.waitFor(() => expect(definition.metadata?.iconDataUrl).toBe("data:image/png;base64," + btoa(String.fromCharCode(...wide))))
        const wideUrl = definition.metadata?.iconDataUrl
        expect(submit.attributes("disabled")).toBeUndefined()
        expect(dialog.get(".icon-row img").attributes("src")).toBe(wideUrl)
        expect(dialog.get(".icon-row .muted").text()).toContain("/icon.png")
        expect(picker.attributes("accept")).toBe("image/png,.png")
        const svg = '<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 16 16"><path fill="currentColor" d="M1 1h14v14H1z"/></svg>'
        await choose(svg, "renamed.png")
        await vi.waitFor(() => expect(dialog.get('[role="alert"]').text()).toBe(t("scaffold.localIconInvalid")))
        expect(definition.metadata?.iconDataUrl).toBe(wideUrl)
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
        setLocale("zh-cn")
        vi.unstubAllGlobals()
    }
})
