/**
 * FilePath    : pbi-utils\web\tests\app\UdfWorkspace.test.ts
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 验证侧栏 UDF 目录浏览、本地函数管理以及模型页共享已更新的来源.
 */
import { afterEach, expect, it, vi } from "vitest"
import { DOMWrapper, flushPromises, mount, type VueWrapper } from "@vue/test-utils"
import { ElPagination, ElSelect } from "element-plus"
import App from "@/app/App.vue"
import ModelPanel from "@/app/ModelPanel.vue"
import { BridgeClient, type Methods } from "@/bridge/client"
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

/** 按方法暂存模拟宿主请求, 释放后沿用原有响应, 无需依赖网络或计时. */
function holdBridgeRequests(transport: MockTransport, methods: readonly (keyof Methods)[]) {
    const held = new Map<keyof Methods, unknown[]>(methods.map((method) => [method, []]))
    const post = MockTransport.prototype.postMessage.bind(transport)
    vi.spyOn(transport, "postMessage").mockImplementation((request) => {
        const waiting = held.get((request as { method: keyof Methods }).method)
        if (waiting) waiting.push(request)
        else post(request)
    })
    return (method: keyof Methods): void => {
        const pending = held.get(method) ?? []
        held.delete(method)
        for (const request of pending) post(request)
    }
}

/** 读取屏幕上的共享浮动进度, 排除页内缓存状态和终态通知. */
function operationMessages() {
    return Array.from(document.querySelectorAll<HTMLElement>(".operation-messages .operation-message"))
}

it("侧栏首次打开时静默读取宿主已缓存的 DAXLib 目录", async () => {
    const transport = new MockTransport()
    const setup = new BridgeClient(transport)
    await setup.request("udf.catalogRefresh", { source: "daxlib" }).promise
    setup.dispose()
    const release = holdBridgeRequests(transport, ["udf.sources"])
    vi.stubGlobal("chrome", { webview: transport })
    const wrapper = mount(App, { attachTo: document.body })
    try {
        await flushPromises()
        await wrapper.get('nav button[aria-label="UDF"]').trigger("click")
        await flushPromises()
        expect(wrapper.find('[data-package="mock.sample"]').exists()).toBe(false)
        expect(operationMessages().map((message) => message.textContent)).toEqual([])
        release("udf.sources")
        await flushPromises()
        expect(wrapper.get('[data-package="mock.sample"]').isVisible()).toBe(true)
    } finally {
        wrapper.unmount()
    }
})

it("离开后重开侧栏 UDF 立即显示已浏览的函数库", async () => {
    const transport = new MockTransport()
    const setup = new BridgeClient(transport)
    await setup.request("udf.catalogRefresh", { source: "daxlib" }).promise
    setup.dispose()
    vi.stubGlobal("chrome", { webview: transport })
    const wrapper = mount(App, { attachTo: document.body })
    try {
        await flushPromises()
        const sidebarUdf = wrapper.get('nav button[aria-label="UDF"]')
        await sidebarUdf.trigger("click")
        await flushPromises()
        expect(wrapper.get('[data-package="mock.sample"]').isVisible()).toBe(true)
        await wrapper.get('nav button[aria-label="格式"]').trigger("click")
        await flushPromises()
        const metadata = ["udf.sources", "udf.catalog", "udf.localList"] as const
        const release = holdBridgeRequests(transport, metadata)
        await sidebarUdf.trigger("click")
        await flushPromises()
        expect(wrapper.findAll('[data-package="mock.sample"]').some((item) => item.isVisible())).toBe(true)
        expect(operationMessages().map((message) => message.textContent)).toEqual([])
        for (const method of metadata) release(method)
        await flushPromises()
    } finally {
        wrapper.unmount()
    }
})

