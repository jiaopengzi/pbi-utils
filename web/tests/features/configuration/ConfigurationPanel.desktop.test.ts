/**
 * FilePath    : pbi-utils\web\tests\features\configuration\ConfigurationPanel.desktop.test.ts
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 验证连接 Desktop 的模型名称、时间智能回填、连续集合更新及未知提交恢复回读.
 */
import { expect, it, vi } from "vitest"
import { DOMWrapper, flushPromises, mount } from "@vue/test-utils"
import { ElMessageBox, ElSelect, type MessageBoxData } from "element-plus"
import { previewProject } from "@/bridge/preview"
import type { BridgeClient, ConfigurationContext, Methods, ModelConfigurationRequest } from "@/bridge/client"
import ConfigurationPanel from "@/features/configuration/ConfigurationPanel.vue"
import CalendarStep from "@/features/scaffold/CalendarStep.vue"
import { ScaffoldMock } from "@/features/scaffold/scaffoldMock"
import { setLocale } from "@/i18n"

const periodDialog = () => new DOMWrapper(document.body).get('[role="dialog"]')
const baseOptions = (listId = "") => Array.from(document.getElementById(listId)?.querySelectorAll<HTMLElement>("[role=option]") ?? [])

/** 生成指定基础度量和期间 ID 的模型回读记录, 名称只用于匹配界面与确认清单. */
function outputs(baseMeasure: string, ids: string[]) {
    return ids.map((templateId) => ({ baseMeasure, templateId, name: `${baseMeasure} ${templateId}` }))
}

/** 返回已核验的连接模型上下文, 不发送文件路径或伪造文件保存事实. */
function context(): ConfigurationContext {
    const periods = {
        dateTable: "Dates",
        dateColumn: "Date",
        measureTable: "Sales",
        baseMeasures: ["Revenue"],
        templates: ["D3"],
        folder: "Periods",
        numberDigits: 2,
        percentDigits: 2,
    }
    return {
        targetId: "desktop-host-target",
        project: {
            ...structuredClone(previewProject),
            projectPath: "model://desktop-handle",
            connection: { kind: "desktop", label: "Power BI Desktop" },
            hasPendingChanges: false,
            model: {
                ...structuredClone(previewProject.model),
                periodMeasures: [
                    { baseMeasure: "Revenue", templateId: "D3", name: "Revenue previous day" },
                    { baseMeasure: "Cost", templateId: "D2", name: "Cost current value" },
                ],
            },
        },
        details: {
            tables: [
                { name: "Dates", columns: [{ name: "Date", dataType: "DateTime" }], measures: [], isDate: true },
                { name: "Sales", columns: [], measures: ["Revenue", "Cost"], isDate: false },
            ],
            defaultDateTable: "Dates",
            defaultDateColumn: "Date",
            defaultMeasureTable: "Sales",
            periods,
        },
        canWrite: true,
        canGenerateSample: false,
        isCreatedTarget: false,
    }
}

