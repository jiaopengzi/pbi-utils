/**
 * FilePath    : pbi-utils\web\tests\features\configuration\ConfigurationPanel.activation.test.ts
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 验证模型配置无需段落开关, 旧草稿保留并独立应用, 只读和在途锁仍生效.
 */
import { afterEach, expect, it, vi } from "vitest"
import { flushPromises, mount, type VueWrapper } from "@vue/test-utils"
import { markRaw } from "vue"
import type { BridgeClient, ConfigurationContext, Methods } from "@/bridge/client"
import { previewProject } from "@/bridge/preview"
import ConfigurationPanel from "@/features/configuration/ConfigurationPanel.vue"
import ConfigurationFields from "@/features/configuration/ConfigurationFields.vue"
import CalendarStep from "@/features/scaffold/CalendarStep.vue"
import UdfStep from "@/features/scaffold/UdfStep.vue"
import MeasuresEditor from "@/features/scaffold/MeasuresEditor.vue"
import DwmqhyDateFields from "@/features/scaffold/DwmqhyDateFields.vue"
import { createConfigurationDraft, type ConfigurationOperation } from "@/features/configuration/draft"
import { configurationDrafts } from "@/features/configuration/session"
import { bindTemplateMeasureDraft } from "@/features/configuration/templateMeasureDraft"
import { ScaffoldMock } from "@/features/scaffold/scaffoldMock"
import { setLocale } from "@/i18n"

const mounted: VueWrapper[] = []
afterEach(() => {
    for (const wrapper of mounted.splice(0)) wrapper.unmount()
    vi.useRealTimers()
    setLocale("zh-cn")
})

/** 以宿主边界替身提供目标和只读目录, 字段、锁及提交校验均运行真实组件. */
async function harness(operation: ConfigurationOperation = "measures", state = "editable", cached = true, prepare?: (context: ConfigurationContext) => void) {
    vi.useFakeTimers()
    const context: ConfigurationContext = {
        targetId: "activation-target",
        project: { ...structuredClone(previewProject), hasPendingChanges: state === "pending" },
        details: {
            tables: [
                { name: "Dates", columns: [{ name: "Date", dataType: "DateTime" }], measures: [], isDate: true },
                { name: "Sales", columns: [], measures: ["Revenue"], isDate: false },
            ],
            defaultDateTable: "Dates",
            defaultDateColumn: "Date",
            defaultMeasureTable: "Sales",
        },
        canWrite: state !== "readonly",
        canGenerateSample: false,
        canUseMeasureConfig: false,
        measureConfiguration: {
            mode: "tmdl",
            measures: [{ name: "SourceFact", value: "1", enabled: true, dataCategory: "Uncategorized", description: "宿主原值", displayFolder: "" }],
        },
        measureConfigurationRevision: null,
        configMeasures: null,
        measureConfigUnavailableReason: "layout",
        isCreatedTarget: false,
        isSimulation: true,
    }
    prepare?.(context)
    const applications: Methods["configuration.apply"]["params"][] = []
    const request = vi.fn((method: string, params: unknown) => {
        let result: unknown
        if (method === "scaffold.templates") result = new ScaffoldMock().handle(method, {})
        else if (method === "configuration.context") result = structuredClone(context)
        else if (method === "udf.sources") result = { items: [] }
        else if (method === "configuration.apply") {
            applications.push(JSON.parse(JSON.stringify(params)) as Methods["configuration.apply"]["params"])
            result = structuredClone(context)
        } else if (method === "request.cancel") result = { accepted: true }
        else throw new Error(`Unexpected activation request: ${method}`)
        return { id: `${method}-${request.mock.calls.length}`, promise: Promise.resolve(result) }
    })
    const bridge = markRaw({ request } as unknown as BridgeClient)
    const draft = createConfigurationDraft("zh-cn")
    // 缓存表达已从宿主读取后发生的未保存编辑, 先建立来源基线再写入用户旧草稿.
    bindTemplateMeasureDraft(draft, context, [])
    draft.measures = [{ name: "SavedDraft", value: "1", enabled: false, dataCategory: "Uncategorized", description: "保留说明", displayFolder: "" }]
    draft.periods = { ...draft.periods, dateTable: "Dates", dateColumn: "Date", measureTable: "Sales", baseMeasures: ["Revenue"], templates: ["D1"] }
    draft.udfs = [{ source: "local", packageId: "a".repeat(32), functions: ["Saved.Function"], baseline: "b".repeat(64), version: "1.0.0" }]
    if (cached) configurationDrafts(bridge).set(context.targetId, draft)
    const wrapper = mount(ConfigurationPanel, {
        props: {
            bridge,
            project: context.project,
            section: operation === "periods" ? "calendar" : operation,
            active: true,
            externalLocked: state === "external",
        },
        global: { stubs: { CodeEditor: operation === "auxiliary" ? false : { props: ["modelValue"], template: "<pre>{{ modelValue }}</pre>" } } },
    })
    mounted.push(wrapper)
    await flushPromises()
    if (operation === "periods") await wrapper.get('[role="tab"][id$="-periods"]').trigger("click")
    const labels = {
        auxiliary: "应用所选辅助表",
        measures: "写入模板度量值",
        calendar: "应用日期表",
        periods: "应用时间智能",
        udfs: "导入所选 UDF",
        sample: "应用模拟数据",
    }
    const button = wrapper.findAll("button").find((item) => item.text() === labels[operation])!
    return { wrapper, draft, applications, button, bridge, context }
}

