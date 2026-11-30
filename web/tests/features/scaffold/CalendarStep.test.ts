/**
 * FilePath    : pbi-utils\web\tests\features\scaffold\CalendarStep.test.ts
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 验证51项平铺分组, 期间独立选择和真实日期字段选择.
 */
import { expect, it, vi } from "vitest"
import { flushPromises, mount } from "@vue/test-utils"
import { nextTick, reactive, shallowRef } from "vue"
import { ElOption } from "element-plus"
import CalendarStep from "@/features/scaffold/CalendarStep.vue"
import CalendarTableFields from "@/features/scaffold/CalendarTableFields.vue"
import PeriodsFields from "@/features/scaffold/PeriodsFields.vue"
import { ScaffoldMock } from "@/features/scaffold/scaffoldMock"
import type { ScaffoldCalendarOptions, ScaffoldMethods, ScaffoldPeriodOptions } from "@/features/scaffold/contracts"
import CalendarFieldPicker from "@/features/scaffold/CalendarFieldPicker.vue"
import { setLocale } from "@/i18n"
import UiTabs from "@/ui/UiTabs.vue"
import { createConfigurationDraft } from "@/features/configuration/draft"
import { scaffoldValidationKey } from "@/features/scaffold/validationContext"
import type { ScaffoldValidationIssue } from "@/features/scaffold/validation"
it.each(["calendar", "periods"])("%s 独立表单默认保留新建开关, 模型显式隐藏仍保留字段", async (section) => {
    const draft = createConfigurationDraft("zh-cn")
    const props = { calendar: draft.calendar, periods: draft.periods, calendarEnabled: true, disabled: false }
    const wrapper =
        section === "calendar"
            ? mount(CalendarTableFields, { props })
            : mount(PeriodsFields, { props: { ...props, periodsEnabled: true, definitions: [], measures: [] } })
    try {
        expect(wrapper.findAll('[data-optional] input[role="switch"]')).toHaveLength(1)
        await wrapper.setProps({ showEnableSwitch: false })
        expect(wrapper.find("[data-optional]").exists()).toBe(false)
        expect(wrapper.find(".scaffold-grid").exists()).toBe(true)
    } finally {
        wrapper.unmount()
    }
})
it("日期和期间业务页签保留草稿, 隐藏字段校验自动路由并保留覆盖绝对分页", async () => {
    const draft = createConfigurationDraft("zh-cn")
    // 每页50行, 第二页的第二行同时检验跨页路由和页内偏移.
    draft.calendar.overrides = Array.from({ length: 52 }, () => ({ date: "2024-01-01", status: "工作日" as const, description: "保留" }))
    const issue = shallowRef<ScaffoldValidationIssue>()
    const wrapper = mount(CalendarStep, {
        props: {
            calendar: draft.calendar,
            periods: draft.periods,
            calendarEnabled: true,
            periodsEnabled: true,
            disabled: false,
            definitions: [],
            measures: [],
        },
        global: { provide: { [scaffoldValidationKey as symbol]: issue }, stubs: { ElDatePicker: { template: "<input />" } } },
    })
    const tabs = wrapper.findComponent(UiTabs)
    expect(tabs.exists()).toBe(true)
    await flushPromises()
    expect(wrapper.findAll('[data-optional] input[role="switch"]')).toHaveLength(2)
    expect(wrapper.find('[data-scaffold-field="overrideDescription"][data-scaffold-row="52"]').exists()).toBe(false)
    const [calendarTab, periodsTab] = tabs.props("items").map(([id]) => id)
    expect(tabs.props("modelValue")).toBe(calendarTab)
    tabs.vm.$emit("update:modelValue", periodsTab)
    await nextTick()
    expect(tabs.props("modelValue")).toBe(periodsTab)
    expect(wrapper.get('[data-calendar-panel="calendar"]').attributes("style")).toContain("display: none")
    expect(wrapper.get('[data-calendar-panel="periods"]').attributes("style") ?? "").not.toContain("display: none")
    draft.periods.folder = "保留期间目录"
    issue.value = { step: "calendar", field: "overrideDescription", row: 52, key: "scaffold.validationOverrideDescription" }
    await nextTick()
    expect(tabs.props("modelValue")).toBe(calendarTab)
    expect(wrapper.get('[data-scaffold-field="overrideDescription"][data-scaffold-row="52"] input').attributes("aria-invalid")).toBe("true")
    expect(wrapper.find('[data-scaffold-field="overrideDescription"][data-scaffold-row="2"]').exists()).toBe(false)
    issue.value = { step: "calendar", field: "periodFolder", key: "scaffold.validationName" }
    await nextTick()
    expect(tabs.props("modelValue")).toBe(periodsTab)
    expect(draft.periods.folder).toBe("保留期间目录")
    expect(draft.calendar.overrides[51]?.description).toBe("保留")
    await wrapper.setProps({ disabled: true })
    tabs.vm.$emit("update:modelValue", calendarTab)
    await nextTick()
    expect(tabs.props("modelValue")).toBe(periodsTab)
    wrapper.unmount()
})
it.each(["new", "existing"] as const)("%s 内置表取消编号后期间改绑Dates并移除裁掉的旧列选项", async (mode) => {
    const draft = createConfigurationDraft("zh-cn")
    draft.periods.dateTable = draft.calendar.tableName
    draft.periods.dateColumn = "C01_Dates"
    const wrapper = mount(CalendarStep, {
        props: {
            calendar: draft.calendar,
            periods: draft.periods,
            calendarEnabled: true,
            periodsEnabled: true,
            disabled: false,
            definitions: [],
            measures: [],
            details: {
                tables: [
                    {
                        name: draft.calendar.tableName,
                        columns: [
                            { name: "C01_Dates", dataType: "DateTime" },
                            { name: "C32_StartOfMonth", dataType: "DateTime" },
                        ],
                        measures: [],
                        isDate: true,
                    },
                ],
                defaultDateTable: draft.calendar.tableName,
                defaultDateColumn: "C01_Dates",
                defaultMeasureTable: null,
                calendarCapabilities: [
                    {
                        tableName: draft.calendar.tableName,
                        mode,
                        fields: ["Dates", "StartOfMonth"],
                        columns: [
                            { field: "Dates", name: "C01_Dates" },
                            { field: "StartOfMonth", name: "C32_StartOfMonth" },
                        ],
                        lockedFields: [],
                        dateColumn: "C01_Dates",
                    },
                ],
            },
        },
    })
    draft.calendar.numberedColumns = false
    await nextTick()
    expect(draft.periods.dateColumn).toBe("Dates")
    const options = wrapper.findAllComponents(ElOption).map((option) => option.props("value"))
    expect(options).toContain("Dates")
    expect(options).not.toContain("C01_Dates")
    expect(options).not.toContain("C32_StartOfMonth")
    wrapper.unmount()
})
it("大导入覆盖只挂载50行, 校验第75行自动翻页且保留绝对行号", async () => {
    const draft = createConfigurationDraft("zh-cn")
    draft.calendar.overrides = Array.from({ length: 101 }, (_, index) => ({
        date: new Date(Date.UTC(2025, 0, index + 1)).toISOString().slice(0, 10),
        status: "工作日" as const,
        description: "",
    }))
    const issue = shallowRef<ScaffoldValidationIssue>()
    const wrapper = mount(CalendarStep, {
        props: {
            calendar: draft.calendar,
            periods: draft.periods,
            calendarEnabled: true,
            periodsEnabled: false,
            disabled: false,
            definitions: [],
            measures: [],
        },
        global: {
            provide: { [scaffoldValidationKey as symbol]: issue },
            stubs: { ElDatePicker: { template: "<input />" } },
        },
    })
    expect(wrapper.findAll("tbody tr")).toHaveLength(50)
    issue.value = { step: "calendar", field: "overrideDate", row: 75, key: "scaffold.validationDate" }
    await nextTick()
    expect(wrapper.find('[data-scaffold-row="75"] input').attributes("aria-invalid")).toBe("true")
    expect(wrapper.find('[data-scaffold-row="1"]').exists()).toBe(false)
    wrapper.unmount()
})
it("迟到偏好不覆盖已编辑年份, 主动编号变更更新实际时间智能日期键", async () => {
    let resolveRead!: (value: unknown) => void
    const request = vi.fn((method, params) => ({
        promise:
            method === "calendar.preferences"
                ? new Promise((resolve) => {
                      resolveRead = resolve
                  })
                : Promise.resolve(params),
    }))
    const draft = createConfigurationDraft("zh-cn")
    draft.calendarEnabled = true
    draft.periods.dateTable = draft.calendar.tableName
    draft.periods.dateColumn = "C01_Dates"
    const wrapper = mount(CalendarStep, {
        props: {
            calendar: draft.calendar,
            periods: draft.periods,
            calendarEnabled: true,
            periodsEnabled: true,
            disabled: false,
            definitions: [],
            measures: [],
            bridge: { request } as never,
        },
    })
    await flushPromises()
    draft.calendar.startYear--
    resolveRead({ fields: ["Dates", "LunarYear"], numberedColumns: false })
    await flushPromises()
    expect(draft.calendar.fields).not.toContain("LunarYear")
    wrapper.findComponent(CalendarFieldPicker).vm.$emit("change", ["Dates", "Status"], ["Dates", "Status"], false)
    await flushPromises()
    expect(draft.periods.dateColumn).toBe("Dates")
    expect(request.mock.calls.filter((call) => call[0] === "calendar.savePreferences")).toHaveLength(1)
    wrapper.unmount()
})
it("合法上次方案跨入口用于新草稿, 已有目标回读不写入偏好", async () => {
    const request = vi.fn(() => ({ promise: Promise.resolve({ fields: ["Dates", "Status", "YearShort"], numberedColumns: false }) }))
    const bridge = { request } as never
    const first = createConfigurationDraft("zh-cn"),
        second = createConfigurationDraft("zh-cn")
    const one = mount(CalendarStep, {
        props: {
            calendar: first.calendar,
            periods: first.periods,
            calendarEnabled: true,
            periodsEnabled: false,
            disabled: false,
            definitions: [],
            measures: [],
            bridge,
        },
    })
    await flushPromises()
    expect(first.calendar.fields).toEqual(["Dates", "YearShort", "Status"])
    one.unmount()
    const two = mount(CalendarStep, {
        props: {
            calendar: second.calendar,
            periods: second.periods,
            calendarEnabled: true,
            periodsEnabled: false,
            disabled: false,
            definitions: [],
            measures: [],
            bridge,
            details: {
                tables: [],
                defaultDateTable: null,
                defaultDateColumn: null,
                defaultMeasureTable: null,
                calendarCapabilities: [
                    {
                        tableName: second.calendar.tableName,
                        mode: "existing",
                        fields: ["Dates", "Day"],
                        columns: [{ field: "Dates", name: "日期" }],
                        lockedFields: [{ field: "Day", reason: "已有列" }],
                    },
                ],
            },
        },
    })
    await flushPromises()
    expect(second.calendar.fields).not.toContain("YearShort")
    expect(request).toHaveBeenCalledTimes(1)
    two.unmount()
})
it("六组平铺51项, 支持全选、清空及分组选择, 跳过保留工作日覆盖", async () => {
    const definitions = new ScaffoldMock().handle("scaffold.templates", {}) as ScaffoldMethods["scaffold.templates"]["result"]
    const calendar: ScaffoldCalendarOptions = {
        kind: "simple",
        startYear: 2024,
        endYear: 2025,
        tableName: "MyCalendar",
        overrides: [{ date: "2024-02-10", status: "假期" as const, description: "override" }],
    }
    const periods = reactive<ScaffoldPeriodOptions>({
        dateTable: "MyCalendar",
        dateColumn: "",
        measureTable: "Measures",
        baseMeasures: ["Revenue"],
        templates: ["D3"],
        folder: "Periods",
        numberDigits: 2,
        percentDigits: 2,
    })
    const wrapper = mount(CalendarStep, {
        props: { calendar, periods, calendarEnabled: true, periodsEnabled: true, disabled: false, definitions: definitions.periods, measures: [] },
    })
    expect(wrapper.findAll(".scaffold-period-group .el-checkbox-button")).toHaveLength(51)
    expect(wrapper.findAll(".scaffold-period-group").map((group) => group.findAll(".el-checkbox-button").length)).toEqual([7, 10, 10, 10, 10, 4])
    expect(periods.templates).toEqual(["D3"])
    expect(wrapper.findAllComponents(ElOption).map((option) => option.props("value"))).toContain("C01_Dates")
    await wrapper.findAll(".scaffold-period-group")[1]!.findAll("button")[0]!.trigger("click")
    expect(periods.templates).toContain("D3")
    expect(periods.templates.filter((id) => id.startsWith("W"))).toHaveLength(10)
    const periodFields = wrapper.getComponent(PeriodsFields)
    expect(periodFields.find('[data-scaffold-field="periodUnitMarker"]').exists()).toBe(false)
    expect(periodFields.text()).not.toContain("启用单位标记")
    const selectAll = () => periodFields.findAll("button").find((button) => button.text() === "全选")!
    const clearAll = () => periodFields.findAll("button").find((button) => button.text() === "清空")!
    const checkedPeriods = () => periodFields.findAll('.scaffold-period-group input[type="checkbox"]:checked')
    expect(selectAll()).toBeDefined()
    await selectAll().trigger("click")
    expect(periods.templates).toEqual(definitions.periods.map(({ id }) => id))
    expect(checkedPeriods()).toHaveLength(51)
    await periodFields.findAll(".scaffold-period-group")[1]!.findAll("button")[1]!.trigger("click")
    expect(checkedPeriods()).toHaveLength(41)
    await clearAll().trigger("click")
    expect(periods.templates).toEqual([])
    expect(checkedPeriods()).toHaveLength(0)
    expect(periods.baseMeasures).toEqual(["Revenue"])
    await wrapper.setProps({ disabled: true })
    expect(selectAll().attributes("disabled")).toBeDefined()
    expect(clearAll().attributes("disabled")).toBeDefined()
    await selectAll().trigger("click")
    expect(periods.templates).toEqual([])
    await wrapper.setProps({ disabled: false })
    calendar.kind = "full"
    await nextTick()
    await wrapper.setProps({ calendar: { ...calendar } })
    expect(wrapper.findAllComponents(ElOption).map((option) => option.props("value"))).toContain("C01_Dates")
    await wrapper.setProps({ calendarEnabled: false, periodsEnabled: false })
    expect(selectAll().attributes("disabled")).toBeDefined()
    expect(clearAll().attributes("disabled")).toBeDefined()
    expect(calendar.overrides).toHaveLength(1)
    expect(wrapper.findAll(".el-checkbox-button").every((button) => button.classes().includes("is-disabled"))).toBe(true)
    wrapper.unmount()
})

