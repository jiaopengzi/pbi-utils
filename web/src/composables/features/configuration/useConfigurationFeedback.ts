/**
 * FilePath    : pbi-utils\web\src\composables\features\configuration\useConfigurationFeedback.ts
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 根据本次配置回执显示结果、模板告警及恢复动作的提示.
 */
import type { ConfigurationContext, ModelConfigurationRequest } from "@/bridge/client"
import { isConnectedDesktopProject, isModelUpdateComplete } from "@/bridge/modelAccess"
import { useI18n } from "@/composables/i18n/useI18n"
import { useFeedback } from "@/composables/ui/useFeedback"
import { sameConfigurationTarget } from "@/features/configuration/context"
import { modelUpdateMessage } from "@/features/configuration/saveStatus"
import type { ConfigurationOperation } from "@/features/configuration/draft"
import { calendarRefreshWarning, savedStageWarningPrefix } from "@/i18n/hostMessages"

/** 提供仅在收到本次终态时调用的配置反馈. 消息跟随当前语言, 卸载后由共享反馈通道丢弃. */
export function useConfigurationFeedback() {
    const { t, hostText } = useI18n()
    const { showFeedback } = useFeedback()

    /** 仅收集同目标确定完成回执相对 original 新增的模板告警; 重复值合并, 历史快照不重放, 不改变成功或恢复状态. */
    function measureWarnings(original: ConfigurationContext, value: ConfigurationContext): string[] {
        if (!isModelUpdateComplete(value.project) || !sameConfigurationTarget(original, value)) return []
        const previous = new Map<string, number>()
        for (const warning of original.project.warnings) previous.set(warning, (previous.get(warning) ?? 0) + 1)
        const added = new Set<string>()
        for (const warning of value.project.warnings) {
            if (warning.startsWith(savedStageWarningPrefix)) continue
            const count = previous.get(warning) ?? 0
            if (count) previous.set(warning, count - 1)
            else added.add(warning)
        }
        return Array.from(added, hostText)
    }

    /** 将完成说明和本次新增警告合为一个终态, 保留每项业务事实. */
    function completed(message: string, warnings: string[]): void {
        showFeedback({ message: [message, ...warnings].join("\n"), type: warnings.length ? "warning" : "success" })
    }
    /** 显示 operation 的已完成结果, 使用原上下文 current 和本次回执 value 筛选新告警, 辅助表提示只看实际提交的 request. */
    function showApplied(
        operation: ConfigurationOperation,
        current: ConfigurationContext,
        value: ConfigurationContext,
        request: ModelConfigurationRequest,
    ): void {
        const desktop = isConnectedDesktopProject(value.project)
        const applied = desktop ? modelUpdateMessage(value.project) : t("configuration.applied")
        const reportSaved = desktop && value.project.saveResult?.fileSaved
        if (operation === "calendar" && !value.noChanges) {
            const warnings = new Set(value.project.warnings.filter((warning) => !warning.startsWith(savedStageWarningPrefix)))
            // 同一模型可以连续两次需要刷新; 以每次真实提交的回执为准, 其余警告跳过已存在的快照说明.
            const refresh = desktop && warnings.delete(calendarRefreshWarning)
            for (const warning of current.project.warnings) warnings.delete(warning)
            const summary = refresh && !reportSaved ? t("configuration.calendarAppliedRefreshDesktop") : applied
            showFeedback({
                message: [summary, ...(refresh && reportSaved ? [hostText(calendarRefreshWarning)] : []), ...Array.from(warnings, hostText)].join("\n"),
                type: warnings.size ? "warning" : "success",
            })
        } else if (operation === "auxiliary" && value.isSimulation) {
            showFeedback({ message: t(value.noChanges ? "configuration.noChanges" : "configuration.auxiliarySimulation"), type: "info" })
        } else if (operation === "auxiliary" && desktop && !value.noChanges && request.templateQueries?.some((id) => id !== "TypeDetails")) {
            const message = reportSaved ? `${applied}\n${t("configuration.auxiliaryRefreshSaved")}` : t("configuration.auxiliaryRefreshDesktop")
            showFeedback({ message, type: "success" })
        } else completed(value.noChanges ? t("configuration.noChanges") : applied, operation === "measures" ? measureWarnings(current, value) : [])
    }

    /** 显示恢复动作的成功回执, 区分重新读取和补存, 模板恢复时按同一目标比较新增告警. */
    function showRecovered(current: ConfigurationContext, value: ConfigurationContext, discard: boolean, measureRecovery: boolean): void {
        completed(
            t(discard && isConnectedDesktopProject(value.project) ? "app.modelReloaded" : discard ? "configuration.discarded" : "configuration.completed"),
            measureRecovery ? measureWarnings(current, value) : [],
        )
    }

    return { measureWarnings, showApplied, showRecovered }
}
