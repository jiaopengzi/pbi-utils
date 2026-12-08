/**
 * FilePath    : pbi-utils\web\tests\app\ModelSecurityAndRelationships.test.ts
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 验证只读关系的筛选语义、角色权限原文、双语与刷新边界.
 */
import { mount } from "@vue/test-utils"
import { nextTick } from "vue"
import { expect, it } from "vitest"
import ModelSecurityAndRelationships from "@/app/ModelSecurityAndRelationships.vue"
import { previewProject } from "@/bridge/preview"
import { setLocale } from "@/i18n"

it("基数按 From、To 顺序以 1 和 * 展示, 关系表仅显示交叉筛选方向", async () => {
    const first = {
        name: "订单日期",
        fromTable: "订单",
        fromColumn: "日期",
        toTable: "日历",
        toColumn: "日期键",
        isActive: true,
        fromCardinality: "Many",
        toCardinality: "One",
        crossFilteringBehavior: "OneDirection",
        securityFilteringBehavior: "None",
    }
    const second = {
        ...first,
        name: "历史关系",
        isActive: false,
        fromCardinality: "One",
        toCardinality: "Many",
        crossFilteringBehavior: "BothDirections",
        securityFilteringBehavior: "OneDirection",
    }
    const relationships = [first, second, { ...first, name: "多对多", toCardinality: "Many" }, { ...second, name: "一对一", toCardinality: "One" }]
    const model = { ...previewProject.model, relationshipCount: relationships.length, relationships }
    const wrapper = mount(ModelSecurityAndRelationships, { props: { model } })
    try {
        const headers = wrapper.findAll("thead th")
        const rows = wrapper.findAll("tbody tr")
        expect(headers.map((cell) => cell.text())).toEqual(["源字段", "交叉筛选方向", "目标字段", "基数", "状态", "关系名称"])
        expect(rows[0]!.findAll("td").map((cell) => cell.text())).toEqual(["订单[日期]", "← 单向", "日历[日期键]", "*:1", "已启用", "订单日期"])
        expect(rows[1]!.findAll("td").map((cell) => cell.text())).toEqual(["订单[日期]", "↔ 双向", "日历[日期键]", "1:*", "未启用", "历史关系"])
        expect(rows.map((row) => row.findAll("td")[3]!.text())).toEqual(["*:1", "1:*", "*:*", "1:1"])
        setLocale("en-us")
        await nextTick()
        expect(wrapper.get("table").attributes("aria-label")).toBe("Relationships")
        expect(headers.map((cell) => cell.text())).toEqual(["From field", "Cross-filter direction", "To field", "Cardinality", "State", "Relationship name"])
        expect(rows[1]!.findAll("td").map((cell) => cell.text())).toEqual(["订单[日期]", "↔ Both", "日历[日期键]", "1:*", "Inactive", "历史关系"])
    } finally {
        wrapper.unmount()
    }
})

it("按角色分组多张表, 省略默认权限并保留非默认权限和 DAX 原文", async () => {
    const filterExpression = '[日期] >= dt"2026-12-09"\n    && [地区] <> "<b>"'
    const roles = [
        {
            name: "区域主管",
            description: "仅限本区域",
            modelPermission: "Read",
            tablePermissions: [
                {
                    table: "日历",
                    filterExpression,
                    metadataPermission: "Default",
                    columnPermissions: [],
                },
                {
                    table: "客户",
                    filterExpression: null,
                    metadataPermission: "Default",
                    columnPermissions: [{ column: "内部编码", metadataPermission: "None" }],
                },
                { table: "成本", filterExpression: null, metadataPermission: "None", columnPermissions: [] },
            ],
        },
        { name: "管理员", description: null, modelPermission: "Administrator", tablePermissions: [] },
    ]
    const model = { ...previewProject.model, roleCount: 2, roles }
    const wrapper = mount(ModelSecurityAndRelationships, { props: { model } })
    try {
        const groups = wrapper.findAll<HTMLDetailsElement>("details.role-group")
        expect(groups.map((group) => group.element.open)).toEqual([false, false])
        expect(groups[0]!.get("summary").text()).toContain("区域主管")
        expect(groups[0]!.get("summary").text()).toContain("3 张表")
        expect(groups[0]!.text()).toContain("仅限本区域")
        expect(groups[0]!.text()).not.toMatch(/模型权限 · 读取|元数据权限 · 默认|行筛选表达式/)
        const rows = groups[0]!.findAll(".role-table-row")
        expect(rows.map((row) => row.get("strong").text())).toEqual(["日历", "客户", "成本"])
        expect(rows[0]!.get("code").element.textContent).toBe(filterExpression)
        expect(rows[1]!.get("dt").text()).toBe("内部编码")
        expect(rows[1]!.get("dd").text()).toBe("访问受限")
        expect(rows[1]!.text()).toContain("无行筛选")
        expect(rows[1]!.find("button").exists()).toBe(false)
        expect(rows[2]!.text()).toContain("元数据访问受限")
        expect(groups[1]!.text()).toContain("未定义表权限")
        expect(wrapper.find("input, textarea, [contenteditable], code b").exists()).toBe(false)
        groups[0]!.element.open = true
        setLocale("en-us")
        await nextTick()
        expect(groups[0]!.element.open).toBe(true)
        expect(groups[0]!.get("summary").text()).toContain("Tables (3)")
        expect(groups[1]!.get("summary").text()).toContain("Model permission · Administrator")
        expect(rows[0]!.get("code").element.textContent).toBe(filterExpression)
        await wrapper.setProps({ model: { ...model, roleCount: 1, roles: roles.slice(1) } })
        expect(wrapper.get<HTMLDetailsElement>("details.role-group").element.open).toBe(true)
        await wrapper.setProps({ model: { ...model, roleCount: 0, roles: [] } })
        expect(wrapper.text()).toContain("This model has no roles.")
        expect(wrapper.text()).not.toContain("区域主管")
        await wrapper.setProps({ model, limited: true })
        expect(wrapper.text()).toContain("This connection does not provide role information.")
        expect(wrapper.text()).not.toContain("区域主管")
        expect(wrapper.text()).not.toContain("(0)")
    } finally {
        wrapper.unmount()
    }
})
