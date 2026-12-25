/**
 * FilePath    : pbi-utils\web\tests\features\scaffold\TemplateQueries.test.ts
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 验证模板页固定查询选择、跨步骤保留、真实草稿提交和只读代码复制.
 */
import { afterEach, expect, it, vi } from "vitest"
import { flushPromises, mount } from "@vue/test-utils"
import { markRaw } from "vue"
import { BridgeClient } from "@/bridge/client"
import { MockTransport } from "@/bridge/mock"
import { setLocale } from "@/i18n"
import ScaffoldPanel from "@/features/scaffold/ScaffoldPanel.vue"
import TemplateQueries from "@/features/scaffold/TemplateQueries.vue"
import DwmqhyDateFields from "@/features/scaffold/DwmqhyDateFields.vue"
import DwmqhySettings from "@/features/scaffold/DwmqhySettings.vue"
import CodeEditor from "@/features/code/CodeEditor.vue"
import { mockTemplateQueries as templateQueries } from "@/features/scaffold/mockTemplateQueries"
import { ScaffoldMock } from "@/features/scaffold/scaffoldMock"
import * as messageUi from "@/ui/message"
import { auxiliaryTableIssue, validateScaffoldBase } from "@/features/scaffold/validation"
import { defaultDwmqhyMarkers, dwmqhyPreview } from "@/features/scaffold/auxiliaryTables"
import { dwmqhyDateTables, resolveDwmqhyDate } from "@/features/scaffold/dwmqhyDate"
import { scaffoldSession } from "@/features/scaffold/session"
import { parseCalculationGroupPrecedence, resolveCalculationGroupPrecedences } from "@/features/scaffold/calculationGroupPriorities"

const originalWriteText = navigator.clipboard.writeText
afterEach(() => {
    setLocale("zh-cn")
    vi.restoreAllMocks()
    expect(navigator.clipboard.writeText).toBe(originalWriteText)
})

it("辅助表的默认及编辑分组跨步骤、语言和重新挂载保留, 创建仅提交选中项的显式分组", async () => {
    const transport = new MockTransport()
    const send = vi.spyOn(transport, "postMessage")
    const bridge = markRaw(new BridgeClient(transport))
    let wrapper = mount(ScaffoldPanel, { props: { bridge } })
    try {
        await flushPromises()
        expect(wrapper.findAll("[data-template-query]").map((item) => item.attributes("data-template-query"))).toEqual([
            "Hour24",
            "MQHY",
            "RefreshTime",
            "TypeDetails",
            "Unit",
            "DWMQHY",
        ])
        expect(wrapper.findAll("[data-template-group] input").map((item) => (item.element as HTMLInputElement).value)).toEqual([
            "model",
            "model",
            "model",
            "config",
        ])
        await wrapper.get('[data-template-group="Hour24"] input').setValue("业务辅助")
        await wrapper.get('[data-template-group="MQHY"] input').setValue("保留但本次不提交")
        await wrapper.get('[data-template-group="RefreshTime"] input').setValue("刷新分组")
        await wrapper.get('[data-scaffold-field="dwmqhyPeriodMarker"] input').setValue("保留但未选标记")
        await wrapper.get('[data-template-query="Hour24"] input').setValue(true)
        await wrapper.get('[data-template-query="TypeDetails"] input').setValue(true)
        await wrapper.get('[data-template-query="RefreshTime"] input').setValue(true)
        await wrapper.get('[data-step="scaffold-measures"]').trigger("click")
        await wrapper.get('[data-step="scaffold-template"]').trigger("click")
        expect((wrapper.get('[data-template-query="Hour24"] input').element as HTMLInputElement).checked).toBe(true)
        expect((wrapper.get('[data-template-group="Hour24"] input').element as HTMLInputElement).value).toBe("业务辅助")
        setLocale("en-us")
        await flushPromises()
        expect((wrapper.get('[data-template-group="MQHY"] input').element as HTMLInputElement).value).toBe("保留但本次不提交")
        expect(wrapper.get<HTMLInputElement>('[data-scaffold-field="dwmqhyPeriodMarker"] input').element.value).toBe("保留但未选标记")
        expect(wrapper.findComponent(TemplateQueries).props("queries")).toEqual(templateQueries)
        expect((wrapper.get('[data-template-query="RefreshTime"] input').element as HTMLInputElement).checked).toBe(true)
        expect((wrapper.get('[data-template-group="RefreshTime"] input').element as HTMLInputElement).value).toBe("刷新分组")
        wrapper.unmount()
        wrapper = mount(ScaffoldPanel, { props: { bridge } })
        await flushPromises()
        expect((wrapper.get('[data-template-query="Hour24"] input').element as HTMLInputElement).checked).toBe(true)
        expect((wrapper.get('[data-template-group="Hour24"] input').element as HTMLInputElement).value).toBe("业务辅助")
        expect((wrapper.get('[data-template-group="MQHY"] input').element as HTMLInputElement).value).toBe("保留但本次不提交")
        expect((wrapper.get('[data-template-query="RefreshTime"] input').element as HTMLInputElement).checked).toBe(true)
        expect((wrapper.get('[data-template-group="RefreshTime"] input').element as HTMLInputElement).value).toBe("刷新分组")
        setLocale("zh-cn")
        await flushPromises()
        await wrapper
            .findAll("button")
            .find((item) => item.text() === "选择目录")!
            .trigger("click")
        await flushPromises()
        await wrapper
            .findAll("button")
            .find((item) => item.text() === "创建项目")!
            .trigger("click")
        await flushPromises()
        const updates = send.mock.calls.map(([value]) => value as { method: string; params: { section?: string; value?: unknown } })
        expect(updates.find((item) => item.method === "scaffold.updateDraft" && item.params.section === "templateQueries")?.params.value).toEqual([
            "Hour24",
            "RefreshTime",
            "TypeDetails",
        ])
        expect(updates.find((item) => item.method === "scaffold.updateDraft" && item.params.section === "templateQueryGroups")?.params.value).toEqual({
            Hour24: "业务辅助",
            TypeDetails: "config",
            RefreshTime: "刷新分组",
        })
        const base = updates.find((item) => item.method === "scaffold.updateDraft" && item.params.section === "base")?.params.value
        expect(base).not.toHaveProperty("unitMarker")
        expect(base).not.toHaveProperty("dwmqhyMarkers")
        expect(base).not.toHaveProperty("dwmqhyDate")
    } finally {
        wrapper.unmount()
        bridge.dispose()
    }
})

