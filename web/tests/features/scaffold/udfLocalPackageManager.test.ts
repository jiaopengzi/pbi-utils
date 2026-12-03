/**
 * FilePath    : pbi-utils\web\tests\features\scaffold\udfLocalPackageManager.test.ts
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 真实桥接下本地列表按名合并和tag切换后的精确编辑删除.
 */
import { localAction } from "./udfLocalActions"
import { afterEach, expect, it, vi } from "vitest"
import { DOMWrapper, flushPromises, mount } from "@vue/test-utils"
import { markRaw } from "vue"
import { ElMessage, ElMessageBox, ElSelect, type MessageBoxData } from "element-plus"
import { BridgeClient } from "@/bridge/client"
import { MockTransport } from "@/bridge/mock"
import CodeEditor from "@/features/code/CodeEditor.vue"
import UdfLocalBrowser from "@/features/scaffold/UdfLocalBrowser.vue"
import type { UdfSelection } from "@/features/scaffold/contracts"
import UdfStep from "@/features/scaffold/UdfStep.vue"
import UdfTagDialog from "@/features/scaffold/UdfTagDialog.vue"
import UdfLocalCard from "@/features/scaffold/UdfLocalCard.vue"
import { t } from "@/i18n"
import { expectConsoleWarnings } from "../../support/testDiagnostics"
const cleanup: (() => void)[] = []
afterEach(() => {
    cleanup.splice(0).forEach((close) => close())
    vi.restoreAllMocks()
    ElMessage.closeAll()
})
/** 从真实模态查找当前操作按钮. */
function dialogButton(label: string) {
    return new DOMWrapper([...document.querySelectorAll<HTMLButtonElement>(".el-dialog button")].findLast((item) => item.textContent?.trim() === label)!)
}
/** 同名多tag通过宿主保存获得各自ID与基线. */
async function fixture(selected = false) {
    const bridge = markRaw(new BridgeClient(new MockTransport())),
        request = vi.spyOn(bridge, "request")
    const entries = await Promise.all(
        ["1.9.0", "1.10.0", "2.0.0-beta"].map(
            (version) =>
                bridge.request("udf.localSave", {
                    definition: {
                        schemaVersion: 1,
                        name: "Local.Managed",
                        version,
                        tmdl: "function 'Local.Managed' = () => 1",
                        description: "",
                        dependencies: [],
                    },
                }).promise,
        ),
    )
    const wrapper = mount(UdfStep, {
        attachTo: document.body,
        props: {
            bridge,
            disabled: false,
            modelValue: selected
                ? [
                      {
                          source: "local",
                          packageId: entries[1]!.id,
                          version: entries[1]!.definition.version,
                          functions: [entries[1]!.definition.name],
                          baseline: entries[1]!.baseline,
                      },
                  ]
                : ([] as UdfSelection[]),
            "onUpdate:modelValue": (value: UdfSelection[]) => {
                void wrapper.setProps({ modelValue: value })
            },
        },
    })
    cleanup.push(() => {
        wrapper.unmount()
        bridge.dispose()
    })
    await flushPromises()
    expect(wrapper.text()).not.toContain("管理本地函数")
    return { bridge, request, wrapper, entries, browser: wrapper.findComponent(UdfLocalBrowser) }
}
/** 在共享版本弹窗中选择精确版本或 latest, 确认后等待父级核验, 取消不改变选择. */
async function chooseVersion(wrapper: Awaited<ReturnType<typeof fixture>>["wrapper"], version: string, cancel = false): Promise<void> {
    await wrapper.get('[data-package="Local.Managed"] .udf-package-version button').trigger("click")
    await flushPromises()
    const picker = wrapper.getComponent(UdfTagDialog).getComponent(ElSelect)
    await picker.setValue(version)
    await dialogButton(cancel ? "取消" : "确认版本").trigger("click")
    await flushPromises()
}

