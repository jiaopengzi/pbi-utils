/**
 * FilePath    : pbi-utils\web\src\features\model\modelTarget.ts
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 当前工作区模型的完整宿主目标身份, 供快照复用、草稿隔离与操作核验共享.
 */
import type { ProjectSnapshot } from "@/bridge/client"

/** 按原顺序取出模型身份字段, 保留可选值原貌, 供严格比较及序列化共用. */
function modelTargetFields(project: ProjectSnapshot) {
    return [project.projectId, project.projectPath, project.connection?.kind, project.connection?.instanceId, project.connection?.modelId] as const
}

/** 比较两个快照的完整宿主身份, 严格区分缺失值和 null, 排除显示名称和可替换的基线. */
export function sameModelTarget(left: ProjectSnapshot, right: ProjectSnapshot): boolean {
    const expected = modelTargetFields(left)
    return modelTargetFields(right).every((value, index) => value === expected[index])
}

/** 生成草稿及缓存的 JSON 键, 保留可选字段原有序列化行为, 基线、统计及显示名称不参与. */
export function modelTargetKey(project: ProjectSnapshot): string {
    return JSON.stringify(modelTargetFields(project))
}

/** 绑定一次操作看到的目标与基线, 用于撤销旧分析和导出响应. */
export function modelBaselineKey(project: ProjectSnapshot): string {
    return JSON.stringify([modelTargetKey(project), project.baselineId])
}

/** 统计读取与恢复确认绑定目标、基线和保存事实; 恢复状态变化后须重新核验. */
export function modelReadIdentity(project: ProjectSnapshot): string {
    return JSON.stringify([modelTargetKey(project), project.baselineId, project.hasPendingChanges === true, project.saveResult ?? null])
}
