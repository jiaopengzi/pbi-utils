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

it("按 From、To 顺序展示基数, 单向筛选从 To 指向 From, 安全筛选与交叉筛选独立", async () => {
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
    const model = { ...previewProject.model, relationshipCount: 2, relationships: [first, second] }
    const wrapper = mount(ModelSecurityAndRelationships, { props: { model } })
    try {
        const rows = wrapper.findAll("tbody tr")
        expect(rows[0]!.findAll("td").map((cell) => cell.text())).toEqual(["订单[日期]", "← 单向", "日历[日期键]", "N:1", "已启用", "无", "订单日期"])
        expect(rows[1]!.findAll("td").map((cell) => cell.text())).toEqual(["订单[日期]", "↔ 双向", "日历[日期键]", "1:N", "未启用", "← 单向", "历史关系"])
        setLocale("en-us")
        await nextTick()
        expect(wrapper.get("table").attributes("aria-label")).toBe("Relationships")
        expect(rows[1]!.text()).toContain("Inactive")
        expect(rows[1]!.text()).toContain("← Single")
        expect(rows[1]!.text()).toContain("历史关系")
    } finally {
        wrapper.unmount()
    }
})

it("分角色展示原始行筛选、表列权限与空权限, 更新为空或不可用时清除旧内容", async () => {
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
                    columnPermissions: [{ column: "内部编码", metadataPermission: "None" }],
                },
            ],
        },
        { name: "管理员", description: null, modelPermission: "Administrator", tablePermissions: [] },
    ]
    const model = { ...previewProject.model, roleCount: 2, roles }
    const wrapper = mount(ModelSecurityAndRelationships, { props: { model } })
    try {
        const cards = wrapper.findAll("article")
        expect(cards[0]!.text()).toContain("区域主管")
        expect(cards[0]!.text()).toContain("模型权限 · 读取")
        expect(cards[0]!.text()).toContain("仅限本区域")
        expect(cards[0]!.text()).toContain("表 · 日历")
        expect(cards[0]!.text()).toContain("元数据权限 · 默认")
        expect(cards[0]!.get("dt").text()).toContain("内部编码")
        expect(cards[0]!.get("dd").text()).toContain("元数据权限 · 无")
        expect(cards[0]!.get("code").element.textContent).toBe(filterExpression)
        expect(cards[1]!.text()).toContain("未定义表权限")
        expect(wrapper.find("input, textarea, [contenteditable], code b").exists()).toBe(false)
        setLocale("en-us")
        await nextTick()
        expect(cards[1]!.text()).toContain("Model permission · Administrator")
        expect(cards[0]!.get("code").element.textContent).toBe(filterExpression)
        await wrapper.setProps({ model: { ...model, roleCount: 0, roles: [] } })
        expect(wrapper.text()).toContain("This model has no roles.")
        expect(wrapper.text()).not.toContain("区域主管")
        await wrapper.setProps({ model: { ...model, roleCount: null, relationshipCount: null, roles: [] } })
        expect(wrapper.text()).toContain("This connection does not provide role information.")
        expect(wrapper.text()).not.toContain("(0)")
    } finally {
        wrapper.unmount()
    }
})
