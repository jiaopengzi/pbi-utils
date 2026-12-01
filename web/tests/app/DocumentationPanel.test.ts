/**
 * FilePath    : pbi-utils\web\tests\app\DocumentationPanel.test.ts
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 从侧栏读取随包文档, 验证四个视图、迟到回包、页脚信息、外链及导出.
 */
import { flushPromises, mount } from "@vue/test-utils"
import { afterEach, expect, it, vi } from "vitest"
import App from "@/app/App.vue"
import { MockTransport } from "@/bridge/mock"
import type { Transport } from "@/bridge/client"
import { setLocale } from "@/i18n"
import { showMessage } from "@/ui/message"

vi.mock("@/ui/message", () => ({ showMessage: vi.fn() }))
afterEach(() => {
    setLocale("zh-cn")
    vi.unstubAllGlobals()
    vi.clearAllMocks()
})

const row = {
    name: "#table",
    category: "表函数",
    summary: "创建表。",
    chineseUrl: "https://learn.microsoft.com/zh-cn/powerquery-m/sharptable?WT.mc_id=example",
    englishUrl: "https://learn.microsoft.com/en-us/powerquery-m/sharptable?WT.mc_id=example",
    guideUrl: null,
}
const catalog = {
    version: "2026-12-01T04:41:19.5568630+00:00",
    attribution: "随包文档测试来源",
    total: 1,
    groups: [{ key: "#", label: "#", count: 1 }],
    rows: [row],
}
const englishAttribution = "Bundled catalog test attribution"

/** 使用实际 App、桥接客户端与预览宿主, 只控制文档读写的权威回执及发送顺序. */
async function openDocs() {
    const mock = new MockTransport(false, false)
    const calls: { id: string; method: string; params: Record<string, unknown> }[] = []
    let listener!: (event: MessageEvent) => void
    const transport: Transport = {
        addEventListener(type, handler) {
            listener = handler
            mock.addEventListener(type, handler)
        },
        removeEventListener(type, handler) {
            mock.removeEventListener(type, handler)
        },
        postMessage(value) {
            const item = value as (typeof calls)[number]
            if (item.method.startsWith("documentation.") || item.method === "request.cancel") calls.push(item)
            else mock.postMessage(value) // oxlint-disable-line unicorn/require-post-message-target-origin -- 模拟 WebView2 单参数接口.
        },
    }
    vi.stubGlobal("chrome", { webview: transport })
    const app = mount(App)
    await flushPromises()
    const nav = app.get('nav button[aria-label="文档"]')
    await nav.trigger("click")
    await flushPromises()
    const emit = (data: object) => listener(new MessageEvent("message", { data: { protocolVersion: 1, ...data } }))
    const reply = (id: string, data: object) => emit({ id, ...data })
    const last = () => calls.at(-1)!
    return { app, calls, emit, reply, last }
}

it("无模型时读取随包目录与页脚, 并支持分页、双语外链和四个标签", async () => {
    const { app, calls, reply, last } = await openDocs()
    try {
        expect(calls.map((x) => x.method)).toEqual(["documentation.query"])
        expect(last().params).toMatchObject({ language: "dax", view: "category", locale: "zh-cn", limit: 40, offset: 0 })
        expect(app.findAll("[role=tab]").map((tab) => tab.text())).toEqual(["DAX 分类", "DAX.A–Z", "M 分类", "M.A–Z"])
        expect(app.findAll(".documentation-toolbar button").map((button) => button.text())).toEqual(["导出 HTML"])
        const stale = last().id
        await app.get("#tab-m-alpha").trigger("click")
        await flushPromises()
        expect(last().params).toMatchObject({ language: "m", view: "alpha" })
        reply(last().id, { result: { ...catalog, total: 41 } })
        reply(stale, { result: { ...catalog, version: "2025-01-01T00:00:00Z", attribution: "STALE", rows: [{ ...row, name: "STALE" }] } })
        await flushPromises()
        const instant = new Date(catalog.version)
        const local = new Date(instant.getTime() - instant.getTimezoneOffset() * 60_000).toISOString().slice(0, 19).replace("T", " ")
        expect(app.get(".documentation-source time").text()).toBe(`更新时间 ${local}`)
        expect(app.get(".documentation-source time").attributes("datetime")).toBe(catalog.version)
        expect(app.get(".documentation-source span").text()).toBe(catalog.attribution)
        expect(app.text()).toContain("41 个函数")
        expect(app.text()).not.toContain("STALE")
        const links = app.findAll("tbody a")
        expect(links.map((link) => [link.attributes("href"), link.attributes("target")])).toEqual([
            [row.chineseUrl, "_blank"],
            [row.englishUrl, "_blank"],
        ])
        await app.get("button.btn-next").trigger("click")
        await flushPromises()
        expect(last().params.offset).toBe(40)
        reply(last().id, { result: { ...catalog, total: 41 } })
        await flushPromises()
        const hashGroup = app.findAll(".documentation-groups button").find((b) => b.text().startsWith("#"))!
        await hashGroup.trigger("click")
        expect(last().params).toMatchObject({ group: "#", offset: 0 })
        await app.get(".documentation-reader input").setValue("table")
        await vi.waitFor(() => expect(last().params.search).toBe("table"))
        reply(last().id, { result: catalog })
        await flushPromises()
        expect(app.get("tbody code").text()).toBe("#table")
        expect(app.get("tbody code mark").text()).toBe("table")
        await app.get("#tab-m-category").trigger("click")
        await flushPromises()
        expect(last().params).toMatchObject({ language: "m", view: "category", search: "table", offset: 0 })
        expect(last().params.group).toBeUndefined()
        setLocale("en-us")
        await flushPromises()
        expect(last().params).toMatchObject({ locale: "en-us", search: "table" })
        expect(app.get(".documentation-source").text()).not.toContain(catalog.attribution)
        reply(last().id, { result: { ...catalog, attribution: englishAttribution, total: 0, rows: [], groups: [] } })
        await flushPromises()
        expect(app.get(".documentation-reader input").attributes("placeholder")).toContain("Search")
        expect(app.get(".documentation-source time").text()).toBe(`Updated ${local}`)
        expect(app.get(".documentation-source span").text()).toBe(englishAttribution)
        expect(
            app
                .findAll(".documentation-toolbar button")
                .filter((button) => button.text())
                .map((button) => button.text()),
        ).toEqual(["Export HTML"])
        expect(app.text()).toContain("No matching functions")
    } finally {
        app.unmount()
    }
})

