/**
 * FilePath    : pbi-utils\web\tests\app\ModelTableDeletion.test.ts
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 验证所选表删除走单批次编辑, 防止旧基线重绑、远端写入、取消提前解锁与迟到污染.
 */
import { expect, it } from "vitest"
import { flushPromises } from "@vue/test-utils"
import { BridgeClient, type ProjectSnapshot } from "@/bridge/client"
import { setLocale } from "@/i18n"
import { MockTransport } from "@/bridge/mock"
import { previewProject } from "@/bridge/preview"
import { selectTable, setupTables, tablesProject } from "./ModelTablesPanel.support"

/** 创建本测试可编辑的独立本机目标, 不代表发现真实 Desktop 实例. */
function desktop(): ProjectSnapshot {
    const project = tablesProject()
    project.connection = { kind: "desktop", label: "isolated", instanceId: "isolated-desktop", modelId: "model" }
    return project
}

it("只删除所选表, 先读权威同基线再发一个完整批次并保持共享锁", async () => {
    const test = await setupTables({ project: desktop() })
    const { wrapper, project, sent, send, cleanup } = test
    try {
        expect(wrapper.get(".table-delete-button").attributes("disabled")).toBeDefined()
        await selectTable(wrapper, "销售")
        await wrapper.get(".table-delete-button").trigger("click")
        expect(sent).toHaveLength(1)
        expect(sent[0]!.method).toBe("project.inspect")
        expect(wrapper.get(".table-export-button").attributes("disabled")).toBeDefined()
        send({ id: sent[0]!.id, result: project })
        await flushPromises()
        expect(sent).toHaveLength(2)
        expect(sent[1]).toMatchObject({
            method: "model.edit",
            params: { operation: "table.deleteBatch", objectName: "tables", property: "items", table: "" },
        })
        expect(JSON.parse(sent[1]!.params.value as string)).toEqual({ projectId: project.projectId, baselineId: project.baselineId, tables: ["销售"] })
        const saved = { ...project, baselineId: "deleted", model: { ...project.model, tables: [project.model.tables[1]!] } }
        send({ id: sent[1]!.id, result: saved })
        await flushPromises()
        expect(wrapper.emitted("updated")?.at(-1)).toEqual([saved])
        expect(wrapper.emitted("busy")?.at(-1)).toEqual([false])
        await wrapper.setProps({ project: saved })
        await flushPromises()
        expect(wrapper.find('[aria-label="选择表 销售"]').exists()).toBe(false)
        expect(wrapper.get(".table-delete-button").attributes("disabled")).toBeDefined()
    } finally {
        cleanup()
    }
})

it("切换同工程同基线下的模型后, 同名表须重新选择才能导出或删除", async () => {
    const { wrapper, project, sent, cleanup } = await setupTables({ project: desktop() })
    try {
        await selectTable(wrapper, "销售")
        await wrapper.setProps({ project: { ...project, connection: { ...project.connection!, modelId: "different-model" } } })
        await flushPromises()
        expect(wrapper.get<HTMLInputElement>('[aria-label="选择表 销售"] input').element.checked).toBe(false)
        expect(wrapper.get(".table-delete-button").attributes("disabled")).toBeDefined()
        expect(wrapper.get(".table-export-button").attributes("disabled")).toBeDefined()
        await wrapper.get(".table-delete-button").trigger("click")
        expect(sent).toHaveLength(0)
    } finally {
        cleanup()
    }
})

it("编辑入口仅定位编辑器, 不提交模型; 在途操作不发出定位事件", async () => {
    const { wrapper, sent, cleanup } = await setupTables({ project: desktop() })
    try {
        await wrapper.get(".table-edit-button").trigger("click")
        expect(wrapper.emitted("edit")).toHaveLength(1)
        expect(sent).toHaveLength(0)
        await wrapper.setProps({ locked: true })
        await wrapper.get(".table-edit-button").trigger("click")
        expect(wrapper.emitted("edit")).toHaveLength(1)
        expect(wrapper.get(".table-delete-button").element.closest(".table-export-toolbar")).toBeNull()
    } finally {
        cleanup()
    }
})

