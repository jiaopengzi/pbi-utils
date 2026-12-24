/**
 * FilePath    : pbi-utils\web\tests\features\scaffold\UdfLocalExport.test.ts
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 验证本地函数导出预览、一次性覆盖确认、取消、锁和双语反馈.
 */
import { expect, it, vi } from "vitest"
import { DOMWrapper, flushPromises } from "@vue/test-utils"
import { ElSelect } from "element-plus"
import { MockTransport } from "@/bridge/mock"
import { setLocale } from "@/i18n"
import { action, button, ExportTransport, fixture, plan, preview } from "./udfLocalExportFixture"

it("未连接的侧栏可预览多个包和跨包依赖, 只显式提交一次摘要和覆盖选择, 模拟回执为中性消息", async () => {
    const { wrapper, request, feedback } = await fixture(new MockTransport(false, false), true)
    await wrapper.get(".udf-local-browser " + button).trigger("click")
    await flushPromises()
    const dialog = new DOMWrapper(document.querySelector<HTMLElement>(preview)!)
    expect(dialog.text()).toContain("C:\\Mock\\DaxLib")
    expect(dialog.findAll("h3").map((item) => item.text())).toEqual(["Acme.Color@1.0.0", "Acme.Text@1.0.0", "文件变更"])
    expect(dialog.findAll("dt").map((item) => item.text())).toEqual(expect.arrayContaining(["覆盖", "新建"]))
    expect(dialog.text()).toContain("首次默认选用最新稳定版。所需依赖按声明的版本自动补齐。可在下拉列表中指定版本。")
    expect(dialog.find("[data-test=udf-local-export-reset]").exists()).toBe(false)
    expect(dialog.find("[data-test=udf-local-export-edit]").exists()).toBe(false)
    expect(
        dialog
            .get('ol[aria-label="安装顺序"]')
            .findAll("li")
            .map((row) => row.text()),
    ).toEqual(["Acme.Text.Trim@1.1.0", "Acme.Color.Name@1.1.0"])
    expect(dialog.get("tbody td:last-child").text()).toBe("Acme.Text.Trim@1.1.0")
    expect(dialog.text()).not.toContain("2.0.0-beta")
    expect(wrapper.get(button).attributes("disabled")).toBeDefined()
    expect(action("confirm").text()).toBe("覆盖并导出")
    setLocale("en-us")
    await flushPromises()
    expect(dialog.get('ol[aria-label="Installation order"]').get("li").text()).toBe("Acme.Text.Trim@1.1.0")
    expect(dialog.text()).toContain("Dependencies are included automatically at their declared versions.")
    expect(dialog.get("thead").findAll("th")).toHaveLength(3)
    expect(action("confirm").text()).toBe("Overwrite and export")
    expect(request.mock.calls.map(([method, params]) => [method, params])).toEqual([["udf.localExportPreview", {}]])
    const confirm = action("confirm")
    confirm.element.click()
    confirm.element.click()
    await flushPromises()
    expect(request.mock.calls.filter(([method]) => method === "udf.localExport").map(([, params]) => params)).toEqual([
        { digest: expect.stringMatching(/^[a-f0-9]{64}$/u), allowOverwrite: true, allowRemoval: false },
    ])
    expect(feedback).toHaveBeenCalledWith(expect.stringContaining("Browser simulation"), "info")
    expect(wrapper.get(button).attributes("disabled")).toBeUndefined()
    expect(wrapper.emitted("update:modelValue")).toBeUndefined()
})

it("安装顺序保留宿主返回的外部包版本、包外本地函数版本与顺序, 不混用本地函数版本和包版本", async () => {
    const transport = new ExportTransport()
    const { wrapper } = await fixture(transport)
    await wrapper.get(button).trigger("click")
    const result = structuredClone(plan)
    result.packages[0]!.installationOrder.unshift(
        { source: "daxlib", packageId: "Dax.Tools", version: "3.0.0", functions: ["Tools.A", "Tools.B"] },
        { source: "custom", packageId: "Team.Library", version: "1.1.0-rc.2", functions: ["Team.C"] },
        { source: "daxlib", packageId: "Other.Library", version: "4.5.6", functions: [] },
        { source: "local", packageId: null, version: "1.3.2", functions: ["Shared.One"] },
    )
    await transport.reply(undefined, result)
    const dialog = new DOMWrapper(document.querySelector<HTMLElement>(preview)!)
    expect(
        dialog
            .get('ol[aria-label="安装顺序"]')
            .findAll("li")
            .map((row) => row.text()),
    ).toEqual(["Tools.A@3.0.0", "Tools.B@3.0.0", "Team.C@1.1.0-rc.2", "Other.Library@4.5.6", "Shared.One@1.3.2", "Acme.Text.Trim@1.1.0"])
    expect(action("confirm").element.disabled).toBe(false)
})