it.each(["measures", "calendar", "periods", "udfs"] as const)("旧草稿关闭的 %s 在模型页直接可编辑并独立应用, 不显示段落开关", async (operation) => {
    const { wrapper, draft, applications, button } = await harness(operation)
    expect(wrapper.find('section[id$="-measures"] [data-optional]').exists()).toBe(false)
    expect(wrapper.find('section[id$="-udfs"] [data-optional]').exists()).toBe(false)
    expect(wrapper.find("[data-calendar-panel] [data-optional]").exists()).toBe(false)
    expect(wrapper.find('section[id$="-sample"] [data-optional]').exists()).toBe(true)
    expect([draft.measuresEnabled, draft.calendarEnabled, draft.periodsEnabled, draft.udfsEnabled]).toEqual([true, true, true, true])
    expect(draft.sampleEnabled).toBe(false)
    if (operation === "measures") {
        const row = wrapper.get(".scaffold-measures tbody tr")
        expect(row.get("input").attributes("disabled")).toBeUndefined()
        expect((row.get('[aria-label="启用 1"] input[type="checkbox"]').element as HTMLInputElement).checked).toBe(false)
        await row.get("input").setValue("EditedDraft")
    } else if (operation === "udfs") expect(wrapper.getComponent(UdfStep).props("disabled")).toBe(false)
    else expect(wrapper.getComponent(CalendarStep).props(operation === "calendar" ? "calendarEnabled" : "periodsEnabled")).toBe(true)
    if (operation !== "calendar") draft.calendar.endYear = draft.calendar.startYear - 1
    if (operation !== "measures") draft.measures[0]!.name = ""
    await button.trigger("click")
    await flushPromises()
    expect(applications).toHaveLength(1)
    const request = applications[0]!.request
    for (const section of ["sample", "measures", "calendar", "periods", "udfs"] as const) expect(request[section] === null).toBe(section !== operation)
    if (operation === "measures") expect(request.measures).toMatchObject([{ name: "EditedDraft", enabled: false, description: "保留说明" }])
    expect(draft.udfs[0]?.functions).toEqual(["Saved.Function"])
})

it("新模型的模板度量直接启用, 每行启用开关仍保留", async () => {
    const { wrapper, button } = await harness("measures", "editable", false)
    expect(wrapper.getComponent(MeasuresEditor).props("disabled")).toBe(false)
    expect(wrapper.findAll('.scaffold-measures .el-checkbox input[type="checkbox"]').length).toBeGreaterThan(0)
    expect(button.attributes("disabled")).toBeUndefined()
})

it.each(
    (["auxiliary", "measures", "calendar", "periods", "udfs"] as const).flatMap((operation) =>
        ["readonly", "pending", "external"].map((state) => ({ operation, state })),
    ),
)("模型 $operation 默认启用仍服从 $state 限制", async ({ operation, state }) => {
    const { wrapper, applications, button } = await harness(operation, state)
    const fields = {
        auxiliary: "[data-template-select-all] input",
        measures: ".scaffold-measures tbody tr input",
        calendar: '[data-scaffold-field="tableName"] input',
        periods: '[data-scaffold-field="periodFolder"] input',
        udfs: '[data-test="udf-source"] input',
    }
    expect(wrapper.get(fields[operation]).attributes("disabled")).toBeDefined()
    expect(button.attributes("disabled")).toBeDefined()
    await button.trigger("click")
    await flushPromises()
    expect(applications).toHaveLength(0)
})