it.each(["ssas-xmla", "powerbi-service"] as const)("%s 只读时隐藏删除, 保留可用导出", async (kind) => {
    const project = tablesProject()
    project.connection = { kind, label: kind }
    const { wrapper, sent, cleanup } = await setupTables({ project })
    try {
        await selectTable(wrapper, "销售")
        expect(wrapper.find(".table-delete-button").exists()).toBe(false)
        expect(wrapper.find(".local-date-delete-button").exists()).toBe(false)
        expect(wrapper.get(".table-export-button").attributes("disabled")).toBeUndefined()
        expect(sent).toHaveLength(0)
    } finally {
        cleanup()
    }
})

it("本地离线和无数据列的表可选择删除, 导出仍保持真实不可用", async () => {
    const project = tablesProject()
    project.connection = { kind: "pbip", label: "PBIP" }
    project.model.tables[0]!.columns = []
    const { wrapper, sent, send, cleanup } = await setupTables({ project })
    try {
        await selectTable(wrapper, "销售")
        expect(wrapper.get(".table-delete-button").attributes("disabled")).toBeUndefined()
        expect(wrapper.get(".table-export-button").attributes("disabled")).toBeDefined()
        await wrapper.get(".table-export-button").trigger("click")
        expect(sent).toHaveLength(0)
        await wrapper.get(".table-delete-button").trigger("click")
        await flushPromises()
        expect(sent[0]!.method).toBe("model.edit")
        expect(document.body.querySelector<HTMLButtonElement>(".operation-message button")).not.toBeNull()
        send({ id: sent[0]!.id, result: project })
        await flushPromises()
    } finally {
        cleanup()
    }
})

it.each(["selected-baseline", "authoritative-baseline"])("%s 变化拒绝破坏性选择自动重绑", async (change) => {
    const { wrapper, project, sent, send, cleanup } = await setupTables({ project: desktop() })
    try {
        await selectTable(wrapper, "销售")
        const fresh = { ...project, baselineId: "external" }
        if (change === "selected-baseline") {
            await wrapper.setProps({ project: fresh })
            await flushPromises()
        }
        await wrapper.get(".table-delete-button").trigger("click")
        await flushPromises()
        if (change === "authoritative-baseline") {
            expect(sent[0]!.method).toBe("project.inspect")
            send({ id: sent[0]!.id, result: fresh })
            await flushPromises()
            expect(wrapper.emitted("updated")?.at(-1)).toEqual([fresh])
        }
        expect(sent.filter((request) => request.method === "model.edit")).toHaveLength(0)
        expect(document.body.textContent).toContain("模型已变化, 请刷新后重新选择要删除的表")
        expect(wrapper.get<HTMLInputElement>('[aria-label="选择表 销售"] input').element.checked).toBe(true)
    } finally {
        cleanup()
    }
})

it("取消确认后仍等待原请求终态, 不发删除批次; 提交阶段不再提供可用取消", async () => {
    const { wrapper, project, sent, send, cleanup } = await setupTables({ project: desktop() })
    try {
        await selectTable(wrapper, "销售")
        await wrapper.get(".table-delete-button").trigger("click")
        await flushPromises()
        document.body.querySelector<HTMLButtonElement>(".operation-message button")!.click()
        await flushPromises()
        expect(sent[1]).toMatchObject({ method: "request.cancel", params: { requestId: sent[0]!.id } })
        send({ id: sent[1]!.id, result: { accepted: true } })
        await flushPromises()
        expect(wrapper.emitted("busy")?.at(-1)).toEqual([true])
        send({ id: sent[0]!.id, result: project })
        await flushPromises()
        expect(sent.filter((request) => request.method === "model.edit")).toHaveLength(0)
        expect(wrapper.emitted("busy")?.at(-1)).toEqual([false])
        await wrapper.get(".table-delete-button").trigger("click")
        send({ id: sent[2]!.id, result: project })
        await flushPromises()
        send({ requestPhase: { requestId: sent[3]!.id, phase: "committing" } })
        await flushPromises()
        expect(document.body.querySelector<HTMLButtonElement>(".operation-message button")!.disabled).toBe(true)
        send({ id: sent[3]!.id, result: project })
        await flushPromises()
    } finally {
        cleanup()
    }
})

