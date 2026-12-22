/**
 * FilePath    : pbi-utils\web\tests\features\scaffold\UdfLocalDetailHandoff.test.ts
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 以真实新建/模型配置父级验证本地详情关闭到编辑的锁交接和卸载保护.
 */
import { localAction } from "./udfLocalActions"
import { afterEach, expect, it, vi } from "vitest"
import { DOMWrapper, flushPromises, mount } from "@vue/test-utils"
import { markRaw } from "vue"
import { ElSelect } from "element-plus"
import { BridgeClient } from "@/bridge/client"
import { MockTransport } from "@/bridge/mock"
import { previewProject } from "@/bridge/preview"
import ScaffoldPanel from "@/features/scaffold/ScaffoldPanel.vue"
import ConfigurationPanel from "@/features/configuration/ConfigurationPanel.vue"
import UdfStep from "@/features/scaffold/UdfStep.vue"
import UdfTagDialog from "@/features/scaffold/UdfTagDialog.vue"
import CodeEditor from "@/features/code/CodeEditor.vue"
import { t } from "@/i18n"

type Request = { id: string; method: string; params: Record<string, unknown> }
const cleanup: (() => void)[] = []
afterEach(() => cleanup.splice(0).forEach((close) => close()))

/** 定位实际本地详情弹窗, 不通过组件私有状态跳过模态或父级更新. */
function localDialog(): DOMWrapper<HTMLElement> {
    return new DOMWrapper(document.querySelector<HTMLElement>('[role="dialog"][aria-label="Local.Handoff"]')!)
}

/** 读取详情内动作打开的共享版本弹窗. */
function tagDialog(): DOMWrapper<HTMLElement> {
    return new DOMWrapper(document.querySelector<HTMLElement>(".udf-tag-dialog")!)
}

/** 记录真实桥接信封, 其余行为运行既有显式内存宿主, 不 mock 父级/子级锁. */
class RecordingTransport extends MockTransport {
    requests: Request[] = []
    holdLocalGet = false
    held?: Request
    override postMessage(value: unknown): void {
        this.requests.push(structuredClone(value) as Request)
        const request = value as Request
        if (this.holdLocalGet && request.method === "udf.localGet") {
            this.held = request
            return
        }
        // oxlint-disable-next-line unicorn/require-post-message-target-origin
        super.postMessage(value)
    }
    /** 释放已发送读取的迟到响应, 仅用于观察卸载后是否仍更新弹窗. */
    release(): void {
        // oxlint-disable-next-line unicorn/require-post-message-target-origin
        super.postMessage(this.held!)
    }
}

