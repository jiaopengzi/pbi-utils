/**
 * FilePath    : pbi-utils\web\src\ui\message.ts
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 共用浮动消息提示, 同一时刻只展示一条终态, 不挤占页面布局.
 */
import { ElMessage } from "element-plus"
import { hostText } from "@/i18n"
import { savedStageWarningPrefix } from "@/i18n/hostMessages"
// 浮动提示也走品牌 SCSS, 默认 CSS 会重新注入基础变量并覆盖全局品牌色.
import "element-plus/es/components/message/style/index"

type MessageEntry = { important: boolean; host: HTMLElement; close?: () => void; persistent: string[] }
let current: MessageEntry | undefined

/** 新操作接管提示位置时清除上次短消息, 常驻清理警告必须等待用户手动关闭. */
export function dismissTransientMessage(): void {
    if (!current || current.persistent.length) return
    current.host.remove()
    current.close?.()
    current = undefined
}

/** 全部页面共用一个终态位置. 替换时保留尚未手动关闭的清理警告, 不关闭独立在途操作、确认或第三方消息. */
export function showMessage(message: string, type: "success" | "error" | "warning" | "info" = "success", staticHint = false) {
    // 设置等多面板并行初始化时, 迟到的静态说明不能遮住已显示的错误或警告.
    if (staticHint && current?.important) return
    const text = hostText(message)
    const persistent = new Set(current?.persistent)
    if (message.startsWith(savedStageWarningPrefix)) persistent.add(text)
    // close 会等待 Vue 离场动画. 先移除本应用持有的挂载点, 保证同帧连续结果也不会叠放.
    current?.host.remove()
    current?.close?.()
    const entry: MessageEntry = {
        important: type === "error" || type === "warning" || !!persistent.size,
        host: document.createElement("div"),
        persistent: [...persistent],
    }
    current = entry
    document.body.append(entry.host)
    const handle = ElMessage({
        appendTo: entry.host,
        message: [...new Set([text, ...persistent])].join("\n"),
        type: persistent.size && type !== "error" ? "warning" : type,
        customClass: "app-feedback-message",
        showClose: true,
        grouping: false,
        duration: persistent.size ? 0 : type === "error" ? 6000 : 3000,
        onClose: () => {
            entry.host.remove()
            if (current === entry) current = undefined
        },
    })
    entry.close = handle.close
    // Element Plus 同步挂载可能触发另一个页面状态回调, 迟到的实例不能盖住新消息.
    if (current !== entry) handle.close()
}
