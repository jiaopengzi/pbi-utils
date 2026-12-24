/**
 * FilePath    : pbi-utils\web\tests\features\scaffold\udfLocalDependencies.test.ts
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 验证依赖行的来源、精确版本、分页和取消边界.
 */
import { flushPromises, mount } from "@vue/test-utils"
import { ElForm, ElSelect, ElSelectV2 } from "element-plus"
import { expect, it, onTestFinished } from "vitest"
import { h, reactive, ref } from "vue"
import { BridgeClient } from "@/bridge/client"
import type { LocalUdfDefinition, LocalUdfEntry, UdfSourceEntry } from "@/features/scaffold/contracts"
import UdfLocalDependencies from "@/features/scaffold/UdfLocalDependencies.vue"
import { t } from "@/i18n"
import { expectConsoleWarnings } from "../../support/testDiagnostics"

const builtin: UdfSourceEntry = { id: "daxlib", baseline: null, name: "DAXLib", kind: "builtin", protocol: "git", baseUrl: null }
const custom: UdfSourceEntry = { ...builtin, id: "source:" + "a".repeat(32), kind: "custom", name: "Team", baseline: "b".repeat(64) }
const option = { packageId: "Lib.Tools", version: "1.2.0", function: "Lib.Test", baseline: "c".repeat(64) }
const snapshot = "d".repeat(64)

/** 使用实际桥接和选择器, 测试决定每次分页回执及到达时间. */
function fixture(sources: UdfSourceEntry[] = [builtin]) {
    const requests: { id: string; method: string; params: Record<string, unknown> }[] = []
    let receive: ((event: MessageEvent) => void) | undefined
    const bridge = new BridgeClient({
        postMessage(message) {
            requests.push(message as (typeof requests)[number])
        },
        addEventListener(_type, listener) {
            receive = listener
        },
        removeEventListener() {
            receive = undefined
        },
    })
    const definition = reactive<LocalUdfDefinition>({ schemaVersion: 1, name: "Local.Draft", version: "1.0.0", description: "", tmdl: "", dependencies: [] })
    const locals = ref<LocalUdfEntry[]>(
        ["1.2.0", "1.10.0", "2.0.0-beta"].map((version, index) => ({
            id: String(index).repeat(32),
            baseline: String(index).repeat(64),
            definition: { ...definition, name: "Lib.Test", version, dependencies: [] },
        })),
    )
    const state = { definition, locals, sources: ref(sources), bridge }
    const sourceLabel = (id: string) => sources.find((entry) => id === entry.id)?.name ?? "本地"
    const wrapper = mount(ElForm, {
        attachTo: document.body,
        props: { model: definition, labelPosition: "top" },
        slots: { default: () => h(UdfLocalDependencies, { state, sourceLabel, busy: false }) },
    })
    onTestFinished(() => {
        wrapper.unmount()
        bridge.dispose()
    })
    /** 用给定的函数页响应指定请求, 可模拟目录刷新后的不同基线. */
    async function reply(index: number, items: (typeof option)[], total = items.length, nextOffset: number | null = null, baseline = snapshot) {
        const dependencyPage = { items, total, nextOffset, status: { initialized: true, baseline } }
        receive?.(new MessageEvent("message", { data: { protocolVersion: 1, id: requests[index]!.id, result: { dependencyPage } } }))
        await flushPromises()
    }
    const add = () => wrapper.get("header button").trigger("click")
    const functions = () => wrapper.getComponent(ElSelectV2)
    const labels = () =>
        functions()
            .props("options")
            .map((entry) => entry.label as string)
    const version = () => wrapper.getComponent(ElSelect)
    const choices = () =>
        version()
            .findAllComponents({ name: "ElOption" })
            .map((entry) => entry.props("label"))
    /** 按界面来源标签选择函数, 不复刻组件的内部选项键. */
    async function choose(source: string) {
        const selected = functions()
            .props("options")
            .find((entry) => String(entry.label).includes(source))!
        await functions().setValue(selected.value)
        await flushPromises()
    }
    return { wrapper, requests, definition, add, reply, choose, labels, version, choices }
}