/** 两个真实父级按业务界面进入 UDF, 保留 busy→父级locked→子级disabled 完整反向链路. */
async function fixture(parent: "scaffold" | "configuration", source: "daxlib" | "local" | "custom", realTransition = false, withOlderVersion = false) {
    const transport = new RecordingTransport(),
        bridge = markRaw(new BridgeClient(transport))
    await bridge.request("udf.catalogRefresh", { source: "daxlib" }).promise
    const local = await bridge.request("udf.localSave", {
        definition: {
            schemaVersion: 1,
            name: "Local.Handoff",
            version: "1.2.3",
            tmdl: "function 'Local.Handoff' = () => 7",
            description: "**Original local description**",
            metadata: {
                authors: "Example Author",
                tags: "Finance, Sample",
                description: "Example **summary**",
                releaseNotes: "- Added `Local.Handoff`",
                projectUrl: "",
                repositoryUrl: "",
                iconDataUrl: "",
            },
            dependencies: [],
        },
    }).promise
    const older = withOlderVersion
        ? await bridge.request("udf.localSave", {
              id: local.id,
              baseline: local.baseline,
              fork: true,
              definition: {
                  ...local.definition,
                  version: "1.2.2",
                  tmdl: "function 'Local.Handoff' = () => 8",
                  description: "**Older local description**",
                  metadata: { ...local.definition.metadata!, releaseNotes: "  " },
              },
          }).promise
        : undefined
    const custom = await bridge.request("udf.sourceSave", { name: "Handoff source", baseUrl: "https://github.com/example/udfs" }).promise
    await bridge.request("udf.catalogRefresh", { source: custom.id, sourceBaseline: custom.baseline }).promise
    // 本用例聚焦父级与详情弹窗之间的锁交接, CodeEditor 复用既有父级套件的展示替身.
    // 真实 CodeMirror 行为由编辑器套件覆盖, 本用例仍保留全部诊断门禁.
    const global = {
        stubs: {
            transition: !realTransition,
            CodeEditor: {
                props: { modelValue: String, language: { type: String, default: "dax" } },
                template: "<pre>{{ modelValue }}</pre>",
            },
        },
    }
    const wrapper =
        parent === "scaffold"
            ? mount(ScaffoldPanel, { attachTo: document.body, props: { bridge }, global })
            : mount(ConfigurationPanel, {
                  attachTo: document.body,
                  props: { bridge, project: structuredClone(previewProject), section: "udfs", active: true },
                  global,
              })
    let closed = false
    const close = () => {
        if (closed) return
        closed = true
        wrapper.unmount()
        bridge.dispose()
    }
    cleanup.push(close)
    await flushPromises()
    if (parent === "scaffold") {
        await wrapper.get('[data-step="scaffold-udfs"]').trigger("click")
        await flushPromises()
        await wrapper.get("#section-scaffold-udfs [data-optional] input").setValue(true)
        await flushPromises()
    }
    const udf = wrapper.getComponent(UdfStep)
    if (source !== "daxlib") {
        const picker = udf.getComponent(ElSelect),
            id = source === "local" ? "local" : custom.id
        await picker.setValue(id)
        picker.vm.$emit("change", id)
        await flushPromises()
    }
    await udf.get('button[aria-label="函数包详情 Local.Handoff"]').trigger("click")
    await flushPromises()
    expect(localDialog().get(".udf-detail-hero").text()).toContain(local.definition.version)
    expect(localDialog().get(".udf-detail-hero").text()).toContain("Example Author")
    expect(localDialog().get(".udf-detail-hero").text()).toContain("Example summary")
    expect(
        localDialog()
            .findAll(".udf-detail-tags .el-tag")
            .map((tag) => tag.text()),
    ).toEqual(["Finance", "Sample"])
    expect(localDialog().get(".udf-detail-document").text()).toContain("Original local description")
    expect(localDialog().text()).not.toContain(local.definition.tmdl)
    expect(localDialog().text()).not.toContain("复制 TMDL")
    expect(localDialog().text()).not.toContain("官方文档")
    expect(udf.props("disabled")).toBe(true)
    transport.requests = []
    return { wrapper, udf, transport, bridge, local, older, dialog: localDialog, close }
}

it("在本地详情中选择精确版本, 取消保留当前版, 确认后详情和安装脚本跟随列表", async () => {
    const { dialog, udf, transport, local, older } = await fixture("configuration", "local", false, true)
    const versionName = t("scaffold.packageTag", { name: local.definition.name })
    const versionSelector = `button[aria-label="${versionName}"]`
    const detailElement = dialog().element
    const listVersion = () => udf.get(`[data-package="${local.definition.name}"] ${versionSelector}`).text()

    expect(dialog().get(versionSelector).text()).toBe(local.definition.version)
    expect(listVersion()).toBe(local.definition.version)
    await dialog().get(versionSelector).trigger("click")
    const picker = udf.getComponent(UdfTagDialog).getComponent(ElSelect)
    expect(picker.props("modelValue")).toBe(local.definition.version)
    await picker.setValue(older!.definition.version)
    await tagDialog().get(".el-dialog__footer button:not(.el-button--primary)").trigger("click")
    await flushPromises()
    expect(dialog().element).toBe(detailElement)
    expect(dialog().get(versionSelector).text()).toBe(local.definition.version)
    expect(listVersion()).toBe(local.definition.version)
    expect(dialog().get(".udf-detail-document").text()).toContain("Original local description")
    expect(dialog().get(".udf-detail-intro strong").text()).toBe("summary")
    expect(dialog().get(".udf-release-notes li code").text()).toBe("Local.Handoff")

    await dialog().get(versionSelector).trigger("click")
    await udf.getComponent(UdfTagDialog).getComponent(ElSelect).setValue(older!.definition.version)
    await tagDialog().get(".el-dialog__footer .el-button--primary").trigger("click")
    await flushPromises()
    expect(dialog().element).toBe(detailElement)
    expect(dialog().get(versionSelector).text()).toBe(older!.definition.version)
    expect(listVersion()).toBe(older!.definition.version)
    expect(dialog().get(".udf-detail-document").text()).toContain("Older local description")
    expect(dialog().get(".udf-detail-document").text()).not.toContain("Original local description")
    expect(dialog().find(".udf-release-notes").exists()).toBe(false)

    await dialog().get(".udf-install-action").trigger("click")
    await flushPromises()
    const install = transport.requests.findLast(({ method, params }) => method === "udf.localGet" && params.includeInstallTmdl === true)
    expect(install?.params).toEqual({ id: older!.id, includeInstallTmdl: true })
    expect(document.querySelector(".udf-install-dialog pre")?.textContent).toContain(older!.definition.tmdl)
})