it("单选回显实际期间, 多选从空白开始, 删除显示具体名称并在确认后才提交", async () => {
    let current = context()
    current.details.periods!.baseMeasures.push("revenue PREVIOUS day")
    current.details.tables[1]!.measures.push("Revenue previous day", "Cost current value", "Revenue.03.PD")
    const applied: ModelConfigurationRequest[] = []
    const request = vi.fn((method: string, parameters: { request?: ModelConfigurationRequest }) => {
        if (method === "configuration.apply") {
            applied.push(JSON.parse(JSON.stringify(parameters.request!)) as ModelConfigurationRequest)
            const inventory = current.project.model.periodMeasures ?? []
            const periodMeasures = inventory.filter(({ baseMeasure }) => baseMeasure !== "Revenue")
            current = {
                ...current,
                project: {
                    ...current.project,
                    baselineId: `updated-${applied.length}`,
                    model: {
                        ...current.project.model,
                        periodMeasures,
                    },
                    saveResult: {
                        modelSaved: true,
                        fileSaved: false,
                        desktopSynchronized: true,
                        message: "当前连接模型已更新；请在 Power BI Desktop 保存报表。",
                    },
                },
            }
        }
        return {
            id: method,
            promise: Promise.resolve(
                method === "scaffold.templates"
                    ? new ScaffoldMock().handle(method, {})
                    : method === "calendar.preferences"
                      ? { fields: ["Dates"], numberedColumns: true }
                      : current,
            ),
        }
    })
    const wrapper = mount(ConfigurationPanel, {
        props: { bridge: { request } as unknown as BridgeClient, project: current.project, section: "calendar", active: true },
    })
    try {
        await flushPromises()
        expect(wrapper.find(".scaffold-path").exists()).toBe(false)
        const step = wrapper.findComponent(CalendarStep)
        await wrapper.get('[role="tab"][id$="-periods"]').trigger("click")
        expect(step.props("periodsEnabled")).toBe(true)
        expect(step.props("periods").baseMeasures).toEqual(["Revenue"])
        expect(step.props("periods").templates).toEqual(["D3"])
        const dateTableField = wrapper.get('[data-scaffold-field="periodDateTable"]')
        expect(dateTableField.text()).toContain("日期表")
        const apply = () => wrapper.findAll("button").find((button) => button.text() === "应用时间智能")!
        const picker = wrapper.get('[data-scaffold-field="periodBaseMeasures"]').getComponent(ElSelect)
        const options = () => baseOptions(picker.get('[role="combobox"]').attributes("aria-controls")).map((option) => option.textContent)
        await picker.get(".el-select__wrapper").trigger("click")
        await flushPromises()
        expect(options()).toEqual(["Revenue已生成 1 项", "Cost已生成 1 项", "Revenue.03.PD"])
        setLocale("en-us")
        await flushPromises()
        expect(dateTableField.text()).toContain("Date table")
        expect(options()).toEqual(["Revenue1 generated", "Cost1 generated", "Revenue.03.PD"])
        setLocale("zh-cn")
        picker.vm.$emit("update:modelValue", ["Revenue", "Cost"])
        await flushPromises()
        expect(step.props("periods").templates).toEqual([])
        expect(apply().attributes("disabled")).toBeDefined()
        picker.vm.$emit("update:modelValue", ["Cost"])
        await flushPromises()
        expect(step.props("periods").templates).toEqual(["D2"])
        picker.vm.$emit("update:modelValue", ["Revenue"])
        await flushPromises()
        expect(step.props("periods").templates).toEqual(["D3"])
        step.props("periods").templates = []
        await apply().trigger("click")
        await flushPromises()
        expect(periodDialog().text()).toContain("Revenue previous day")
        expect(periodDialog().text()).not.toContain("Cost current value")
        await periodDialog()
            .findAll("button")
            .find((button) => button.text() === "取消")!
            .trigger("click")
        await flushPromises()
        expect(applied).toHaveLength(0)
        expect(step.props("periods").templates).toEqual([])
        await apply().trigger("click")
        await flushPromises()
        await periodDialog()
            .findAll("button")
            .find((button) => button.text() === "删除并应用")!
            .trigger("click")
        await flushPromises()
        expect(applied[0]).toMatchObject({ allowPeriodRemoval: true, periods: { baseMeasures: ["Revenue"], templates: [] } })
        expect(wrapper.emitted("updated")?.at(-1)?.[0]).toMatchObject({ hasPendingChanges: false, saveResult: { modelSaved: true, fileSaved: false } })
        expect(wrapper.find(".configuration-recovery").exists()).toBe(false)
        expect(apply().attributes("disabled")).toBeDefined()
        picker.vm.$emit("update:modelValue", ["Cost"])
        await flushPromises()
        expect(step.props("periods").templates).toEqual(["D2"])
        const periodsPanel = wrapper.get('[data-calendar-panel="periods"]')
        expect(periodsPanel.findAll<HTMLInputElement>('.scaffold-period-group input[type="checkbox"]:checked').map((input) => input.element.value)).toEqual([
            "D2",
        ])
        expect(periodsPanel.text()).not.toContain("已生成的时间智能度量值（1）")
        expect(periodsPanel.text()).not.toContain("单选时勾选框回显已有期间。取消勾选的已有期间在确认后删除。")
        expect(request.mock.calls.filter(([method]) => ["configuration.complete", "configuration.discard"].includes(method))).toHaveLength(0)
    } finally {
        wrapper.unmount()
        setLocale("zh-cn")
    }
})

