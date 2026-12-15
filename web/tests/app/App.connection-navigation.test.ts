/**
 * FilePath    : pbi-utils\web\tests\app\App.connection-navigation.test.ts
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 验证连接成功排空后统一进入模型, 失败和取消保留原页面与工作区.
 */
import { afterEach, expect, it, vi } from "vitest"
import { flushPromises, mount } from "@vue/test-utils"
import { ElMessage } from "element-plus"
import App from "@/app/App.vue"
import ConnectionPanel from "@/app/ConnectionPanel.vue"
import ModelPanel from "@/app/ModelPanel.vue"
import { BridgeClient, BridgeError, type PowerBiSnapshot, type ProjectSnapshot } from "@/bridge/client"
import lostNotice from "../../../tests/contracts/bridge-connection-lost.json"
import { MockTransport } from "@/bridge/mock"
import { previewProject } from "@/bridge/preview"

afterEach(() => {
    ElMessage.closeAll()
    vi.restoreAllMocks()
    vi.unstubAllGlobals()
})

/** 独立控制宿主连接终态, 不以请求提交或取消确认推定成功. */
function pendingResult<T>() {
    let resolve!: (value: T) => void
    let reject!: (error: Error) => void
    const promise = new Promise<T>((accept, fail) => {
        resolve = accept
        reject = fail
    })
    return { promise, resolve, reject }
}

/** 从真实连接 UI 准备指定来源; 仅使用显式模拟传输, 返回单次用户连接操作. */
async function prepare(source: "file" | "instance" | "service" | "remote") {
    vi.stubGlobal("chrome", { webview: new MockTransport() })
    const wrapper = mount(App)
    await flushPromises()
    await wrapper.get('nav button[aria-label="连接"]').trigger("click")
    await flushPromises()
    const connection = wrapper.getComponent(ConnectionPanel)
    const bridge = connection.props("bridge") as BridgeClient
    const original: ProjectSnapshot = { ...structuredClone(previewProject), projectPath: "Original.pbip" }
    connection.vm.$emit("connected", original)
    await flushPromises()
    await wrapper.get('nav button[aria-label="连接"]').trigger("click")
    await flushPromises()
    if (source === "service") {
        await bridge.request("powerbi.serviceSignIn", { email: "preview@example.com", environmentName: "GlobalCloud", remember: true }).promise
        await wrapper.get("#tab-service").trigger("click")
        await flushPromises()
        wrapper.findAllComponents({ name: "ElSelect" })[1]!.vm.$emit("update:modelValue", "preview-service-model")
        await flushPromises()
    } else if (source === "remote") {
        await wrapper.get("#tab-server").trigger("click")
        await flushPromises()
        await wrapper.get('input[aria-label="服务器"]').setValue("ssas.example")
        await wrapper.get('input[aria-label="数据库 / 模型"]').setValue("demo")
    }
    const method =
        source === "file"
            ? "project.open"
            : source === "instance"
              ? "project.connectLocal"
              : source === "service"
                ? "project.connectService"
                : "project.connectRemote"
    const action = () =>
        (source === "file"
            ? wrapper.get(".desktop-file-button")
            : source === "instance"
              ? wrapper.get(".instance-connect-button")
              : source === "service"
                ? wrapper.get(".connection-center .instance-connect-button")
                : wrapper.findAll(".remote-connection button").find((button) => button.text() === "连接")!
        ).trigger("click")
    return { wrapper, bridge, original, method, action }
}

it.each(["file", "instance", "service"] as const)("%s 连接成功后自动进入模型并释放导航锁", async (source) => {
    const { wrapper, bridge, method, action } = await prepare(source)
    try {
        const result = pendingResult<ProjectSnapshot>()
        const request = vi.spyOn(bridge, "request").mockReturnValueOnce({ id: "connect-pending", promise: result.promise })
        await action()
        await flushPromises()
        expect(request.mock.calls[0]?.[0]).toBe(method)
        expect(wrapper.get('nav button[aria-label="连接"]').attributes("aria-current")).toBe("page")
        expect(wrapper.get(".content").attributes("aria-busy")).toBe("true")
        const snapshot: ProjectSnapshot = {
            ...structuredClone(previewProject),
            projectId: `connected-${source}`,
            projectPath: `model://${source}`,
            connection: { kind: source === "service" ? "powerbi-service" : "desktop", label: source },
        }
        result.resolve(snapshot)
        await flushPromises()
        expect(wrapper.get('nav button[aria-label="模型"]').attributes("aria-current")).toBe("page")
        expect(wrapper.getComponent(ModelPanel).props("project")).toEqual(snapshot)
        expect(wrapper.get(".content").attributes("aria-busy")).toBe("false")
        expect(wrapper.findAll("nav button").every((button) => button.attributes("disabled") === undefined)).toBe(true)
        expect(request.mock.calls.filter(([name]) => name === method)).toHaveLength(1)
    } finally {
        wrapper.unmount()
    }
})

