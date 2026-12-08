/**
 * FilePath    : pbi-utils\web\src\features\configuration\saveStatus.ts
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 根据宿主保存事实选择配置恢复提示, 不把未保存草稿或未知结果当成已提交.
 */
import type { ProjectSnapshot } from "@/bridge/client"
import { requiresModelVerification } from "@/bridge/modelAccess"
import { hostText, t } from "@/i18n"

/** 从挂起快照提取恢复说明. 缺少回读证据且没有错误码时不能照搬可能声称成功的消息. */
export function modelRecoveryMessage(project?: ProjectSnapshot): string {
    const fallback = t(configurationRecoveryKey(project))
    return requiresModelVerification(project) && !project?.saveResult?.errorCode ? fallback : hostText(project?.saveResult?.message) || fallback
}

/** 返回当前项目的兜底提示键, 待核验优先于提交布尔值; 调用方仍优先展示宿主原错误, 本函数不改变保存权限或草稿. */
export function configurationRecoveryKey(project?: ProjectSnapshot): string {
    const result = project?.saveResult
    return requiresModelVerification(project)
        ? "configuration.verification"
        : result?.modelSaved === true
          ? "configuration.partial"
          : result?.fileSaved === true
            ? "configuration.fileSaved"
            : "configuration.uncommitted"
}
