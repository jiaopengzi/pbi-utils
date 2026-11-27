/**
 * FilePath    : pbi-utils\web\tests\features\sample\PeriodVerificationExample.test.ts
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 验证独立期间示例的目录绑定、真实请求边界、取消及终态反馈.
 */
import { afterEach, expect, it, vi } from "vitest"
import { flushPromises, mount } from "@vue/test-utils"
import { markRaw } from "vue"
import { BridgeClient, type Transport } from "@/bridge/client"
import { createConfigurationDraft } from "@/features/configuration/draft"
import CalendarStep from "@/features/scaffold/CalendarStep.vue"
import PeriodVerificationExample from "@/features/sample/PeriodVerificationExample.vue"
import { setLocale } from "@/i18n"
import { showMessage } from "@/ui/message"
import UiTabs from "@/ui/UiTabs.vue"

vi.mock("@/ui/message", () => ({ showMessage: vi.fn() }))
afterEach(() => {
    setLocale("zh-cn")
    vi.clearAllMocks()
})

/** 在页面外层消息中定位真实取消按钮. */
function cancelButton() {
    return document.querySelector<HTMLButtonElement>(".operation-message .operation-feedback__cancel")!
}

/** 挂载真实期间页和桥接客户端, 由用例回送原生选择、提交阶段或终态. */
async function mountPeriods(periodsEnabled = true) {
    const requests: { method: string; params: unknown; id: string }[] = []
    let receive!: (event: MessageEvent) => void
    const transport: Transport = {
        addEventListener: (_type, handler) => {
            receive = handler
        },
        removeEventListener: () => {},
        postMessage: (message) => {
            const request = message as (typeof requests)[number]
            requests.push(request)
            if (request.method === "calendar.preferences")
                receive(new MessageEvent("message", { data: { protocolVersion: 1, id: request.id, result: { fields: [], numberedColumns: false } } }))
        },
    }
    const bridge = new BridgeClient(transport)
    const draft = createConfigurationDraft("zh-cn")
    const wrapper = mount(CalendarStep, {
        attachTo: document.body,
        props: {
            bridge: markRaw(bridge),
            disabled: false,
            calendarEnabled: false,
            periodsEnabled,
            calendar: draft.calendar,
            periods: draft.periods,
            definitions: [],
            measures: [],
        },
    })
    const tabs = wrapper.getComponent(UiTabs)
    tabs.vm.$emit("update:modelValue", tabs.props("items")[1]![0])
    await flushPromises()
    const panel = wrapper.getComponent(PeriodVerificationExample)
    const buttons = () => panel.findAll("button")
    /** 回复最近请求, 下一个动作只在原请求终结后开始. */
    async function respond(message: Record<string, unknown>) {
        receive(new MessageEvent("message", { data: { protocolVersion: 1, id: requests.at(-1)!.id, ...message } }))
        await flushPromises()
    }
    return {
        wrapper,
        panel,
        buttons,
        requests,
        respond,
        dispose: () => {
            wrapper.unmount()
            bridge.dispose()
        },
    }
}

it("生成时间智能开关展开时在期间配置末尾显示示例, 再次展开保留已选目录", async () => {
    const view = await mountPeriods(false)
    try {
        const region = view.wrapper.get('[data-calendar-panel="periods"]')
        const toggle = region.get('input[role="switch"]')
        expect(view.panel.isVisible()).toBe(false)
        await toggle.setValue(true)
        expect(view.panel.isVisible()).toBe(true)
        const fields = region.findAll("[data-scaffold-field]")
        expect(fields.at(-1)!.element.compareDocumentPosition(view.panel.element) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy()
        await view.buttons()[0]!.trigger("click")
        await view.respond({ result: { outputPath: "C:/example" } })
        await toggle.setValue(false)
        expect(view.panel.isVisible()).toBe(false)
        await toggle.setValue(true)
        expect(view.panel.get("input").element.value).toBe("C:/example")
    } finally {
        view.dispose()
    }
})

it("无模型时可生成, 在提交前允许取消, 完成后展示宿主路径", async () => {
    setLocale("zh-cn")
    const view = await mountPeriods()
    try {
        expect(view.panel.isVisible()).toBe(true)
        expect(view.requests.map((request) => request.method)).toEqual(["calendar.preferences"])
        expect(view.buttons()[1]!.attributes("disabled")).toBeDefined()
        expect(view.buttons()[2]!.attributes("disabled")).toBeDefined()
        await view.buttons()[0]!.trigger("click")
        await view.respond({ result: { outputPath: "C:/example" } })
        expect(view.panel.get("input").element.value).toBe("C:/example")
        expect(view.panel.get("input").attributes("readonly")).toBeDefined()
        await view.buttons()[1]!.trigger("click")
        await view.respond({ result: { opened: true } })
        setLocale("en-us")
        await flushPromises()
        expect(view.buttons()[2]!.text()).toBe("Generate verification example")
        await view.buttons()[2]!.trigger("click")
        expect(view.requests.map(({ method, params }) => [method, params])).toEqual([
            ["calendar.preferences", {}],
            ["sample.chooseDirectory", { purpose: "timeIntelligence" }],
            ["sample.openDirectory", { purpose: "timeIntelligence" }],
            ["sample.verifyTimeIntelligence", {}],
        ])
        expect(view.wrapper.emitted("busy")?.at(-1)).toEqual([true])
        const id = view.requests.at(-1)!.id
        expect(cancelButton().disabled).toBe(false)
        await view.respond({ requestPhase: { requestId: id, phase: "committing" } })
        expect(cancelButton().disabled).toBe(true)
        const projectPath = "C:/example/TimeIntelligence/TimeIntelligence.pbip"
        await view.respond({ result: { projectPath } })
        expect(view.panel.text()).toContain(projectPath)
        expect(view.wrapper.emitted("busy")?.at(-1)).toEqual([false])
        expect(showMessage).toHaveBeenCalledWith("Time intelligence verification example created", "success")
        await view.buttons()[2]!.trigger("click")
        await view.respond({ error: { code: "OUTPUT_EXISTS", message: "OUTPUT_EXISTS" } })
        expect(showMessage).toHaveBeenLastCalledWith(expect.stringContaining("Choose another output directory"), "error")
        expect(view.panel.text()).toContain(projectPath)
    } finally {
        view.dispose()
    }
})

it("取消目录选择和生成都保留绑定, 模拟回执不显示已创建的工程路径", async () => {
    const view = await mountPeriods()
    try {
        await view.buttons()[0]!.trigger("click")
        await view.respond({ result: { outputPath: "C:/example" } })
        await view.buttons()[0]!.trigger("click")
        await view.respond({ error: { code: "CANCELLED", message: "cancel" } })
        expect(view.panel.get("input").element.value).toBe("C:/example")
        await view.buttons()[2]!.trigger("click")
        const id = view.requests.at(-1)!.id
        cancelButton().click()
        expect(view.requests.at(-1)).toMatchObject({ method: "request.cancel", params: { requestId: id } })
        await view.respond({ result: { accepted: true } })
        expect(view.wrapper.emitted("busy")?.at(-1)).toEqual([true])
        await view.respond({ id, error: { code: "CANCELLED", message: "cancel" } })
        expect(showMessage).not.toHaveBeenCalled()
        await view.buttons()[2]!.trigger("click")
        await view.respond({ result: { isSimulation: true, projectPath: "simulated.pbip" } })
        expect(showMessage).toHaveBeenCalledWith(expect.stringContaining("浏览器模拟"), "info")
        expect(view.panel.text()).not.toContain("simulated.pbip")
    } finally {
        view.dispose()
    }
})
