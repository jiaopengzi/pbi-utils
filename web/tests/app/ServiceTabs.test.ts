/**
 * FilePath    : pbi-utils\web\tests\app\ServiceTabs.test.ts
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 验证 Service 静默核验允许切换来源, 保留已验证选项, 并让显式操作优先.
 */
import { ElMessage } from "element-plus"
import { flushPromises, mount } from "@vue/test-utils"
import { afterEach, expect, it, vi } from "vitest"
import { h, markRaw } from "vue"
import ConnectionPanel from "@/app/ConnectionPanel.vue"
import { BridgeClient, type Methods, type ProjectSnapshot } from "@/bridge/client"
import { MockTransport } from "@/bridge/mock"
import { previewProject } from "@/bridge/preview"

afterEach(() => ElMessage.closeAll())

/** 将指定桥接调用保持为在途状态, 直到用例发布唯一终态. */
function pendingResult<T>() {
    let resolve!: (value: T) => void
    const promise = new Promise<T>((accept) => (resolve = accept))
    return { promise, resolve }
}

const signedIn: Methods["powerbi.serviceStatus"]["result"] = {
    account: { username: "preview@example.com", environmentName: "GlobalCloud", environmentLabel: "全球版" },
    recentLogins: [],
    isSimulation: true,
}
const salesModel = { id: "sales", name: "Sales model", workspace: "Sales", workspaceId: "sales-group", unavailableReason: null }
const salesRecents: Methods["powerbi.serviceRecentModels"]["result"] = {
    items: [{ id: "recent-sales", name: "Sales model", modelId: "sales", workspace: "Sales", lastUsedAt: "2026-12-08T08:00:00Z" }],
    storageWarning: null,
}

it("Service 首次状态在途时可以编辑邮箱和切换来源, 迟到已登录状态不继续读目录", async () => {
    const bridge = markRaw(new BridgeClient(new MockTransport()))
    const status = pendingResult<typeof signedIn>()
    let reentering = false
    const original = bridge.request.bind(bridge)
    const request = vi.spyOn(bridge, "request").mockImplementation((method, ...args) => {
        const forward = () => original(method, ...args)
        if (method === "powerbi.serviceStatus") {
            return { id: "account-check", promise: reentering ? Promise.resolve({ ...signedIn, account: null }) : status.promise }
        }
        return forward()
    })
    const wrapper = mount(ConnectionPanel, { props: { bridge } })
    try {
        await flushPromises()
        await wrapper.get("#tab-service").trigger("click")
        await flushPromises()
        expect(request).toHaveBeenCalledWith("powerbi.serviceStatus", {})
        const email = wrapper.get('input[aria-label="工作或学校邮箱"]')
        expect(email.attributes("disabled")).toBeUndefined()
        await email.setValue("my-draft@example.com")
        expect(wrapper.get("#tab-server").classes()).not.toContain("is-disabled")
        await wrapper.get("#tab-server").trigger("click")
        await flushPromises()
        expect(wrapper.get("#tab-server").attributes("aria-selected")).toBe("true")
        status.resolve(signedIn)
        await flushPromises()
        expect(request.mock.calls.some(([method]) => method === "powerbi.serviceRecentModels" || method === "powerbi.serviceModels")).toBe(false)
        expect(wrapper.get("#tab-server").attributes("aria-selected")).toBe("true")
        expect(document.querySelector(".operation-feedback")).toBeNull()
        reentering = true
        await wrapper.get("#tab-service").trigger("click")
        await flushPromises()
        expect(wrapper.get<HTMLInputElement>('input[aria-label="工作或学校邮箱"]').element.value).toBe("my-draft@example.com")
    } finally {
        wrapper.unmount()
        bridge.dispose()
    }
})

it("回到 Service 保留目录选项和最近记录, 退出优先并排空目录核验", async () => {
    const project: ProjectSnapshot = {
        ...structuredClone(previewProject),
        connection: { kind: "powerbi-service", label: "Power BI Service", modelId: "sales" },
    }
    const bridge = markRaw(new BridgeClient(new MockTransport()))
    const recentCheck = pendingResult<typeof salesRecents>()
    let verifyingAgain = false
    const original = bridge.request.bind(bridge)
    const request = vi.spyOn(bridge, "request").mockImplementation((method, ...args) => {
        const forward = () => original(method, ...args)
        switch (method) {
            case "powerbi.serviceStatus":
                return { id: "status", promise: Promise.resolve(signedIn) }
            case "powerbi.serviceRecentModels":
                return { id: "recent-models", promise: verifyingAgain ? recentCheck.promise : Promise.resolve(salesRecents) }
            case "powerbi.serviceModels":
                return { id: "models", promise: Promise.resolve([salesModel]) }
            case "powerbi.serviceSignOut":
                return { id: "signed-out", promise: Promise.resolve({ ...signedIn, account: null }) }
            default:
                return forward()
        }
    })
    const wrapper = mount(ConnectionPanel, {
        props: { bridge, activeProject: project },
        slots: {
            recent: ({ serviceRecents, serviceActionsBlocked }) =>
                h(
                    "output",
                    { id: "recent-service-models", "data-blocked": serviceActionsBlocked },
                    serviceRecents.map((item: { name: string }) => item.name).join(","),
                ),
        },
    })
    try {
        await flushPromises()
        expect(wrapper.get(".instance-card.is-current").text()).toContain("Sales model")
        expect(wrapper.get("#recent-service-models").text()).toBe("Sales model")
        await wrapper.get("#tab-desktop").trigger("click")
        await flushPromises()
        verifyingAgain = true
        await wrapper.get("#tab-service").trigger("click")
        await flushPromises()
        expect(wrapper.get(".instance-card.is-current").text()).toContain("Sales model")
        expect(wrapper.get("#recent-service-models").text()).toBe("Sales model")
        expect(wrapper.get("#recent-service-models").attributes("data-blocked")).toBe("false")
        expect(wrapper.get("#tab-server").classes()).not.toContain("is-disabled")
        const signOut = wrapper.findAll("button").find((button) => button.text() === "退出登录")!
        expect(signOut.attributes("disabled")).toBeUndefined()
        await signOut.trigger("click")
        await flushPromises()
        expect(request).toHaveBeenCalledWith("request.cancel", { requestId: "recent-models" })
        expect(request.mock.calls.filter(([method]) => method === "powerbi.serviceSignOut")).toHaveLength(0)
        recentCheck.resolve(salesRecents)
        await flushPromises()
        expect(request.mock.calls.filter(([method]) => method === "powerbi.serviceSignOut")).toHaveLength(1)
        expect(request.mock.calls.filter(([method]) => method === "powerbi.serviceModels")).toHaveLength(1)
        expect(wrapper.get("#recent-service-models").text()).toBe("")
        expect(wrapper.find('input[aria-label="工作或学校邮箱"]').exists()).toBe(true)
    } finally {
        wrapper.unmount()
        bridge.dispose()
    }
})