it("基线变化后重新选择单张表不会静默继承旧选择", async () => {
    const { wrapper, project, sent, send, cleanup } = await setupTables({ project: desktop() })
    try {
        await selectTable(wrapper, "销售")
        const fresh = { ...project, baselineId: "external" }
        await wrapper.setProps({ project: fresh })
        await flushPromises()
        await selectTable(wrapper, "另一张表")
        expect(wrapper.get<HTMLInputElement>('[aria-label="选择表 销售"] input').element.checked).toBe(false)
        await wrapper.get(".table-delete-button").trigger("click")
        send({ id: sent[0]!.id, result: fresh })
        await flushPromises()
        expect(JSON.parse(sent[1]!.params.value as string)).toEqual({ projectId: fresh.projectId, baselineId: "external", tables: ["另一张表"] })
        send({ id: sent[1]!.id, result: fresh })
        await flushPromises()
    } finally {
        cleanup()
    }
})

it("写失败保留选择, 回读未知提交状态, 不重放删除", async () => {
    const { wrapper, project, sent, send, cleanup } = await setupTables({ project: desktop() })
    try {
        await selectTable(wrapper, "销售")
        await wrapper.get(".table-delete-button").trigger("click")
        send({ id: sent[0]!.id, result: project })
        await flushPromises()
        send({ id: sent[1]!.id, error: { code: "EXECUTION_NEEDS_VERIFICATION", message: "需要核验" } })
        await flushPromises()
        expect(document.querySelector(".app-feedback-message")).toBeNull()
        expect(sent[2]!.method).toBe("project.inspect")
        const pending = { ...project, hasPendingChanges: true }
        send({ id: sent[2]!.id, result: pending })
        await flushPromises()
        expect(wrapper.emitted("updated")?.at(-1)).toEqual([pending])
        expect(document.querySelector(".app-feedback-message")).toBeNull()
        expect(wrapper.get<HTMLInputElement>('[aria-label="选择表 销售"] input').element.checked).toBe(true)
        expect(sent.filter((request) => request.method === "model.edit")).toHaveLength(1)
    } finally {
        cleanup()
    }
})

it.each(["target", "unmount"])("%s 后旧请求不更新新目标或报告完成", async (change) => {
    const { wrapper, project, sent, send, unmount, cleanup } = await setupTables({ project: desktop() })
    try {
        await selectTable(wrapper, "销售")
        await wrapper.get(".table-delete-button").trigger("click")
        send({ id: sent[0]!.id, result: project })
        await flushPromises()
        if (change === "target") await wrapper.setProps({ project: { ...project, projectId: "different" } })
        else unmount()
        expect(sent[2]).toMatchObject({ method: "request.cancel", params: { requestId: sent[1]!.id } })
        send({ id: sent[2]!.id, result: { accepted: true } })
        send({ id: sent[1]!.id, result: { ...project, model: { ...project.model, tables: [] } } })
        await flushPromises()
        expect(wrapper.emitted("updated")).toBeUndefined()
    } finally {
        cleanup()
    }
})

