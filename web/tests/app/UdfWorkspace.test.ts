/**
 * FilePath    : pbi-utils\web\tests\app\UdfWorkspace.test.ts
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 验证未连接模型时从侧栏浏览 UDF 目录和管理本地函数.
 */
import { afterEach, expect, it, vi } from "vitest"
import { DOMWrapper, flushPromises, mount, type VueWrapper } from "@vue/test-utils"
import { ElPagination, ElSelect } from "element-plus"
import App from "@/app/App.vue"
import { BridgeClient } from "@/bridge/client"
import { MockTransport } from "@/bridge/mock"
import CodeEditor from "@/features/code/CodeEditor.vue"
import UdfTagDialog from "@/features/scaffold/UdfTagDialog.vue"
import { localAction } from "../features/scaffold/udfLocalActions"

afterEach(() => vi.unstubAllGlobals())

/** 从真实弹窗按可见文案执行操作, 避免误点同名的页面按钮. */
function dialogButton(label: string) {
    const buttons = [...document.querySelectorAll<HTMLButtonElement>('[role="dialog"] button')]
    return new DOMWrapper(buttons.findLast((button) => button.textContent?.trim() === label)!)
}

/** 从详情进入精确版本的手动安装流程, 核对脚本已准备好复制. */
async function openInstallDialog(detail: Pick<DOMWrapper<Element>, "get">) {
    const action = detail.get(".udf-install-action")
    expect(action.text()).toBe("添加到 Power BI")
    await action.trigger("click")
    await flushPromises()
    const script = new DOMWrapper(document.body).get('[role="dialog"][aria-label="添加到 Power BI"]')
    expect(script.get("ol").text()).toContain("在 Power BI Desktop 打开目标报表")
    expect(dialogButton("复制 TMDL").attributes("disabled")).toBeUndefined()
    expect(script.get(".cm-content").text()).toContain("createOrReplace")
    return script
}

/** 浏览页显示目录与分页时, 导入专用选择控件不进入 DOM. */
function expectBrowsingOnly(wrapper: VueWrapper): void {
    expect(wrapper.find('[aria-label^="选择完整函数包"]').exists()).toBe(false)
    expect(wrapper.text()).not.toMatch(/选择本页函数|选择当前来源全部函数|导入所选 UDF/)
    expect(wrapper.find(".udf-selected").exists()).toBe(false)
}

it("未连接模型也能打开、搜索和查看侧栏 UDF 目录", async () => {
    const transport = new MockTransport()
    const setup = new BridgeClient(transport)
    await setup.request("udf.catalogRefresh", { source: "daxlib" }).promise
    setup.dispose()
    const requests = vi.spyOn(transport, "postMessage")
    vi.stubGlobal("chrome", { webview: transport })
    const wrapper = mount(App, { attachTo: document.body })
    try {
        await flushPromises()
        requests.mockClear()
        expect(wrapper.find('nav button[aria-label="UDF"]').exists()).toBe(true)
        await wrapper.get('nav button[aria-label="UDF"]').trigger("click")
        await flushPromises()
        expect(wrapper.get('nav button[aria-label="UDF"]').attributes("aria-current")).toBe("page")
        expect(wrapper.get(".header-actions").text()).toContain("未连接")
        expect(wrapper.find(".connect-first-panel").exists()).toBe(false)
        expect(wrapper.find('[aria-label="函数包列表分页"]').exists()).toBe(true)
        wrapper.getComponent(ElPagination).vm.$emit("update:page-size", 100)
        await flushPromises()
        expect(requests).toHaveBeenCalledWith(
            expect.objectContaining({ method: "udf.catalog", params: expect.objectContaining({ action: "packages", offset: 0, limit: 100 }) }),
        )
        const input = wrapper.get('input[aria-label="搜索函数名称、说明、代码或包信息"]')
        await input.setValue("Mock.Sample.First")
        await input.trigger("keydown", { key: "Enter" })
        await flushPromises()
        expect(requests).toHaveBeenCalledWith(
            expect.objectContaining({ method: "udf.catalog", params: expect.objectContaining({ action: "packages", query: "Mock.Sample.First", limit: 100 }) }),
        )
        expect(wrapper.find('[data-package="mock.sample"]').exists()).toBe(true)
        expectBrowsingOnly(wrapper)
        expect(wrapper.find('[data-package="mock.sample"] input[type="checkbox"]').exists()).toBe(false)
        const version = wrapper.get('[data-package="mock.sample"] .udf-package-version button')
        await version.trigger("click")
        await flushPromises()
        await wrapper.getComponent(UdfTagDialog).getComponent(ElSelect).setValue("0.9.0")
        await dialogButton("确认版本").trigger("click")
        await flushPromises()
        expect(version.text()).toBe("0.9.0")
        expect(requests).not.toHaveBeenCalledWith(expect.objectContaining({ params: expect.objectContaining({ packageId: "mock.dependency" }) }))
        await wrapper.get('[data-package="mock.sample"] footer button').trigger("click")
        await flushPromises()
        const detail = new DOMWrapper(document.body).get('[role="dialog"][aria-label="mock.sample"]')
        expect(detail.text()).toContain("This package contains all sample functions.")
        expect(wrapper.get('nav button[aria-label="格式"]').attributes("disabled")).toBeDefined()
        const script = await openInstallDialog(detail)
        expect(script.get("ol").text()).toContain("核对脚本后点击")
        expect(script.text()).toContain("mock.dependency 1.0.0")
        expect(requests).toHaveBeenCalledWith(
            expect.objectContaining({
                method: "udf.catalog",
                params: expect.objectContaining({ action: "tmdl", packageId: "mock.sample", version: "0.9.0" }),
            }),
        )
        expect(requests.mock.calls.every(([message]) => ["udf.sources", "udf.catalog", "udf.localList"].includes((message as { method: string }).method))).toBe(
            true,
        )
    } finally {
        wrapper.unmount()
    }
})

