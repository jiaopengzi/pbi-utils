/**
 * FilePath    : pbi-utils\web\tests\app\ModelMetadataLimits.test.ts
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 验证模型页面按实际元数据展示 DAX、关系与现有 UDF.
 */
import { expect, it } from "vitest"
import { mount, flushPromises } from "@vue/test-utils"
import { markRaw } from "vue"
import ModelPanel from "@/app/ModelPanel.vue"
import ModelUdfLint from "@/app/ModelUdfLint.vue"
import CodeBlock from "@/features/code/CodeBlock.vue"
import { BridgeClient } from "@/bridge/client"
import { MockTransport } from "@/bridge/mock"
import { previewProject } from "@/bridge/preview"

it("架构只读模型明确显示未提供范围, 隐藏空 DAX 与零角色/函数的假结论", async () => {
    const bridge = markRaw(new BridgeClient(new MockTransport()))
    const project = structuredClone(previewProject)
    project.projectPath = "model://limited"
    project.connection = { kind: "powerbi-service", label: "Power BI Service", isLimited: true }
    project.model.compatibilityLevel = 0
    project.model.measures[0]!.expression = ""
    const wrapper = mount(ModelPanel, { props: { project, bridge } })
    await flushPromises()
    expect(document.body.textContent).not.toContain("当前为 Service 架构只读连接")
    expect(wrapper.findComponent(CodeBlock).exists()).toBe(false)
    await wrapper
        .findAll('[role="tab"]')
        .find((tab) => tab.text() === "表格模型")!
        .trigger("click")
    expect(wrapper.text()).toContain("未提供关系信息")
    expect(wrapper.text()).toContain("未提供角色信息")
    expect(wrapper.findComponent(CodeBlock).exists()).toBe(false)
    await wrapper
        .findAll('[role="tab"]')
        .find((tab) => tab.text() === "UDF")!
        .trigger("click")
    expect(wrapper.text()).toContain("不提供 UDF 定义")
    expect(wrapper.text()).not.toContain("0 个模型函数")
    wrapper.unmount()
    bridge.dispose()
})

it("未更新函数来源时只在当前模型有函数的快照中展示清单与 Lint", async () => {
    const bridge = markRaw(new BridgeClient(new MockTransport()))
    const populated = structuredClone(previewProject)
    const empty = { ...populated, model: { ...populated.model, functions: [] } }
    const wrapper = mount(ModelPanel, { props: { project: empty, bridge, initialTab: "udf" } })
    try {
        await flushPromises()
        expect(wrapper.find('[data-test="udf-refresh"]').exists()).toBe(true)
        expect(wrapper.find(".model-function-shortcut").exists()).toBe(false)
        expect(wrapper.text()).not.toContain("当前模型函数")
        expect(wrapper.findComponent(ModelUdfLint).exists()).toBe(false)

        await wrapper.setProps({ project: populated })
        await flushPromises()
        expect(wrapper.get(".model-function-shortcut").text()).toContain("当前模型函数 (1)")
        expect(wrapper.text()).toContain("Demo.Double")
        expect(wrapper.findComponent(ModelUdfLint).exists()).toBe(true)

        await wrapper.setProps({ project: empty })
        await flushPromises()
        expect(wrapper.find(".model-function-shortcut").exists()).toBe(false)
        expect(wrapper.text()).not.toContain("当前模型函数")
        expect(wrapper.findComponent(ModelUdfLint).exists()).toBe(false)
    } finally {
        wrapper.unmount()
        bridge.dispose()
    }
})
