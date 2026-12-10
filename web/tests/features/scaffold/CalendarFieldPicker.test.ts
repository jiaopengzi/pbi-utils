/**
 * FilePath    : pbi-utils\web\tests\features\scaffold\CalendarFieldPicker.test.ts
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 验证全部字段可见, 清空保留目标锁, 混合历史别名完整显示.
 */
import { expect, it } from "vitest"
import { mount } from "@vue/test-utils"
import CalendarFieldPicker from "@/features/scaffold/CalendarFieldPicker.vue"
import { calendarFields } from "@/features/scaffold/calendarFields"
import { ElCheckboxGroup } from "element-plus"
it("71字段平铺, 保留旧别名和锁定原因, 清空后保留必需字段", async () => {
    const wrapper = mount(CalendarFieldPicker, {
        props: {
            calendar: {
                kind: "simple",
                startYear: 2025,
                endYear: 2025,
                tableName: "Calendar",
                overrides: [],
                fields: ["Dates", "Day", "Status"],
                numberedColumns: true,
            },
            disabled: false,
            capability: {
                tableName: "Calendar",
                mode: "existing",
                fields: ["Dates", "Day"],
                columns: [
                    { field: "Dates", name: "日期" },
                    { field: "Dates", name: "C01_Dates" },
                ],
                lockedFields: [{ field: "Day", reason: "保留用户引用" }],
            },
        },
    })
    expect(wrapper.findAll(".calendar-fields__choice")).toHaveLength(71)
    expect(wrapper.text()).toContain("日期 / C01_Dates")
    expect(wrapper.text()).toContain("保留用户引用")
    const buttons = wrapper.findAll("button")
    expect(buttons.map((button) => button.text())).toEqual(["推荐 15 字段", "简单 5 字段", "全部字段", "清空"])
    await buttons[3]!.trigger("click")
    expect(wrapper.emitted("change")?.[0]).toEqual([["Dates", "Day"], true])
    wrapper.unmount()
})
it("单字段增删更新当前选择并保留既有锁列", async () => {
    const wrapper = mount(CalendarFieldPicker, {
        props: {
            calendar: { kind: "simple", startYear: 2025, endYear: 2025, tableName: "Calendar", overrides: [], fields: ["Dates", "Day"] },
            disabled: false,
            capability: { tableName: "Calendar", mode: "existing", fields: ["Dates", "Day"], columns: [], lockedFields: [{ field: "Day", reason: "已存在" }] },
        },
    })
    wrapper.findAllComponents(ElCheckboxGroup).at(-1)!.vm.$emit("update:modelValue", ["Dates", "Day", "Status"])
    expect(wrapper.emitted("change")?.[0]).toEqual([["Dates", "Day", "Status"], false])
    wrapper.unmount()
})

it("已有标准字段随编号选择覆盖显示, 人工别名保持且提示完整覆盖语义", async () => {
    const calendar = { kind: "simple", startYear: 2025, endYear: 2025, tableName: "Calendar", overrides: [], fields: ["Dates", "Year"], numberedColumns: false }
    const wrapper = mount(CalendarFieldPicker, {
        props: {
            calendar,
            disabled: false,
            capability: {
                tableName: "Calendar",
                mode: "existing",
                fields: ["Dates", "Year"],
                columns: [
                    { field: "Dates", name: "C01_Dates" },
                    { field: "Year", name: "C28_Year" },
                    { field: "Year", name: "自定义年" },
                    { field: "Year", name: "C90_Year" },
                ],
                lockedFields: [],
            },
        },
    })
    try {
        expect(wrapper.text()).toContain("已有标准日期列按当前编号选择覆盖")
        expect(wrapper.text()).not.toContain("新增字段加编号")
        expect(
            wrapper
                .findAll(".calendar-fields__choice")
                .find((field) => field.text().includes("日期"))
                ?.text(),
        ).not.toContain("C01_Dates")
        expect(wrapper.text()).toContain("Year / 自定义年 / C90_Year")
        await wrapper.setProps({ calendar: { ...calendar, numberedColumns: true } })
        expect(wrapper.text()).toContain("C01_Dates")
        expect(wrapper.text()).toContain("C34_Year / 自定义年 / C90_Year")
    } finally {
        wrapper.unmount()
    }
})

