/**
 * FilePath    : pbi-utils\web\tests\app\PrototypeAdjustment.test.ts
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 验证搜索二级定位、已移除功能不可检索及实例切换.
 */
import { expect, it, vi } from "vitest"
import { mount, flushPromises, DOMWrapper } from "@vue/test-utils"
import { markRaw } from "vue"
import SearchDialog from "@/app/SearchDialog.vue"
import PowerBiPanel from "@/app/PowerBiPanel.vue"
import { BridgeClient } from "@/bridge/client"
import { MockTransport } from "@/bridge/mock"

it("搜索描述命中二级目标, 无匹配时显示空态", async () => {
    const wrapper = mount(SearchDialog, { props: { disabled: false }, attachTo: document.body })
    const popup = new DOMWrapper(document.body)
    window.dispatchEvent(new KeyboardEvent("keydown", { key: "/", bubbles: true }))
    await flushPromises()
    expect(popup.get('[role="dialog"]').isVisible()).toBe(true)
    vi.useFakeTimers({ toFake: ["setTimeout", "clearTimeout"] })
    const input = () => popup.get('[role="dialog"] input')
    /** 由搜索框应用防抖后的查询, 再检查当前结果. */
    async function search(query: string) {
        await input().setValue(query)
        await vi.advanceTimersByTimeAsync(250)
    }
    try {
        await search("UDF")
        expect(popup.findAll(".search-results button")).toHaveLength(2)
        await input().trigger("keydown", { key: "/" })
        expect((input().element as HTMLInputElement).value).toBe("UDF")
        await popup.get(".search-results button").trigger("click")
        expect(wrapper.emitted("select")?.[0]).toEqual(["udf", ""])
        expect(popup.get('[role="dialog"]').isVisible()).toBe(false)
        await wrapper.get(".nav-search").trigger("click")
        await search("UDF")
        await popup.findAll(".search-results button")[1]!.trigger("click")
        expect(wrapper.emitted("select")?.at(-1)).toEqual(["model", "udf"])
        await wrapper.get(".nav-search").trigger("click")
        await search("页面编辑")
        expect(popup.findAll(".search-results button")).toHaveLength(0)
        await input().setValue("RLS")
        await input().trigger("keydown", { key: "Enter" })
        expect(wrapper.emitted("select")?.at(-1)).toEqual(["model", "tables"])
        await wrapper.get(".nav-search").trigger("click")
        await search("关于")
        expect(popup.findAll(".search-results button")).toHaveLength(0)
        await search("运行环境")
        expect(popup.findAll(".search-results button")).toHaveLength(1)
        await popup.get(".search-results button").trigger("click")
        expect(wrapper.emitted("select")?.at(-1)).toEqual(["system", "environment"])
        await wrapper.get(".nav-search").trigger("click")
        await search("本地数据")
        expect(popup.findAll(".search-results button")).toHaveLength(1)
        await popup.get(".search-results button").trigger("click")
        expect(wrapper.emitted("select")?.at(-1)).toEqual(["system", "data"])
        await wrapper.get(".nav-search").trigger("click")
        await search("not-found")
        expect(popup.text()).toContain("没有匹配结果")
    } finally {
        vi.useRealTimers()
        wrapper.unmount()
    }
})

it("实例选择绑定已发现的 PID 与身份, 不允许网页指定连接地址", async () => {
    const bridge = markRaw(new BridgeClient(new MockTransport()))
    const request = vi.spyOn(bridge, "request")
    const wrapper = mount(PowerBiPanel, { props: { bridge } })
    await flushPromises()
    await wrapper
        .findAll("button")
        .find((b) => b.text() === "连接此实例")!
        .trigger("click")
    await flushPromises()
    expect(request).toHaveBeenCalledWith("project.connectLocal", { processId: "1000", instanceId: "mock-desktop-instance-1000" })
    expect(wrapper.emitted("connected")).toHaveLength(1)
    wrapper.unmount()
    bridge.dispose()
})