it("模型四段草稿在同目标刷新、页面重挂、换目标再切回时保留, 段内 false 不被启用归一覆盖", async () => {
    const fixture = await harness("calendar")
    const { draft, bridge, context } = fixture
    draft.calendar.numberedColumns = false
    draft.calendar.fields = ["Dates", "Year", "YearShort"]
    draft.calendar.overrides = [{ date: "2026-10-01", status: "假期" as const, description: "保留覆盖" }]
    draft.periods.templates = []
    draft.periods.folder = "保留期间目录"
    const firstProject = { ...context.project }
    fixture.wrapper.unmount()
    mounted.splice(mounted.indexOf(fixture.wrapper), 1)
    const wrapper = mount(ConfigurationPanel, {
        props: { bridge, project: firstProject, section: "calendar", active: true },
        global: { stubs: { CodeEditor: { props: ["modelValue"], template: "<pre>{{ modelValue }}</pre>" } } },
    })
    mounted.push(wrapper)
    await flushPromises()
    expect(wrapper.getComponent(ConfigurationFields).props("draft")).toBe(draft)
    context.project = { ...firstProject, baselineId: "same-target-refreshed" }
    await wrapper.setProps({ project: context.project })
    await flushPromises()
    expect(wrapper.getComponent(ConfigurationFields).props("draft")).toBe(draft)
    context.targetId = "other-target"
    context.project = { ...firstProject, projectId: "other-project", baselineId: "other-baseline" }
    await wrapper.setProps({ project: context.project })
    await flushPromises()
    const other = wrapper.getComponent(ConfigurationFields).props("draft")
    expect(other).not.toBe(draft)
    expect(other.calendar.overrides).toEqual([])
    expect(other.calendar.fields).not.toContain("YearShort")
    other.periods.folder = "其他目标目录"
    context.targetId = "activation-target"
    context.project = { ...firstProject, baselineId: "first-target-returned" }
    await wrapper.setProps({ project: context.project })
    await flushPromises()
    expect(wrapper.getComponent(ConfigurationFields).props("draft")).toBe(draft)
    expect([draft.measuresEnabled, draft.calendarEnabled, draft.periodsEnabled, draft.udfsEnabled]).toEqual([true, true, true, true])
    expect(draft.measures[0]?.enabled).toBe(false)
    expect(draft.calendar.numberedColumns).toBe(false)
    expect(draft.calendar.fields).toEqual(["Dates", "Year", "YearShort"])
    expect(wrapper.find('.calendar-fields__choice input[value="YearShort"]:checked').exists()).toBe(true)
    expect(draft.calendar.overrides).toEqual([{ date: "2026-10-01", status: "假期" as const, description: "保留覆盖" }])
    expect(draft.periods).toMatchObject({ templates: [], folder: "保留期间目录" })
    expect(draft.udfs[0]).toMatchObject({ functions: ["Saved.Function"] })
})

it.each(["zh-cn", "en-us"] as const)("%s 辅助表更新并保存报表后仅提示刷新计算项, GUI 不代替用户授权保存", async (locale) => {
    const { button, applications, context } = await harness("auxiliary", "editable", false, (value) => {
        value.isSimulation = false
        value.project.projectPath = "model://desktop"
        value.project.connection = { kind: "desktop", label: "Power BI Desktop" }
        value.project.model.existingAuxiliaryIds = ["Unit"]
    })
    setLocale(locale)
    context.project = {
        ...context.project,
        saveResult: { modelSaved: true, fileSaved: true, desktopSynchronized: true, message: "模型和报表已保存，Power BI Desktop 已重新加载报表引用。" },
    }
    await button.trigger("click")
    await flushPromises()
    expect(applications).toHaveLength(1)
    expect(applications[0]!.request).not.toHaveProperty("allowReportSave")
    const feedback = document.querySelector(".el-message--success")?.textContent
    expect(feedback).toContain(locale === "zh-cn" ? "已重新加载报表引用" : "reloaded the report references")
    expect(feedback).toContain(locale === "zh-cn" ? "刷新" : "Refresh")
    expect(feedback).not.toContain(locale === "zh-cn" ? "保存报表" : "save the report")
})