it("本地来源的隐藏搜索项仍按宿主清单导出, 预览锁交接无空隙, 新文件不授权覆盖", async () => {
    const transport = new ExportTransport()
    const { wrapper, feedback } = await fixture(transport)
    const picker = wrapper.getComponent(ElSelect)
    await picker.setValue("local")
    picker.vm.$emit("change", "local")
    await flushPromises()
    await wrapper.get(".udf-search input").setValue("missing")
    await vi.waitFor(() => expect(wrapper.findAll(".udf-library-card")).toHaveLength(0))
    const before = wrapper.emitted("busy")?.length ?? 0
    await wrapper.get(button).trigger("click")
    expect(transport.exports[0]).toMatchObject({ method: "udf.localExportPreview", params: {} })
    await wrapper.setProps({ disabled: true })
    await transport.reply()
    expect(document.querySelector(preview)!.textContent).toContain("Acme.Text.Trim")
    expect(action("confirm").text()).toBe("确认导出")
    await action("confirm").trigger("click")
    expect(wrapper.emitted("busy")?.slice(before)).toEqual([[true]])
    expect(transport.exports[1]!.params).toEqual({ digest: plan.digest, allowOverwrite: false, allowRemoval: false })
    await transport.reply()
    expect(wrapper.emitted("busy")?.slice(before)).toEqual([[true], [false]])
    expect(feedback).toHaveBeenCalledWith(expect.stringContaining(plan.directory), "success")
    expect(wrapper.emitted("update:modelValue")).toBeUndefined()
})

it("放弃确认和取消原生选择都不写入, 过期回执只有错误且下一次重新选择目录", async () => {
    setLocale("en-us")
    const transport = new ExportTransport()
    const { wrapper, feedback } = await fixture(transport)
    await wrapper.get(button).trigger("click")
    await transport.reply()
    await action("cancel").trigger("click")
    await flushPromises()
    expect(document.querySelector(preview)).toBeNull()
    await wrapper.get(button).trigger("click")
    await transport.reply({ code: "CANCELLED", message: "已取消选择目录" })
    expect(feedback).not.toHaveBeenCalled()
    expect(transport.exports.map((item) => item.method)).toEqual(["udf.localExportPreview", "udf.localExportPreview"])
    await wrapper.get(button).trigger("click")
    await transport.reply()
    await action("confirm").trigger("click")
    await transport.reply({ code: "UDF_EXPORT_CHANGED", message: "本地函数或目标文件已改变, 请重新预览" })
    expect(feedback).toHaveBeenCalledExactlyOnceWith("A local function or destination file has changed. Preview the export again.", "error")
    expect(document.querySelector(preview)).toBeNull()
    await wrapper.get(button).trigger("click")
    expect(transport.exports.at(-1)?.method).toBe("udf.localExportPreview")
    await wrapper.setProps({ active: false })
    await transport.reply()
    await wrapper.setProps({ active: true })
    expect(document.querySelector(preview)).toBeNull()
})

it("本地库为空时保持真实禁用状态", async () => {
    const transport = new ExportTransport()
    const { wrapper } = await fixture(transport, true, true)
    const trigger = wrapper.get(button)
    expect(trigger.attributes("disabled")).toBeDefined()
    await trigger.trigger("click")
    expect(transport.exports).toHaveLength(0)
})

it("目录选择超时后排空并丢弃迟到成功, 发布提交后不再超时取消或丢失终态", async () => {
    const transport = new ExportTransport()
    const { wrapper, feedback } = await fixture(transport)
    vi.useFakeTimers({ toFake: ["setTimeout", "clearTimeout"] })
    try {
        await wrapper.get(button).trigger("click")
        await vi.advanceTimersByTimeAsync(180000)
        expect(transport.cancelled).toEqual([{ requestId: transport.exports[0]!.id }])
        expect(wrapper.get(button).attributes("disabled")).toBeDefined()
        await transport.reply()
        expect(document.querySelector(preview)).toBeNull()
        expect(wrapper.get(button).attributes("disabled")).toBeUndefined()
        await wrapper.get(button).trigger("click")
        await transport.reply()
        await action("confirm").trigger("click")
        transport.committing()
        await vi.advanceTimersByTimeAsync(200000)
        expect(transport.cancelled).toHaveLength(1)
        expect(document.querySelector<HTMLButtonElement>(".operation-feedback__cancel")!.disabled).toBe(true)
        await transport.reply()
        expect(feedback).toHaveBeenCalledWith(expect.stringContaining(plan.directory), "success")
    } finally {
        vi.useRealTimers()
    }
})

it("连接无关的目录选择在卸载时取消, 迟到预览不打开弹窗也不提交", async () => {
    const transport = new ExportTransport()
    const { wrapper, feedback } = await fixture(transport)
    await wrapper.get(button).trigger("click")
    wrapper.unmount()
    expect(transport.cancelled).toEqual([{ requestId: transport.exports[0]!.id }])
    await transport.reply()
    expect(document.querySelector(preview)).toBeNull()
    expect(transport.exports).toHaveLength(1)
    expect(feedback).not.toHaveBeenCalled()
})
