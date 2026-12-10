/**
 * FilePath    : pbi-utils\web\src\ui\searchDelay.ts
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 交互搜索共用的防抖时长、定时器和下拉筛选词上下文.
 */
import type { InjectionKey, Ref } from "vue"

export const searchDelay = 250
export const selectSearchQuery: InjectionKey<Readonly<Ref<string>>> = Symbol("selectSearchQuery")

/** 为传入的搜索动作安排一次尾随执行, 调用方退出或需要立即执行时可取消等待. */
export function createSearchDelay(run: () => void) {
    let timer: ReturnType<typeof setTimeout> | undefined
    /** 取消尚未执行的搜索, 可重复调用. */
    function cancel() {
        clearTimeout(timer)
        timer = undefined
    }
    /** 从最近一次输入起重新计时. */
    function schedule() {
        cancel()
        timer = setTimeout(() => {
            timer = undefined
            run()
        }, searchDelay)
    }
    return { cancel, schedule }
}