it("英文界面显示随包目录读取和导出失败的具体原因, 重试沿用原筛选", async () => {
    const { app, reply, last } = await openDocs()
    try {
        setLocale("en-us")
        await flushPromises()
        reply(last().id, { error: { code: "DOCUMENTATION_INVALID", message: "随包文档目录格式或内容无效" } })
        await flushPromises()
        expect(showMessage).toHaveBeenCalledWith("The bundled documentation catalog has an invalid format or invalid content.", "error")
        const button = (label: string) => app.findAll(".documentation-reader button").find((item) => item.text() === label)!
        await button("Retry").trigger("click")
        expect(last().params).toMatchObject({ locale: "en-us", language: "dax" })
        reply(last().id, { result: { ...catalog, attribution: englishAttribution } })
        await flushPromises()
        await button("Export HTML").trigger("click")
        reply(last().id, { error: { code: "DOCUMENTATION_RECOVERY_REQUIRED", message: "输出文件在恢复期间发生变化, 已保留暂存和原件" } })
        await flushPromises()
        expect(showMessage).toHaveBeenCalledWith("The output files changed during recovery. The staged files and originals have been kept.", "error")
    } finally {
        app.unmount()
    }
})

it("导出委托宿主选择目标, 取消等待原回执且开始写入后不可取消", async () => {
    const { app, calls, emit, reply, last } = await openDocs()
    try {
        reply(last().id, { result: catalog })
        await flushPromises()
        const action = (text: string) => app.findAll(".documentation-reader button").find((b) => b.text() === text)!
        await action("导出 HTML").trigger("click")
        const firstExport = last()
        expect(firstExport).toMatchObject({ method: "documentation.export", params: {} })
        await flushPromises()
        expect(document.querySelector(".operation-message")?.textContent).toContain("正在导出四份 HTML 文档")
        ;(document.querySelector(".operation-message button") as HTMLButtonElement).click()
        await flushPromises()
        expect(last()).toMatchObject({ method: "request.cancel", params: { requestId: firstExport.id } })
        reply(last().id, { result: { accepted: true } })
        await flushPromises()
        expect(action("导出 HTML").attributes("disabled")).toBeDefined()
        reply(firstExport.id, { error: { code: "CANCELLED", message: "取消" } })
        await flushPromises()
        expect(app.text()).toContain(row.summary)
        expect(showMessage).not.toHaveBeenCalledWith(expect.anything(), "success")
        await action("导出 HTML").trigger("click")
        expect(last()).toMatchObject({ method: "documentation.export", params: {} })
        emit({ requestPhase: { requestId: last().id, phase: "committing" } })
        await flushPromises()
        expect(document.querySelector(".operation-message")?.textContent).toContain("正在写入 HTML 文档")
        expect(document.querySelector(".operation-message button")).toBeNull()
        reply(last().id, { result: { version: catalog.version, files: ["dax-category.html", "dax-sort.html", "m-category.html", "m-sort.html"] } })
        await flushPromises()
        expect(showMessage).toHaveBeenCalledWith("已导出 4 份 HTML 文档", "success")
        expect(calls.map((call) => call.method)).toEqual(["documentation.query", "documentation.export", "request.cancel", "documentation.export"])
    } finally {
        app.unmount()
    }
})