it("删除请求收到取消确认仍锁定至原终态与权威回读结束", async () => {
    const { wrapper, project, sent, send, cleanup } = await setupTables({ project: desktop() })
    try {
        await selectTable(wrapper, "销售")
        await wrapper.get(".table-delete-button").trigger("click")
        send({ id: sent[0]!.id, result: project })
        await flushPromises()
        document.body.querySelector<HTMLButtonElement>(".operation-message button")!.click()
        await flushPromises()
        expect(sent[2]).toMatchObject({ method: "request.cancel", params: { requestId: sent[1]!.id } })
        send({ id: sent[2]!.id, result: { accepted: true } })
        await flushPromises()
        expect(wrapper.emitted("busy")?.at(-1)).toEqual([true])
        send({ id: sent[1]!.id, error: { code: "CANCELLED", message: "已取消保存, 未写入模型" } })
        await flushPromises()
        expect(sent[3]!.method).toBe("project.inspect")
        expect(wrapper.emitted("busy")?.at(-1)).toEqual([true])
        send({ id: sent[3]!.id, result: project })
        await flushPromises()
        expect(wrapper.emitted("busy")?.at(-1)).toEqual([false])
        expect(wrapper.get<HTMLInputElement>('[aria-label="选择表 销售"] input').element.checked).toBe(true)
    } finally {
        cleanup()
    }
})

it("显式浏览器模拟删除所选表及其度量值, 明确返回未提交真实模型的模拟回执", async () => {
    const bridge = new BridgeClient(new MockTransport())
    try {
        const project = await bridge.request("project.inspect", {}).promise
        const result = await bridge.request("model.edit", {
            operation: "table.deleteBatch",
            objectName: "tables",
            property: "items",
            value: JSON.stringify({ projectId: project.projectId, baselineId: project.baselineId, tables: ["销售"] }),
            table: "",
        }).promise
        expect(result.model.tables.some((table) => table.name === "销售")).toBe(false)
        expect(result.model.measures.some((measure) => measure.table === "销售")).toBe(false)
        expect(result.saveResult?.message).toContain("浏览器模拟保存结果")
        expect(previewProject.model.tables.some((table) => table.name === "销售")).toBe(true)
    } finally {
        bridge.dispose()
    }
})

it("依赖阻止整批删除时仅展示可关闭的引用清单, 保留名称和选择", async () => {
    const { wrapper, project, sent, send, cleanup } = await setupTables({ project: desktop() })
    try {
        await selectTable(wrapper, "销售")
        await wrapper.get(".table-delete-button").trigger("click")
        send({ id: sent[0]!.id, result: project })
        await flushPromises()
        const detail = "- 销售 ← 统计 / <金额>"
        send({
            id: sent[1]!.id,
            error: { code: "TABLE_REFERENCED", message: "所选表仍有模型依赖或无法安全核实引用，未删除任何表。请先检查以下对象。\n" + detail },
        })
        await flushPromises()
        expect(sent).toHaveLength(2)
        expect(document.querySelector(".app-feedback-message")).toBeNull()
        expect(document.body.textContent).toContain("未删除任何表")
        setLocale("en-us")
        await flushPromises()
        expect(document.body.textContent).toContain("No tables were deleted")
        expect(document.body.textContent).toContain(detail)
        document.querySelector<HTMLButtonElement>(".el-dialog__footer button")!.click()
        setLocale("zh-cn")
        await flushPromises()
        expect(wrapper.get<HTMLInputElement>('[aria-label="选择表 销售"] input').element.checked).toBe(true)
        expect(sent.filter((request) => request.method === "model.edit")).toHaveLength(1)
    } finally {
        cleanup()
    }
})

/** 同时放入普通表、模板、空后缀和大小写不同的本地日期表, 验证清理范围只由完整模型决定. */
function dateProject() {
    const project = desktop()
    for (const name of ["LocalDateTable_one", "localdatetable_TWO", "LocalDateTable_", "LocalDateTable_   ", "DateTableTemplate_1", "OtherLocalDateTable_1"])
        project.model.tables.push({ ...structuredClone(project.model.tables[0]!), name, localDateReport: { status: "clear", references: [] } })
    return project
}

