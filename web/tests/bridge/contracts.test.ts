/**
 * FilePath    : pbi-utils\web\tests\bridge\contracts.test.ts
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 使用共享样例验证 TypeScript 请求字段与响应关联契约.
 */

import { expect, it } from "vitest"
import { MockTransport } from "@/bridge/mock"
import fixtures from "../../../tests/contracts/bridge.json"
import { BridgeClient, type Methods, type Transport } from "@/bridge/client"
import { mockTemplateQueries as templateQueries } from "@/features/scaffold/mockTemplateQueries"

/** 与 C# dispatcher 共用的实际结果和错误样例, 旧基线仍允许声明字段. */
interface ContractFixture {
    id: string
    method: string
    params: unknown
    expectedField?: string
    result?: unknown
    error?: { code: string; message: string; measureDeletionDependencies?: unknown }
}

it("辅助表跨语言契约覆盖 Unit 和四个 M 对象及 RefreshTime 独立分组", () => {
    const updates = fixtures.filter((fixture) => fixture.method === "scaffold.updateDraft")
    const selection = updates.find((fixture) => "section" in fixture.params && fixture.params.section === "templateQueries")
    const groups = updates.find((fixture) => "section" in fixture.params && fixture.params.section === "templateQueryGroups")
    expect(selection?.params).toMatchObject({ value: templateQueries.map((query) => query.id) })
    expect(selection?.params).toMatchObject({ value: expect.arrayContaining(["RefreshTime"]) })
    expect(groups?.params).toMatchObject({ value: { RefreshTime: "model" } })
})

it("C# 和 TS 使用相同请求字段、协议版本与响应关联契约", async () => {
    let listener: (event: MessageEvent) => void
    let currentFixture: ContractFixture
    const transport: Transport = {
        /** 保存客户端监听器用于发送结构化响应. */
        addEventListener: (_type, handler) => {
            listener = handler
        },
        /** 契约测试无需外部资源释放. */
        removeEventListener: () => undefined,
        /** 检查实际客户端输出与共享样例一致, 再发匹配 ID 的响应. */
        postMessage: (value) => {
            const message = value as {
                protocolVersion: number
                id: string
                method: string
                params: unknown
            }
            const fixture = currentFixture
            expect(message.protocolVersion).toBe(1)
            expect(message.method).toBe(fixture.method)
            expect(message.params).toEqual(fixture.params)
            expect(typeof message.id).toBe("string")
            listener(
                new MessageEvent("message", {
                    data: {
                        protocolVersion: 1,
                        id: message.id,
                        ...(fixture.error ? { error: fixture.error } : { result: fixture.result ?? { [fixture.expectedField!]: "fixture" } }),
                    },
                }),
            )
        },
    }
    const bridge = new BridgeClient(transport)
    for (const fixture of fixtures as ContractFixture[]) {
        currentFixture = fixture
        const method = fixture.method as keyof Methods
        // 按共享样例逐项请求并断言, 失败时明确定位对应契约.
        // oxlint-disable-next-line no-await-in-loop
        const request = bridge.request(method, fixture.params as Methods[typeof method]["params"])
        if (fixture.error) {
            // oxlint-disable-next-line no-await-in-loop -- 每个固定错误样例单独验证关联和稳定错误码.
            await expect(request.promise).rejects.toMatchObject(fixture.error)
        } else {
            // oxlint-disable-next-line no-await-in-loop -- 同一传输按共享夹具串行进行实际往返.
            const result = await request.promise
            if (fixture.result !== undefined) expect(result).toEqual(fixture.result)
            if (fixture.expectedField) expect(result).toHaveProperty(fixture.expectedField)
        }
    }
    bridge.dispose()
})

it("模拟宿主按原请求展示同名项, 取消保留基线, 确认后仅完成原请求", async () => {
    const bridge = new BridgeClient(new MockTransport(true))
    try {
        const initial = await bridge.request("configuration.context", { target: "current" }).promise
        const params: Methods["configuration.apply"]["params"] = {
            targetId: initial.targetId,
            baselineId: initial.project.baselineId,
            section: "auxiliary",
            request: { templateQueries: ["Unit", "DWMQHY", "TypeDetails"] },
        }
        const created = await bridge.request("configuration.apply", params).promise
        expect(created.project.model.tables.filter((table) => table.name === "Unit")).toHaveLength(1)
        expect(created.project.model.tables.filter((table) => table.name === "DWMQHY")).toHaveLength(1)
        expect(created.project.model.tables.some((table) => table.name === "TypeDetails")).toBe(false)
        expect(created.project.model.measures.filter((item) => item.displayFolder === "DWMQHY")).toHaveLength(4)
        params.baselineId = created.project.baselineId
        params.request.calculationGroupBaseMeasures = { Unit: ["销售额"], DWMQHY: ["销售额"] }
        params.request.dwmqhyFolder = "期间提示"
        let id = ""
        bridge.onDialog((dialog) => {
            expect(dialog.titleKey).toBe("configuration.auxiliaryReplaceTitle")
            expect(dialog.data?.names).toEqual([
                "Unit",
                "DWMQHY",
                "TypeDetails",
                "工具提示.指标",
                "工具提示.开始日期",
                "工具提示.结束日期",
                "工具提示.指标说明",
            ])
            id = dialog.id
        })
        const cancelled = bridge.request("configuration.apply", params)
        await bridge.request("ui.dialogRespond", { dialogId: id, action: "cancel", values: {} }).promise
        await expect(cancelled.promise).rejects.toMatchObject({ code: "CANCELLED" })
        const current = await bridge.request("configuration.context", { target: "current" }).promise
        expect(current.project.baselineId).toBe(created.project.baselineId)
        const confirmed = bridge.request("configuration.apply", params)
        await bridge.request("ui.dialogRespond", { dialogId: id, action: "confirm", values: {} }).promise
        const applied = await confirmed.promise
        expect(applied.project.model.tables.filter((table) => table.name === "Unit")).toHaveLength(1)
        expect(applied.project.model.tables.filter((table) => table.name === "DWMQHY")).toHaveLength(1)
        expect(applied.project.baselineId).not.toBe(created.project.baselineId)
        expect(applied.project.model.measures.filter((item) => item.displayFolder === "期间提示")).toHaveLength(4)
        expect(applied.project.model.measures.some((item) => item.name === "销售额.单位.D")).toBe(true)
        let previous = applied
        let name = "销售额.单位.D"
        // 每轮必须使用上一轮的基线和真实回读名称, 以验证标记变更和重复应用.
        async function reapply(unit: string, period: string, expected: string) {
            params.baselineId = previous.project.baselineId
            params.request.unitMarker = unit
            params.request.dwmqhyMarkers = { period, startDate: ".开始日期", endDate: ".结束日期" }
            params.request.calculationGroupBaseMeasures = { Unit: [name], DWMQHY: [name] }
            const pending = bridge.request("configuration.apply", params)
            await bridge.request("ui.dialogRespond", { dialogId: id, action: "confirm", values: {} }).promise
            previous = await pending.promise
            expect(previous.project.model.measures.filter((item) => item.name.startsWith("销售额")).map((item) => item.name)).toEqual([expected])
            name = expected
        }
        await reapply(".单位变更", ".D.", "销售额.单位变更.D.")
        await reapply(".单位变更", ".D.", "销售额.单位变更.D.")
        await reapply(".U.", ".P.", "销售额.U.P.")
        await reapply(".单位", ".D.", "销售额.单位.D.")
        await reapply(".单位", ".D", "销售额.单位.D")
    } finally {
        bridge.dispose()
    }
})