it.each(["CONNECTION_FAILED", "CANCELLED"])("连接 %s 保留原页面和模型, 不触发成功导航", async (code) => {
    const { wrapper, bridge, action } = await prepare("file")
    try {
        vi.spyOn(bridge, "request").mockReturnValueOnce({ id: "connect-failed", promise: Promise.reject(new BridgeError(code, code)) })
        await action()
        await flushPromises()
        expect(wrapper.get('nav button[aria-label="连接"]').attributes("aria-current")).toBe("page")
        expect(wrapper.get(".header-actions").text()).toContain("Original.pbip")
        expect(wrapper.findComponent(ModelPanel).exists()).toBe(false)
        expect(wrapper.get(".content").attributes("aria-busy")).toBe("false")
    } finally {
        wrapper.unmount()
    }
})

it("离开连接页可以取消静默实例核验, 快速返回时等待旧请求排空后重查", async () => {
    const { wrapper, bridge } = await prepare("instance")
    try {
        const connections = () => wrapper.get('nav button[aria-label="连接"]')
        const model = () => wrapper.get('nav button[aria-label="模型"]')
        await model().trigger("click")
        await flushPromises()
        const pending = pendingResult<PowerBiSnapshot>()
        const request = vi.spyOn(bridge, "request").mockReturnValueOnce({ id: "scan-on-return", promise: pending.promise })
        await connections().trigger("click")
        await flushPromises()
        expect(wrapper.get(".powerbi-panel").attributes("aria-busy")).toBe("false")
        expect(wrapper.get("#tab-service").classes()).not.toContain("is-disabled")
        expect(model().attributes("disabled")).toBeUndefined()
        expect(request).toHaveBeenCalledWith("powerbi.instances", { reuseRecentDetails: true })

        await model().trigger("click")
        expect(request).toHaveBeenCalledWith("request.cancel", { requestId: "scan-on-return" })
        await connections().trigger("click")
        await flushPromises()
        const scans = () => request.mock.calls.filter(([method]) => method === "powerbi.instances")
        expect(scans()).toHaveLength(1)
        pending.resolve({ timestamp: new Date().toISOString(), instances: [] })
        await flushPromises()
        expect(scans()).toHaveLength(2)
        expect(wrapper.find(".instance-card").exists()).toBe(true)
    } finally {
        wrapper.unmount()
    }
})

it.each(["configuration.context", "model.tableStatistics"] as const)("表格自动读取 %s 时点连接只取消本次读取, 无需再次点击", async (phase) => {
    const { wrapper, bridge, action } = await prepare("instance")
    try {
        await action()
        await flushPromises()
        const reading = pendingResult<never>()
        const original = bridge.request.bind(bridge)
        const request = vi.spyOn(bridge, "request").mockImplementation((method, ...args) => {
            const forward = () => original(method, ...args)
            if (method === phase) return { id: "automatic-table-read", promise: reading.promise }
            if (method === "request.cancel") return { id: "cancel-table-read", promise: Promise.resolve({ accepted: true }) }
            return forward()
        })
        await wrapper.get("#tab-tables").trigger("click")
        await flushPromises()
        expect(document.querySelector(".operation-feedback")?.textContent).toContain("正在加载表格模型")
        const connections = () => wrapper.get('nav button[aria-label="连接"]')
        expect(connections().attributes("disabled")).toBeUndefined()
        expect(wrapper.get('nav button[aria-label="设置"]').attributes("disabled")).toBeDefined()
        await connections().trigger("click")
        await flushPromises()
        expect(request).toHaveBeenCalledWith("request.cancel", { requestId: "automatic-table-read" })
        expect(document.querySelector(".operation-feedback")).toBeNull()
        expect(wrapper.findComponent(ModelPanel).exists()).toBe(true)
        expect(connections().attributes("disabled")).toBeDefined()

        reading.reject(new BridgeError("CANCELLED", "操作已取消"))
        await flushPromises()
        expect(connections().attributes("aria-current")).toBe("page")
        expect(wrapper.findComponent(ModelPanel).exists()).toBe(false)
        expect(request.mock.calls.filter(([method]) => method === "model.tableStatistics")).toHaveLength(phase === "model.tableStatistics" ? 1 : 0)
        expect(request.mock.calls.filter(([method]) => method === "request.cancel")).toHaveLength(1)
    } finally {
        wrapper.unmount()
    }
})