it("未选择也能预览并复制宿主原文, 切语言保持选择和代码", async () => {
    const writeText = vi.spyOn(navigator.clipboard, "writeText").mockResolvedValue(undefined)
    const transport = new MockTransport()
    const send = vi.spyOn(transport, "postMessage")
    const bridge = markRaw(new BridgeClient(transport))
    const wrapper = mount(ScaffoldPanel, { props: { bridge } })
    try {
        await flushPromises()
        const requestCount = send.mock.calls.length
        await Promise.all(templateQueries.map((query) => wrapper.get(`[data-template-copy="${query.id}"]`).trigger("click")))
        expect(writeText.mock.calls.map(([value]) => value)).toEqual(templateQueries.map((query) => query.expression))
        expect((wrapper.get('[data-template-query="Hour24"] input').element as HTMLInputElement).checked).toBe(false)
        setLocale("en-us")
        await flushPromises()
        expect(wrapper.text()).toContain("Helper tables")
        expect(wrapper.text()).toContain("Hour24")
        await wrapper.get("button[aria-expanded]").trigger("click")
        expect(wrapper.findComponent(CodeEditor).props("modelValue")).toBe(templateQueries[0]!.expression)
        expect(send.mock.calls).toHaveLength(requestCount)
    } finally {
        wrapper.unmount()
        bridge.dispose()
    }
})

it("临时操作锁阻止选择和复制, 解锁后原文与选择均保留", async () => {
    const writeText = vi.spyOn(navigator.clipboard, "writeText").mockResolvedValue(undefined)
    const wrapper = mount(TemplateQueries, { props: { queries: templateQueries, modelValue: ["MQHY"], groups: { Hour24: "独立分组" }, disabled: true } })
    try {
        expect(wrapper.findAll("input").every((item) => (item.element as HTMLInputElement).disabled)).toBe(true)
        expect((wrapper.get('[data-template-query="MQHY"] input').element as HTMLInputElement).checked).toBe(true)
        const groupInput = wrapper.get('[data-template-group="Hour24"] input')
        expect((groupInput.element as HTMLInputElement).value).toBe("独立分组")
        await groupInput.setValue("不得修改")
        expect(wrapper.emitted("update:groups")).toBeUndefined()
        await wrapper.get('[data-scaffold-field="unitMarker"] input').setValue("不得修改")
        expect(wrapper.emitted("update:unitMarker")).toBeUndefined()
        await wrapper.get('[data-scaffold-field="dwmqhyPeriodMarker"] input').setValue("不得修改")
        expect(wrapper.emitted("update:dwmqhyMarkers")).toBeUndefined()
        await wrapper.get('[data-template-copy="Hour24"]').trigger("click")
        expect(writeText).not.toHaveBeenCalled()
        expect(wrapper.findAllComponents(CodeEditor).every((editor) => editor.props("readonly") === true)).toBe(true)
        await wrapper.setProps({ disabled: false })
        await wrapper.get('[data-template-copy="Hour24"]').trigger("click")
        expect(writeText).toHaveBeenCalledExactlyOnceWith(templateQueries[0]!.expression)
        expect(wrapper.emitted("update:modelValue")).toBeUndefined()
    } finally {
        wrapper.unmount()
    }
})

it("Unit 标记只在选中时校验, 错误可定位, 新建冻结原始值并在预览复制中按字面匹配", async () => {
    const transport = new MockTransport()
    const send = vi.spyOn(transport, "postMessage")
    const bridge = markRaw(new BridgeClient(transport))
    const wrapper = mount(ScaffoldPanel, { props: { bridge }, attachTo: document.body })
    const writeText = vi.spyOn(navigator.clipboard, "writeText").mockResolvedValue(undefined)
    try {
        await flushPromises()
        await wrapper
            .findAll("button")
            .find((item) => item.text() === "选择目录")!
            .trigger("click")
        await flushPromises()
        const marker = wrapper.get('[data-scaffold-field="unitMarker"] input')
        const create = wrapper.findAll("button").find((item) => item.text() === "创建项目")!
        expect((marker.element as HTMLInputElement).value).toBe(".单位")
        await marker.setValue("")
        expect(create.attributes("disabled")).toBeUndefined()
        await wrapper.get('[data-template-query="Unit"] input').setValue(true)
        expect(create.attributes("disabled")).toBeDefined()
        expect(marker.attributes("aria-invalid")).toBe("true")
        expect(wrapper.get('[data-template-copy="Unit"]').attributes("disabled")).toBeDefined()
        await wrapper.get(".scaffold-create-hint").trigger("click")
        await flushPromises()
        expect(document.activeElement).toBe(marker.element)
        const value = ' ~$&*?"单位 '
        await marker.setValue(value)
        await wrapper.get('[data-template-query="Unit"] input').setValue(false)
        await wrapper.get('[data-step="scaffold-measures"]').trigger("click")
        await wrapper.get('[data-step="scaffold-template"]').trigger("click")
        setLocale("en-us")
        await flushPromises()
        expect(wrapper.get(`label[for="${marker.attributes("id")}"]`).text()).toBe("Measure name marker")
        expect((marker.element as HTMLInputElement).value).toBe(value)
        await wrapper.get('[data-template-query="Unit"] input').setValue(true)
        await wrapper.get('button[aria-label*="Unit"][aria-expanded]').trigger("click")
        const code = String(wrapper.getComponent(CodeEditor).props("modelValue"))
        expect(code.split('FIND ( " ~$&*?""单位 ", MeasureName, 1, 0 )')).toHaveLength(4)
        expect(code.split('SEARCH ( ".%", MeasureName, 1, 0 )')).toHaveLength(4)
        await wrapper.get('[data-template-copy="Unit"]').trigger("click")
        expect(writeText).toHaveBeenCalledExactlyOnceWith(code)
        await create.trigger("click")
        await flushPromises()
        const updates = send.mock.calls.map(([item]) => item as { method: string; params: { section?: string; value?: unknown } })
        expect(updates.find((item) => item.method === "scaffold.updateDraft" && item.params.section === "base")?.params.value).toHaveProperty(
            "unitMarker",
            value,
        )
    } finally {
        wrapper.unmount()
        bridge.dispose()
    }
})