it("详情按当前本地条目读取安装脚本, 只展示脚本且不提交模型", async () => {
    const { dialog, transport, local } = await fixture("configuration", "local")
    await dialog()
        .findAll("button")
        .find((button) => button.text() === "添加到 Power BI")!
        .trigger("click")
    await flushPromises()
    expect(transport.requests.map(({ method, params }) => ({ method, params }))).toEqual([
        { method: "udf.localGet", params: { id: local.id, includeInstallTmdl: true } },
    ])
    const script = document.querySelector(".udf-install-dialog pre")?.textContent
    expect(script).toContain("createOrReplace")
    expect(script).toContain("Local.Handoff")
})

it("详情打开后本地基线已变更, 不展示或允许复制另一版安装脚本", async () => {
    const { dialog, bridge, local } = await fixture("configuration", "local")
    await bridge.request("udf.localSave", {
        id: local.id,
        baseline: local.baseline,
        definition: { ...local.definition, tmdl: "function 'Local.Handoff' = () => 9" },
    }).promise
    await dialog().get(".udf-install-action").trigger("click")
    await flushPromises()
    const install = new DOMWrapper(document.querySelector<HTMLElement>(".udf-install-dialog")!)
    expect(install.get('[role="alert"]').text()).toContain("未能读取此版本")
    expect(install.find("pre").exists()).toBe(false)
    expect(install.get(".el-dialog__footer .el-button--primary").attributes("disabled")).toBeDefined()
})

it("详情新建打开空白定义, 不沿用当前函数身份", async () => {
    const { dialog, transport } = await fixture("scaffold", "daxlib")
    await dialog().get('button[aria-label="新建本地函数"]').trigger("click")
    await flushPromises()
    const create = new DOMWrapper(document.querySelector<HTMLElement>('[role="dialog"][aria-label="新建本地函数"]')!)
    expect(create.get<HTMLInputElement>(".udf-definition-name input").element.value).toBe("")
    expect(transport.requests.some(({ method }) => method === "udf.localGet")).toBe(false)
})

it("详情删除交接精确条目, 确认前没有删除请求", async () => {
    const { dialog, transport, local } = await fixture("configuration", "custom")
    await dialog().get('button[aria-label="删除"]').trigger("click")
    await flushPromises()
    const confirmation = new DOMWrapper(document.querySelector<HTMLElement>('[role="dialog"][aria-label="删除本地函数"]')!)
    expect(confirmation.text()).toContain(local.definition.name)
    expect(confirmation.text()).toContain(local.definition.version)
    expect(transport.requests.some(({ method }) => method === "udf.localDelete")).toBe(false)
    await confirmation
        .findAll("button")
        .find((button) => button.text() === "确认删除")!
        .trigger("click")
    await flushPromises()
    expect(transport.requests.find(({ method }) => method === "udf.localDelete")?.params).toEqual({ id: local.id, baseline: local.baseline, confirm: true })
})

it.each([
    { parent: "scaffold", source: "daxlib" },
    { parent: "configuration", source: "local" },
    { parent: "configuration", source: "custom" },
] as const)("$parent 的 $source 入口关闭本地详情后重新读取当前基线并打开编辑器", async ({ parent, source }) => {
    const { udf, transport, local, dialog } = await fixture(parent, source)
    await dialog().get('button[aria-label="编辑"]').trigger("click")
    await flushPromises()
    expect(transport.requests.filter((request) => request.method === "udf.localGet").map((request) => request.params)).toEqual([{ id: local.id }])
    const editor = new DOMWrapper(document.querySelector<HTMLElement>('[role="dialog"][aria-label="编辑"]')!)
    expect(editor.exists()).toBe(true)
    expect(editor.find<HTMLInputElement>("input").element.value).toBe("Local.Handoff")
    expect(udf.props("disabled")).toBe(true)
})