it("离开侧栏时尚未应用的本地函数筛选会在重开后生效", async () => {
    const transport = new MockTransport()
    const setup = new BridgeClient(transport)
    await Promise.all(
        ["Local.Analysis", "Local.Zoology"].map(
            (name) =>
                setup.request("udf.localSave", {
                    definition: { schemaVersion: 1, name, version: "1.0.0", tmdl: `function '${name}' = () => 1`, description: "", dependencies: [] },
                }).promise,
        ),
    )
    setup.dispose()
    vi.stubGlobal("chrome", { webview: transport })
    const wrapper = mount(App, { attachTo: document.body })
    try {
        await flushPromises()
        const udf = wrapper.get('nav button[aria-label="UDF"]')
        const format = wrapper.get('nav button[aria-label="格式"]')
        await udf.trigger("click")
        await flushPromises()
        const source = wrapper.getComponent(ElSelect)
        await source.setValue("local")
        source.vm.$emit("change", "local")
        await flushPromises()
        expect(wrapper.get('[data-package="Local.Analysis"]').isVisible()).toBe(true)
        expect(wrapper.get('[data-package="Local.Zoology"]').isVisible()).toBe(true)

        vi.useFakeTimers({ toFake: ["setTimeout", "clearTimeout"] })
        const input = 'input[aria-label="搜索函数名称、说明或 TMDL"]'
        await wrapper.get<HTMLInputElement>(input).setValue("Zoology")
        expect(wrapper.get('[data-package="Local.Analysis"]').isVisible()).toBe(true)
        await format.trigger("click")
        await flushPromises()
        expect(format.attributes("aria-current")).toBe("page")
        await vi.advanceTimersByTimeAsync(250)

        await udf.trigger("click")
        await flushPromises()
        expect(wrapper.get<HTMLInputElement>(input).element.value).toBe("Zoology")
        await vi.advanceTimersByTimeAsync(250)
        await flushPromises()
        expect(wrapper.get('[data-package="Local.Zoology"]').isVisible()).toBe(true)
        expect(wrapper.find('[data-package="Local.Analysis"]').exists()).toBe(false)
        expect(operationMessages()).toHaveLength(0)
    } finally {
        wrapper.unmount()
        vi.useRealTimers()
    }
})

it("重开侧栏 UDF 只在宿主目录基线变化时重读包列表", async () => {
    const transport = new MockTransport()
    const external = new BridgeClient(transport)
    const original = await external.request("udf.catalogRefresh", { source: "daxlib" }).promise
    const requests = vi.spyOn(transport, "postMessage")
    vi.stubGlobal("chrome", { webview: transport })
    const wrapper = mount(App, { attachTo: document.body })
    const packageList = expect.objectContaining({ method: "udf.catalog", params: expect.objectContaining({ action: "packages", limit: 50 }) })
    try {
        await flushPromises()
        const sidebarUdf = wrapper.get('nav button[aria-label="UDF"]')
        const format = wrapper.get('nav button[aria-label="格式"]')
        await sidebarUdf.trigger("click")
        await flushPromises()
        expect(requests).toHaveBeenCalledWith(packageList)
        expect(wrapper.get('.udf-source-section [role="status"]').text()).toContain("缓存来自 Gitee 镜像")

        await format.trigger("click")
        await flushPromises()
        requests.mockClear()
        await sidebarUdf.trigger("click")
        await flushPromises()
        expect(requests).not.toHaveBeenCalledWith(packageList)
        expect(wrapper.get('[data-package="mock.sample"]').isVisible()).toBe(true)

        await format.trigger("click")
        await flushPromises()
        await external.request("udf.daxlibPolicySave", { preferGitHub: true }).promise
        const updated = await external.request("udf.catalogRefresh", { source: "daxlib" }).promise
        expect(updated.baseline).not.toBe(original.baseline)
        requests.mockClear()
        await sidebarUdf.trigger("click")
        await flushPromises()
        expect(requests).toHaveBeenCalledWith(
            expect.objectContaining({
                method: "udf.catalog",
                params: expect.objectContaining({ action: "packages", limit: 50, catalogBaseline: updated.baseline }),
            }),
        )
        expect(wrapper.get('[data-package="mock.sample"]').isVisible()).toBe(true)
        expect(wrapper.get('.udf-source-section [role="status"]').text()).not.toContain("缓存来自 Gitee 镜像")
        expect(operationMessages()).toHaveLength(0)
    } finally {
        wrapper.unmount()
        external.dispose()
    }
})

