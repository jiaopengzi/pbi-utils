/**
 * FilePath    : pbi-utils\web\src\features\model\operationFreshness.ts
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : Desktop 操作准备前读取同一权威目标, 保留待处理状态和精确请求边界.
 */
import { BridgeError, type BridgeClient, type ProjectSnapshot } from "@/bridge/client"
import { hasPendingModelUpdate, isConnectedDesktopProject, isReadOnlyProject } from "@/bridge/modelAccess"
import { sameModelTarget } from "./modelTarget"

/**
 * Desktop 操作准备前只读最新模型. refreshReport 为真时离线工程也须重读报表引用, onRequest 交接请求身份以支持取消.
 * 返回同目标权威快照, 其他来源保留原快照; 身份变化或待处理状态抛出稳定错误, 不重放写入.
 */
export async function readModelForOperation(
    bridge: BridgeClient,
    original: ProjectSnapshot,
    onRequest: (id: string) => void,
    refreshReport = false,
): Promise<ProjectSnapshot> {
    if (hasPendingModelUpdate(original)) throw new BridgeError("UNSAVED_CHANGES", "上次保存未完成, 请先完成保存或核验")
    if (!refreshReport && !isConnectedDesktopProject(original)) return original
    const request = bridge.request("project.inspect", {})
    onRequest(request.id)
    const fresh = await request.promise
    if (!sameModelTarget(original, fresh)) throw new BridgeError("STALE_CONFIGURATION_TARGET", "配置目标已失效, 请重新读取")
    if (hasPendingModelUpdate(fresh)) throw new BridgeError("UNSAVED_CHANGES", "上次保存未完成, 请先完成保存或核验")
    if (isReadOnlyProject(fresh)) throw new BridgeError("READ_ONLY_MODEL", "当前远端模型只读")
    return fresh
}