it("侧栏本地 UDF 的新建、编辑、读取安装脚本和确认删除只调用本地库", async () => {
    const transport = new MockTransport()
    const setup = new BridgeClient(transport)
    const requests = vi.spyOn(transport, "postMessage")
    vi.stubGlobal("chrome", { webview: transport })
    const wrapper = mount(App, { attachTo: document.body })
    try {
        await flushPromises()
        await wrapper.get('nav button[aria-label="UDF"]').trigger("click")
        await flushPromises()
        const source = wrapper.getComponent(ElSelect)
        await source.setValue("local")
        source.vm.$emit("change", "local")
        await flushPromises()
        requests.mockClear()
        await wrapper.get('[data-test="udf-create-local"]').trigger("click")
        await flushPromises()
        const name = new DOMWrapper(document.body).findAll(".el-dialog .scaffold-form .el-input__inner")[0]!
        await name.setValue("Local.Sidebar")
        await wrapper
            .findAllComponents(CodeEditor)
            .find((editor) => editor.props("language") === "tmdl")!
            .setValue("function 'Local.Sidebar' = () => 1")
        await dialogButton("保存").trigger("click")
        await flushPromises()
        expect(wrapper.find('[data-package="Local.Sidebar"]').exists()).toBe(true)
        expect(wrapper.find('[data-package="Local.Sidebar"] input[type="checkbox"]').exists()).toBe(false)
        expect(wrapper.find('[aria-label="函数列表分页"]').exists()).toBe(true)
        expectBrowsingOnly(wrapper)

        const original = (await setup.request("udf.localList", {}).promise).items[0]!
        await localAction(wrapper, "Local.Sidebar", "编辑")
        await wrapper
            .findAllComponents(CodeEditor)
            .find((editor) => editor.props("language") === "tmdl")!
            .setValue("function 'Local.Sidebar' = () => 2")
        await dialogButton("保存").trigger("click")
        await flushPromises()
        const current = (await setup.request("udf.localList", {}).promise).items[0]!
        expect(current.id).toBe(original.id)
        expect(current.baseline).not.toBe(original.baseline)
        expect(current.definition.tmdl).toContain("=> 2")

        await wrapper.get('[data-package="Local.Sidebar"] footer button').trigger("click")
        await flushPromises()
        const detail = new DOMWrapper(document.body).get('[role="dialog"][aria-label="Local.Sidebar"]')
        const script = await openInstallDialog(detail)
        expect(script.get(".cm-content").text()).toContain("function 'Local.Sidebar' = () => 2")
        expect(requests).toHaveBeenCalledWith(expect.objectContaining({ method: "udf.localGet", params: { id: current.id, includeInstallTmdl: true } }))
        await script.get(".el-dialog__headerbtn").trigger("click")
        await flushPromises()
        await detail.get(".el-dialog__headerbtn").trigger("click")
        await flushPromises()

        await localAction(wrapper, "Local.Sidebar", "删除")
        expect(requests.mock.calls.some(([message]) => (message as { method: string }).method === "udf.localDelete")).toBe(false)
        await dialogButton("确认删除").trigger("click")
        await flushPromises()
        expect(wrapper.find('[data-package="Local.Sidebar"]').exists()).toBe(false)
        expect((await setup.request("udf.localList", {}).promise).items).toHaveLength(0)
        expect(requests.mock.calls.every(([message]) => (message as { method: string }).method.startsWith("udf.local"))).toBe(true)
        expect(wrapper.get('nav button[aria-label="格式"]').attributes("disabled")).toBeUndefined()
    } finally {
        wrapper.unmount()
        setup.dispose()
    }
})