it("基础度量多选折叠额外项, 点击字段留白保留选项, 支持单项移除", async () => {
    const draft = createConfigurationDraft("zh-cn")
    const longName = "销售收入".repeat(32) + ".单位"
    const names = [longName, "Cost", "Profit", "Units", "Margin.%", "Returns"]
    draft.periods.baseMeasures = names
    const wrapper = mount(PeriodsFields, {
        attachTo: document.body,
        props: {
            calendar: draft.calendar,
            periods: draft.periods,
            calendarEnabled: true,
            periodsEnabled: true,
            disabled: false,
            independent: true,
            definitions: [],
            measures: [],
            details: {
                tables: [{ name: "Measures", columns: [], measures: names, isDate: false }],
                defaultDateTable: null,
                defaultDateColumn: null,
                defaultMeasureTable: "Measures",
            },
            periodMeasures: [{ baseMeasure: longName, templateId: "AC", name: "Sales.01.AC.单位" }],
        },
    })
    try {
        await flushPromises()
        const field = wrapper.get<HTMLElement>('[data-scaffold-field="periodBaseMeasures"]')
        const picker = field.get<HTMLInputElement>('[role="combobox"]')
        expect(picker.attributes("aria-label")).toBe("基础度量值")
        expect(field.get("[title]").attributes("title")).toBe(longName)
        expect(field.get(".el-select__tags-text").text()).toBe(`${longName}已生成 1 项`)
        expect(field.get(".el-select__collapse-item").text()).toBe("+ 2")
        field.element.click()
        await nextTick()
        expect(picker.attributes("aria-expanded")).toBe("false")
        expect(draft.periods.baseMeasures).toEqual(names)
        setLocale("en-us")
        await nextTick()
        expect(picker.attributes("aria-label")).toBe("Base measures")
        expect(field.get(".el-select__tags-text").text()).toBe(`${longName}1 generated`)
        await field.get(".el-tag__close").trigger("click")
        expect(draft.periods.baseMeasures).toEqual(names.slice(1))
        expect(field.get(".el-select__collapse-item").text()).toBe("+ 1")
    } finally {
        wrapper.unmount()
        setLocale("zh-cn")
    }
})

