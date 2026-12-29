/**
 * FilePath    : pbi-utils\web\scripts\ci.ts
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 统一前端检查、构建和测试的 CI 环境判定.
 */

/** 与 PowerShell 的 Test-PbiCiEnvironment 一致, 任一 CI 标记启用即按阶段串行, 测试阶段内限制并发. */
export function isCiEnvironment(): boolean {
    return [process.env.CI, process.env.GITHUB_ACTIONS].some((value) => {
        const flag = value?.trim().toLowerCase()
        return !!flag && flag !== "false" && flag !== "0"
    })
}