it("已有辅助表和命名查询按目录回显, 两组按实际标记独立选中数值项, 同基线保留手动取消", async () => {
    const { wrapper, button, applications, context } = await harness("auxiliary", "editable", false, ({ project }) => {
        const model = project.model
        model.existingAuxiliaryIds = ["RefreshTime", "TypeDetails", "Unit", "DWMQHY", "Unknown"]
        model.tables.push({ name: "mqhy", description: null, columns: [], partitionKinds: [], isHidden: false })
        model.auxiliarySettings = {
            templateQueryGroups: { MQHY: "", TypeDetails: "说明" },
            unitMarker: ".Scale",
            dwmqhyMarkers: { period: ".P.", startDate: ".Start", endDate: ".End" },
            dwmqhyDate: { table: "Dates", column: "Date" },
        }
        const amount = model.measures.find(({ name }) => name === "销售额")!
        model.measures.push(
            { ...amount, name: "金额.Scale.P." },
            { ...amount, name: "订单.Scale" },
            { ...amount, name: "目标.p." },
            { ...amount, name: "文本.Scale.P.", isCalculationGroupBase: false },
            { ...amount, name: "工具提示.指标", displayFolder: "期间提示", isCalculationGroupBase: false },
        )
    })
    const checked = (id: string) => wrapper.get<HTMLInputElement>('[data-template-query="' + id + '"] input').element.checked
    expect(checked("Hour24")).toBe(false)
    for (const id of ["MQHY", "RefreshTime", "TypeDetails", "Unit", "DWMQHY"]) expect(checked(id)).toBe(true)
    expect(wrapper.get<HTMLInputElement>('[data-template-group="MQHY"] input').element.value).toBe("")
    expect(wrapper.get<HTMLInputElement>('[data-template-group="TypeDetails"] input').element.value).toBe("说明")
    expect(wrapper.get<HTMLInputElement>('[data-scaffold-field="dwmqhyFolder"] input').element.value).toBe("期间提示")
    const values = (id: string) =>
        wrapper
            .get('[data-calculation-bases="' + id + '"]')
            .getComponent({ name: "ElSelect" })
            .props("modelValue")
    expect(values("Unit")).toEqual(["金额.Scale.P.", "订单.Scale"])
    expect(values("DWMQHY")).toEqual(["金额.Scale.P."])
    expect(applications).toHaveLength(0)
    await wrapper.get('[data-template-query="Unit"] input').setValue(false)
    await wrapper.setProps({ active: false })
    await wrapper.setProps({ active: true })
    await flushPromises()
    expect(checked("Unit")).toBe(false)
    await button.trigger("click")
    await flushPromises()
    expect(applications[0]?.request.templateQueries).toEqual(["MQHY", "RefreshTime", "TypeDetails", "DWMQHY"])
    expect(applications[0]?.request).not.toHaveProperty("unitMarker")
    context.project.baselineId = "reread"
    context.project.model.existingAuxiliaryIds = ["Unit"]
    context.project.model.measures = context.project.model.measures.filter(({ name }) => name !== "订单.Scale")
    await wrapper.setProps({ project: structuredClone(context.project) })
    await flushPromises()
    expect(checked("Unit")).toBe(true)
    expect(values("Unit")).toEqual(["金额.Scale.P."])
    expect(checked("DWMQHY")).toBe(false)
    expect(wrapper.find(".tooltip-names").exists()).toBe(false)
})

it("计算组仅回显完整的点分隔标记, 跳过同前缀业务词, 继续寻找后续完整标记", async () => {
    const { wrapper } = await harness("auxiliary", "editable", false, ({ project }) => {
        const model = project.model
        model.existingAuxiliaryIds = ["Unit", "DWMQHY"]
        model.auxiliarySettings = {
            templateQueryGroups: {},
            unitMarker: ".单位",
            dwmqhyMarkers: { period: ".D", startDate: ".开始日期", endDate: ".结束日期" },
        }
        const amount = model.measures.find(({ name }) => name === "销售额")!
        for (const name of [
            "产品数量.单位.D",
            "产品数量.单位.Data",
            "产品数量.单位成本.D",
            "产品.Data.d.数量",
            "产品.D1",
            "产品.D.",
            "产品数量.单位.D.其他内容",
            "产品数量.D.单位.其他内容",
            "产品数量.单位.d",
        ])
            model.measures.push({ ...amount, name })
    })
    const values = (id: string) =>
        wrapper
            .get('[data-calculation-bases="' + id + '"]')
            .getComponent({ name: "ElSelect" })
            .props("modelValue")
    expect(values("Unit")).toEqual(["产品数量.单位.D", "产品数量.单位.Data", "产品数量.单位.D.其他内容", "产品数量.D.单位.其他内容", "产品数量.单位.d"])
    expect(values("DWMQHY")).toEqual(["产品数量.单位.D", "产品数量.单位成本.D", "产品.D.", "产品数量.单位.D.其他内容", "产品数量.D.单位.其他内容"])
})