it("时间智能释义仅在悬停或聚焦时显示, 切语言不改选择", async () => {
    const draft = createConfigurationDraft("zh-cn")
    draft.periods.templates = ["AC"]
    const definitions = [
        { id: "AC", label: "AC", group: "Day", description: "AC：当前选择日期对应的值。", dependencies: [] },
        { id: "PD", label: "PD", group: "Day", description: "PD：当前选择日期的前一日的值。", dependencies: [] },
    ]
    const wrapper = mount(PeriodsFields, {
        attachTo: document.body,
        props: { calendar: draft.calendar, periods: draft.periods, calendarEnabled: true, periodsEnabled: true, disabled: false, definitions, measures: [] },
    })
    try {
        expect(wrapper.text()).toContain("聚焦或悬停可查看含义。")
        expect(wrapper.text()).not.toContain("当前选择日期")
        const previousDay = wrapper.get<HTMLInputElement>('input[value="PD"]')
        const button = previousDay.element.closest("label")!
        const tooltip = () => document.getElementById(button.getAttribute("aria-describedby") ?? "")
        button.dispatchEvent(new MouseEvent("mouseenter"))
        await vi.waitFor(() => expect(tooltip()?.textContent).toContain("前一日"))
        button.dispatchEvent(new MouseEvent("mouseleave"))
        await vi.waitFor(() => expect(tooltip()).toBeNull())
        previousDay.element.focus()
        await vi.waitFor(() => expect(tooltip()?.textContent).toContain("前一日"))
        expect(previousDay.element.dispatchEvent(new KeyboardEvent("keydown", { code: "Space", bubbles: true, cancelable: true }))).toBe(true)
        const before = [...draft.periods.templates]
        setLocale("en-us")
        await nextTick()
        expect(wrapper.text()).toContain("Focus or hover to see the meaning.")
        expect(wrapper.findAll("button").map((control) => control.text())).toEqual(expect.arrayContaining(["Select all", "Clear all"]))
        expect(tooltip()?.textContent).toContain("previous day")
        expect(draft.periods.templates).toEqual(before)
    } finally {
        wrapper.unmount()
        setLocale("zh-cn")
    }
})
