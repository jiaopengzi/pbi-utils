/**
 * FilePath    : pbi-utils\web\tests\features\scaffold\ScaffoldInteractionDetails.test.ts
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 验证辅助表独立折叠与日期业务禁用、临时锁和迟到事件的交互边界.
 */
import { expect, it, vi } from "vitest"
import { DOMWrapper, mount, flushPromises } from "@vue/test-utils"
import { markRaw, reactive } from "vue"
import { BridgeClient } from "@/bridge/client"
import { MockTransport } from "@/bridge/mock"
import ConfigurationFields from "@/features/configuration/ConfigurationFields.vue"
import MeasureRowDialog from "@/features/scaffold/MeasureRowDialog.vue"
import MeasuresEditor from "@/features/scaffold/MeasuresEditor.vue"
import { ElCheckbox, ElCheckboxGroup, ElDialog } from "element-plus"
import TemplateQueries from "@/features/scaffold/TemplateQueries.vue"
import CalendarFieldPicker from "@/features/scaffold/CalendarFieldPicker.vue"
import CalendarTableFields from "@/features/scaffold/CalendarTableFields.vue"
import CodeEditor from "@/features/code/CodeEditor.vue"
import { mockTemplateQueries as templateQueries } from "@/features/scaffold/mockTemplateQueries"
import { createConfigurationDraft } from "@/features/configuration/draft"
import type { TemplateMeasureDefinition } from "@/features/scaffold/contracts"
import { measuresIssue } from "@/features/scaffold/validationSections"

