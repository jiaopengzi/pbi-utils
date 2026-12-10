/**
 * FilePath    : pbi-utils\web\src\features\code\editorSearch.ts
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 为 CodeMirror 原生查找栏添加尾随防抖, 保留查找与替换命令.
 */
import { searchPanelOpen } from "@codemirror/search"
import { Prec } from "@codemirror/state"
import { ViewPlugin, type EditorView } from "@codemirror/view"
import { createSearchDelay } from "@/ui/searchDelay"

/** 返回当前原生查找输入框; 搜索面板关闭时返回 null. */
export function getEditorSearchInput(view: EditorView) {
    return view.dom.querySelector<HTMLInputElement>(".cm-search input[main-field]")
}

/** 查找框改用 input 事件, 阻止同一输入从原生的 keyup 或 change 提前提交. */
function skipNativeCommit(event: Event) {
    event.stopImmediatePropagation()
}

/** 绑定已挂载的查找栏; 返回取消等待和事件的函数, 面板尚未挂载时不注册. */
function bindSearchInput(view: EditorView): (() => void) | undefined {
    const field = getEditorSearchInput(view)
    const panel = field?.closest(".cm-search")
    const change = field?.onchange
    if (!field || !panel || !change) return

    const events = new AbortController()
    const { signal } = events
    const commit = change.bind(field)
    let composing = false
    const { cancel, schedule } = createSearchDelay(apply)

    field.addEventListener("change", skipNativeCommit, { capture: true, signal })
    field.addEventListener("keyup", skipNativeCommit, { capture: true, signal })

    /** 结束当前等待, 让原生处理器按面板里的文本和选项提交查询. */
    function apply() {
        cancel()
        commit(new Event("change"))
    }

    /** 合并文字输入; 空查找词立即恢复未筛选状态. */
    const queue = () => {
        if (field.value) schedule()
        else apply()
    }

    field.addEventListener(
        "input",
        (event) => {
            if (!composing && !(event instanceof InputEvent && event.isComposing)) queue()
        },
        { signal },
    )
    field.addEventListener(
        "compositionstart",
        () => {
            composing = true
            cancel()
        },
        { signal },
    )
    field.addEventListener(
        "compositionend",
        () => {
            composing = false
            queue()
        },
        { signal },
    )
    view.dom.addEventListener(
        "keydown",
        (event) => {
            const inTextField = event.target instanceof HTMLInputElement && event.target.type === "text" && panel.contains(event.target)
            const shortcut = event.key === "F3" || ((event.ctrlKey || event.metaKey) && !event.altKey && event.key.toLowerCase() === "g")
            if (!shortcut && !(inTextField && event.key === "Enter")) return
            if (composing || event.isComposing || event.keyCode === 229) event.stopPropagation()
            else apply()
        },
        { capture: true, signal },
    )
    panel.addEventListener(
        "click",
        (event) => {
            if (event.target instanceof Element && event.target.closest('button:not([name="close"])')) apply()
        },
        { capture: true, signal },
    )

    return () => {
        cancel()
        events.abort()
    }
}

/** 在原生面板渲染后接入查找框, 关闭面板或销毁视图时释放监听和定时器. */
export const editorSearchInput = Prec.lowest(
    ViewPlugin.define((view) => {
        let unbind = searchPanelOpen(view.state) ? bindSearchInput(view) : undefined
        /** 清理当前面板, 语言切换打开的新面板拥有独立的等待状态. */
        function release() {
            unbind?.()
            unbind = undefined
        }
        return {
            update(update) {
                if (searchPanelOpen(update.state)) unbind ??= bindSearchInput(view)
                else release()
            },
            destroy: release,
        }
    }),
)