it("多选精确缩减 51 项和部分期间, 确认全部移除对象后按模型回读更新下拉", async () => {
    const catalog = new ScaffoldMock().handle("scaffold.templates", {}) as Methods["scaffold.templates"]["result"]
    const initial = context()
    initial.details.tables[1]!.measures = ["Margin", "Revenue", "Cost", "Units"]
    const kept = ["D1", "D2", "D3"]
    const unitOutput = outputs("Units", ["D6"])
    initial.project.model.periodMeasures = [
        ...outputs(
            "Revenue",
            catalog.periods.map(({ id }) => id),
        ),
        ...outputs("Cost", ["D2", "D4", "D5"]),
        ...unitOutput,
    ]
    initial.details.periods = { ...initial.details.periods!, templates: catalog.periods.map(({ id }) => id) }
    let current = initial
    const applied: ModelConfigurationRequest[] = []
    const request = vi.fn((method: string, parameters: { request?: ModelConfigurationRequest }) => {
        if (method === "configuration.apply") {
            applied.push(parameters.request!)
            current = {
                ...initial,
                project: {
                    ...initial.project,
                    baselineId: "scoped-periods-after",
                    model: { ...initial.project.model, periodMeasures: [...outputs("Revenue", kept), ...outputs("Cost", kept), ...unitOutput] },
                    saveResult: { modelSaved: true, fileSaved: false, desktopSynchronized: true, message: "Committed" },
                },
            }
        }
        return {
            id: method,
            promise: Promise.resolve(method === "scaffold.templates" ? catalog : method === "calendar.preferences" ? { fields: ["Dates"] } : current),
        }
    })
    const wrapper = mount(ConfigurationPanel, {
        props: { bridge: { request } as unknown as BridgeClient, project: initial.project, section: "calendar", active: true },
    })
    try {
        await flushPromises()
        await wrapper.get('[role="tab"][id$="-periods"]').trigger("click")
        const step = wrapper.getComponent(CalendarStep)
        const picker = wrapper.get('[data-scaffold-field="periodBaseMeasures"]').getComponent(ElSelect)
        const options = () => baseOptions(picker.get('[role="combobox"]').attributes("aria-controls"))
        const optionLabels = () => options().map((option) => option.textContent)
        const apply = () => wrapper.findAll("button").find((button) => button.text() === "应用时间智能")!
        await picker.get(".el-select__wrapper").trigger("click")
        await flushPromises()
        expect(optionLabels()).toEqual(["Revenue已生成 51 项", "Cost已生成 3 项", "Units已生成 1 项", "Margin"])
        expect(step.props("periods").templates).toHaveLength(51)
        const costOption = options().find((option) => option.textContent === "Cost已生成 3 项")!
        await new DOMWrapper(costOption).trigger("click")
        await flushPromises()
        expect(step.props("periods").templates).toEqual([])
        expect(apply().attributes("disabled")).toBeDefined()
        const choosePeriod = (id: string) => wrapper.get<HTMLInputElement>(`.scaffold-period-group input[value="${id}"]`).setValue(true)
        await choosePeriod("D1")
        await choosePeriod("D2")
        await choosePeriod("D3")
        await apply().trigger("click")
        await flushPromises()
        expect(applied).toHaveLength(0)
        const names = periodDialog()
            .findAll("li")
            .map((item) => item.text())
        expect(names).toHaveLength(50)
        expect(names).toEqual(expect.arrayContaining(["Revenue D4", "Revenue Y4", "Cost D4", "Cost D5"]))
        expect(names).not.toContain("Revenue D1")
        expect(names).not.toContain("Units D6")
        await periodDialog()
            .findAll("button")
            .find((button) => button.text() === "取消")!
            .trigger("click")
        await flushPromises()
        expect(step.props("periods").templates).toEqual(kept)
        await apply().trigger("click")
        await flushPromises()
        await periodDialog()
            .findAll("button")
            .find((button) => button.text() === "删除并应用")!
            .trigger("click")
        await flushPromises()
        expect(applied).toMatchObject([{ allowPeriodRemoval: true, periods: { baseMeasures: ["Revenue", "Cost"], templates: kept } }])
        expect(optionLabels()).toEqual(["Revenue已生成 3 项", "Cost已生成 3 项", "Units已生成 1 项", "Margin"])
        picker.vm.$emit("update:modelValue", ["Revenue"])
        await flushPromises()
        expect(step.props("periods").templates).toEqual(kept)
    } finally {
        wrapper.unmount()
    }
})

it("未知提交保持配置只读, 确认重新读取后只请求 configuration.discard 并接受权威结果", async () => {
    let current = context()
    current.project.hasPendingChanges = true
    current.project.saveResult = {
        modelSaved: false,
        fileSaved: false,
        desktopSynchronized: false,
        errorCode: "EXECUTION_NEEDS_VERIFICATION",
        message: "提交结果待核验",
    }
    current.canWrite = false
    const request = vi.fn((method: string) => {
        if (method === "configuration.discard") current = context()
        return {
            id: method,
            promise: Promise.resolve(
                method === "scaffold.templates"
                    ? new ScaffoldMock().handle(method, {})
                    : method === "calendar.preferences"
                      ? { fields: ["Dates"], numberedColumns: true }
                      : current,
            ),
        }
    })
    const confirm = vi.spyOn(ElMessageBox, "confirm").mockResolvedValue("confirm" as MessageBoxData)
    const wrapper = mount(ConfigurationPanel, {
        props: { bridge: { request } as unknown as BridgeClient, project: current.project, section: "calendar", active: true },
    })
    try {
        await flushPromises()
        expect(
            wrapper
                .findAll("button")
                .find((button) => button.text() === "应用时间智能")
                ?.attributes("disabled"),
        ).toBeDefined()
        await wrapper
            .findAll("button")
            .find((button) => button.text() === "重新读取模型")!
            .trigger("click")
        await flushPromises()
        expect(request.mock.calls.filter(([method]) => method === "configuration.discard")).toHaveLength(1)
        expect(request.mock.calls.filter(([method]) => ["configuration.apply", "configuration.complete"].includes(method))).toHaveLength(0)
        expect(wrapper.find(".configuration-recovery").exists()).toBe(false)
    } finally {
        wrapper.unmount()
        confirm.mockRestore()
    }
})
