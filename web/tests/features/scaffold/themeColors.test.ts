/**
 * FilePath    : pbi-utils\web\tests\features\scaffold\themeColors.test.ts
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 验证主题预览、草稿合并、色盘和迟到结果隔离.
 */
import { afterEach, expect, it, vi } from "vitest"
import { markRaw, reactive } from "vue"
import { DOMWrapper, flushPromises, mount } from "@vue/test-utils"
import { ElColorPicker, ElSelect } from "element-plus"
import { BridgeError, type BridgeClient } from "@/bridge/client"
import type { Methods } from "@/bridge/methods"
import { setLocale } from "@/i18n"
import MeasuresEditor from "@/features/scaffold/MeasuresEditor.vue"
import ThemeColorsDialog from "@/features/scaffold/ThemeColorsDialog.vue"
import { mockThemeColors } from "@/features/scaffold/mockThemeColors"
import type { TemplateMeasureDefinition } from "@/features/scaffold/contracts"

type Theme = Methods["configuration.themeColors"]
const target = { kind: "model" as const, targetId: "target", baselineId: "baseline" }
const mounted: { unmount(): void }[] = []
afterEach(() => {
    mounted.splice(0).forEach((item) => item.unmount())
    setLocale("zh-cn")
})
/** 通过真实添加按钮打开预览, 仅替换桥接应答并保留调用证据. */
async function start(
    initial: TemplateMeasureDefinition[] = [],
    context?: typeof target,
    read: (params: Theme["params"]) => Promise<Theme["result"]> = async (params) => mockThemeColors(params),
) {
    const rows = reactive(initial)
    const request = vi.fn((method: string, params: Theme["params"]) => ({
        id: "preview",
        promise: method === "request.cancel" ? Promise.resolve({ accepted: true }) : read(params),
    }))
    const wrapper = mount(MeasuresEditor, {
        attachTo: document.body,
        props: { modelValue: rows, disabled: false, context, bridge: markRaw({ request } as unknown as BridgeClient) },
    })
    mounted.push(wrapper)
    const add = wrapper.findAll(".measure-add button")[1]!
    await add.trigger("click")
    await flushPromises()
    return { wrapper, rows, request, add, dialog: new DOMWrapper(document.body.querySelector(".el-dialog")!) }
}
it("新建确认后整批追加, 色盘只更新文本值并随类型、锁和手工改色同步", async () => {
    const { wrapper, rows, request, dialog } = await start()
    expect(request).toHaveBeenCalledWith("configuration.themeColors", { kind: "defaults", namingLanguage: "zh" })
    expect(rows).toEqual([])
    expect(dialog.findAll("li")).toHaveLength(15)
    await dialog.get(".el-dialog__footer .el-button--primary").trigger("click")
    expect(rows).toHaveLength(15)
    expect(rows[0]).toMatchObject({ name: "颜色.1", displayFolder: "主题", value: "#1E2F56" })
    expect(wrapper.findAllComponents(ElColorPicker)).toHaveLength(15)
    const picker = wrapper.getComponent(ElColorPicker)
    picker.vm.$emit("update:modelValue", "#abcdef")
    expect(rows[0]!.value).toBe("#ABCDEF")
    await wrapper.setProps({ disabled: true })
    picker.vm.$emit("update:modelValue", "#111111")
    expect(rows[0]!.value).toBe("#ABCDEF")
    rows[0]!.isExpression = true
    rows[1]!.value = "普通文本"
    await flushPromises()
    expect(wrapper.findAllComponents(ElColorPicker)).toHaveLength(13)
    expect(request).toHaveBeenCalledTimes(1)
})
it("当前模型传精确目标, 英文明确同名更新并保留目录、开关及其他行", async () => {
    setLocale("en-us")
    const item = { ...mockThemeColors({ kind: "defaults" }).measures[0]!, value: "1+2", isExpression: true, enabled: false, displayFolder: "keep" }
    const { rows, request, dialog, add } = await start([item, { ...item, name: "other" }], target)
    expect(add.text()).toBe("Add theme colors")
    expect(request).toHaveBeenCalledWith("configuration.themeColors", { ...target, namingLanguage: "zh" })
    expect(dialog.text()).toContain("Fluent2-CY26SU11")
    expect(dialog.text()).toContain("Add and update matches")
    expect(rows[0]!.value).toBe("1+2")
    await dialog.get(".el-dialog__footer .el-button--primary").trigger("click")
    expect(rows).toHaveLength(16)
    expect(rows[0]).toMatchObject({ value: "#118DFF", isExpression: false, enabled: false, displayFolder: "keep" })
    expect(rows[1]!.value).toBe("1+2")
})
it("报表不可用时不静默添加, 导出文件只传文本, 切换基础主题重新预览, 取消保留原草稿", async () => {
    const { wrapper, rows, request, dialog } = await start([], target, async (params) => {
        if (params.kind === "model") throw new BridgeError("THEME_UNAVAILABLE", "")
        return mockThemeColors(params)
    })
    expect(dialog.text()).toContain("无法读取当前报表主题")
    expect(dialog.get(".el-dialog__footer .el-button--primary").attributes("disabled")).toBeDefined()
    const json = '{"dataColors":["#abc"]}'
    const input = dialog.get('input[type="file"]')
    Object.defineProperty(input.element, "files", {
        value: [{ name: "theme.json", size: json.length, arrayBuffer: async () => new TextEncoder().encode(json).buffer }],
    })
    await input.trigger("change")
    await flushPromises()
    expect(request).toHaveBeenLastCalledWith("configuration.themeColors", { kind: "json", namingLanguage: "zh", json })
    expect(dialog.text()).toContain("#AABBCC")
    const first = dialog.get(".theme-preview li").element
    expect(dialog.findAll(".theme-flags small")).toHaveLength(14)
    await dialog.get(".theme-naming .el-switch").trigger("click")
    expect(dialog.text()).toContain("Color.Good")
    expect(dialog.findAll(".theme-flags small")).toHaveLength(14)
    expect(dialog.get(".theme-preview li").element).toBe(first)
    await dialog.get(".theme-naming .el-switch").trigger("click")
    const select = wrapper.getComponent(ThemeColorsDialog).getComponent(ElSelect)
    select.vm.$emit("update:modelValue", "classic2018")
    select.vm.$emit("change", "classic2018")
    await flushPromises()
    expect(request).toHaveBeenLastCalledWith("configuration.themeColors", { kind: "json", namingLanguage: "zh", json, baseTheme: "classic2018" })
    expect(dialog.text()).toContain("#374649")
    await dialog.get(".theme-naming .el-switch").trigger("click")
    await flushPromises()
    expect(request).toHaveBeenCalledTimes(3)
    expect(dialog.get(".theme-preview li").element).toBe(first)
    expect(dialog.text()).toContain("Color.Good")
    expect(dialog.text()).toContain("#374649")
    await dialog.get(".el-dialog__footer button").trigger("click")
    expect(rows).toEqual([])
})
it("切换模型时取消预览并丢弃迟到结果", async () => {
    let resolve!: (value: Theme["result"]) => void
    const pending = new Promise<Theme["result"]>((done) => {
        resolve = done
    })
    const { wrapper, rows, request } = await start([], target, () => pending)
    await wrapper.setProps({ context: { ...target, baselineId: "new" } })
    resolve(mockThemeColors({ kind: "defaults" }))
    await flushPromises()
    expect(request).toHaveBeenCalledWith("request.cancel", { requestId: "preview" })
    expect(wrapper.emitted("dialog")?.at(-1)).toEqual([false])
    expect(rows).toEqual([])
})
it.each([false, true])("同名合并保留首行设置、无关行和不同用途的同色项, 确认=%s", async (confirm) => {
    const row = mockThemeColors({ kind: "defaults" }).measures[0]!
    const initial = [
        { ...row, value: "old", displayFolder: "keep" },
        { ...row, name: "other" },
        { ...row, displayFolder: "remove" },
        { ...row, name: "other" },
    ]
    const { dialog, rows } = await start(structuredClone(initial))
    expect(dialog.text()).toContain("删除其余 1 行草稿")
    expect(dialog.text()).toContain("合并 2 行")
    expect(dialog.text()).toContain("确认合并并更新")
    expect(rows).toEqual(initial)
    await dialog.findAll(".el-dialog__footer button")[confirm ? 1 : 0]!.trigger("click")
    if (!confirm) {
        expect(rows).toEqual(initial)
        return
    }
    expect(rows).toHaveLength(17)
    expect(rows[0]).toMatchObject({ name: "颜色.1", value: "#1E2F56", displayFolder: "keep" })
    expect(rows.filter((x) => x.name === "other")).toHaveLength(2)
    expect(rows.filter((x) => x.value === "#DDEEFF").map((x) => x.name)).toEqual(["颜色.最小值", "颜色.空值"])
})
it("去重后计算容量, 恰好 128 项可合并, 多一项则禁止整批写入", async () => {
    const row = mockThemeColors({ kind: "defaults" }).measures[0]!
    const measures = reactive([...Array.from({ length: 114 }, (_, i) => ({ ...row, name: String(i) })), { ...row }, { ...row }])
    const bridge = markRaw({ request: () => ({ id: "preview", promise: Promise.resolve(mockThemeColors({ kind: "defaults" })) }) } as unknown as BridgeClient)
    const wrapper = mount(ThemeColorsDialog, { attachTo: document.body, props: { modelValue: false, measures, bridge, disabled: false } })
    mounted.push(wrapper)
    await wrapper.setProps({ modelValue: true })
    await flushPromises()
    const dialog = new DOMWrapper(document.body.querySelector(".el-dialog")!)
    const apply = dialog.get(".el-dialog__footer .el-button--primary")
    expect(apply.attributes("disabled")).toBeDefined()
    measures.shift()
    await flushPromises()
    expect(apply.attributes("disabled")).toBeUndefined()
    await apply.trigger("click")
    expect(measures).toHaveLength(128)
})
it("命名独立于界面语言, 在途切换后使用同一次回复的英文名称并重新匹配", async () => {
    let resolve!: (value: Theme["result"]) => void
    const pending = new Promise<Theme["result"]>((done) => {
        resolve = done
    })
    const row = { ...mockThemeColors({ kind: "defaults" }).measures[0]!, name: "color.good", value: "old" }
    const { dialog, rows, request } = await start([row], target, (params) =>
        params.namingLanguage === "zh" ? pending : Promise.resolve(mockThemeColors(params)),
    )
    const toggle = dialog.get('.theme-naming [role="switch"]')
    expect(toggle.attributes("aria-checked")).toBe("false")
    await dialog.get(".theme-naming .el-switch").trigger("click")
    resolve(mockThemeColors(target))
    await flushPromises()
    expect(request).toHaveBeenCalledTimes(1)
    expect(request).toHaveBeenLastCalledWith("configuration.themeColors", { ...target, namingLanguage: "zh" })
    expect(toggle.attributes("aria-checked")).toBe("true")
    expect(dialog.text()).toContain("Theme")
    expect(dialog.text()).toContain("Color.Good")
    expect(dialog.text()).toContain("更新 1 个同名项")
    expect(dialog.text()).not.toContain("颜色.较好")
    await dialog.get(".el-dialog__footer .el-button--primary").trigger("click")
    expect(rows).toHaveLength(15)
    expect(rows[0]).toMatchObject({ name: "color.good", value: "#9FD89F" })
    expect(rows[1]).toMatchObject({ name: "Color.1", displayFolder: "Theme" })
})
it("PBIX 返回默认色时按实际来源显示, 不标为报表配色", async () => {
    const { dialog } = await start([], target, async () => mockThemeColors({ kind: "defaults" }))
    expect(dialog.text()).toContain("默认主题颜色")
    expect(dialog.text()).not.toContain("当前报表主题")
    expect(dialog.text()).toContain("#1E2F56")
})
it("重复读取保留原色板与节点, 在途禁止应用, 失败清除旧值, 成功后关闭动画保留提交前预览", async () => {
    let fail!: (error: Error) => void
    const pending = new Promise<Theme["result"]>((_, reject) => {
        fail = reject
    })
    let calls = 0
    const { dialog, rows } = await start([], target, async (params) => (++calls === 3 ? pending : mockThemeColors(params)))
    const first = dialog.get(".theme-preview li").element
    const report = dialog.findAll(".theme-actions button")[0]!
    const defaults = dialog.findAll(".theme-actions button")[2]!
    const apply = dialog.get(".theme-apply")
    await report.trigger("click")
    await flushPromises()
    expect(dialog.get(".theme-preview li").element).toBe(first)
    await defaults.trigger("click")
    expect(dialog.get(".theme-preview li").element).toBe(first)
    expect(apply.attributes("disabled")).toBeDefined()
    fail(new BridgeError("THEME_UNAVAILABLE", ""))
    await flushPromises()
    expect(dialog.find(".theme-preview li").exists()).toBe(false)
    expect(apply.attributes("disabled")).toBeDefined()
    expect(rows).toHaveLength(0)
    await defaults.trigger("click")
    await flushPromises()
    expect(apply.attributes("disabled")).toBeUndefined()
    const before = dialog.get(".theme-preview li").element
    await apply.trigger("click")
    expect(rows).toHaveLength(15)
    expect(dialog.get(".theme-preview li").element).toBe(before)
    expect(dialog.text()).not.toContain("更新 15 个同名项")
})