it.each([true, false])("移除冗余日期表独立于搜索和勾选 (%s), 整批只发一次且清理后隐藏", async (selected) => {
    const { wrapper, project, sent, send, cleanup } = await setupTables({ project: dateProject() })
    try {
        if (selected) await selectTable(wrapper, "销售")
        await wrapper.get(".table-search-toolbar input").setValue("销售")
        const button = wrapper.get(".local-date-delete-button")
        expect(button.text()).toBe("移除冗余日期表")
        expect(button.attributes("disabled")).toBeUndefined()
        await button.trigger("click")
        expect(wrapper.get(".table-delete-button").attributes("disabled")).toBeDefined()
        send({ id: sent[0]!.id, result: project })
        await flushPromises()
        expect(sent[1]).toMatchObject({
            method: "model.edit",
            params: { operation: "table.removeLocalDateTables", objectName: "tables", property: "items", table: "" },
        })
        const tables = ["LocalDateTable_one", "localdatetable_TWO"]
        expect(JSON.parse(sent[1]!.params.value as string)).toEqual({ projectId: project.projectId, baselineId: project.baselineId, tables })
        const saved = {
            ...project,
            baselineId: "cleaned",
            model: { ...project.model, tables: project.model.tables.filter((table) => !tables.includes(table.name)) },
        }
        send({ id: sent[1]!.id, result: saved })
        await flushPromises()
        await wrapper.setProps({ project: saved })
        await flushPromises()
        expect(wrapper.find(".local-date-delete-button").exists()).toBe(false)
        expect(wrapper.get<HTMLInputElement>('[aria-label="选择表 销售"] input').element.checked).toBe(selected)
        expect(sent).toHaveLength(2)
    } finally {
        cleanup()
    }
})

it("无匹配表时隐藏入口, 同目标刷新后按完整模型显示", async () => {
    const { wrapper, cleanup } = await setupTables({ project: desktop() })
    try {
        expect(wrapper.find(".local-date-delete-button").exists()).toBe(false)
        await wrapper.setProps({ project: dateProject() })
        expect(wrapper.find(".local-date-delete-button").exists()).toBe(true)
    } finally {
        cleanup()
    }
})

it("保留关系任一端的日期表, 只发送孤立表, 全有关联时仅展示两端字段和状态", async () => {
    const project = dateProject()
    const link = {
        name: "order",
        fromTable: "销售",
        fromColumn: "下单日期",
        toTable: "LocalDateTable_one",
        toColumn: "Date",
        isActive: true,
        fromCardinality: "Many",
        toCardinality: "One",
        crossFilteringBehavior: "OneDirection",
        securityFilteringBehavior: "None",
    }
    project.model.relationships = [
        link,
        { ...link, name: "delivery", fromTable: "LocalDateTable_one", fromColumn: "Day", toTable: "销售", toColumn: "发货日期", isActive: false },
    ]
    project.model.relationshipCount = 2
    const { wrapper, sent, send, cleanup } = await setupTables({ project })
    try {
        await wrapper.get(".local-date-delete-button").trigger("click")
        send({ id: sent[0]!.id, result: project })
        await flushPromises()
        expect(JSON.parse(sent[1]!.params.value as string).tables).toEqual(["localdatetable_TWO"])
        const saved = {
            ...project,
            baselineId: "cleaned",
            model: { ...project.model, tables: project.model.tables.filter((table) => table.name !== "localdatetable_TWO") },
        }
        send({ id: sent[1]!.id, result: saved })
        await flushPromises()
        await wrapper.setProps({ project: saved })
        await flushPromises()
        await wrapper.get(".local-date-delete-button").trigger("click")
        send({ id: sent[2]!.id, result: saved })
        await flushPromises()
        expect(sent.map((item) => item.method)).toEqual(["project.inspect", "model.edit", "project.inspect"])
        const dialog = document.querySelector(".el-dialog")!
        expect(dialog.textContent).toContain("没有可移除")
        expect(dialog.textContent).toContain("LocalDateTable_one")
        expect(dialog.textContent).toContain("销售[下单日期]")
        expect(dialog.textContent).toContain("销售[发货日期]")
        expect(dialog.textContent).toContain("[Day]")
        expect(dialog.textContent).toContain("未启用")
        expect(dialog.querySelectorAll(".el-dialog__footer button")).toHaveLength(1)
        setLocale("en-us")
        await flushPromises()
        expect(dialog.textContent).toContain("Inactive")
        dialog.querySelector<HTMLButtonElement>(".el-dialog__footer button")!.click()
        await flushPromises()
        expect(sent).toHaveLength(3)
    } finally {
        setLocale("zh-cn")
        cleanup()
    }
})