it("远端连接成功仍等待一次性上下文排空, 再进入模型且不遗留 busy", async () => {
    const { wrapper, bridge, method, action } = await prepare("remote")
    try {
        const connection = pendingResult<ProjectSnapshot>()
        const context = pendingResult<{ formId: string; recent: [] }>()
        const request = vi.spyOn(bridge, "request")
        request.mockReturnValueOnce({ id: "connect-remote", promise: connection.promise })
        request.mockReturnValueOnce({ id: "renew-context", promise: context.promise })
        await action()
        const snapshot: ProjectSnapshot = {
            ...structuredClone(previewProject),
            projectId: "remote-complete",
            projectPath: "model://remote",
            connection: { kind: "ssas-xmla", label: "SSAS / XMLA" },
        }
        connection.resolve(snapshot)
        await flushPromises()
        expect(request).toHaveBeenLastCalledWith("remote.form", {})
        expect(wrapper.get('nav button[aria-label="连接"]').attributes("aria-current")).toBe("page")
        expect(wrapper.get(".content").attributes("aria-busy")).toBe("true")
        context.resolve({ formId: "next-context", recent: [] })
        await flushPromises()
        expect(wrapper.get('nav button[aria-label="模型"]').attributes("aria-current")).toBe("page")
        expect(wrapper.getComponent(ModelPanel).props("project")).toEqual(snapshot)
        expect(wrapper.get(".content").attributes("aria-busy")).toBe("false")
        expect(wrapper.findAll("nav button").every((button) => button.attributes("disabled") === undefined)).toBe(true)
        expect(request.mock.calls.filter(([name]) => name === method)).toHaveLength(1)
        expect(request.mock.calls.filter(([name]) => name === "request.cancel")).toHaveLength(0)
    } finally {
        wrapper.unmount()
    }
})

it("空闲断开前保留真实编辑框的输入, 复制成功后可以重新连接", async () => {
    const listen = vi.spyOn(MockTransport.prototype, "addEventListener")
    const { wrapper, bridge, action } = await prepare("instance")
    try {
        await action()
        await flushPromises()
        const model = wrapper.getComponent(ModelPanel)
        const input = model.get('textarea[aria-label="说明"]')
        await input.setValue("未保存的测试说明")
        const receive = listen.mock.calls[0]![1]
        const fileState = { ...lostNotice.workspaceChanged.connectionLost, hasUnsavedChanges: true }
        receive(new MessageEvent("message", { data: { protocolVersion: 1, desktopFileState: fileState } }))
        await flushPromises()
        expect(wrapper.get(".workspace-header").text()).not.toContain("请在 Power BI Desktop 中保存报表")
        receive(new MessageEvent("message", { data: { protocolVersion: 1, desktopFileState: { ...fileState, hasUnsavedChanges: false } } }))
        await flushPromises()
        expect(wrapper.get(".workspace-header").text()).not.toContain("请在 Power BI Desktop 中保存报表")
        // 其他句柄的通知不得清理当前页面.
        const other = structuredClone(lostNotice)
        other.workspaceChanged.connectionLost.projectPath = "model://other"
        receive(new MessageEvent("message", { data: other }))
        await flushPromises()
        expect((input.element as HTMLTextAreaElement).value).toBe("未保存的测试说明")
        receive(new MessageEvent("message", { data: lostNotice }))
        await flushPromises()
        expect(wrapper.get(".workspace-header").text()).toContain("未连接")
        expect(wrapper.findComponent(ModelPanel).exists()).toBe(false)
        const draft = document.querySelector<HTMLTextAreaElement>('[role="dialog"] textarea[readonly]')!
        expect(JSON.parse(draft.value).measures.fields.description).toBe("未保存的测试说明")
        const clipboard = vi.spyOn(navigator.clipboard, "writeText").mockResolvedValue(undefined)
        const buttons = Array.from(document.querySelectorAll<HTMLButtonElement>('[role="dialog"] button'))
        buttons.find((button) => button.textContent?.includes("复制草稿"))!.click()
        await flushPromises()
        expect(clipboard).toHaveBeenCalledWith(draft.value)
        buttons.find((button) => button.textContent?.includes("关闭并清除草稿副本"))!.click()
        await flushPromises()
        const request = vi.spyOn(bridge, "request")
        await wrapper.get(".instance-connect-button").trigger("click")
        await flushPromises()
        expect(request.mock.calls.some(([name]) => name === "project.connectLocal")).toBe(true)
        expect(wrapper.findComponent(ModelPanel).exists()).toBe(true)
    } finally {
        wrapper.unmount()
    }
})

