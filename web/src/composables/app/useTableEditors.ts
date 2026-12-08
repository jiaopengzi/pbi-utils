/**
 * FilePath    : pbi-utils\web\src\composables\app\useTableEditors.ts
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 按当前模型和表保留已展开过的说明编辑器及断线草稿.
 */
import { computed, inject, provide, shallowReactive, watch, type InjectionKey } from "vue"
import type { ProjectSnapshot } from "@/bridge/client"
import { isReadOnlyProject } from "@/bridge/modelAccess"
import { modelTargetKey } from "@/features/model/modelTarget"
import type { ModelEditSession } from "@/features/model/modelEditSession"

const outletsKey: InjectionKey<Map<string, HTMLElement | null>> = Symbol("tableEditors")

/** 应用拥有编辑器, 表行只登记挂载位置. 筛选或切页时移回隐藏区保留原生撤销历史, 换模型或删表时销毁. */
export function provideTableEditors(project: () => ProjectSnapshot | undefined) {
    const outlets = shallowReactive(new Map<string, HTMLElement | null>())
    const drafts = new Map<string, ModelEditSession>()
    provide(outletsKey, outlets)
    const identity = computed(() => {
        const current = project()
        return current && !isReadOnlyProject(current) ? modelTargetKey(current) : ""
    })
    watch(
        [identity, () => project()?.model.tables],
        ([target, tables], [previous]) => {
            const valid = new Set(target && target === previous ? tables?.map((table) => table.name) : [])
            for (const name of outlets.keys())
                if (!valid.has(name)) {
                    outlets.delete(name)
                    drafts.delete(name)
                }
        },
        { flush: "sync" },
    )
    /** 只采集当前绑定下确有修改的说明, 忽略已卸载目标的迟到通知. */
    function capture(session: ModelEditSession) {
        if (session.targetIdentity !== identity.value || !outlets.has(session.objectName)) return
        if (session.conflict || session.value !== session.sourceValue) drafts.set(session.objectName, session)
        else drafts.delete(session.objectName)
    }
    return { outlets, identity, capture, drafts }
}

/** 独立挂载表面板时没有应用容器, 由面板自身托管同一组编辑器. */
export function useTableOutlets() {
    return inject(outletsKey, undefined)
}