it("日期搜索匹配双语含义和技术名, 筛选期间修改保留隐藏选择与必选列", async () => {
    const calendar = { kind: "simple", startYear: 2025, endYear: 2025, tableName: "Calendar", overrides: [], fields: ["Dates", "Day", "Year"] }
    const wrapper = mount(CalendarFieldPicker, { props: { calendar, disabled: false } })
    try {
        const search = wrapper.get('input[aria-label="搜索日期字段"]')
        await search.setValue("C02_Day")
        await search.trigger("keydown", { key: "Enter" })
        expect(wrapper.findAll(".calendar-fields__choice").filter((item) => (item.element as HTMLElement).style.display !== "none")).toHaveLength(1)
        await wrapper.get('.calendar-fields__choice input[value="Day"]').setValue(false)
        expect(wrapper.emitted("change")?.at(-1)?.[0]).toEqual(["Dates", "Year"])
        await search.setValue("星期")
        await search.trigger("keydown", { key: "Enter" })
        expect(wrapper.findAll(".calendar-fields__choice").filter((item) => (item.element as HTMLElement).style.display !== "none").length).toBeGreaterThan(1)
        await search.setValue("weekday")
        await search.trigger("keydown", { key: "Enter" })
        expect(
            wrapper
                .findAll(".calendar-fields__choice")
                .some((item) => (item.element as HTMLElement).style.display !== "none" && item.text().includes("WeekDay")),
        ).toBe(true)
        await search.setValue("不存在的字段")
        await search.trigger("keydown", { key: "Enter" })
        expect(wrapper.text()).toContain("没有匹配的日期字段")
        expect(wrapper.emitted("change")).toHaveLength(1)
        await search.setValue("")
        expect(wrapper.findAll(".calendar-fields__choice").filter((item) => (item.element as HTMLElement).style.display !== "none")).toHaveLength(71)
        expect((wrapper.get('input[value="Dates"]').element as HTMLInputElement).disabled).toBe(true)
    } finally {
        wrapper.unmount()
    }
})

it.each([false, true])("目录来自宿主=%s 时, 两位年份和描述在同一分组直接跟随对应字段", async (fromHost) => {
    const calendar = {
        kind: "simple",
        startYear: 2025,
        endYear: 2025,
        tableName: "Calendar",
        overrides: [],
        fields: ["Dates", "Year", "YearShort"],
        numberedColumns: true,
    }
    const wrapper = mount(CalendarFieldPicker, {
        props: { calendar, disabled: false, fields: fromHost ? structuredClone(calendarFields) : undefined },
    })
    try {
        const pairs = [
            ["YearWeek", 13],
            ["YearMonthM", 20],
            ["YearMonth", 23],
            ["YearQuarterQ", 27],
            ["YearQuarter", 29],
            ["YearHalf", 33],
            ["Year", 35],
            ["LunarYear", 71],
        ] as const
        for (const [id, shortNumber] of pairs) {
            const original = wrapper.get(`input[value="${id}"]`).element.closest(".calendar-fields__choice")
            const short = original?.nextElementSibling
            expect(short?.querySelector("input")?.value).toBe(`${id}Short`)
            expect(original?.textContent).toContain(`C${shortNumber - 1}_${id}`)
            expect(short?.textContent).toContain(`C${shortNumber}_${id}Short`)
        }
        const status = wrapper.get('input[value="Status"]').element.closest(".calendar-fields__choice")
        const description = status?.nextElementSibling
        expect(status?.textContent).toContain("C63_Status")
        expect(description?.querySelector("input")?.value).toBe("Description")
        expect(description?.textContent).toContain("C64_Description")
        const groups = wrapper.findAll(".calendar-fields__group")
        expect(groups.slice(-2).map((group) => group.get("h4").text())).toEqual(["状态与描述", "农历"])
        expect(groups[0]?.classes()).not.toContain("calendar-fields__group--separated")
        expect(groups.slice(1).every((group) => group.classes("calendar-fields__group--separated"))).toBe(true)
        await wrapper.setProps({ calendar: { ...calendar, numberedColumns: false } })
        const abbreviatedYear = wrapper.get('input[value="YearShort"]:checked').element.closest(".calendar-fields__choice")
        expect(abbreviatedYear?.textContent).toContain("YearShort")
        expect(abbreviatedYear?.textContent).not.toContain("C35_YearShort")
        expect(wrapper.find('input[value="Year"]:checked').exists()).toBe(true)
        const search = wrapper.get('input[aria-label="搜索日期字段"]')
        await search.setValue("LunarYear")
        await search.trigger("keydown", { key: "Enter" })
        expect(groups.at(-1)?.classes()).not.toContain("calendar-fields__group--separated")
    } finally {
        wrapper.unmount()
    }
})
