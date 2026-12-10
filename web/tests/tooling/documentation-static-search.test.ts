/**
 * FilePath    : pbi-utils\web\tests\tooling\documentation-static-search.test.ts
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 在静态文档的目录与函数列表中验证实际内嵌脚本的搜索时序.
 */
import { readFileSync } from "node:fs"
import { dirname, resolve } from "node:path"
import { fileURLToPath } from "node:url"
import { Script } from "node:vm"
import { afterEach, beforeEach, expect, it, vi } from "vitest"

const filterPath = resolve(dirname(fileURLToPath(import.meta.url)), "../../../src/PbiUtils.Infrastructure/Documentation/filter.js")
const filterScript = new Script(readFileSync(filterPath, "utf8"), { filename: "filter.js" })

beforeEach(() => {
    vi.useFakeTimers({ toFake: ["setTimeout", "clearTimeout"] })
    document.body.innerHTML = `
        <header id="top"></header>
        <aside><details id="directory"><ul><li><a>表 <span>2</span></a></li></ul></details></aside>
        <main>
            <div id="searchbar" hidden><input id="search" type="search"><output id="matches"></output></div>
            <section><table><tbody>
                <tr><th scope="row">#table</th><td>构造表</td></tr>
                <tr><th scope="row">Table.AddColumn</th><td>添加列</td></tr>
            </tbody></table></section>
        </main>
        <footer><time datetime="2026-12-01T00:00:00Z"></time></footer>
        <a class="back-top"></a>`
    // 补齐窄屏导航依赖的 API, 过滤逻辑仍操作真实 DOM.
    const readerWindow = Object.assign(new EventTarget(), { matchMedia: () => Object.assign(new EventTarget(), { matches: false }) })
    filterScript.runInNewContext({ document, window: readerWindow, setTimeout, clearTimeout })
})

afterEach(() => {
    vi.useRealTimers()
})

/** 返回真实搜索框; 若测试夹具缺失搜索入口则立即失败. */
function searchInput(): HTMLInputElement {
    const input = document.querySelector("#search")
    if (!(input instanceof HTMLInputElement)) throw new Error("缺少导出文档搜索框")
    return input
}

/** 向搜索框输入文字, 保留输入法事件的合成状态供内嵌脚本读取. */
function enterText(input: HTMLInputElement, value: string, isComposing = false): void {
    input.value = value
    input.dispatchEvent(new InputEvent("input", { bubbles: true, isComposing }))
}

/** 从页面读取仍显示的函数名称, 包含脚本添加的高亮文本. */
function visibleFunctions(): (string | null)[] {
    return [...document.querySelectorAll("tr:not([hidden]) th")].map((cell) => cell.textContent)
}

it("延迟连续输入的筛选并只应用最后一个搜索词", () => {
    const input = searchInput()
    enterText(input, "#table")
    vi.advanceTimersByTime(150)
    enterText(input, "Column")
    vi.advanceTimersByTime(249)
    expect(visibleFunctions()).toEqual(["#table", "Table.AddColumn"])
    vi.advanceTimersByTime(1)
    expect(visibleFunctions()).toEqual(["Table.AddColumn"])
    expect(document.querySelector("mark")?.textContent).toBe("Column")
})

it("输入法选词期间保持现有结果, Enter 和清空立即更新", () => {
    const input = searchInput()
    enterText(input, "Column")
    input.dispatchEvent(new CompositionEvent("compositionstart", { bubbles: true }))
    enterText(input, "gou", true)
    input.dispatchEvent(new KeyboardEvent("keydown", { key: "Enter", isComposing: true }))
    vi.advanceTimersByTime(300)
    expect(visibleFunctions()).toEqual(["#table", "Table.AddColumn"])

    enterText(input, "构造表", true)
    input.dispatchEvent(new CompositionEvent("compositionend", { bubbles: true }))
    expect(visibleFunctions()).toEqual(["#table", "Table.AddColumn"])
    input.dispatchEvent(new KeyboardEvent("keydown", { key: "Enter" }))
    expect(visibleFunctions()).toEqual(["#table"])

    enterText(input, "Column")
    enterText(input, "")
    expect(visibleFunctions()).toEqual(["#table", "Table.AddColumn"])
    vi.advanceTimersByTime(300)
    expect(visibleFunctions()).toEqual(["#table", "Table.AddColumn"])
})
