/**
 * FilePath    : pbi-utils\web\tests\app\FormatPanel.test.ts
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 验证独立格式化的草稿归属、输入边界、重复提交和失败恢复.
 */
import { flushPromises, mount, type VueWrapper } from "@vue/test-utils"
import { markRaw } from "vue"
import { expect, it, vi } from "vitest"
import { BridgeClient, type Transport } from "@/bridge/client"
import FormatPanel from "@/app/FormatPanel.vue"
import CodeEditor from "@/features/code/CodeEditor.vue"
import { showMessage } from "@/ui/message"

vi.mock("@/ui/message", () => ({ showMessage: vi.fn() }))

/** 按可见名称查找操作按钮, 让行为断言独立于按钮颜色及排列顺序. */
function actionButton(wrapper: VueWrapper, label: string) {
    return wrapper.findAll(".format-actions button").find((button) => button.text() === label)!
}

/** 通过真实桥接客户端发送和关联回包, 由测试决定各语言返回顺序与结果. */
class FormatTransport implements Transport {
    private readonly listeners = new Set<(event: MessageEvent) => void>()
    postMessage = vi.fn<(request: { id: string; method: string; params: { text: string } }) => void>()

    /** 注册用于回传受控结果的客户端监听器. */
    addEventListener(_type: "message", listener: (event: MessageEvent) => void) {
        this.listeners.add(listener)
    }

    /** 客户端销毁时移除对应的监听器. */
    removeEventListener(_type: "message", listener: (event: MessageEvent) => void) {
        this.listeners.delete(listener)
    }

    /** 向第 index 个请求发送完整的成功或错误信封. */
    reply(index: number, payload: object) {
        const { id } = this.postMessage.mock.calls[index]![0]
        const event = new MessageEvent("message", { data: { protocolVersion: 1, id, ...payload } })
        for (const listener of this.listeners) listener(event)
    }
}

it("切换语言时保留草稿, 迟到响应只更新原编辑器, 重复快捷键不重复提交", async () => {
    const transport = new FormatTransport()
    const bridge = markRaw(new BridgeClient(transport))
    const wrapper = mount(FormatPanel, { props: { bridge } })
    try {
        const [dax, m, tmdl] = wrapper.findAllComponents(CodeEditor)
        dax!.vm.$emit("update:modelValue", "SUM(T[A])")
        await flushPromises()
        const format = actionButton(wrapper, "格式化")
        const icon = format.get(".ui-icon").element
        await format.trigger("click")
        dax!.vm.$emit("submit")
        expect(format.attributes("disabled")).toBeDefined()
        expect(format.classes()).not.toContain("is-loading")
        expect(format.classes()).toContain("operation-lock")
        expect(format.get(".ui-icon").element).toBe(icon)
        expect(wrapper.get(".format-card").attributes("aria-busy")).toBe("true")
        expect(dax!.props("readonly")).toBe(true)
        await wrapper.get("#tab-m").trigger("click")
        expect(wrapper.get(".format-card").attributes("aria-busy")).toBe("false")
        m!.vm.$emit("update:modelValue", "let A=1 in A")
        await flushPromises()
        await actionButton(wrapper, "格式化").trigger("click")
        expect(transport.postMessage.mock.calls.map(([request]) => [request.method, request.params.text])).toEqual([
            ["format_dax", "SUM(T[A])"],
            ["format_m", "let A=1 in A"],
        ])
        transport.reply(1, { error: { code: "M_FORMAT_INVALID", message: "M 源码残缺或包含暂不支持的结构, 原内容已保留" } })
        transport.reply(0, { result: { language: "dax", text: "SUM ( T[A] )", executed: false } })
        await flushPromises()
        expect(m!.props("modelValue")).toBe("let A=1 in A")
        expect(dax!.props("modelValue")).toBe("SUM ( T[A] )")
        expect(dax!.props("readonly")).toBe(false)
        expect(m!.props("readonly")).toBe(false)
        expect(format.attributes("disabled")).toBeUndefined()
        expect(format.classes()).not.toContain("operation-lock")
        expect(showMessage).toHaveBeenCalledWith(expect.stringContaining("Power Query (M)"), "error")
        await wrapper.get("#tab-tmdl").trigger("click")
        tmdl!.vm.$emit("update:modelValue", "table Example")
        await flushPromises()
        tmdl!.vm.$emit("submit")
        expect(transport.postMessage.mock.lastCall?.[0].method).toBe("format_tmdl")
        transport.reply(2, { result: { language: "m", text: "wrong", executed: false } })
        await flushPromises()
        expect(tmdl!.props("modelValue")).toBe("table Example")
        await wrapper.get("#tab-dax").trigger("click")
        dax!.vm.$emit("submit")
        transport.reply(3, { result: { language: "dax", text: "SUM ( T[A] )", executed: false } })
        await flushPromises()
        expect(showMessage).toHaveBeenLastCalledWith("DAX 已符合当前格式", "success")
    } finally {
        wrapper.unmount()
        bridge.dispose()
    }
})