it("同名本地版本共用卡片和版本弹窗, 取消保持当前版本, 编辑和删除使用精确身份", async () => {
    const { bridge, request, wrapper, browser, entries } = await fixture()
    expect(browser.findAllComponents(UdfLocalCard)).toHaveLength(1)
    const row = browser.getComponent(UdfLocalCard)
    const version = () => row.get(".udf-package-version button").text()
    expect(version()).toBe("1.10.0")
    expect(row.find(".udf-local-actions").exists()).toBe(false)
    await row.get(".udf-package-version button").trigger("click")
    await flushPromises()
    const options = wrapper.getComponent(UdfTagDialog).getComponent(ElSelect).findAllComponents({ name: "ElOption" })
    expect(options.map((option) => option.props("value"))).toEqual(["latest", "2.0.0-beta", "1.10.0", "1.9.0"])
    await dialogButton("取消").trigger("click")
    await flushPromises()
    await chooseVersion(wrapper, "1.9.0", true)
    expect(version()).toBe("1.10.0")
    await chooseVersion(wrapper, "1.9.0")
    expect(version()).toBe("1.9.0")
    await localAction(wrapper, "Local.Managed", "编辑")
    expect(request.mock.calls.findLast(([method]) => method === "udf.localGet")?.[1]).toEqual({ id: entries[0]!.id })
    await dialogButton("取消").trigger("click")
    await flushPromises()
    await localAction(wrapper, "Local.Managed", "删除")
    await dialogButton("确认删除").trigger("click")
    await flushPromises()
    expect(request.mock.calls.findLast(([method]) => method === "udf.localDelete")?.[1]).toEqual({
        id: entries[0]!.id,
        baseline: entries[0]!.baseline,
        confirm: true,
    })
    expect((await bridge.request("udf.localList", {}).promise).items).toHaveLength(2)
    expect(browser.findAllComponents(UdfLocalCard)).toHaveLength(1)
    expect(browser.get(".udf-package-version button").text()).toBe("1.10.0")
})

/** 从编辑状态显式派生, 不通过直接改只读输入绕过用户操作. */
async function startFork() {
    const dialog = new DOMWrapper(document.querySelector<HTMLElement>(".udf-definition-dialog")!)
    const version = () => dialog.findAll<HTMLInputElement>(".udf-definition-name input")[1]!
    expect(dialog.find('[data-test="udf-edit-version-selector"]').exists()).toBe(true)
    const fork = dialog.get('[data-test="udf-fork-local"]')
    expect(fork.text()).toBe("Fork")
    expect(fork.get(".ui-icon").attributes("style")).toContain("repo-forked.svg")
    await fork.trigger("click")
    await flushPromises()
    expect(version().element.readOnly).toBe(false)
    expect(dialog.find('[data-test="udf-edit-version-selector"]').exists()).toBe(false)
    expect(version().element.value).toBe("")
    expect(document.activeElement).toBe(version().element)
    expect(dialog.find('[data-test="udf-fork-local"]').exists()).toBe(false)
    expect(dialog.find(".el-form-item.is-error").exists()).toBe(false)
    return version()
}

it("派生复制当前草稿并保留旧条目和精确选择, 通过版本弹窗切换并按基线读取对应安装脚本", async () => {
    const { bridge, wrapper, browser, entries, request } = await fixture(true)
    const previous = entries[1]!
    const original = JSON.parse(JSON.stringify(wrapper.props("modelValue"))) as UdfSelection[]
    await localAction(wrapper, "Local.Managed", "编辑")
    await wrapper
        .findAllComponents(CodeEditor)
        .find((editor) => editor.props("language") === "tmdl")!
        .setValue("function 'Local.Managed' = () => 11")
    await wrapper
        .findAllComponents(CodeEditor)
        .find((editor) => editor.props("language") === "markdown")!
        .setValue("# 未保存的说明")
    await new DOMWrapper(document.querySelector<HTMLInputElement>(".udf-manifest input")!).setValue("Chen")
    request.mockClear()
    const version = await startFork()
    expect(request.mock.calls).toHaveLength(0)
    await version.setValue("1.11.0")
    await dialogButton("保存").trigger("click")
    await flushPromises()
    expect(request.mock.calls.find(([method]) => method === "udf.localSave")?.[1]).toMatchObject({
        id: previous.id,
        baseline: previous.baseline,
        fork: true,
        definition: { version: "1.11.0", tmdl: "function 'Local.Managed' = () => 11", description: "# 未保存的说明", metadata: { authors: "Chen" } },
    })
    const all = (await bridge.request("udf.localList", {}).promise).items
    expect(all).toHaveLength(entries.length + 1)
    expect(all.find((item) => item.id === previous.id)).toEqual(previous)
    const saved = all.find((item) => item.definition.version === "1.11.0")!
    expect(saved.id).not.toBe(previous.id)
    expect(saved.definition).toMatchObject({ description: "# 未保存的说明", metadata: { authors: "Chen" } })
    expect(browser.get(".udf-package-version button").text()).toBe("1.11.0")
    expect(browser.get<HTMLInputElement>('input[type="checkbox"]').element.checked).toBe(false)
    expect(wrapper.props("modelValue")).toEqual(original)
    await chooseVersion(wrapper, "1.10.0")
    expect(wrapper.props("modelValue")).toEqual(original)
    expect(browser.get<HTMLInputElement>('input[type="checkbox"]').element.checked).toBe(true)
    await chooseVersion(wrapper, "latest")
    expect(wrapper.props("modelValue")).toEqual([
        { source: "local", packageId: saved.id, version: "1.11.0", functions: ["Local.Managed"], baseline: saved.baseline },
    ])
    await Promise.all(
        [previous, saved].map(async (item) => {
            const result = await bridge.request("udf.localGet", { id: item.id, includeInstallTmdl: true }).promise
            expect(result.baseline).toBe(item.baseline)
            expect(result.installTmdl?.trim()).toBe("createOrReplace\n\t" + item.definition.tmdl)
        }),
    )
})