it.each(["Unit", "DWMQHY"] as const)("手动改名后按 %s 逐组核对, 采用名称或恢复公式均需主动应用且不沿用旧基线确认", async (group) => {
    const unit = group === "Unit"
    const detected = unit ? ".单位变更" : ".D1D."
    const configured = unit ? ".单位" : ".D2D."
    const measure = unit ? "毛利.单位变更.D2D." : "毛利.单位.D1D."
    const { wrapper, button, applications, context } = await harness("auxiliary", "editable", false, ({ project }) => {
        const model = project.model
        model.existingAuxiliaryIds = ["Unit", "DWMQHY"]
        model.measures.push({ ...model.measures.find(({ name }) => name === "销售额")!, name: measure })
        model.auxiliarySettings = {
            templateQueryGroups: {},
            unitMarker: ".单位",
            dwmqhyMarkers: { period: ".D2D.", startDate: ".开始日期", endDate: ".结束日期" },
            dwmqhyDate: { table: "Dates", column: "Date" },
            markerDifferences: [{ group, marker: detected, measures: [measure] }],
        }
    })
    const alert = wrapper.get('[data-marker-review="' + group + '"]')
    const selection = wrapper.get('[data-calculation-bases="' + group + '"]').getComponent({ name: "ElSelect" })
    const field = wrapper.get<HTMLInputElement>('[data-scaffold-field="' + (unit ? "unitMarker" : "dwmqhyPeriodMarker") + '"] input')
    expect(alert.text()).toContain(measure)
    expect(alert.text()).toContain(configured)
    expect(field.element.value).toBe(configured)
    expect(button.attributes("disabled")).toBeDefined()
    expect(selection.props("modelValue")).toEqual([])
    await alert
        .findAll("button")
        .find((item) => item.text() === "采用 " + detected)!
        .trigger("click")
    expect(field.element.value).toBe(detected)
    expect(selection.props("modelValue")).toEqual([measure])
    expect(button.attributes("disabled")).toBeUndefined()
    expect(applications).toHaveLength(0)
    await field.setValue(".手写.")
    expect(button.attributes("disabled")).toBeDefined()
    await alert
        .findAll("button")
        .find((item) => item.text().includes("按公式"))!
        .trigger("click")
    expect(field.element.value).toBe(configured)
    await button.trigger("click")
    await flushPromises()
    expect(applications[0]?.request.reconcileMarkerGroups).toEqual([group])
    expect(applications[0]?.request.calculationGroupBaseMeasures?.[group]).toEqual([measure])
    context.project.baselineId = "fresh"
    await wrapper.setProps({ project: structuredClone(context.project) })
    await flushPromises()
    expect(button.attributes("disabled")).toBeDefined()
    expect(selection.props("modelValue")).toEqual([])
    await wrapper.get('[data-template-query="' + group + '"] input').setValue(false)
    expect(button.attributes("disabled")).toBeUndefined()
})