it.each([false, true])("模板度量弹窗读入行属性, 保存或取消同时处理属性、类型和正文 (save=%s)", async (save) => {
    const row = reactive<TemplateMeasureDefinition>({
        name: "version",
        value: "1",
        dataCategory: save ? "Unrecognized" : "WebUrl",
        enabled: true,
        description: "项目版本",
        displayFolder: "模板",
    })
    const wrapper = mount(MeasuresEditor, { attachTo: document.body, props: { modelValue: [row], bridge: markRaw({} as BridgeClient), disabled: false } })
    try {
        expect(
            wrapper
                .findAll("thead th")
                .slice(-5)
                .map((cell) => cell.text()),
        ).toEqual(["数据分类", "显示文件夹", "描述", "启用", "操作"])
        expect(
            wrapper
                .findAll("tbody td")
                .slice(3)
                .map((cell) => cell.attributes("data-label")),
        ).toEqual(["数据分类", "显示文件夹", "描述", "启用", "操作"])
        const enabledCell = wrapper.get("tbody td:nth-last-child(2)")
        const rowEnabled = enabledCell.get<HTMLInputElement>('input[type="checkbox"]')
        await rowEnabled.setValue(false)
        expect(row.enabled).toBe(false)
        await rowEnabled.setValue(true)
        const type = wrapper.get<HTMLInputElement>('input[role="switch"][aria-label="DAX 公式 1"]')
        await type.setValue(true)
        expect(row.value).toBe("1")
        expect(row.isExpression).toBe(true)
        await Promise.all(wrapper.findAll("tbody textarea").map((cell) => cell.trigger("dblclick")))
        expect(wrapper.emitted("dialog")).toBeUndefined()
        const actions = wrapper.get("tbody td:last-child")
        const edit = actions.get('button[aria-label="编辑 1"]')
        expect(edit.text()).toBe("")
        expect(actions.get('button[aria-label="移除 1"]').text()).toBe("")
        await edit.trigger("click")
        await flushPromises()
        const dialog = new DOMWrapper(document.body.querySelector<HTMLElement>('[role="dialog"]')!)
        const code = wrapper.getComponent(CodeEditor)
        expect(dialog.get(".measure-value-type .el-switch__core").text()).toBe("DAX")
        expect(code.props("language")).toBe("dax")
        await dialog.get('input[aria-label="DAX 公式"]').setValue(false)
        expect(dialog.get(".measure-value-type .el-switch__core").text()).toBe("文本")
        expect(code.props("language")).toBe("plaintext")
        const select = dialog.get(".el-select")
        expect(select.text()).toContain(save ? "Unrecognized" : "Web URL")
        if (save) {
            expect(dialog.get("button.el-button--primary").attributes("disabled")).toBeDefined()
            await vi.waitFor(() => expect(dialog.get('[data-scaffold-field="dataCategory"] .el-form-item__error').text()).toBe("请选择有效的度量值数据分类。"))
        }
        await select.get(".el-select__wrapper").trigger("click")
        await flushPromises()
        const listId = select.get('[role="combobox"]').attributes("aria-controls")
        expect.assert(listId)
        const list = new DOMWrapper(document.getElementById(listId)!)
        await list
            .findAll('[role="option"]')
            .find((option) => option.text() === "图像 URL")!
            .trigger("click")
        const folder = dialog.get<HTMLTextAreaElement>('textarea[aria-label="显示文件夹"]')
        const description = dialog.get<HTMLTextAreaElement>('textarea[aria-label="描述"]')
        const enabled = dialog.get<HTMLInputElement>('.measure-edit-fields input[type="checkbox"]')
        expect(folder.element.compareDocumentPosition(description.element) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy()
        expect(description.element.style.resize).toBe("both")
        expect(description.element.value).toBe("项目版本")
        expect(folder.element.value).toBe("模板")
        expect(enabled.element.checked).toBe(true)
        await description.setValue("更新说明")
        await folder.setValue("报表")
        await enabled.setValue(false)
        code.vm.insertText("v")
        await flushPromises()
        expect(row.value).toBe("1")
        expect(row).toMatchObject({ enabled: true, displayFolder: "模板", description: "项目版本", dataCategory: save ? "Unrecognized" : "WebUrl" })
        expect(type.element.checked).toBe(true)
        await dialog
            .findAll("button")
            .find((button) => button.text() === (save ? "保存" : "取消"))!
            .trigger("click")
        await flushPromises()
        expect(row.value).toBe(save ? "v1" : "1")
        expect(type.element.checked).toBe(!save)
        expect(rowEnabled.element.checked).toBe(!save)
        expect(row).toMatchObject({
            enabled: !save,
            displayFolder: save ? "报表" : "模板",
            description: save ? "更新说明" : "项目版本",
            dataCategory: save ? "ImageUrl" : "WebUrl",
        })
    } finally {
        wrapper.unmount()
    }
})

it("关闭编辑立即禁止保存, 离场完成才释放表单, 迟到关闭不清除新草稿", async () => {
    const row = { name: "颜色.1", value: "#123456", dataCategory: "Uncategorized", enabled: true, description: "", displayFolder: "主题", isExpression: false }
    const wrapper = mount(MeasureRowDialog, { attachTo: document.body, props: { draft: row, field: "value", disabled: false } })
    try {
        await flushPromises()
        const dialog = wrapper.getComponent(ElDialog)
        const form = document.body.querySelector(".measure-edit-fields")!
        expect(form).toBeTruthy()
        await wrapper.setProps({ draft: undefined })
        expect(form.isConnected).toBe(true)
        expect(!!form.closest("[inert]")).toBe(true)
        expect(document.body.querySelector<HTMLButtonElement>(".el-dialog__footer .el-button--primary")?.disabled).toBe(true)
        await wrapper.setProps({ draft: { ...row, name: "颜色.2" } })
        dialog.vm.$emit("closed")
        await flushPromises()
        expect(document.body.textContent).toContain("颜色.2")
        await wrapper.setProps({ draft: undefined })
        dialog.vm.$emit("closed")
        await flushPromises()
        expect(document.body.querySelector(".measure-edit-fields")).toBeNull()
    } finally {
        wrapper.unmount()
    }
})

it("行内与详细编辑保留原文并共享字段错误, 替换目标不会回填旧草稿", async () => {
    const row = reactive<TemplateMeasureDefinition>({
        name: "demo",
        value: "值",
        dataCategory: "Uncategorized",
        enabled: true,
        description: "一\n二",
        displayFolder: "",
    })
    const wrapper = mount(MeasuresEditor, { attachTo: document.body, props: { modelValue: [row], bridge: markRaw({} as BridgeClient), disabled: false } })
    try {
        const cell = wrapper.get<HTMLTextAreaElement>('textarea[aria-label="描述 1"]')
        expect(cell.element.value).toBe("一\n二")
        cell.element.focus()
        await cell.setValue(" 开头\n结尾")
        expect(cell.attributes("aria-invalid")).toBe("true")
        const tableForm = cell.element.closest("form.el-form")!
        const descriptionError = cell.attributes("aria-describedby")!
        cell.element.blur()
        await vi.waitFor(() => expect(document.getElementById(descriptionError)?.textContent).toBe("请删除开头或末尾的空白。"))
        const reason = tableForm.querySelector('[data-scaffold-field="description"] .is-error .el-form-item__error')
        expect(reason).toBe(document.getElementById(descriptionError))
        expect(wrapper.find('[data-scaffold-invalid="true"]').exists()).toBe(false)
        expect(measuresIssue([row])?.field).toBe("description")
        await cell.trigger("keydown", { key: "F2" })
        await flushPromises()
        const dialog = new DOMWrapper(document.body.querySelector<HTMLElement>('[role="dialog"]')!)
        const description = dialog.get('textarea[aria-label="描述"]')
        const folder = dialog.get<HTMLTextAreaElement>('textarea[aria-label="显示文件夹"]')
        const save = dialog.findAll("button").find((button) => button.text() === "保存")!
        expect(description.attributes("aria-invalid")).toBe("true")
        const detailForm = dialog.get("form.el-form")
        expect(tableForm.contains(detailForm.element)).toBe(false)
        expect(description.attributes("aria-describedby")).not.toBe(descriptionError)
        expect(save.attributes("disabled")).toBeDefined()
        await folder.setValue("销售\n明细")
        expect(folder.attributes("aria-invalid")).toBe("true")
        await vi.waitFor(() => expect(detailForm.findAll(".is-error .el-form-item__error")).toHaveLength(2))
        expect(document.getElementById(description.attributes("aria-describedby")!)?.textContent).toBe("请删除开头或末尾的空白。")
        expect(document.getElementById(folder.attributes("aria-describedby")!)?.textContent).toBe("显示文件夹不能包含换行。")
        await description.setValue("第一行\n第二行")
        expect(save.attributes("disabled")).toBeDefined()
        await folder.setValue("销售 明细")
        expect(folder.attributes("aria-describedby")).toBeUndefined()
        // 收起期间仍挂载的提示应保留原文, 空节点会在移除前留下第二段间距.
        expect(detailForm.findAll('[role="alert"]').map((alert) => alert.text())).not.toContain("")
        expect(save.attributes("disabled")).toBeUndefined()
        await save.trigger("click")
        expect(row).toMatchObject({ description: "第一行\n第二行", displayFolder: "销售 明细" })
        expect(cell.attributes("aria-describedby")).toBeUndefined()
        await vi.waitFor(() => expect(reason?.isConnected).toBe(false))
        expect(measuresIssue([row])).toBeUndefined()
        const inlineFolder = wrapper.get('textarea[aria-label="显示文件夹 1"]')
        await inlineFolder.setValue("原\u2028文")
        expect(inlineFolder.attributes("aria-invalid")).toBe("true")
        expect(measuresIssue([row])?.field).toBe("displayFolder")
        await wrapper.get('button[aria-label="编辑 1"]').trigger("click")
        await flushPromises()
        await dialog.get('textarea[aria-label="显示文件夹"]').setValue("弹窗草稿")
        const replacement = { ...row, displayFolder: "" }
        await wrapper.setProps({ modelValue: [replacement] })
        expect(wrapper.emitted("dialog")?.at(-1)).toEqual([false])
        expect(row.displayFolder).toBe("原\u2028文")
        expect(replacement.displayFolder).toBe("")
        await wrapper.setProps({ disabled: true })
        expect(wrapper.get('button[aria-label="移除 1"]').attributes("disabled")).toBeDefined()
        await wrapper.get('button[aria-label="编辑 1"]').trigger("click")
        expect(wrapper.emitted("dialog")?.at(-1)).toEqual([false])
        const rows = reactive([replacement, { ...replacement, name: "second" }])
        await wrapper.setProps({ modelValue: rows, disabled: false })
        await wrapper.get('button[aria-label="移除 2"]').trigger("click")
        expect(rows.map((item) => item.name)).toEqual(["demo"])
    } finally {
        wrapper.unmount()
    }
})

it("辅助表默认全部折叠, 独立展开与关闭且锁定时保持原状态", async () => {
    const wrapper = mount(TemplateQueries, { props: { queries: templateQueries, modelValue: [], groups: {}, disabled: false } })
    try {
        const toggles = wrapper.findAll("button[aria-expanded]")
        expect(toggles).toHaveLength(templateQueries.length)
        expect(toggles.every((button) => button.attributes("aria-expanded") === "false")).toBe(true)
        expect(wrapper.findAllComponents(CodeEditor)).toHaveLength(0)
        await toggles[0]!.trigger("click")
        await toggles[1]!.trigger("click")
        expect(wrapper.findAllComponents(CodeEditor)).toHaveLength(2)
        expect(toggles.slice(0, 2).every((button) => button.attributes("aria-expanded") === "true")).toBe(true)
        await toggles[0]!.trigger("click")
        expect(toggles[0]!.attributes("aria-expanded")).toBe("false")
        expect(toggles[1]!.attributes("aria-expanded")).toBe("true")
        await wrapper.setProps({ disabled: true })
        await toggles[1]!.trigger("click")
        expect(toggles[1]!.attributes("aria-expanded")).toBe("true")
        await wrapper.setProps({ disabled: false })
        expect(wrapper.findAllComponents(CodeEditor)).toHaveLength(1)
    } finally {
        wrapper.unmount()
    }
})

it("日期关闭保持原生禁用和业务禁用外观, 再开启保留字段与编号", async () => {
    const draft = createConfigurationDraft("zh-cn")
    const before = JSON.stringify(draft.calendar)
    const wrapper = mount(CalendarTableFields, {
        props: { calendar: draft.calendar, periods: draft.periods, calendarEnabled: false, disabled: false },
    })
    try {
        const picker = wrapper.getComponent(CalendarFieldPicker)
        expect((wrapper.get(".scaffold-grid").element.parentElement as HTMLElement).style.display).toBe("none")
        const element = picker.element
        expect(picker.findAll('input[type="checkbox"]').every((input) => (input.element as HTMLInputElement).disabled)).toBe(true)
        expect(picker.findAll(".operation-lock")).toHaveLength(0)
        picker.findAllComponents(ElCheckboxGroup)[0]!.vm.$emit("update:modelValue", ["Dates"])
        picker.findAllComponents(ElCheckbox)[0]!.vm.$emit("update:modelValue", false)
        expect(JSON.stringify(draft.calendar)).toBe(before)
        expect(picker.emitted("change")).toBeUndefined()
        await wrapper.setProps({ calendarEnabled: true })
        expect((wrapper.get(".scaffold-grid").element.parentElement as HTMLElement).style.display).toBe("")
        expect(wrapper.getComponent(CalendarFieldPicker).element).toBe(element)
        expect(JSON.stringify(draft.calendar)).toBe(before)
        expect(picker.findAll('input[type="checkbox"]').some((input) => !(input.element as HTMLInputElement).disabled)).toBe(true)
    } finally {
        wrapper.unmount()
    }
})

it("临时锁只稳定原本可编辑的字段和按钮, 必需字段保持业务禁用", () => {
    const draft = createConfigurationDraft("zh-cn")
    const wrapper = mount(CalendarFieldPicker, {
        props: { calendar: draft.calendar, disabled: true, operationLocked: true },
    })
    try {
        const choices = wrapper.findAll(".calendar-fields__choice")
        expect(choices[0]!.classes()).not.toContain("operation-lock")
        expect(choices[1]!.classes()).toContain("operation-lock")
        expect(wrapper.findAll("button").every((button) => button.classes().includes("operation-lock"))).toBe(true)
        expect(wrapper.findAll(".el-checkbox-group.operation-lock")).toHaveLength(0)
    } finally {
        wrapper.unmount()
    }
})

it("辅助表整体折叠保留草稿, 分组校验错误自动展开", async () => {
    const wrapper = mount(TemplateQueries, { props: { queries: templateQueries, modelValue: ["Hour24"], groups: { Hour24: "model" }, disabled: false } })
    try {
        const details = wrapper.get("details")
        expect((details.element as HTMLDetailsElement).open).toBe(false)
        await wrapper.setProps({ groups: { Hour24: "   " } })
        expect((details.element as HTMLDetailsElement).open).toBe(true)
        expect(wrapper.get('[data-template-group="Hour24"] input').attributes("aria-invalid")).toBe("true")
        await details.get("summary").trigger("click")
        expect((details.element as HTMLDetailsElement).open).toBe(true)
        expect(wrapper.emitted("update:modelValue")).toBeUndefined()
    } finally {
        wrapper.unmount()
    }
})

it("新建模板度量值关闭后保留同一编辑器与草稿, 模型场景始终显示", async () => {
    const bridge = markRaw(new BridgeClient(new MockTransport()))
    const draft = reactive(createConfigurationDraft("zh-cn"))
    draft.measuresEnabled = true
    draft.measures = [{ name: "原名称", value: "未提交长值", dataCategory: "Uncategorized", enabled: true, description: "保留", displayFolder: "模板" }]
    const wrapper = mount(ConfigurationFields, {
        props: { draft, bridge, step: "measures", visited: new Set(["measures"]), idPrefix: "test", disabled: false, locked: false, definitions: [] },
    })
    try {
        const editor = wrapper.getComponent(MeasuresEditor)
        const input = editor.get('textarea[aria-label="值 1"]')
        await input.setValue("修改后的草稿")
        draft.measuresEnabled = false
        await flushPromises()
        const content = editor.get("form").element.parentElement as HTMLElement
        expect(content.style.display).toBe("none")
        expect((input.element as HTMLInputElement).disabled).toBe(true)
        draft.measuresEnabled = true
        await flushPromises()
        expect(content.style.display).toBe("")
        expect(wrapper.getComponent(MeasuresEditor).get('textarea[aria-label="值 1"]').element).toBe(input.element)
        expect(draft.measures[0]?.value).toBe("修改后的草稿")
        await wrapper.setProps({ modelConfiguration: true })
        expect(wrapper.get("#section-test-measures").find("[data-optional]").exists()).toBe(false)
        expect(content.style.display).toBe("")
    } finally {
        wrapper.unmount()
        bridge.dispose()
    }
})