it("仅未启用关系也保护日期表, 其他依赖阻止删除时仍可查看保留名单", async () => {
    const project = dateProject()
    project.model.relationships = [
        {
            name: "inactive",
            fromTable: "LOCALDATETABLE_ONE",
            fromColumn: "Date",
            toTable: "销售",
            toColumn: "开票时间",
            isActive: false,
            fromCardinality: "One",
            toCardinality: "Many",
            crossFilteringBehavior: "OneDirection",
            securityFilteringBehavior: "None",
        },
    ]
    project.model.relationshipCount = 1
    const { wrapper, sent, send, cleanup } = await setupTables({ project })
    try {
        await wrapper.get(".local-date-delete-button").trigger("click")
        send({ id: sent[0]!.id, result: project })
        await flushPromises()
        expect(JSON.parse(sent[1]!.params.value as string).tables).toEqual(["localdatetable_TWO"])
        send({ id: sent[1]!.id, error: { code: "TABLE_REFERENCED", message: "localdatetable_TWO ← 销售 / 金额" } })
        await flushPromises()
        const dialog = document.querySelector(".el-dialog")!
        expect(dialog.textContent).toContain("localdatetable_TWO ← 销售 / 金额")
        expect(dialog.textContent).toContain("销售[开票时间]")
        expect(dialog.textContent).toContain("未启用")
        expect(sent).toHaveLength(2)
    } finally {
        cleanup()
    }
})

it("只忽略宿主核实的配套关系, 同时存在独立关系的表和自动绑定都保留", async () => {
    const project = dateProject()
    const auto = {
        name: "automatic",
        fromTable: "销售",
        fromColumn: "下单日期",
        toTable: "LocalDateTable_one",
        toColumn: "Date",
        isActive: true,
        fromCardinality: "Many",
        toCardinality: "One",
        crossFilteringBehavior: "OneDirection",
        securityFilteringBehavior: "None",
        localDateVariationTable: "LOCALDATETABLE_ONE",
    }
    project.model.relationships = [
        auto,
        { ...auto, name: "alsoAutomatic", fromColumn: "发货日期", toTable: "localdatetable_TWO", localDateVariationTable: "localdatetable_TWO" },
        { ...auto, name: "manual", fromColumn: "开票日期", toTable: "localdatetable_TWO", localDateVariationTable: null, isActive: false },
    ]
    project.model.relationshipCount = 3
    const { wrapper, sent, send, cleanup } = await setupTables({ project })
    try {
        await wrapper.get(".local-date-delete-button").trigger("click")
        send({ id: sent[0]!.id, result: project })
        await flushPromises()
        expect(JSON.parse(sent[1]!.params.value as string).tables).toEqual(["LocalDateTable_one"])
        send({ id: sent[1]!.id, error: { code: "TABLE_REFERENCED", message: "LocalDateTable_one ← 销售 / 金额" } })
        await flushPromises()
        const dialog = document.querySelector(".el-dialog")!
        expect(dialog.textContent).toContain("销售[开票日期]")
        expect(dialog.textContent).not.toContain("销售[发货日期]")
        expect(dialog.textContent).not.toContain("销售[下单日期]")
    } finally {
        cleanup()
    }
})