it("辅助表沿当前目标和基线独立提交所选 ID 与 M 分组, 覆盖授权交给宿主", async () => {
    const { wrapper, applications, button, context } = await harness("auxiliary")
    expect(button.attributes("disabled")).toBeDefined()
    const picker = (id: string) => wrapper.get('[data-calculation-bases="' + id + '"]').getComponent({ name: "ElSelect" })
    expect(picker("Unit").props("disabled")).toBe(true)
    expect(wrapper.find(".tooltip-names").exists()).toBe(false)
    await wrapper.get('[data-template-group="Hour24"] input').setValue("  ")
    await wrapper.get("[data-template-select-all] input").setValue(true)
    expect(button.attributes("disabled")).toBeDefined()
    await wrapper.get('[data-template-group="Hour24"] input').setValue("")
    expect(picker("Unit").props("disabled")).toBe(false)
    for (const id of ["Unit", "DWMQHY"]) {
        const toolbar = wrapper.get('[data-template-query="' + id + '"]').element.closest(".template-query-toolbar")!
        const marker = id === "Unit" ? "unitMarker" : "dwmqhyPeriodMarker"
        expect(toolbar.querySelector('[data-scaffold-field="' + marker + '"] label')?.textContent).toBe("度量值名称标记")
        expect(toolbar.nextElementSibling?.getAttribute("data-calculation-bases")).toBe(id)
        expect(picker(id).props("maxCollapseTags")).toBe(6)
    }
    expect(wrapper.get(".dwmqhy-settings").find(".tooltip-names").exists()).toBe(true)
    await picker("Unit").vm.$emit("update:modelValue", ["销售额"])
    expect(picker("DWMQHY").props("modelValue")).toEqual([])
    await picker("DWMQHY").vm.$emit("update:modelValue", ["不可用"])
    expect(picker("DWMQHY").props("modelValue")).toEqual([])
    await picker("DWMQHY").vm.$emit("update:modelValue", ["销售额"])
    expect(wrapper.findAll(".tooltip-names .el-tag").map((item) => item.text())).toEqual([
        "工具提示.指标",
        "工具提示.开始日期",
        "工具提示.结束日期",
        "工具提示.指标说明",
    ])
    const folder = wrapper.get<HTMLInputElement>('[data-scaffold-field="dwmqhyFolder"] input')
    expect(folder.element.value).toBe("DWMQHY")
    await folder.setValue(" ")
    expect(folder.attributes("aria-invalid")).toBe("true")
    await folder.setValue("期间提示")
    const marker = wrapper.get('[data-scaffold-field="unitMarker"] input')
    expect((marker.element as HTMLInputElement).value).toBe(".单位")
    await marker.setValue("   ")
    expect(button.attributes("disabled")).toBeDefined()
    await marker.setValue(' 量"级 ')
    const dateColumn = wrapper.getComponent(DwmqhyDateFields).getComponent({ name: "ElSelect" })
    expect(dateColumn.props("modelValue")).toBe("")
    expect(dateColumn.props("disabled")).toBe(false)
    expect(button.attributes("disabled")).toBeDefined()
    await dateColumn.vm.$emit("update:modelValue", JSON.stringify(["Dates", "Date"]))
    const dwmqhyEnd = wrapper.get<HTMLInputElement>('[data-scaffold-field="dwmqhyEndDateMarker"] input')
    expect(dwmqhyEnd.element.value).toBe(".结束日期")
    await dwmqhyEnd.setValue("")
    expect(button.attributes("disabled")).toBeDefined()
    await dwmqhyEnd.setValue(".d.")
    expect(dwmqhyEnd.attributes("aria-invalid")).toBeUndefined()
    await dwmqhyEnd.setValue(".D")
    expect(button.attributes("disabled")).toBeDefined()
    expect(dwmqhyEnd.attributes("aria-invalid")).toBe("true")
    expect(wrapper.get('[data-scaffold-field="dwmqhyPeriodMarker"] input').attributes("aria-invalid")).toBe("true")
    expect(wrapper.get('[data-template-copy="DWMQHY"]').attributes("disabled")).toBeDefined()
    await dwmqhyEnd.setValue(".截至")
    expect(dwmqhyEnd.attributes("aria-invalid")).toBeUndefined()
    expect(button.attributes("disabled")).toBeUndefined()
    const unitPriority = wrapper.get<HTMLInputElement>('[data-calculation-precedence="Unit"] input')
    const periodPriority = wrapper.get<HTMLInputElement>('[data-calculation-precedence="DWMQHY"] input')
    expect([unitPriority.element.value, periodPriority.element.value]).toEqual(["90", "60"])
    await unitPriority.setValue("100")
    await periodPriority.setValue("100")
    expect(button.attributes("disabled")).toBeDefined()
    expect(periodPriority.attributes("aria-invalid")).toBe("true")
    expect(wrapper.get('[data-template-copy="DWMQHY"]').attributes("disabled")).toBeDefined()
    expect(wrapper.get('[data-template-copy="Unit"]').attributes("disabled")).toBeDefined()
    await periodPriority.setValue("30")
    expect(button.attributes("disabled")).toBeUndefined()
    await wrapper.get('button[aria-expanded][aria-label*="Unit"]').trigger("click")
    const preview = wrapper.get('[data-lang="tmdl"] .cm-content')
    expect(preview.get(".pbi-code-keyword").text()).toBe("table")
    expect(preview.text()).toContain("precedence: 100")
    expect(preview.findAll(".pbi-code-dax.pbi-code-function").map((token) => token.text())).toContain("SELECTEDMEASURE")
    expect(preview.attributes("aria-readonly")).toBe("true")
    await button.trigger("click")
    await flushPromises()
    expect(applications).toHaveLength(1)
    const [input] = applications
    expect(input).toMatchObject({
        targetId: context.targetId,
        baselineId: context.project.baselineId,
        section: "auxiliary",
        request: {
            templateQueries: ["Hour24", "MQHY", "RefreshTime", "TypeDetails", "Unit", "DWMQHY"],
            templateQueryGroups: { Hour24: "", MQHY: "model", RefreshTime: "model", TypeDetails: "config" },
            unitMarker: ' 量"级 ',
            dwmqhyMarkers: { period: ".D", startDate: ".开始日期", endDate: ".截至" },
            dwmqhyDate: { table: "Dates", column: "Date" },
            calculationGroupPrecedences: { Unit: 100, DWMQHY: 30 },
            calculationGroupBaseMeasures: { Unit: ["销售额"], DWMQHY: ["销售额"] },
            dwmqhyFolder: "期间提示",
            measures: null,
            calendar: null,
            periods: null,
            udfs: null,
            sample: null,
        },
    })
    expect(input!.request.templateQueryGroups).not.toHaveProperty("Unit")
    expect(input!.request.templateQueryGroups).not.toHaveProperty("DWMQHY")
    expect(input!.request).not.toHaveProperty("allowAuxiliaryReplacement")
    await wrapper.get('[data-template-query="Unit"] input').setValue(false)
    await wrapper.get('[data-template-query="DWMQHY"] input').setValue(false)
    await button.trigger("click")
    await flushPromises()
    expect(applications).toHaveLength(2)
    expect(applications[1]!.request).not.toHaveProperty("unitMarker")
    expect(applications[1]!.request).not.toHaveProperty("dwmqhyMarkers")
    expect(applications[1]!.request).not.toHaveProperty("dwmqhyDate")
    expect(applications[1]!.request).not.toHaveProperty("calculationGroupPrecedences")
    expect(applications[1]!.request).not.toHaveProperty("calculationGroupBaseMeasures")
    expect(applications[1]!.request).not.toHaveProperty("dwmqhyFolder")
    expect(wrapper.find(".tooltip-names").exists()).toBe(false)
    expect(dwmqhyEnd.element.value).toBe(".截至")
})

