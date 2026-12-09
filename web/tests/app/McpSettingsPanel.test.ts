/**
 * FilePath    : pbi-utils\web\tests\app\McpSettingsPanel.test.ts
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 验证 MCP 统一结果表提示词的双语复制、真实路径与权限, 以及失败与卸载隔离.
 */
import { expect, it, vi } from "vitest"
import { flushPromises, mount } from "@vue/test-utils"
import { markRaw } from "vue"
import { marked } from "marked"
import { BridgeClient, BridgeError, type McpConfiguration } from "@/bridge/client"
import { MockTransport } from "@/bridge/mock"
import { setLocale } from "@/i18n"
import McpSettingsPanel from "@/app/McpSettingsPanel.vue"

/** 构造包含空格和非 ASCII 字符的宿主路径, 检查完整 JSON 转义及启动参数保持. */
function configuration(): McpConfiguration {
    const command = "C:\\用户目录\\Power BI tools\\pbi-utils.exe"
    return {
        executablePath: command,
        readWrite: { command, args: ["mcp", "serve", "--allow-write"] },
        isSimulation: false,
    }
}

it("默认折叠全文仍可复制完整提示词, 展开往返不重读配置且边界说明始终可见", async () => {
    const bridge = markRaw(new BridgeClient(new MockTransport()))
    const request = vi.spyOn(bridge, "request").mockReturnValue({ id: "configuration", promise: Promise.resolve(configuration()) })
    const copy = vi.spyOn(navigator.clipboard, "writeText").mockResolvedValue(undefined)
    const wrapper = mount(McpSettingsPanel, { props: { bridge }, attachTo: document.body, global: { stubs: { McpConnectionsPanel: true } } })
    await flushPromises()
    const toggle = wrapper.get('[aria-controls="mcp-prompt-content"]')
    expect(toggle.attributes("aria-expanded")).toBe("false")
    expect(wrapper.get("pre").isVisible()).toBe(false)
    await wrapper.get(".mcp-prompt button").trigger("click")
    expect(copy.mock.lastCall?.[0]).toContain("--allow-write")
    for (const boundary of wrapper.findAll(".mcp-boundary")) expect(boundary.isVisible()).toBe(true)
    await toggle.trigger("click")
    expect(wrapper.get("pre").isVisible()).toBe(true)
    await toggle.trigger("click")
    expect(wrapper.get("pre").isVisible()).toBe(false)
    expect(request).toHaveBeenCalledTimes(1)
    wrapper.unmount()
    bridge.dispose()
})

