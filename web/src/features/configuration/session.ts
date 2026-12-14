/**
 * FilePath    : pbi-utils\web\src\features\configuration\session.ts
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 按当前文档的桥接会话和宿主目标句柄保留模型配置草稿.
 */
import type { BridgeClient, ProjectSnapshot } from "@/bridge/client"
import type { ConfigurationDraft, ConfigurationOperation } from "./draft"

/** 收集各个可独立应用的配置段, 排除业务修订和服务端句柄. */
function editableSections(draft: ConfigurationDraft) {
    return {
        auxiliary: {
            tables: draft.templateQueries,
            bases: draft.calculationGroupBaseMeasures,
            markerDecisions: draft.markerDecisions,
            folder: draft.dwmqhyFolder,
            groups: draft.templateQueryGroups,
            unitMarker: draft.unitMarker,
            dwmqhyMarkers: draft.dwmqhyMarkers,
            dwmqhyDate: draft.dwmqhyDate,
            calculationGroupPrecedences: draft.calculationGroupPrecedences,
        },
        measures: { mode: draft.measuresMode, measures: draft.measures },
        sample: draft.sample,
        periods: draft.periods,
        calendar: draft.calendar,
        udfs: draft.udfs,
    }
}

const recovery = new WeakMap<BridgeClient, { path: string; draft: ConfigurationDraft; baseline: Map<string, string> }>()

/** 在权威回填前记住未提交的段, 回填后只更新干净段与显式重读或成功提交的段. */
export function bindRecoveryDraft(bridge: BridgeClient, project: ProjectSnapshot, draft: ConfigurationDraft, accepted?: ConfigurationOperation) {
    const previous = recovery.get(bridge)
    const baseline = previous?.draft === draft && previous.path === project.projectPath ? previous.baseline : new Map<string, string>()
    const dirty = new Set(
        Object.entries(editableSections(draft))
            .filter(([key, value]) => baseline.has(key) && baseline.get(key) !== JSON.stringify(value))
            .map(([key]) => key),
    )
    return () => {
        for (const [key, value] of Object.entries(editableSections(draft))) if (!dirty.has(key) || key === accepted) baseline.set(key, JSON.stringify(value))
        recovery.set(bridge, { path: project.projectPath, draft, baseline })
    }
}

/** 仅取此次失联句柄的已改配置, 包括切到其他页面后仍保存在会话中的草稿. */
export function lostConfigurationDraft(bridge: BridgeClient, path: string) {
    const current = recovery.get(bridge)
    if (current?.path !== path) return undefined
    const changes = Object.entries(editableSections(current.draft)).filter(([key, value]) => current.baseline.get(key) !== JSON.stringify(value))
    return changes.length ? Object.fromEntries(changes) : undefined
}

const currentDrafts = new WeakMap<BridgeClient, Map<string, ConfigurationDraft>>()

/** 当前模型草稿仅以宿主完整目标句柄为键, 目标换绑后不会按同名或路径迁移. */
export function configurationDrafts(bridge: BridgeClient): Map<string, ConfigurationDraft> {
    let drafts = currentDrafts.get(bridge)
    if (!drafts) {
        drafts = new Map()
        currentDrafts.set(bridge, drafts)
    }
    return drafts
}