it("应用前完整基线变化撤销辅助表选择并保留分组, 不重放到新基线", async () => {
    const { wrapper, applications, button, context } = await harness("auxiliary")
    await wrapper.get('[data-template-group="Hour24"] input').setValue("分析")
    const marker = wrapper.get('[data-scaffold-field="unitMarker"] input')
    await marker.setValue("标记")
    const dateColumn = wrapper.getComponent(DwmqhyDateFields).getComponent({ name: "ElSelect" })
    const selectedDate = JSON.stringify(["Dates", "Date"])
    await dateColumn.vm.$emit("update:modelValue", selectedDate)
    await wrapper.get("[data-template-select-all] input").setValue(true)
    context.project = { ...context.project, baselineId: "updated-independently" }
    await button.trigger("click")
    await flushPromises()
    expect(applications).toHaveLength(0)
    expect(wrapper.emitted("updated")?.at(-1)?.[0]).toMatchObject({ baselineId: "updated-independently" })
    expect((wrapper.get("[data-template-select-all] input").element as HTMLInputElement).checked).toBe(false)
    expect((wrapper.get('[data-template-group="Hour24"] input').element as HTMLInputElement).value).toBe("分析")
    expect((marker.element as HTMLInputElement).value).toBe("标记")
    expect(dateColumn.props("modelValue")).toBe("")
    await wrapper.setProps({ project: context.project })
    await flushPromises()
    expect(dateColumn.props("modelValue")).toBe(selectedDate)
})