it("DWMQHY 标记可跨步骤编辑, 已选错误定位到对应字段, 预览、复制和创建使用同一组标记", async () => {
    const transport = new MockTransport()
    const send = vi.spyOn(transport, "postMessage")
    const bridge = markRaw(new BridgeClient(transport))
    const wrapper = mount(ScaffoldPanel, { props: { bridge }, attachTo: document.body })
    const writeText = vi.spyOn(navigator.clipboard, "writeText").mockResolvedValue(undefined)
    try {
        await flushPromises()
        await wrapper
            .findAll("button")
            .find((item) => item.text() === "选择目录")!
            .trigger("click")
        await flushPromises()
        const period = () => wrapper.get<HTMLInputElement>('[data-scaffold-field="dwmqhyPeriodMarker"] input')
        const start = () => wrapper.get<HTMLInputElement>('[data-scaffold-field="dwmqhyStartDateMarker"] input')
        const end = () => wrapper.get<HTMLInputElement>('[data-scaffold-field="dwmqhyEndDateMarker"] input')
        const create = wrapper.findAll("button").find((item) => item.text() === "创建项目")!
        expect([period().element.value, start().element.value, end().element.value]).toEqual([".D", ".开始日期", ".结束日期"])
        const dateColumn = wrapper.getComponent(DwmqhyDateFields).getComponent({ name: "ElSelect" })
        expect(dateColumn.props("filterable")).toBe(true)
        expect(dateColumn.props("modelValue")).toBe(JSON.stringify(["Calendar", "Dates"]))
        expect(dateColumn.text()).toContain("Calendar[Dates]")
        await dateColumn.vm.$emit("update:modelValue", JSON.stringify(["Calendar", "C01_Dates"]))
        await wrapper.get('[data-template-query="DWMQHY"] input').setValue(true)
        const session = scaffoldSession(bridge, "zh-cn")
        const details = session.details.value!
        session.details.value = {
            ...details,
            tables: details.tables.map((table) => ({ ...table, columns: table.columns.filter(({ name }) => name !== "C01_Dates") })),
        }
        await flushPromises()
        expect(create.attributes("disabled")).toBeDefined()
        expect(dateColumn.props("modelValue")).toBe("")
        const dateInput = wrapper.get<HTMLInputElement>('[data-scaffold-field="dwmqhyDateColumn"] input')
        expect(dateInput.attributes("aria-invalid")).toBe("true")
        await wrapper.get(".scaffold-create-hint").trigger("click")
        await flushPromises()
        expect(document.activeElement).toBe(dateInput.element)
        session.details.value = details
        await flushPromises()
        expect(dateColumn.props("modelValue")).toBe(JSON.stringify(["Calendar", "C01_Dates"]))
        await wrapper.get('[data-template-query="DWMQHY"] input').setValue(false)
        await end().setValue("　")
        expect(create.attributes("disabled")).toBeUndefined()
        await wrapper.get('[data-template-query="DWMQHY"] input').setValue(true)
        expect(create.attributes("disabled")).toBeDefined()
        expect(end().attributes("aria-invalid")).toBe("true")
        expect(wrapper.get('[data-template-copy="DWMQHY"]').attributes("disabled")).toBeDefined()
        await wrapper.get(".scaffold-create-hint").trigger("click")
        await flushPromises()
        expect(document.activeElement).toBe(end().element)
        await start().setValue(".日期")
        await end().setValue(".日期结束")
        expect(period().attributes("aria-invalid")).toBeUndefined()
        for (const input of [start(), end()]) {
            expect(input.attributes("aria-invalid")).toBe("true")
            expect(document.getElementById(input.attributes("aria-describedby")!)?.textContent).toContain("互相包含")
        }
        expect(create.attributes("disabled")).toBeDefined()
        expect(wrapper.get('[data-template-copy="DWMQHY"]').attributes("disabled")).toBeDefined()
        await wrapper.get(".scaffold-create-hint").trigger("click")
        await flushPromises()
        expect(document.activeElement).toBe(start().element)
        await wrapper.get('[data-template-query="DWMQHY"] input').setValue(false)
        expect(start().attributes("aria-invalid")).toBeUndefined()
        expect(create.attributes("disabled")).toBeUndefined()
        await wrapper.get('[data-template-query="DWMQHY"] input').setValue(true)
        const markers = { period: ' ~$&*?"期间 ', startDate: ".结束日期", endDate: "Stop" }
        await period().setValue(markers.period)
        await start().setValue(markers.startDate)
        await end().setValue(markers.endDate)
        expect(end().attributes("aria-invalid")).toBeUndefined()
        expect(start().attributes("aria-invalid")).toBeUndefined()
        const precedence = wrapper.get<HTMLInputElement>('[data-calculation-precedence="DWMQHY"] input')
        expect(precedence.element.value).toBe("60")
        await precedence.setValue("-")
        expect(precedence.element.value).toBe("-")
        expect(precedence.attributes("aria-invalid")).toBe("true")
        expect(create.attributes("disabled")).toBeDefined()
        expect(wrapper.get('[data-template-copy="Unit"]').attributes("disabled")).toBeUndefined()
        await precedence.setValue("17")
        await wrapper.get('[data-calculation-precedence="Unit"] input').setValue("40")
        await wrapper.get('[data-step="scaffold-measures"]').trigger("click")
        await wrapper.get('[data-step="scaffold-template"]').trigger("click")
        setLocale("en-us")
        await flushPromises()
        expect([period().element.value, start().element.value, end().element.value]).toEqual(Object.values(markers))
        expect(wrapper.get(`label[for="${end().attributes("id")}"]`).text()).toBe("End date marker")
        await wrapper.get('button[aria-label*="DWMQHY"][aria-expanded]').trigger("click")
        const code = String(wrapper.getComponent(CodeEditor).props("modelValue"))
        expect(code.split('" ~$&*?""期间 "')).toHaveLength(3)
        expect(code).toContain('FIND ( ".结束日期" & ".", MeasureName & ".", 1, 0 )')
        expect(code).toContain('FIND ( "Stop", MeasureName, 1, 0 )')
        expect(code).toContain("LASTDATE ( 'Calendar'[C01_Dates] )")
        expect(code).toContain("\t\tprecedence: 17")
        await wrapper.get('[data-template-copy="DWMQHY"]').trigger("click")
        expect(writeText).toHaveBeenCalledExactlyOnceWith(code)
        await end().setValue("")
        expect(wrapper.findComponent(CodeEditor).exists()).toBe(false)
        await end().setValue(markers.endDate)
        await create.trigger("click")
        await flushPromises()
        const updates = send.mock.calls.map(([item]) => item as { method: string; params: { section?: string; value?: unknown } })
        expect(updates.find((item) => item.method === "scaffold.updateDraft" && item.params.section === "base")?.params.value).toHaveProperty(
            "dwmqhyMarkers",
            markers,
        )
        expect(updates.find((item) => item.method === "scaffold.updateDraft" && item.params.section === "base")?.params.value).toHaveProperty("dwmqhyDate", {
            table: "Calendar",
            column: "C01_Dates",
        })
        expect(updates.find((item) => item.method === "scaffold.updateDraft" && item.params.section === "base")?.params.value).toHaveProperty(
            "calculationGroupPrecedences",
            { DWMQHY: 17 },
        )
    } finally {
        wrapper.unmount()
        bridge.dispose()
    }
})

