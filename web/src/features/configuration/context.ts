/**
 * FilePath    : pbi-utils\web\src\features\configuration\context.ts
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 比较当前配置目标和保存事实, 供上下文复用与回执校验.
 */
import type { ConfigurationContext, ProjectSnapshot } from "@/bridge/client"
import { sameModelTarget } from "@/features/model/modelTarget"

/** 核对两个配置上下文的宿主句柄及完整模型身份, 基线变化另由具体操作处理. */
export function sameConfigurationTarget(left: ConfigurationContext, right: ConfigurationContext): boolean {
    return left.targetId === right.targetId && sameModelTarget(left.project, right.project)
}

/** 返回有界保存事实的结构键, 供监听与加载复用判断; 等值 JSON 回填不因对象引用不同而重复读取引擎. */
export function saveStateKey(project: ProjectSnapshot): string {
    const result = project.saveResult
    return JSON.stringify([
        project.hasPendingChanges === true,
        result?.errorCode ?? null,
        result?.modelSaved ?? null,
        result?.fileSaved ?? null,
        result?.desktopSynchronized ?? null,
        result?.message ?? null,
    ])
}
