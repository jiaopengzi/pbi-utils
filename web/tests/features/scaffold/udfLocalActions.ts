/**
 * FilePath    : pbi-utils\web\tests\features\scaffold\udfLocalActions.ts
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 经实际本地卡片和详情执行编辑、删除, 覆盖父级模态锁交接.
 */
import { DOMWrapper, flushPromises, type VueWrapper } from "@vue/test-utils"

/** 打开指定本地函数详情并点击操作图标, 卡片或对应弹窗缺失时直接使测试失败. */
export async function localAction(wrapper: Pick<VueWrapper, "get">, name: string, action: "编辑" | "删除"): Promise<void> {
    await wrapper.get(`[data-package="${name}"] footer button`).trigger("click")
    await flushPromises()
    const detail = new DOMWrapper(document.querySelector<HTMLElement>(`[role="dialog"][aria-label="${name}"]`)!)
    await detail.get(`button[aria-label="${action}"]`).trigger("click")
    await flushPromises()
}