it("新建模板没有日期列时停用 DWMQHY 并保留其草稿, 其他辅助项可正常创建", async () => {
    const transport = new MockTransport()
    const send = vi.spyOn(transport, "postMessage")
    const bridge = markRaw(new BridgeClient(transport))
    const wrapper = mount(ScaffoldPanel, { props: { bridge } })
    try {
        await flushPromises()
        const session = scaffoldSession(bridge, "zh-cn")
        const dateColumn = wrapper.getComponent(DwmqhyDateFields).getComponent({ name: "ElSelect" })
        const marker = () => wrapper.get<HTMLInputElement>('[data-scaffold-field="dwmqhyPeriodMarker"] input')
        const selection = () => wrapper.get<HTMLInputElement>('[data-template-query="DWMQHY"] input')
        await dateColumn.vm.$emit("update:modelValue", JSON.stringify(["Calendar", "C01_Dates"]))
        await marker().setValue("保留标记")
        await selection().setValue(true)
        await wrapper.get('[data-template-query="Hour24"] input').setValue(true)

        const details = session.details.value!
        const withoutDates = { ...details, tables: details.tables.map((table) => ({ ...table, columns: [] })) }
        session.details.value = withoutDates
        await flushPromises()
        expect(selection().element.disabled).toBe(true)
        expect(selection().element.checked).toBe(false)
        const priority = wrapper.get<HTMLInputElement>('[data-calculation-precedence="DWMQHY"] input')
        expect(priority.element.disabled).toBe(true)
        expect(priority.attributes("aria-disabled")).toBe("true")
        for (const field of ["dwmqhyDateColumn", "dwmqhyPeriodMarker", "dwmqhyStartDateMarker", "dwmqhyEndDateMarker"])
            expect(wrapper.get<HTMLInputElement>(`[data-scaffold-field="${field}"] input`).element.disabled).toBe(true)
        const lockedMarkers = { ...session.draft.dwmqhyMarkers }
        await wrapper.get('[data-scaffold-field="dwmqhyPeriodMarker"]').getComponent({ name: "ElInput" }).vm.$emit("update:modelValue", "不可写入")
        await wrapper.getComponent(DwmqhySettings).getComponent({ name: "ElInput" }).vm.$emit("update:modelValue", "不可写入")
        expect(session.draft.dwmqhyMarkers).toEqual(lockedMarkers)
        expect(session.draft.dwmqhyMarkers.period).toBe("保留标记")
        expect(session.draft.dwmqhyDate).toEqual({ table: "Calendar", column: "C01_Dates" })
        expect(wrapper.get('[data-template-copy="DWMQHY"]').attributes("disabled")).toBeDefined()
        expect(wrapper.get('button[aria-label*="DWMQHY"][aria-expanded]').attributes("disabled")).toBeDefined()
        session.details.value = details
        await flushPromises()
        expect(selection().element.checked).toBe(true)
        expect(priority.element.disabled).toBe(false)
        expect(priority.attributes("aria-disabled")).toBe("false")
        expect(marker().element.value).toBe("保留标记")
        session.details.value = withoutDates
        await flushPromises()
        await wrapper.get("[data-template-select-all] input").setValue(true)
        expect(selection().element.checked).toBe(false)
        expect(wrapper.get<HTMLInputElement>('[data-template-query="Unit"] input').element.checked).toBe(true)
        // 模拟页面恢复时仍带旧选择, 验证提交独立核对可用性.
        if (!session.selectedTemplateQueries.value.includes("DWMQHY")) session.selectedTemplateQueries.value.push("DWMQHY")
        await wrapper
            .findAll("button")
            .find((item) => item.text() === "选择目录")!
            .trigger("click")
        await flushPromises()
        const create = wrapper.findAll("button").find((item) => item.text() === "创建项目")!
        expect(create.attributes("disabled")).toBeUndefined()
        await create.trigger("click")
        await flushPromises()
        const requests = send.mock.calls.map(([item]) => item as { method: string; params: { section?: string; value?: unknown } })
        const updates = requests.filter((item) => item.method === "scaffold.updateDraft")
        expect(updates.find((item) => item.params.section === "templateQueries")?.params.value).toEqual([
            "Hour24",
            "MQHY",
            "RefreshTime",
            "TypeDetails",
            "Unit",
        ])
        const base = updates.find((item) => item.params.section === "base")?.params.value
        expect(base).not.toHaveProperty("dwmqhyDate")
        expect(base).not.toHaveProperty("dwmqhyMarkers")
        expect(base).not.toHaveProperty("calculationGroupPrecedences")
        expect(requests.some((item) => item.method === "scaffold.create")).toBe(true)
    } finally {
        wrapper.unmount()
        bridge.dispose()
    }
})