it("派生空版本和原版本在表单拦截, 重复版本保留草稿, 取消重开恢复只读原版本", async () => {
    const { bridge, wrapper, entries, request } = await fixture(true)
    await localAction(wrapper, "Local.Managed", "编辑")
    request.mockClear()
    const version = await startFork()
    const submit = async () => {
        await dialogButton("保存").trigger("click")
        await flushPromises()
    }
    await expectConsoleWarnings([["async-validator:", [t("scaffold.localVersionFormat")]]], submit)
    const same = [["async-validator:", [t("scaffold.localForkVersionDifferent")]]]
    await expectConsoleWarnings(same, () => version.setValue("1.10.0"))
    await expectConsoleWarnings(same, submit)
    expect(request.mock.calls).toHaveLength(0)
    await version.setValue("1.9.0")
    await submit()
    await vi.waitFor(() => expect(version.element.closest(".el-form-item")?.textContent).toContain(t("scaffold.localVersionExists")))
    expect(version.element.value).toBe("1.9.0")
    await dialogButton("取消").trigger("click")
    await flushPromises()
    expect((await bridge.request("udf.localList", {}).promise).items).toEqual(entries)
    await localAction(wrapper, "Local.Managed", "编辑")
    expect(document.querySelector('[data-test="udf-edit-version-selector"]')?.textContent).toContain("1.10.0")
    expect(document.querySelector('[data-test="udf-fork-local"]')).not.toBeNull()
})

it("编辑版本仅可选择已有条目, 取消保留草稿, 确认读取新基线并精确保存, 不切换导入选择", async () => {
    const { bridge, wrapper, entries, browser, request } = await fixture(true)
    const old = entries[0]!,
        selected = entries[1]!
    const original = wrapper.props("modelValue")
    const confirm = vi
        .spyOn(ElMessageBox, "confirm")
        .mockRejectedValueOnce("cancel")
        .mockResolvedValue("confirm" as MessageBoxData)
    await localAction(wrapper, "Local.Managed", "编辑")
    const picker = () => wrapper.findAllComponents(ElSelect).find((item) => item.element.closest('[data-test="udf-edit-version-selector"]'))!
    const code = () => wrapper.findAllComponents(CodeEditor).find((item) => item.props("language") === "tmdl")!
    expect(picker().props("allowCreate")).toBe(false)
    expect(picker().props("modelValue")).toBe(selected.id)
    expect(
        picker()
            .findAllComponents({ name: "ElOption" })
            .map((option) => [option.props("label"), option.props("value")]),
    ).toEqual(entries.toReversed().map((entry) => [entry.definition.version, entry.id]))
    const fresh = await bridge.request("udf.localSave", {
        id: old.id,
        baseline: old.baseline,
        definition: { ...old.definition, tmdl: "function 'Local.Managed' = () => 19", description: "# Updated" },
    }).promise
    request.mockClear()
    const name = new DOMWrapper(document.querySelector<HTMLInputElement>(".udf-definition-name input")!)
    await name.setValue("Local.RenamedDraft")
    const draft = "function 'Local.RenamedDraft' = () => 101"
    await code().setValue(draft)
    await picker().setValue(old.id)
    await flushPromises()
    expect(confirm).toHaveBeenCalledOnce()
    expect(request.mock.calls).toHaveLength(0)
    expect(name.element.value).toBe("Local.RenamedDraft")
    expect(picker().props("modelValue")).toBe(selected.id)
    expect(code().props("modelValue")).toBe(draft)
    await picker().setValue(old.id)
    await flushPromises()
    expect(confirm).toHaveBeenCalledTimes(2)
    expect(request.mock.calls.filter(([method]) => method === "udf.localGet").map(([, params]) => params)).toEqual([{ id: old.id }])
    expect(picker().props("modelValue")).toBe(old.id)
    expect(code().props("modelValue")).toBe(fresh.definition.tmdl)
    expect(
        wrapper
            .findAllComponents(CodeEditor)
            .find((item) => item.props("language") === "markdown")!
            .props("modelValue"),
    ).toBe("# Updated")
    expect(browser.get(".udf-package-version button").text()).toBe(selected.definition.version)
    expect(wrapper.props("modelValue")).toEqual(original)
    await picker().setValue(selected.id)
    await flushPromises()
    await picker().setValue(old.id)
    await flushPromises()
    expect(confirm).toHaveBeenCalledTimes(2)
    await code().setValue("function 'Local.Managed' = () => 20")
    await dialogButton("保存").trigger("click")
    await flushPromises()
    const saved = request.mock.calls.find(([method]) => method === "udf.localSave")?.[1]
    expect(saved).toMatchObject({
        id: old.id,
        baseline: fresh.baseline,
        definition: { version: old.definition.version, tmdl: "function 'Local.Managed' = () => 20" },
    })
    expect(saved).not.toMatchObject({ fork: true })
    expect(wrapper.props("modelValue")).toEqual(original)
    expect(await bridge.request("udf.localGet", { id: selected.id }).promise).toEqual(selected)
})

