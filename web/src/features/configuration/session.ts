/**
 * FilePath    : pbi-utils\web\src\features\configuration\session.ts
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 按当前文档的桥接会话和宿主目标句柄保留模型配置草稿.
 */
import type { BridgeClient } from "@/bridge/client"
import type { ConfigurationDraft } from "./draft"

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