it("新建模拟数据提供默认日期键, 不覆盖已有表或显式日期配置, 不代选辅助项", async () => {
    const handle = vi.spyOn(ScaffoldMock.prototype, "handle")
    const bridge = markRaw(new BridgeClient(new MockTransport()))
    const wrapper = mount(ScaffoldPanel, { props: { bridge } })
    try {
        await flushPromises()
        const session = scaffoldSession(bridge, "zh-cn")
        const blank = { ...session.details.value!, tables: [], calendarCapabilities: [] }
        session.details.value = blank
        const dates = () => wrapper.getComponent(DwmqhyDateFields).props("dates")
        const selection = () => wrapper.get<HTMLInputElement>('[data-template-query="DWMQHY"] input').element
        await wrapper.get('[data-step="scaffold-sample"]').trigger("click")
        expect(selection().disabled).toBe(true)
        const toggle = wrapper.get("#section-scaffold-sample [data-optional] input")
        await toggle.setValue(true)
        expect(wrapper.get("#section-scaffold-sample").text()).toContain("模型兼容级别至少为 1702")
        setLocale("en-us")
        await flushPromises()
        expect(wrapper.get("#section-scaffold-sample").text()).toContain("compatibility level 1702 or higher")
        setLocale("zh-cn")
        await flushPromises()
        expect(dates()).toEqual([{ name: "Calendar", columns: ["Dates"] }])
        expect(selection().disabled).toBe(false)
        expect(selection().checked).toBe(false)
        await toggle.setValue(false)
        expect(selection().disabled).toBe(true)
        await toggle.setValue(true)

        session.details.value = { ...blank, tables: [{ name: "calendar", columns: [], measures: [], isDate: false }] }
        await flushPromises()
        expect(dates()).toEqual([])
        session.details.value = blank
        Object.assign(session.draft.calendar, { tableName: "订单日期", numberedColumns: true, fields: ["Dates"] })
        session.draft.calendarEnabled = true
        await flushPromises()
        expect(dates()).toEqual([{ name: "订单日期", columns: ["C01_Dates"] }])
        session.draft.calendarEnabled = false
        await wrapper.get('[data-step="scaffold-template"]').trigger("click")
        expect(dates()).toEqual([{ name: "Calendar", columns: ["Dates"] }])
        await wrapper
            .findAll("button")
            .find((item) => item.text() === "选择目录")!
            .trigger("click")
        await flushPromises()
        await wrapper
            .findAll("button")
            .find((item) => item.text() === "创建项目")!
            .trigger("click")
        await flushPromises()
        const preview = handle.mock.calls.findIndex(([method]) => method === "scaffold.preview")
        expect(handle.mock.results[preview]?.value).toMatchObject({
            compatibilityLevel: 1702,
            request: { sample: expect.any(Object), templateQueries: [], calendar: null, udfs: null },
        })
        expect(session.result.value?.projectCreated).toBe(true)
    } finally {
        wrapper.unmount()
        bridge.dispose()
    }
})

it("计算组保留符号输入边界, 先分配现有或显式优先级再分配默认, 并允许同批交换", () => {
    expect(["", "-", "+", "1.2", "1e3", "-1", "2147483648"].map(parseCalculationGroupPrecedence)).toEqual(Array(7).fill(undefined))
    expect(["0", "+90", "2147483647"].map(parseCalculationGroupPrecedence)).toEqual([0, 90, 2147483647])
    const occupied = [
        { name: "Other", calculationGroupPrecedence: 90 },
        { name: "Other2", calculationGroupPrecedence: 60 },
    ]
    expect(resolveCalculationGroupPrecedences(templateQueries, ["Unit", "DWMQHY"], {}, occupied)).toEqual({
        effective: { Unit: 91, DWMQHY: 61 },
        explicit: {},
        issues: [],
    })
    expect(resolveCalculationGroupPrecedences(templateQueries, ["Unit", "DWMQHY"], { DWMQHY: "91" }, occupied).effective).toEqual({ Unit: 92, DWMQHY: 91 })
    expect(resolveCalculationGroupPrecedences(templateQueries, ["Unit", "Hour24"], {}, [{ name: "Hour24", calculationGroupPrecedence: 90 }]).effective).toEqual(
        {
            Unit: 90,
        },
    )
    const existing = [
        { name: "unit", calculationGroupPrecedence: 0 },
        { name: "DWMQHY", calculationGroupPrecedence: 20 },
    ]
    expect(resolveCalculationGroupPrecedences(templateQueries, ["Unit", "DWMQHY"], {}, existing).effective).toEqual({ Unit: 0, DWMQHY: 20 })
    expect(resolveCalculationGroupPrecedences(templateQueries, ["Unit"], { Unit: "20" }, existing).issues).toEqual([
        { group: "Unit", kind: "collision", owner: "DWMQHY", priority: 20 },
    ])
    expect(resolveCalculationGroupPrecedences(templateQueries, ["Unit", "DWMQHY"], { Unit: "20", DWMQHY: "0" }, existing)).toEqual({
        effective: { Unit: 20, DWMQHY: 0 },
        explicit: { Unit: 20, DWMQHY: 0 },
        issues: [],
    })
})