it("双语提示词先展示配置和接入待办再列出六项诊断, 切换语言不启动服务", async () => {
    const bridge = markRaw(new BridgeClient(new MockTransport()))
    const value = configuration()
    const request = vi.spyOn(bridge, "request").mockReturnValue({ id: "configuration", promise: Promise.resolve(value) })
    const copy = vi.spyOn(navigator.clipboard, "writeText").mockResolvedValue(undefined)
    const wrapper = mount(McpSettingsPanel, { props: { bridge }, global: { stubs: { McpConnectionsPanel: true } } })
    try {
        await flushPromises()
        /** 切换指定语言并核验实际复制结果; rows/unrun 为预期表格标签, 不匹配时由断言报告失败. */
        async function verifyCopy(locale: "zh-cn" | "en-us", rows: string[], unrun: string): Promise<void> {
            setLocale(locale)
            await flushPromises()
            await wrapper.get(".mcp-prompt button").trigger("click")
            const prompt = copy.mock.lastCall?.[0] ?? ""
            expect(prompt).toBe(wrapper.get(".mcp-prompt pre").text())
            expect(prompt).not.toMatch(/initialize|tools\/list|list_mcp_resources|15 行|15 lines/)
            const lines = prompt.split("\n")
            expect(prompt).not.toMatch(/\bCodex\b|\/mcp\b|实际写入测试|actual write test/i)
            const activation = lines.find((line) => line.startsWith("2. ")) ?? ""
            expect(activation).toContain(locale === "zh-cn" ? "首次新增或修正" : "first added or corrected")
            expect(activation).toContain(locale === "zh-cn" ? "重载 MCP 配置" : "reload MCP configuration")
            expect(activation).toContain(locale === "zh-cn" ? "只有客户端明确要求重启" : "only if the client requires it")
            const handoff = lines.find((line) => line.startsWith("3. ")) ?? ""
            expect(handoff).toContain(locale === "zh-cn" ? "由用户本人确认" : "let the user confirm it in the client")
            expect(handoff).toContain(locale === "zh-cn" ? "待完成" : "PENDING")
            expect(handoff).toContain(unrun)
            const configurationHeading = lines.indexOf(locale === "zh-cn" ? "### pbi-utils 配置回读" : "### pbi-utils configuration readback")
            const actionHeading = lines.indexOf(locale === "zh-cn" ? "**接入还需操作**" : "**Action required**")
            const configurationFence = lines.indexOf("```json", configurationHeading + 1)
            const configurationEnd = lines.indexOf("```", configurationFence + 1)
            expect(configurationHeading).toBeGreaterThan(0)
            expect(configurationFence).toBeGreaterThan(configurationHeading)
            expect(configurationEnd).toBeGreaterThan(configurationFence)
            expect(actionHeading).toBeGreaterThan(configurationEnd)
            expect(actionHeading).toBeLessThan(lines.findIndex((line) => line.startsWith("|")))
            const startup = lines.find((line) => line.includes("MCP_CONNECTIONS_PAUSED"))
            expect(startup).toContain("stderr")
            expect(startup).toContain(locale === "zh-cn" ? "恢复接入" : "Resume admission")
            expect(prompt).toMatch(/server_info \{\}[\s\S]*desktop_sessions \{\}[\s\S]*desktop_app_info/)

            // 核验真实剪贴板中的完整配置与有序参数, 不用逐句文案断言代替复制结果.
            expect(JSON.parse(lines.slice(lines.lastIndexOf("{")).join("\n"))).toEqual({ mcpServers: { "pbi-utils": value.readWrite } })
            const table = lines.filter((line) => line.startsWith("|"))
            expect(table).toHaveLength(8)
            expect(table.slice(2).map((line) => line.split("|")[1]?.trim())).toEqual(rows)
            expect(table[2]).toContain("match=<true/false/unknown>")
            expect(table[3]).toContain(locale === "zh-cn" ? "三个工具是否可见" : "Whether the three tools are visible")
            expect(table.at(-1)).toContain("server_info.allowWrite")

            // 渲染配置、醒目提示和结果表, 检查 Windows 路径可无损复制且表格为六行三列.
            const rendered = document.createElement("div")
            const resultMarkdown = [
                ...lines.slice(configurationHeading, configurationFence + 1),
                JSON.stringify(value.readWrite),
                ...lines.slice(configurationEnd, actionHeading + 1),
                "",
                ...table,
            ].join("\n")
            rendered.innerHTML = marked.parse(resultMarkdown, { async: false })
            expect(rendered.querySelectorAll("thead th")).toHaveLength(3)
            expect(rendered.querySelector("strong")?.textContent).toBe(locale === "zh-cn" ? "接入还需操作" : "Action required")
            expect(rendered.querySelectorAll("tbody tr")).toHaveLength(6)
            for (const row of rendered.querySelectorAll("tbody tr")) expect(row.querySelectorAll("td")).toHaveLength(3)
            const evidence = rendered.querySelector("pre code.language-json")
            expect(evidence).not.toBeNull()
            expect(JSON.parse(evidence?.textContent ?? "")).toEqual(value.readWrite)
        }
        await verifyCopy("zh-cn", ["配置", "工具发现", "server_info", "desktop_sessions", "desktop_app_info", "启动写权限"], "未验证")
        await verifyCopy(
            "en-us",
            ["Configuration", "Tool discovery", "server_info", "desktop_sessions", "desktop_app_info", "Startup write permission"],
            "UNRUN",
        )
        expect(wrapper.findAll("pre")).toHaveLength(1)
        expect(wrapper.findAll("button")).toHaveLength(2)
        expect(wrapper.findAll('[role="tab"]')).toHaveLength(0)
        expect(copy).toHaveBeenCalledTimes(2)
        expect(request.mock.calls).toEqual([["mcp.configuration", {}]])
    } finally {
        wrapper.unmount()
        bridge.dispose()
        setLocale("zh-cn")
    }
})

it("读取失败不显示配置, 重新读取成功后标明模拟状态", async () => {
    const bridge = markRaw(new BridgeClient(new MockTransport()))
    const request = vi.spyOn(bridge, "request").mockReturnValueOnce({ id: "failed", promise: Promise.reject(new BridgeError("MCP_FAILED", "配置读取失败")) })
    const wrapper = mount(McpSettingsPanel, { props: { bridge }, global: { stubs: { McpConnectionsPanel: true } } })
    try {
        await flushPromises()
        expect(wrapper.find("pre").exists()).toBe(false)
        await wrapper.get("button").trigger("click")
        await flushPromises()
        expect(wrapper.text()).toContain("浏览器模拟路径")
        expect(wrapper.find("pre").exists()).toBe(true)
        expect(request.mock.calls).toEqual([
            ["mcp.configuration", {}],
            ["mcp.configuration", {}],
        ])
        expect(wrapper.emitted("busy")?.at(-1)).toEqual([false])
    } finally {
        wrapper.unmount()
        bridge.dispose()
    }
})

it("卸载取消当前读取并忽略迟到结果", async () => {
    const bridge = markRaw(new BridgeClient(new MockTransport()))
    let finish: ((value: McpConfiguration) => void) | undefined
    const request = vi.spyOn(bridge, "request").mockReturnValueOnce({ id: "pending", promise: new Promise((resolve) => (finish = resolve)) })
    const wrapper = mount(McpSettingsPanel, { props: { bridge }, global: { stubs: { McpConnectionsPanel: true } } })
    await flushPromises()
    wrapper.unmount()
    expect(request).toHaveBeenLastCalledWith("request.cancel", { requestId: "pending" })
    const emitted = wrapper.emitted("busy")?.length
    finish?.(configuration())
    await flushPromises()
    expect(wrapper.emitted("busy")?.length).toBe(emitted)
    bridge.dispose()
})