it("模型 UDF 初次打开只准备模型配置, 主动更新仍有一条可取消进度", async () => {
    const transport = new MockTransport()
    const release = holdBridgeRequests(transport, ["scaffold.templates", "udf.sources", "udf.catalogRefresh"])
    vi.stubGlobal("chrome", { webview: transport })
    const wrapper = mount(App, { attachTo: document.body })
    try {
        await flushPromises()
        await wrapper.get(".instance-connect-button").trigger("click")
        await flushPromises()
        await wrapper.get("#tab-udf").trigger("click")
        await flushPromises()
        expect(operationMessages()).toHaveLength(1)
        expect(operationMessages()[0]?.textContent).toContain("正在准备模型配置")
        release("scaffold.templates")
        await flushPromises()
        expect(operationMessages().map((message) => message.textContent)).toEqual([])
        release("udf.sources")
        await flushPromises()

        await wrapper.get('[data-test="udf-refresh"]').trigger("click")
        await flushPromises()
        const notices = operationMessages()
        expect(notices).toHaveLength(1)
        expect(notices[0]?.textContent).toContain("正在拉取最新函数库")
        expect(notices[0]?.querySelector<HTMLButtonElement>("button")?.disabled).toBe(false)
        release("udf.catalogRefresh")
        await flushPromises()
        expect(operationMessages()).toHaveLength(0)
        expect(wrapper.get('[data-package="mock.sample"]').isVisible()).toBe(true)
    } finally {
        wrapper.unmount()
    }
})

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
        const release = holdBridgeRequests(transport, ["udf.catalog"])
        const input = wrapper.get('input[aria-label="搜索函数名称、说明、代码或包信息"]')
        await input.setValue("Mock.Sample.First")
        await input.trigger("keydown", { key: "Enter" })
        await flushPromises()
        expect(requests).toHaveBeenCalledWith(
            expect.objectContaining({ method: "udf.catalog", params: expect.objectContaining({ action: "packages", query: "Mock.Sample.First", limit: 100 }) }),
        )
        expect(wrapper.get(".udf-step").attributes("aria-busy")).toBe("true")
        expect(operationMessages().map((message) => message.textContent)).toEqual([])
        release("udf.catalog")
        await flushPromises()
        expect(wrapper.get(".udf-step").attributes("aria-busy")).toBe("false")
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

it("连接 Desktop 后从侧栏首次更新 DAXLib, 返回模型 UDF 即可选择缓存中的包", async () => {
    const transport = new MockTransport()
    const requests = vi.spyOn(transport, "postMessage")
    vi.stubGlobal("chrome", { webview: transport })
    const wrapper = mount(App, { attachTo: document.body })
    try {
        await flushPromises()
        await wrapper.get(".instance-connect-button").trigger("click")
        await flushPromises()
        const connected = wrapper.getComponent(ModelPanel).props("project")
        expect(connected.connection?.kind).toBe("desktop")
        await wrapper.get("#tab-udf").trigger("click")
        await flushPromises()
        expect(wrapper.find('[data-package="mock.sample"]').exists()).toBe(false)

        await wrapper.get('nav button[aria-label="UDF"]').trigger("click")
        await flushPromises()
        expect(wrapper.find('[data-package="mock.sample"]').exists()).toBe(false)
        await wrapper.get('[data-test="udf-refresh"]').trigger("click")
        await flushPromises()
        expect(wrapper.find('[data-package="mock.sample"]').exists()).toBe(true)

        await wrapper.get('nav button[aria-label="模型"]').trigger("click")
        await flushPromises()
        await wrapper.get("#tab-udf").trigger("click")
        await flushPromises()
        expect(wrapper.getComponent(ModelPanel).props("project").projectId).toBe(connected.projectId)
        expect(wrapper.get('[data-package="mock.sample"] input[type="checkbox"]').attributes("disabled")).toBeUndefined()
        expect(document.body.textContent).not.toContain("脚手架操作尚未结束")
        expect(requests.mock.calls.filter(([message]) => (message as { method: string }).method === "udf.catalogRefresh")).toHaveLength(1)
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