it.each(["Unit", "DWMQHY"] as const)("未勾选 %s 时支持步进, 拒绝非法插入并校验草稿", async (id) => {
    const wrapper = mount(TemplateQueries, {
        props: { queries: templateQueries, modelValue: [], groups: {}, disabled: false, dwmqhyDates: [{ name: "Calendar", columns: ["Dates"] }] },
        attachTo: document.body,
    })
    try {
        const field = wrapper.get(`[data-calculation-precedence="${id}"]`)
        const input = field.get<HTMLInputElement>("input")
        const copy = wrapper.get(`[data-template-copy="${id}"]`)
        const controls = field.get(".el-input-number.is-controls-right")
        const increase = controls.get(".el-input-number__increase")
        const decrease = controls.get(".el-input-number__decrease")
        const initial = id === "Unit" ? 90 : 60
        expect(input.element.value).toBe(String(initial))
        await increase.trigger("keydown", { key: "Enter" })
        expect(input.element.value).toBe(String(initial + 1))
        await input.trigger("keydown", { key: "ArrowDown", code: "ArrowDown" })
        expect(input.element.value).toBe(String(initial))
        await input.setValue("0")
        await decrease.trigger("keydown", { key: "Enter" })
        expect(input.element.value).toBe("0")
        await input.setValue("+0017")
        expect(input.element.value).toBe("+0017")
        await input.setValue("17")
        input.element.setSelectionRange(0, 2)
        const paste = new Event("paste", { bubbles: true, cancelable: true })
        Object.defineProperty(paste, "clipboardData", { value: { getData: () => "90test" } })
        expect(input.element.dispatchEvent(paste)).toBe(false)
        expect(input.element.value).toBe("17")
        expect([input.element.selectionStart, input.element.selectionEnd]).toEqual([0, 2])
        const insert = new InputEvent("beforeinput", { bubbles: true, cancelable: true, inputType: "insertText", data: "t" })
        expect(input.element.dispatchEvent(insert)).toBe(false)
        await input.setValue("90test")
        expect(input.element.value).toBe("17")
        const hint = field.get('[role="status"]')
        expect(hint.text()).toContain("正负号只能放在开头")
        expect(input.attributes("aria-describedby")).toBe(hint.attributes("id"))
        expect(input.attributes("aria-invalid")).toBeUndefined()
        expect(copy.attributes("disabled")).toBeUndefined()

        async function expectInvalidDraft(invalid: string, message: string) {
            await input.setValue(invalid)
            expect(input.element.value).toBe(invalid)
            expect(input.attributes("aria-invalid")).toBe("true")
            expect(copy.attributes("disabled")).toBeDefined()
            expect(field.get(".scaffold-field__error").text()).toBe(message)
        }
        await expectInvalidDraft("-", "请输入优先级整数。")
        await expectInvalidDraft("-1", "优先级必须大于或等于 0。")
        await expectInvalidDraft("2147483648", "优先级不能超过 2147483647。")
        await expectInvalidDraft("", "请输入优先级整数。")
        await input.setValue("2147483647")
        expect(input.attributes("aria-invalid")).toBeUndefined()
        expect(copy.attributes("disabled")).toBeUndefined()
        await increase.trigger("keydown", { key: "Enter" })
        expect(input.element.value).toBe("2147483647")
        await input.trigger("compositionstart")
        input.element.value = "中文"
        input.element.dispatchEvent(new InputEvent("input", { bubbles: true, isComposing: true, data: "中文" }))
        await input.trigger("compositionend")
        await flushPromises()
        expect(input.element.value).toBe("2147483647")
        expect(field.get('[role="status"]').text()).toContain("正负号只能放在开头")
    } finally {
        wrapper.unmount()
    }
})

it("DWMQHY 仅列出合格日期列, 生成编号字段覆盖原目录, 过期显式绑定不跳回默认", () => {
    const metadata = {
        tables: [
            {
                name: "calendar",
                columns: [
                    { name: "dates", dataType: "DateTime" },
                    { name: "Amount", dataType: "Int64" },
                ],
                isDate: true,
                measures: [],
            },
            { name: "Auto Date", columns: [{ name: "Date", dataType: "DateTime" }], isDate: true, measures: [], excludeFromDateSelection: true },
            { name: "RefreshTime", columns: [{ name: "Updated", dataType: "DateTime" }], isDate: false, measures: [] },
        ],
        defaultDateTable: null,
        defaultDateColumn: null,
        defaultMeasureTable: null,
    }
    const options = dwmqhyDateTables(metadata, undefined, ["RefreshTime"])
    expect(options).toEqual([{ name: "calendar", columns: ["dates"] }])
    expect(resolveDwmqhyDate(options)).toEqual({ table: "calendar", column: "dates" })
    expect(resolveDwmqhyDate(options, { table: "Removed", column: "Date" })).toEqual({ table: "", column: "" })
    expect(resolveDwmqhyDate(options, { table: "Calendar", column: "Removed" })).toEqual({ table: "calendar", column: "" })
    const generated = dwmqhyDateTables(metadata, {
        kind: "simple",
        tableName: "calendar",
        startYear: 2025,
        endYear: 2026,
        overrides: [],
        fields: ["Dates"],
        numberedColumns: true,
    })
    expect(generated[0]).toEqual({ name: "calendar", columns: ["C01_Dates"] })
    expect(resolveDwmqhyDate(generated)).toEqual({ table: "", column: "" })
})