it.each([true, false, null])("打开时 Desktop 文件状态为 %s, 仅在当前连接提交模型后提醒保存", async (initialDirty) => {
    const listen = vi.spyOn(MockTransport.prototype, "addEventListener")
    const { wrapper, bridge, action } = await prepare("file")
    try {
        const snapshot: ProjectSnapshot = {
            ...structuredClone(previewProject),
            projectPath: "model://desktop",
            connection: { kind: "desktop", label: "Power BI Desktop", desktopHasUnsavedChanges: initialDirty },
        }
        vi.spyOn(bridge, "request").mockReturnValueOnce({ id: "opened-file", promise: Promise.resolve(snapshot) })
        await action()
        await flushPromises()
        const header = wrapper.get(".workspace-header")
        const reminder = "请在 Power BI Desktop 中保存报表"
        const receive = listen.mock.calls[0]![1]
        const fileState = async (hasUnsavedChanges: boolean, projectId = snapshot.projectId) => {
            receive(
                new MessageEvent("message", {
                    data: { protocolVersion: 1, desktopFileState: { projectPath: snapshot.projectPath, projectId, hasUnsavedChanges } },
                }),
            )
            await flushPromises()
        }
        expect(header.text()).not.toContain(reminder)
        await fileState(true)
        expect(header.text()).not.toContain(reminder)

        const model = wrapper.getComponent(ModelPanel)
        const commit = {
            ...snapshot,
            baselineId: "committed",
            connection: { ...snapshot.connection!, desktopHasUnsavedChanges: true },
            saveResult: { modelSaved: true, fileSaved: false, desktopSynchronized: true, message: "" },
        }
        model.vm.$emit("updated", commit)
        await flushPromises()
        expect(header.text()).toContain(reminder)
        await fileState(false, "another-model")
        expect(header.text()).toContain(reminder)
        await fileState(false)
        expect(header.text()).not.toContain(reminder)
        // 只读刷新可以携带上次提交的回执, Desktop 也可能再次独立标记窗口.
        model.vm.$emit("updated", structuredClone(commit))
        await fileState(true)
        expect(header.text()).not.toContain(reminder)
        model.vm.$emit("updated", { ...commit, baselineId: "next-commit" })
        await flushPromises()
        expect(header.text()).toContain(reminder)
        model.vm.$emit("updated", { ...commit, baselineId: "report-saved", saveResult: { ...commit.saveResult, fileSaved: true } })
        await flushPromises()
        expect(header.text()).not.toContain(reminder)
        await fileState(true)
        expect(header.text()).not.toContain(reminder)
    } finally {
        wrapper.unmount()
    }
})

it("Desktop 保存成功与日期刷新警告由原操作提示一次, App 不在正文或浮动消息重放", async () => {
    const { wrapper, bridge, action } = await prepare("file")
    try {
        const snapshot: ProjectSnapshot = {
            ...structuredClone(previewProject),
            projectPath: "model://desktop",
            connection: { kind: "desktop", label: "Power BI Desktop" },
        }
        vi.spyOn(bridge, "request").mockReturnValueOnce({ id: "connected-desktop", promise: Promise.resolve(snapshot) })
        await action()
        await flushPromises()
        ElMessage.closeAll()
        const saved = "当前连接模型已更新；请在 Power BI Desktop 保存报表。"
        const warning = "日期表数据尚未刷新；请在 Power BI Desktop 显式刷新对应日期表。"
        ElMessage({ message: saved, type: "success" })
        ElMessage({ message: warning, type: "warning" })
        wrapper.getComponent(ModelPanel).vm.$emit("updated", {
            ...snapshot,
            warnings: [warning],
            saveResult: { modelSaved: true, fileSaved: false, desktopSynchronized: true, message: saved },
        })
        await flushPromises()
        const messages = Array.from(document.querySelectorAll(".el-message")).map((message) => message.textContent)
        expect(messages.filter((message) => message === saved)).toHaveLength(1)
        expect(messages.filter((message) => message === warning)).toHaveLength(1)
        expect(wrapper.text()).not.toContain(saved)
        expect(wrapper.text()).not.toContain(warning)
        expect(wrapper.find(".notice").exists()).toBe(false)
    } finally {
        wrapper.unmount()
    }
})