it("保存同名新tag定位展示但保留旧已选版本, 明确勾选新tag才原子替换", async () => {
    const { bridge, wrapper, browser, entries } = await fixture(true)
    const original = JSON.parse(JSON.stringify(wrapper.props("modelValue"))) as UdfSelection[]
    await wrapper.get('[data-test="udf-create-local"]').trigger("click")
    await flushPromises()
    const inputs = [...document.querySelectorAll<HTMLInputElement>(".el-dialog .scaffold-form .el-input__inner")]
    expect(document.querySelector('[data-test="udf-fork-local"]')).toBeNull()
    expect(inputs[1]!.readOnly).toBe(false)
    await new DOMWrapper(inputs[0]!).setValue("Local.Managed")
    await new DOMWrapper(inputs[1]!).setValue("0.8.0")
    await wrapper
        .findAllComponents(CodeEditor)
        .find((editor) => editor.props("language") === "tmdl")!
        .setValue("function 'Local.Managed' = () => 8")
    await dialogButton("保存").trigger("click")
    await flushPromises()
    const saved = (await bridge.request("udf.localList", {}).promise).items.find((item) => item.definition.version === "0.8.0")!
    expect(browser.get(".udf-package-version button").text()).toBe(saved.definition.version)
    const browserRow = wrapper.findComponent(UdfLocalBrowser).findComponent(UdfLocalCard)
    expect(browserRow.props("entry").id).toBe(saved.id)
    expect(browserRow.props("checked")).toBe(false)
    expect(wrapper.props("modelValue")).toEqual(original)
    expect(wrapper.find(".udf-selected").text()).toContain(entries[1]!.definition.version)
    await browserRow.find('input[type="checkbox"]').setValue(true)
    await flushPromises()
    expect(wrapper.props("modelValue")).toHaveLength(1)
    expect(wrapper.props("modelValue")[0]).toMatchObject({ packageId: saved.id, version: "0.8.0", baseline: saved.baseline })
})

it("本地描述使用 Markdown 编辑器, 保存与重开保留多行原文, 取消不覆盖已存内容", async () => {
    const { bridge, wrapper } = await fixture()
    await wrapper.get('[data-test="udf-create-local"]').trigger("click")
    await flushPromises()
    const inputs = [...document.querySelectorAll<HTMLInputElement>(".el-dialog .scaffold-form .el-input__inner")]
    await new DOMWrapper(inputs[0]!).setValue("Local.Markdown")
    const description = "# 函数说明\r\n\r\n**用途** 与 `代码`\r\n- 第一项\r\n- 第二项\r\n\r\n```dax\r\nRETURN 1\r\n```"
    await new DOMWrapper(document.querySelector<HTMLElement>('[role="tab"][id$="-description"]')!).trigger("click")
    const markdown = wrapper.findAllComponents(CodeEditor).find((editor) => editor.props("language") === "markdown")
    expect(markdown).toBeDefined()
    expect(markdown!.props()).toMatchObject({ label: "描述", maxlength: 8192, disabled: false })
    await markdown!.setValue(description)
    await new DOMWrapper(document.querySelector<HTMLElement>('[role="tab"][id$="-tmdl"]')!).trigger("click")
    await wrapper
        .findAllComponents(CodeEditor)
        .find((editor) => editor.props("language") === "tmdl")!
        .setValue("function 'Local.Markdown' = () => 1")
    await dialogButton("保存").trigger("click")
    await flushPromises()
    const saved = (await bridge.request("udf.localList", {}).promise).items.find((item) => item.definition.name === "Local.Markdown")!
    expect(saved.definition.description).toBe(description)
    await localAction(wrapper, "Local.Markdown", "编辑")
    await new DOMWrapper(document.querySelector<HTMLElement>('[role="tab"][id$="-description"]')!).trigger("click")
    const reopened = wrapper.findAllComponents(CodeEditor).find((editor) => editor.props("language") === "markdown")!
    expect(reopened.props("modelValue")).toBe(description)
    await reopened.setValue("# 未保存的修改")
    await dialogButton("取消").trigger("click")
    await flushPromises()
    expect((await bridge.request("udf.localGet", { id: saved.id }).promise).definition.description).toBe(description)
})