it("DWMQHY 的数值与百分比预览均匹配完整的 .D 段, 起止标记保持各自的边界", () => {
    const template = templateQueries.find(({ id }) => id === "DWMQHY")!.expression
    const code = dwmqhyPreview(template, { period: ".D", startDate: ".Start.", endDate: ".End" }, { table: "Calendar", column: "Dates" })
    expect(code).toContain('FIND ( ".D" & ".", MeasureName & ".", 1, 0 )')
    expect(code).toContain('FIND ( ".D" & ".", SELECTEDMEASURENAME () & ".", 1, 0 )')
    const explicit = dwmqhyPreview(template, { ...defaultDwmqhyMarkers, period: ".D." }, { table: "Calendar", column: "Dates" })
    expect(explicit).toContain('FIND ( ".D.", MeasureName, 1, 0 )')
    expect(explicit).toContain('FIND ( ".D.", SELECTEDMEASURENAME (), 1, 0 )')
    expect(code).toContain('FIND ( ".Start.", MeasureName, 1, 0 )')
    expect(code).toContain('FIND ( ".End" & ".", MeasureName & ".", 1, 0 )')
})

it("DWMQHY 只转义固定日期引用和标记, 表级筛选一起换绑且不误改字符串", () => {
    const code = dwmqhyPreview(
        `FIND ( ".D" & ".", MeasureName & ".", 1, 0 ) + LASTDATE ( 'Calendar'[Dates] ) + ALL ( 'Calendar' ) + "'Calendar'[Dates]"`,
        { ...defaultDwmqhyMarkers, period: "'Calendar'[Dates]" },
        { table: "Date's table", column: "Today]" },
    )
    expect(code).toBe(`FIND ( "'Calendar'[Dates]", MeasureName, 1, 0 ) + LASTDATE ( 'Date''s table'[Today]]] ) + ALL ( 'Date''s table' ) + "'Calendar'[Dates]"`)
})

it("复制失败使用统一错误反馈, 不清空可手动选取的只读原文", async () => {
    vi.spyOn(navigator.clipboard, "writeText").mockRejectedValue(new Error("clipboard unavailable"))
    const feedback = vi.spyOn(messageUi, "showMessage").mockImplementation(() => undefined)
    const wrapper = mount(TemplateQueries, { props: { queries: templateQueries, modelValue: [], groups: {}, disabled: false } })
    try {
        await wrapper.get("button[aria-expanded]").trigger("click")
        const before = wrapper.findComponent(CodeEditor).props("modelValue")
        await wrapper.get('[data-template-copy="Hour24"]').trigger("click")
        await flushPromises()
        expect(feedback).toHaveBeenCalledWith(expect.any(String), "error")
        expect(wrapper.findComponent(CodeEditor).props("modelValue")).toBe(before)
        expect(wrapper.findComponent(CodeEditor).props("readonly")).toBe(true)
        expect(wrapper.emitted("update:modelValue")).toBeUndefined()
    } finally {
        wrapper.unmount()
    }
})

it("清空分组保持辅助表选择、宿主目录和完整 M 原文, 创建显式提交空组", async () => {
    const writeText = vi.spyOn(navigator.clipboard, "writeText").mockResolvedValue(undefined)
    const transport = new MockTransport()
    const send = vi.spyOn(transport, "postMessage")
    const bridge = markRaw(new BridgeClient(transport))
    const wrapper = mount(ScaffoldPanel, { props: { bridge } })
    try {
        await flushPromises()
        const groupInput = wrapper.get('[data-template-group="Hour24"] input')
        const groupId = groupInput.attributes("id")
        expect(groupInput.attributes("maxlength")).toBe("200")
        expect(wrapper.get(`label[for="${groupId}"]`).text()).toBe("分组")
        await groupInput.setValue("")
        expect((wrapper.get('[data-template-query="Hour24"] input').element as HTMLInputElement).checked).toBe(false)
        expect(wrapper.findComponent(TemplateQueries).props("queries")).toEqual(templateQueries)
        await wrapper.get("button[aria-expanded]").trigger("click")
        expect(wrapper.findComponent(CodeEditor).props("modelValue")).toBe(templateQueries[0]!.expression)
        await wrapper.get('[data-template-copy="Hour24"]').trigger("click")
        expect(writeText).toHaveBeenCalledExactlyOnceWith(templateQueries[0]!.expression)
        await wrapper.get('[data-template-query="Hour24"] input').setValue(true)
        await wrapper
            .findAll("button")
            .find((item) => item.text() === "选择目录")!
            .trigger("click")
        await flushPromises()
        await wrapper
            .findAll("button")
            .find((item) => item.text() === "创建项目")!
            .trigger("click")
        await flushPromises()
        const updates = send.mock.calls.map(([value]) => value as { method: string; params: { section?: string; value?: unknown } })
        expect(updates.find((item) => item.method === "scaffold.updateDraft" && item.params.section === "templateQueryGroups")?.params.value).toEqual({
            Hour24: "",
        })
    } finally {
        wrapper.unmount()
        bridge.dispose()
    }
})

