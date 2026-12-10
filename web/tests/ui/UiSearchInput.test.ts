/**
 * FilePath    : pbi-utils\web\tests\ui\UiSearchInput.test.ts
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 验证搜索框图标、尾随防抖、输入法和外部查询重置.
 */
import { mount } from "@vue/test-utils"
import { afterEach, beforeEach, expect, it, vi } from "vitest"
import UiSearchInput from "@/ui/UiSearchInput.vue"

beforeEach(() => vi.useFakeTimers())
afterEach(() => vi.useRealTimers())

it("即时显示输入, 停笔后只应用最后一次查询, Enter 和清空可立即应用", async () => {
    const search = mount(UiSearchInput, { props: { modelValue: "", placeholder: "搜索函数" }, attrs: { "aria-label": "搜索" } })
    try {
        const input = search.get<HTMLInputElement>('input[aria-label="搜索"]')
        expect(input.attributes("placeholder")).toBe("搜索函数")
        expect(search.get(".el-input__prefix .ui-icon").attributes("aria-hidden")).toBe("true")
        await input.setValue("S")
        await vi.advanceTimersByTimeAsync(200)
        await input.setValue("SUM")
        expect(input.element.value).toBe("SUM")
        await vi.advanceTimersByTimeAsync(249)
        expect(search.emitted("update:modelValue")).toBeUndefined()
        await vi.advanceTimersByTimeAsync(1)
        expect(search.emitted("update:modelValue")).toEqual([["SUM"]])
        await search.setProps({ modelValue: "SUM" })
        await input.setValue("SUMX")
        await input.trigger("keydown", { key: "Enter" })
        expect(search.emitted("update:modelValue")).toEqual([["SUM"], ["SUMX"]])
        await search.setProps({ modelValue: "SUMX" })
        await input.setValue("")
        expect(search.emitted("update:modelValue")).toEqual([["SUM"], ["SUMX"], [""]])
    } finally {
        search.unmount()
    }
})

it("输入法候选不触发搜索, 重置搜索上下文使待处理输入失效", async () => {
    const search = mount(UiSearchInput, { props: { modelValue: "", resetKey: 0 } })
    try {
        const input = search.get<HTMLInputElement>("input")
        await input.setValue("a")
        await input.trigger("compositionstart")
        await input.setValue("ri")
        await input.trigger("keydown", { key: "Enter", isComposing: true })
        await vi.advanceTimersByTimeAsync(250)
        expect(search.emitted("update:modelValue")).toBeUndefined()
        expect(search.emitted("enter")).toBeUndefined()
        input.element.value = "日期"
        await input.trigger("compositionend")
        await vi.advanceTimersByTimeAsync(249)
        expect(search.emitted("update:modelValue")).toBeUndefined()
        await search.setProps({ resetKey: 1 })
        await vi.advanceTimersByTimeAsync(1)
        expect(input.element.value).toBe("")
        expect(search.emitted("update:modelValue")).toBeUndefined()
    } finally {
        search.unmount()
    }
})