it("本地定义与依赖字段各自提示错误, 修正后才发送保存", async () => {
    const { request, wrapper } = await fixture()
    await wrapper.get('[data-test="udf-create-local"]').trigger("click")
    await flushPromises()
    const dialog = document.querySelector('[role="dialog"][aria-label="新建本地函数"]')!
    await expectConsoleWarnings([["async-validator:", [t("scaffold.localNameFormat")]]], () =>
        new DOMWrapper(dialog.querySelectorAll<HTMLInputElement>(".el-input__inner")[0]!).setValue("大事发生"),
    )
    await expectConsoleWarnings([["async-validator:", [t("scaffold.localVersionFormat")]]], () =>
        new DOMWrapper(dialog.querySelectorAll<HTMLInputElement>(".el-input__inner")[1]!).setValue("1.0.0-01"),
    )
    await dialogButton("添加").trigger("click")
    request.mockClear()
    await expectConsoleWarnings(
        ["localNameFormat", "localVersionFormat", "localExpressionRequired", "localDependencyPackage", "localVersionFormat", "localDependencyFunction"].map(
            (key) => ["async-validator:", [t(`scaffold.${key}`)]],
        ),
        async () => {
            await dialogButton("保存").trigger("click")
            await flushPromises()
        },
    )
    const invalidLabels = [...dialog.querySelectorAll(".el-form-item.is-error .el-form-item__label")].map((label) => label.textContent?.trim())
    expect(invalidLabels).toEqual(["名称", "版本", "TMDL 定义", "包 ID", "版本", "完整函数名"])
    expect(request.mock.calls.some(([method]) => method === "udf.localSave")).toBe(false)
    expect(document.querySelector(".el-message--error")).toBeNull()

    await dialogButton(t("scaffold.remove")).trigger("click")
    const inputs = dialog.querySelectorAll<HTMLInputElement>(".el-input__inner")
    await new DOMWrapper(inputs[0]!).setValue("Local.FieldValidation")
    await new DOMWrapper(inputs[1]!).setValue("1.0.0-rc.1+build.01")
    await wrapper
        .findAllComponents(CodeEditor)
        .find((editor) => editor.props("language") === "tmdl")!
        .setValue("function 'Local.FieldValidation' = () => 1")
    await dialogButton("保存").trigger("click")
    await flushPromises()
    expect(request.mock.calls.filter(([method]) => method === "udf.localSave")).toHaveLength(1)
    expect(request.mock.calls.find(([method]) => method === "udf.localSave")?.[1]).toMatchObject({
        definition: { name: "Local.FieldValidation", version: "1.0.0-rc.1+build.01", description: "", dependencies: [] },
    })
})

it("宿主拒绝同名同版本后在版本字段显示错误, 保留本地定义草稿", async () => {
    const { request, wrapper } = await fixture()
    await wrapper.get('[data-test="udf-create-local"]').trigger("click")
    await flushPromises()
    const dialog = document.querySelector('[role="dialog"][aria-label="新建本地函数"]')!
    const [name, version] = dialog.querySelectorAll<HTMLInputElement>(".el-input__inner")
    await new DOMWrapper(name!).setValue("Local.Managed")
    await new DOMWrapper(version!).setValue("1.9.0")
    await wrapper
        .findAllComponents(CodeEditor)
        .find((editor) => editor.props("language") === "tmdl")!
        .setValue("function 'Local.Managed' = () => 1")
    request.mockClear()
    await dialogButton("保存").trigger("click")
    await flushPromises()
    expect(request.mock.calls.filter(([method]) => method === "udf.localSave")).toHaveLength(1)
    await vi.waitFor(() => expect(version!.closest(".el-form-item")?.querySelector(".el-form-item__error")?.textContent).toContain("已存在同名"))
    expect(name!.value).toBe("Local.Managed")
    expect(document.querySelector(".el-message--error")).toBeNull()
})
