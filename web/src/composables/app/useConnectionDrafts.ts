/**
 * FilePath    : pbi-utils\web\src\composables\app\useConnectionDrafts.ts
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 在模型编辑器卸载前按需读取当前目标未提交的草稿, 仅保留在窗口内存.
 */
import { inject, onScopeDispose, provide, type InjectionKey } from "vue"
import type { ProjectSnapshot } from "@/bridge/client"

type DraftReader = () => unknown
const readersKey: InjectionKey<Map<string, DraftReader>> = Symbol("connectionDraftReaders")
const targetKey: InjectionKey<() => ProjectSnapshot> = Symbol("connectionDraftTarget")

/** 在应用根提供草稿读取入口. 仅在目标失联时采集, 不在键入时复制模型或草稿. */
export function useConnectionDrafts() {
    const readers = new Map<string, DraftReader>()
    provide(readersKey, readers)
    return () => Object.fromEntries(Array.from(readers, ([name, read]) => [name, read()]).filter(([, value]) => value !== undefined))
}

/** 仅在当前模型子树发布身份, 新建工程中复用的编辑器不会进入断线恢复. */
export function provideConnectionDraftTarget(project: () => ProjectSnapshot): void {
    provide(targetKey, project)
}

/** 登记模型内一个实际编辑器; 离开页面即移除, 不保存其业务引用或赋予写入能力. */
export function useConnectionDraft(name: string, read: DraftReader): void {
    const readers = inject(readersKey, undefined)
    const target = inject(targetKey, undefined)
    if (!readers || !target) return
    const readCurrent = () => (target().projectPath.startsWith("model://") ? read() : undefined)
    readers.set(name, readCurrent)
    onScopeDispose(() => readers.delete(name))
}