it("父级真实外部锁在详情交接时保持, 不读取或打开编辑器", async () => {
    const { wrapper, transport, dialog } = await fixture("configuration", "daxlib")
    await wrapper.setProps({ externalLocked: true })
    await dialog().get('button[aria-label="编辑"]').trigger("click")
    await flushPromises()
    expect(transport.requests.filter((request) => request.method === "udf.localGet")).toEqual([])
    expect(document.querySelector('[role="dialog"][aria-label="编辑"]')).toBeNull()
})

it("关闭详情到下一渲染之间卸载不再发读取, 不产生迟到编辑弹窗", async () => {
    const { transport, dialog, close } = await fixture("scaffold", "local")
    dialog()
        .get('button[aria-label="编辑"]')
        .element.dispatchEvent(new MouseEvent("click", { bubbles: true }))
    close()
    await flushPromises()
    expect(transport.requests.filter((request) => request.method === "udf.localGet")).toEqual([])
    expect(document.querySelector('[role="dialog"][aria-label="编辑"]')).toBeNull()
})

it("交接已发读取后卸载, 取消排空与迟到响应不能重新打开编辑器", async () => {
    const { transport, dialog, close } = await fixture("configuration", "custom")
    transport.holdLocalGet = true
    await dialog().get('button[aria-label="编辑"]').trigger("click")
    await flushPromises()
    expect(transport.held?.method).toBe("udf.localGet")
    close()
    transport.release()
    await flushPromises()
    expect(transport.requests.some((request) => request.method === "request.cancel")).toBe(true)
    expect(document.querySelector('[role="dialog"][aria-label="编辑"]')).toBeNull()
})

it("真实新建父级管理本地函数后立即更新可用行, 新建、编辑和删除均不依赖重开来源", async () => {
    const { udf, dialog } = await fixture("scaffold", "daxlib", true)
    await dialog().get(".el-dialog__headerbtn").trigger("click")
    await vi.waitFor(() => expect(udf.props("disabled")).toBe(false))
    await udf.get('[data-test="udf-create-local"]').trigger("click")
    await flushPromises()
    const create = new DOMWrapper(document.querySelector<HTMLElement>('[role="dialog"][aria-label="新建本地函数"]')!)
    await create.findAll("input")[0]!.setValue("Local.Instant")
    udf.findAllComponents(CodeEditor)
        .find((editor) => editor.props("language") === "tmdl")!
        .vm.$emit("update:modelValue", "function 'Local.Instant' = () => 8")
    await create
        .findAll("button")
        .find((button) => button.text() === "保存")!
        .trigger("click")
    await flushPromises()
    expect(udf.find('[data-package="Local.Instant"]').exists()).toBe(true)
    await localAction(udf, "Local.Instant", "编辑")
    const edit = new DOMWrapper(document.querySelector<HTMLElement>('[role="dialog"][aria-label="编辑"]')!)
    await edit.findAll("input")[0]!.setValue("Local.InstantRenamed")
    expect(edit.findAll("input")[1]!.element.readOnly).toBe(true)
    udf.findAllComponents(CodeEditor)
        .find((editor) => editor.props("language") === "tmdl")!
        .vm.$emit("update:modelValue", "function 'Local.InstantRenamed' = () => 8")
    await edit
        .findAll("button")
        .find((button) => button.text() === "保存")!
        .trigger("click")
    await flushPromises()
    expect(udf.find('[data-package="Local.Instant"]').exists()).toBe(false)
    expect(udf.get('[data-package="Local.InstantRenamed"]').text()).toContain("1.0.0")
    await localAction(udf, "Local.InstantRenamed", "删除")
    const confirmation = new DOMWrapper(document.querySelector<HTMLElement>('[role="dialog"][aria-label="删除本地函数"]')!)
    await confirmation
        .findAll("button")
        .find((button) => button.text() === "确认删除")!
        .trigger("click")
    await flushPromises()
    expect(udf.find('[data-package="Local.InstantRenamed"]').exists()).toBe(false)
    expect(udf.find('[data-package="Local.Handoff"]').exists()).toBe(true)
    expect(udf.getComponent(ElSelect).props("modelValue")).toBe("daxlib")
})