it.each(["desktop", "pbip"] as const)("%s 清理每次重读同基线报表, 图表使用和缺少核验结果的表都保留", async (kind) => {
    const project = dateProject()
    if (kind === "pbip") {
        project.projectPath = "sample.pbip"
        project.connection = { kind, label: "sample" }
    }
    const link = {
        name: "used",
        fromTable: "销售",
        fromColumn: "图表日期",
        toTable: "LocalDateTable_one",
        toColumn: "Date",
        isActive: true,
        fromCardinality: "Many",
        toCardinality: "One",
        crossFilteringBehavior: "OneDirection",
        securityFilteringBehavior: "None",
        localDateVariationTable: "LocalDateTable_one",
    }
    project.model.relationships = [
        link,
        {
            ...link,
            name: "unknown",
            fromTable: "localdatetable_TWO",
            fromColumn: "Date",
            toTable: "销售",
            toColumn: "待核实日期",
            localDateVariationTable: "localdatetable_TWO",
        },
    ]
    project.model.relationshipCount = 2
    const fresh = structuredClone(project)
    fresh.model.tables.find((item) => item.name === "LocalDateTable_one")!.localDateReport = { status: "used", references: ["销售页 / <月度图>"] }
    delete fresh.model.tables.find((item) => item.name === "localdatetable_TWO")!.localDateReport
    const { wrapper, sent, send, cleanup } = await setupTables({ project })
    try {
        await wrapper.get(".local-date-delete-button").trigger("click")
        expect(sent[0]!.method).toBe("project.inspect")
        send({ id: sent[0]!.id, result: fresh })
        await flushPromises()
        const dialog = document.querySelector(".el-dialog")!
        expect(dialog.textContent).toContain("销售页 / <月度图>")
        expect(dialog.textContent).toContain("销售[图表日期]")
        expect(dialog.textContent).toContain("销售[待核实日期]")
        expect(fresh.model.tables.find((item) => item.name === "LocalDateTable_one")!.localDateReport?.references).toEqual(["销售页 / <月度图>"])
        expect(dialog.textContent).toContain("localdatetable_TWO")
        expect(dialog.textContent).toContain("无法核实")
        expect(dialog.textContent).toContain("PBIR")
        expect(sent).toHaveLength(1)
        dialog.querySelector<HTMLButtonElement>(".el-dialog__footer button")!.click()
        await flushPromises()
        await wrapper.get(".local-date-delete-button").trigger("click")
        fresh.model.tables.find((item) => item.name === "localdatetable_TWO")!.localDateReport = { status: "clear", references: [] }
        send({ id: sent[1]!.id, result: fresh })
        await flushPromises()
        expect(JSON.parse(sent[2]!.params.value as string).tables).toEqual(["localdatetable_TWO"])
        send({ id: sent[2]!.id, error: { code: "CANCELLED", message: "已取消" } })
        await flushPromises()
    } finally {
        cleanup()
    }
})

it("关系信息不完整时停止, 不将未知关系视作孤立", async () => {
    const project = dateProject()
    project.model.relationshipCount = null
    const { wrapper, sent, send, cleanup } = await setupTables({ project })
    try {
        await wrapper.get(".local-date-delete-button").trigger("click")
        send({ id: sent[0]!.id, result: project })
        await flushPromises()
        expect(sent).toHaveLength(1)
        expect(document.body.textContent).toContain("未提供关系信息")
    } finally {
        cleanup()
    }
})

it("清理预检发现基线变化只更新快照, 不改绑新名单或提交", async () => {
    const { wrapper, project, sent, send, cleanup } = await setupTables({ project: dateProject() })
    try {
        await wrapper.get(".local-date-delete-button").trigger("click")
        send({ id: sent[0]!.id, result: { ...project, baselineId: "other" } })
        await flushPromises()
        expect(sent).toHaveLength(1)
        expect(document.body.textContent).toContain("模型已变化")
    } finally {
        cleanup()
    }
})

it("清理遇到待核验或外部锁时禁用, 不发预检或写入", async () => {
    const { wrapper, project, sent, cleanup } = await setupTables({ project: dateProject() })
    try {
        const button = wrapper.get(".local-date-delete-button")
        await wrapper.setProps({ locked: true })
        expect(button.attributes("disabled")).toBeDefined()
        await button.trigger("click")
        await wrapper.setProps({ locked: false, project: { ...project, hasPendingChanges: true } })
        expect(button.attributes("disabled")).toBeDefined()
        await button.trigger("click")
        expect(sent).toHaveLength(0)
    } finally {
        cleanup()
    }
})
