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

const mounted: VueWrapper[] = []
afterEach(() => {
    for (const wrapper of mounted.splice(0)) wrapper.unmount()
    vi.useRealTimers()
})

/** 以宿主边界替身提供目标和只读目录, 字段、锁及提交校验均运行真实组件. */
async function harness(operation: ConfigurationOperation = "measures", state = "editable", cached = true) {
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

it("辅助表沿当前目标和基线独立提交所选 ID 与 M 分组, 覆盖授权交给宿主", async () => {
    const { wrapper, applications, button, context } = await harness("auxiliary")
    expect(button.attributes("disabled")).toBeDefined()
    await wrapper.get('[data-template-group="Hour24"] input').setValue("  ")
    await wrapper.get("[data-template-select-all] input").setValue(true)
    expect(button.attributes("disabled")).toBeDefined()
    await wrapper.get('[data-template-group="Hour24"] input').setValue("")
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
            dwmqhyMarkers: { period: ".D.", startDate: ".开始日期", endDate: ".截至" },
            dwmqhyDate: { table: "Dates", column: "Date" },
            calculationGroupPrecedences: { Unit: 100, DWMQHY: 30 },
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