it("同名来源分列, 按完整函数名再选版本, 同代短页和本地多版本分别绑定确切的 ID 与基线", async () => {
    const { wrapper, requests, definition, add, reply, choose, labels, version, choices } = fixture([builtin, custom])
    expect(requests).toHaveLength(0)
    await add()
    expect(wrapper.findAll(".el-form-item__label").map((label) => label.text())).toEqual(["完整函数名", "版本"])
    expect(requests[0]).toMatchObject({ method: "udf.catalog", params: { action: "dependencyOptions", source: "daxlib", offset: 0 } })
    await reply(0, [option], 2, 1)
    expect(labels()).toEqual(["Lib.Test · 本地"])
    expect(requests[1]?.params).toMatchObject({ catalogBaseline: snapshot, offset: 1 })
    await reply(1, [{ ...option, version: "1.10.0" }], 2)
    expect(requests[2]?.params).toMatchObject({ source: custom.id, sourceBaseline: custom.baseline })
    await reply(2, [{ ...option, version: "3.0.0-rc.1" }])
    expect(labels()).toHaveLength(3)
    await choose("DAXLib")
    expect(choices()).toEqual(["1.10.0", "1.2.0"])
    await version().setValue("1.10.0")
    const item = definition.dependencies[0]!
    expect(item).toMatchObject({ ...option, version: "1.10.0", source: "daxlib" })
    await choose("Team")
    expect(item).toMatchObject({ version: "", baseline: null })
    expect(choices()).toEqual(["3.0.0-rc.1"])
    await version().setValue("3.0.0-rc.1")
    expect(item).toMatchObject({ ...option, source: custom.id, sourceBaseline: custom.baseline, version: "3.0.0-rc.1" })
    await choose("本地")
    expect(item).toMatchObject({ version: "", baseline: null, packageId: "" })
    expect(item.sourceBaseline).toBeUndefined()
    expect(choices()).toEqual(["2.0.0-beta", "1.10.0", "1.2.0"])
    await version().setValue("1.2.0")
    expect(item).toMatchObject({ source: "local", packageId: "0".repeat(32), baseline: "0".repeat(64), version: "1.2.0" })
    await version().setValue("1.10.0")
    expect(item).toMatchObject({ source: "local", packageId: "1".repeat(32), baseline: "1".repeat(64), version: "1.10.0" })
    await add()
    expect(requests).toHaveLength(3)
})

it("本地同一条目的文件指纹变化时允许验证原草稿, 同版本仍可重选以确认实现变化", async () => {
    const { wrapper, definition, version } = fixture([])
    const original = { ...option, source: "local", packageId: "0".repeat(32), baseline: "a".repeat(64) }
    definition.dependencies.push({ ...original })
    await flushPromises()
    expect(version().props("placeholder")).toBe(option.version)
    await expect(wrapper.vm.validate()).resolves.toBe(true)
    expect(definition.dependencies[0]).toEqual(original)
    await version().setValue(option.version)
    expect(definition.dependencies[0]).toEqual({ ...original, baseline: "0".repeat(64) })
})

it("本地函数同名同版本但条目身份不符时必须重新选择", async () => {
    const { wrapper, definition } = fixture([])
    definition.dependencies.push({ ...option, source: "local", packageId: "a".repeat(32) })
    await flushPromises()
    await expectConsoleWarnings([["async-validator:", [t("scaffold.localDependencyBaseline")]]], async () => {
        await expect(wrapper.vm.validate()).rejects.toHaveProperty(["dependencies.0.version"])
    })
})

it("远端同一函数版本内容变化时保留已存草稿, 明确重选相同版本号后才替换基线", async () => {
    const { definition, reply, version } = fixture()
    const original = { ...option, source: "daxlib", baseline: "a".repeat(64) }
    definition.dependencies.push({ ...original })
    await flushPromises()
    await expectConsoleWarnings([["async-validator:", [t("scaffold.localDependencyBaseline")]]], () => reply(0, [option]))
    expect(definition.dependencies[0]).toEqual(original)
    expect(version().props("placeholder")).toBe(option.version)
    expect(version().props("modelValue")).toBe("")
    await version().setValue(option.version)
    expect(definition.dependencies[0]).toEqual({ ...option, source: "daxlib" })
    expect(version().props("modelValue")).toBe(option.version)
})

it("换代的短页不能发布部分候选, 读取出错不改变已选的本地依赖", async () => {
    const { wrapper, definition, add, reply, choose, labels, version } = fixture()
    await add()
    await reply(0, [option], 2, 1)
    await choose("本地")
    await version().setValue("1.10.0")
    const original = { ...definition.dependencies[0] }
    await reply(1, [{ ...option, version: "1.0.0" }], 2, null, "f".repeat(64))
    expect(wrapper.get('[role="alert"]').text()).toContain("DAXLib")
    expect(labels()).toEqual(["Lib.Test · 本地"])
    expect(definition.dependencies[0]).toEqual(original)
})

it("删除末行取消读取, 重新添加后丢弃旧请求的迟到结果", async () => {
    const { wrapper, requests, add, reply, labels } = fixture()
    await add()
    await wrapper.get(".udf-dependency-row button").trigger("click")
    expect(requests[1]).toMatchObject({ method: "request.cancel", params: { requestId: requests[0]!.id } })
    await add()
    await reply(2, [option])
    await reply(0, [{ ...option, function: "Lib.Stale" }])
    expect(labels()).toHaveLength(2)
    expect(wrapper.find('[role="alert"]').exists()).toBe(false)
    expect(labels().some((label) => label.includes("Stale"))).toBe(false)
})