it.each(["", "　", "a\u0085b", "a\u2028b", "a\u2029b"])("仅已选 Unit 的非法标记阻止创建: %j", (unitMarker) => {
    const input = { templateQueryDefinitions: templateQueries, unitMarker }
    expect(auxiliaryTableIssue({ ...input, templateQueries: ["Unit"] })?.field).toBe("unitMarker")
    expect(auxiliaryTableIssue({ ...input, templateQueries: ["RefreshTime"] })).toBeUndefined()
})

it.each(["   ", "中".repeat(201), "组\u0000名", null])("仅已选辅助表的非法分组阻止创建: %j", (group) => {
    const input = {
        template: { id: "builtin:blank", name: "blank", source: "builtin", baseline: "a".repeat(64), description: "", warnings: [] },
        projectName: "MyProject",
        output: "C:/host-selected",
        templateQueries: ["Hour24"],
        templateQueryGroups: { Hour24: group as string },
        templateQueryDefinitions: templateQueries,
    }
    expect(validateScaffoldBase(input)?.field).toBe("templateQueryGroups")
    expect(validateScaffoldBase({ ...input, templateQueries: [] })).toBeUndefined()
    expect(validateScaffoldBase({ ...input, templateQueryGroups: { Hour24: "" } })).toBeUndefined()
    expect(validateScaffoldBase({ ...input, templateQueryGroups: { Hour24: "分组 中间 空格" } })).toBeUndefined()
})

it("选中项的分组错误关联真实输入并可通过创建提示定位, 修正后恢复创建", async () => {
    const bridge = markRaw(new BridgeClient(new MockTransport()))
    const wrapper = mount(ScaffoldPanel, { props: { bridge }, attachTo: document.body })
    try {
        await flushPromises()
        await wrapper
            .findAll("button")
            .find((item) => item.text() === "选择目录")!
            .trigger("click")
        await flushPromises()
        const group = wrapper.get('[data-template-group="Hour24"] input')
        await group.setValue("   ")
        const create = wrapper.findAll("button").find((item) => item.text() === "创建项目")!
        expect((create.element as HTMLButtonElement).disabled).toBe(false)
        await wrapper.get('[data-template-query="Hour24"] input').setValue(true)
        expect((create.element as HTMLButtonElement).disabled).toBe(true)
        expect(group.attributes("aria-invalid")).toBe("true")
        const description = group.attributes("aria-describedby")
        expect(wrapper.get(`[id="${description}"]`).text()).toContain("200")
        await wrapper.get(".scaffold-create-hint").trigger("click")
        await flushPromises()
        expect(document.activeElement).toBe(group.element)
        await group.setValue("中文 分组")
        expect(group.attributes("aria-invalid")).toBeUndefined()
        expect((create.element as HTMLButtonElement).disabled).toBe(false)
    } finally {
        wrapper.unmount()
        bridge.dispose()
    }
})

it("展开后全选、部分选择及清除共享同一目录顺序, 计算组使用无分组的只读 TMDL", async () => {
    const bridge = markRaw(new BridgeClient(new MockTransport()))
    const wrapper = mount(ScaffoldPanel, { props: { bridge } })
    const writeText = vi.spyOn(navigator.clipboard, "writeText").mockResolvedValue(undefined)
    try {
        await flushPromises()
        await wrapper.get(".template-queries summary").trigger("click")
        expect(wrapper.find('[data-template-group="Unit"]').exists()).toBe(false)
        expect(wrapper.find('[data-template-group="DWMQHY"]').exists()).toBe(false)
        const all = wrapper.get("[data-template-select-all] input")
        await all.setValue(true)
        expect(wrapper.getComponent(TemplateQueries).props("modelValue")).toEqual(templateQueries.map(({ id }) => id))
        expect(wrapper.get<HTMLInputElement>('[data-template-query="DWMQHY"] input').element.checked).toBe(true)
        await wrapper.get('[data-template-query="Hour24"] input').setValue(false)
        expect((all.element as HTMLInputElement).indeterminate).toBe(true)
        await all.setValue(true)
        await all.setValue(false)
        expect(wrapper.getComponent(TemplateQueries).props("modelValue")).toEqual([])
        await wrapper.get('[aria-label="预览 Unit 的 TMDL 代码"]').trigger("click")
        const editor = wrapper.getComponent(CodeEditor)
        expect(editor.props("language")).toBe("tmdl")
        expect(editor.props("readonly")).toBe(true)
        expect(editor.props("modelValue")).toContain("table Unit")
        const surface = editor.get(".cm-content")
        expect(surface.get(".pbi-code-keyword").text()).toBe("table")
        expect(surface.get(".pbi-code-property").text()).toBe("lineageTag")
        expect(surface.findAll(".pbi-code-dax.pbi-code-function").map((token) => token.text())).toContain("SELECTEDMEASURE")
        await wrapper.get('[data-scaffold-field="unitMarker"] input').setValue('量"&<标记>')
        expect(editor.get(".cm-content").element).toBe(surface.element)
        expect(editor.props("modelValue")).toContain('FIND ( "量""&<标记>", MeasureName')
        expect(surface.findAll(".pbi-code-dax.pbi-code-string").map((token) => token.text())).toContain('"量""&<标记>"')
        await wrapper.get('[data-template-copy="Unit"]').trigger("click")
        expect(writeText).toHaveBeenCalledExactlyOnceWith(editor.props("modelValue"))
        await wrapper.get('[aria-label="预览 DWMQHY 的 TMDL 代码"]').trigger("click")
        const dwmqhy = wrapper.findAllComponents(CodeEditor).find((item) => item.props("modelValue").includes("table DWMQHY"))
        expect(dwmqhy?.props("language")).toBe("tmdl")
        expect(dwmqhy?.props("readonly")).toBe(true)
        await wrapper.get('[data-template-copy="DWMQHY"]').trigger("click")
        expect(writeText).toHaveBeenLastCalledWith(dwmqhy?.props("modelValue"))
    } finally {
        wrapper.unmount()
        bridge.dispose()
    }
})