it("空白和超长粘贴均保留原文, 不能使用按钮或快捷键绕过限制", async () => {
    const transport = new FormatTransport()
    const bridge = markRaw(new BridgeClient(transport))
    const wrapper = mount(FormatPanel, { props: { bridge } })
    try {
        const editor = wrapper.getComponent(CodeEditor)
        expect(actionButton(wrapper, "格式化").attributes("disabled")).toBeDefined()
        expect(actionButton(wrapper, "格式化").classes()).not.toContain("operation-lock")
        editor.vm.$emit("update:modelValue", "   ")
        await flushPromises()
        editor.vm.$emit("submit")
        editor.vm.$emit("update:modelValue", "a".repeat(16001))
        await flushPromises()
        editor.vm.$emit("submit")
        expect(wrapper.get(".format-validation").text()).toContain("16000")
        expect(editor.props("modelValue")).toHaveLength(16001)
        expect(transport.postMessage).not.toHaveBeenCalled()
        editor.vm.$emit("update:modelValue", "a".repeat(16000))
        await flushPromises()
        expect(actionButton(wrapper, "格式化").attributes("disabled")).toBeUndefined()
    } finally {
        wrapper.unmount()
        bridge.dispose()
    }
})

it("复制按钮常驻, 空白时禁用且无提示, 有内容时复制当前页签原文", async () => {
    const transport = new FormatTransport()
    const bridge = markRaw(new BridgeClient(transport))
    const wrapper = mount(FormatPanel, { props: { bridge } })
    const write = vi.spyOn(navigator.clipboard, "writeText").mockResolvedValue(undefined)
    const copy = () => actionButton(wrapper, "复制").trigger("click")
    try {
        vi.mocked(showMessage).mockClear()
        expect(actionButton(wrapper, "复制").attributes("disabled")).toBeDefined()
        await copy()
        expect(showMessage).not.toHaveBeenCalled()
        expect(write).not.toHaveBeenCalled()
        await wrapper.get("#tab-m").trigger("click")
        const editor = wrapper.findAllComponents(CodeEditor)[1]!
        const source = "  let\n\tx=1 in x  "
        const text = "let\n  x = 1\nin\n  x"
        editor.vm.$emit("update:modelValue", source)
        await flushPromises()
        expect(actionButton(wrapper, "复制").attributes("disabled")).toBeUndefined()
        await copy()
        expect(write).toHaveBeenLastCalledWith(source)
        expect(transport.postMessage).not.toHaveBeenCalled()
        editor.vm.$emit("submit")
        transport.reply(0, { result: { language: "m", text, executed: false } })
        await flushPromises()
        write.mockRejectedValueOnce(new Error("Clipboard unavailable"))
        await copy()
        await flushPromises()
        expect(showMessage).toHaveBeenCalledWith(expect.stringContaining("剪贴板"), "error")
        await copy()
        expect(write).toHaveBeenLastCalledWith(text)
        editor.vm.$emit("update:modelValue", "let")
        await flushPromises()
        await copy()
        expect(write).toHaveBeenLastCalledWith("let")
        await wrapper.get("#tab-dax").trigger("click")
        wrapper.getComponent(CodeEditor).vm.$emit("update:modelValue", " \t\n ")
        await flushPromises()
        write.mockClear()
        vi.mocked(showMessage).mockClear()
        expect(actionButton(wrapper, "复制").attributes("disabled")).toBeDefined()
        await copy()
        expect(showMessage).not.toHaveBeenCalled()
        expect(write).not.toHaveBeenCalled()
        await wrapper.get("#tab-m").trigger("click")
        editor.vm.$emit("submit")
        transport.reply(1, { error: { code: "M_FORMAT_INVALID", message: "Invalid M" } })
        await flushPromises()
        await copy()
        expect(write).toHaveBeenLastCalledWith("let")
    } finally {
        write.mockRestore()
        wrapper.unmount()
        bridge.dispose()
    }
})
