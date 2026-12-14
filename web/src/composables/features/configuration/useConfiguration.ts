/**
 * FilePath    : pbi-utils\web\src\composables\features\configuration\useConfiguration.ts
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 编排当前模型配置的读取、校验、应用及保存恢复, 统一管理提交和取消阶段.
 */
import { computed, nextTick, onBeforeUnmount, provide, ref, shallowRef, useId, watch, type TemplateRef } from "vue"
import { BridgeError, type BridgeClient, type BridgePhase, type ConfigurationContext, type ProjectSnapshot } from "@/bridge/client"
import { useI18n } from "@/composables/i18n/useI18n"
import { useOperationMessage } from "@/composables/ui/useFeedback"
import { useMessageNotices } from "@/composables/ui/useMessageNotices"
import { hasPendingModelUpdate, isConnectedDesktopProject, isModelUpdateComplete, requiresModelVerification } from "@/bridge/modelAccess"
import { pendingMarkerReview } from "@/features/configuration/auxiliarySelection"
import { configurationRequest, sectionEnabled, type ConfigurationOperation, type ConfigurationSection } from "@/features/configuration/draft"
import { sameConfigurationTarget, saveStateKey } from "@/features/configuration/context"
import { canApplyPeriods, deselectedPeriodNames } from "@/features/configuration/periodSelections"
import { isTemplateMeasureDraftStale, selectTemplateMeasureMode } from "@/features/configuration/templateMeasureDraft"
import { modelRecoveryMessage } from "@/features/configuration/saveStatus"
import { scaffoldValidationKey, scaffoldValidationPrefixKey } from "@/features/scaffold/validationContext"
import { auxiliaryTableRequest } from "@/features/scaffold/auxiliaryTables"
import { dwmqhyDateTables } from "@/features/scaffold/dwmqhyDate"
import { auxiliaryTableIssue, validateConfiguration, type ScaffoldValidationIssue } from "@/features/scaffold/validation"
import { issue as fieldIssue } from "@/features/scaffold/validationRules"
import type { CalendarRelationshipConflict, CalendarRelationshipResolution, TemplateMeasureMode } from "@/features/scaffold/contracts"
import { sameModelTarget } from "@/features/model/modelTarget"
import { useConfigurationTarget } from "./useConfigurationTarget"
import { useConfigurationFeedback } from "./useConfigurationFeedback"

export type ConfigurationProps = {
    bridge: BridgeClient
    project: ProjectSnapshot
    section: ConfigurationSection
    active: boolean
    externalLocked?: boolean
    workspaceRecoveryNotices?: boolean
    /** 表格模型父级统一显示配置读取与表统计的在途提示. */
    workspaceLoadMessage?: boolean
}
export type ConfigurationEmit = {
    (event: "busy", ...args: [value: boolean]): void
    (event: "updated", ...args: [value: ProjectSnapshot]): void
}

/** 管理当前模型目标隔离的配置草稿、应用和保存恢复; props 为当前响应式输入, emit 转发权威结果, root 为视图提供的只读根节点引用, 用于定位并聚焦校验失败控件, 返回视图绑定与操作; 请求失败保留原错误和输入. */
export function useConfiguration(props: ConfigurationProps, emit: ConfigurationEmit, root: TemplateRef<HTMLElement>) {
    const { t, locale, hostText } = useI18n()
    const { showApplied, showRecovered, measureWarnings } = useConfigurationFeedback()
    const {
        context,
        draft,
        auxiliaryQueries,
        definitions,
        canWrite,
        previewContext,
        revision,
        hasCurrentContext,
        canApplyMeasureMode,
        bind,
        bindRead,
        clearForLoad,
        setCatalog,
    } = useConfigurationTarget(props, emit)
    const visited = shallowRef(new Set<string>(props.active ? [props.section] : []))
    const prefix = `configuration-${useId()}`
    const issue = shallowRef<ScaffoldValidationIssue>()
    provide(scaffoldValidationKey, issue)
    provide(scaffoldValidationPrefixKey, prefix)
    const busy = ref(false),
        loading = ref(false),
        childBusy = ref(false),
        dialog = ref(false),
        error = ref(""),
        requestId = ref(""),
        committed = ref(false),
        cancelling = ref(false)
    const relationshipWarning = shallowRef<{ table: string; conflicts: CalendarRelationshipConflict[] }>()
    const periodRemoval = shallowRef<string[]>()
    let resolveWarning: ((value?: CalendarRelationshipResolution[]) => void) | undefined
    let resolvePeriodRemoval: ((confirmed: boolean) => void) | undefined
    /** 手动关闭取消本次应用, 提交方案仅恢复发起预检的操作. */
    function finishWarning(value?: CalendarRelationshipResolution[]) {
        relationshipWarning.value = undefined
        resolveWarning?.(value)
        resolveWarning = undefined
    }
    /** 只结束本轮期间删除确认; 关闭、换目标或卸载均按取消处理. */
    function finishPeriodRemoval(confirmed = false): void {
        periodRemoval.value = undefined
        resolvePeriodRemoval?.(confirmed)
        resolvePeriodRemoval = undefined
    }
    const formLocked = computed(() => busy.value || childBusy.value || props.externalLocked === true)
    const locked = computed(() => formLocked.value || dialog.value)
    const dwmqhyDates = computed(() => dwmqhyDateTables(hasCurrentContext() ? context.value?.details : undefined, undefined, draft.value.templateQueries))
    const calculationGroupTables = computed(() => (hasCurrentContext() ? (context.value?.details.tables ?? []) : []))
    /** 恢复入口负责相同错误, 独立错误附上恢复动作, 避免替换提示时丢失任一事实. */
    const visibleError = computed(() => {
        const message = hostText(error.value)
        const project = context.value?.project
        const recovery = hasPendingModelUpdate(project) ? modelRecoveryMessage(project) : ""
        return !message || message === recovery ? "" : [message, recovery].filter(Boolean).join("\n")
    })
    /** 核验该段的开启状态与写入条件. UDF 直接使用步骤提供的目录有效性, 模型回读不重置目录校验.
     * @param operation 本次应用的配置段.
     * @param udfCanSubmit UDF 步骤当前的目录校验结果, 仅导入 UDF 时需要.
     * @returns 当前动作可以发起时为 true.
     */
    function canApply(operation: ConfigurationOperation, udfCanSubmit?: boolean): boolean {
        return (
            (operation === props.section || (props.section === "calendar" && operation === "periods")) &&
            !locked.value &&
            canWrite.value &&
            sectionEnabled(draft.value, operation) &&
            (operation !== "periods" || canApplyPeriods(draft.value.periods, context.value?.project.model.periodMeasures ?? [])) &&
            (operation !== "auxiliary" ||
                (hasCurrentContext() &&
                    !pendingMarkerReview(draft.value, context.value?.project.model) &&
                    !auxiliaryTableIssue({
                        ...draft.value,
                        templateQueryDefinitions: auxiliaryQueries.value,
                        dwmqhyDates: dwmqhyDates.value,
                        calculationGroupTables: calculationGroupTables.value,
                    }))) &&
            (operation !== "measures" || canApplyMeasureMode(context.value)) &&
            (operation !== "udfs" || udfCanSubmit === true) &&
            (operation !== "sample" || context.value?.canGenerateSample === true)
        )
    }
    useMessageNotices(
        "configuration-errors",
        () => [
            !!visibleError.value && {
                key: `${context.value?.targetId ?? props.project.projectId}:error`,
                message: visibleError.value,
                identity: error.value,
                type: "error",
            },
            !busy.value &&
                props.section === "measures" &&
                !!context.value &&
                isTemplateMeasureDraftStale(draft.value, context.value) && {
                    key: `${context.value.targetId}:measure-source-changed`,
                    message: t("configuration.measureConfigurationChanged"),
                    type: "warning",
                },
        ],
        { ready: () => props.active },
    )
    let disposed = false,
        generation = 0
    watch(
        () => busy.value || childBusy.value || dialog.value,
        (value) => emit("busy", value),
        { flush: "sync" },
    )
    watch(
        () => [props.section, props.active] as const,
        ([value, active]) => {
            if (active) visited.value = new Set([...visited.value, value])
            issue.value = undefined
            // 无变化切换复用已读取上下文; 失败保留显式重读入口, 外部文件由显式重读和应用前核验发现.
        },
    )
    watch(
        draft,
        () => {
            issue.value = undefined
        },
        { deep: true, flush: "sync" },
    )
    const operationMessage = computed(() =>
        busy.value && !relationshipWarning.value && !periodRemoval.value
            ? {
                  message: t(committed.value ? "configuration.committing" : "configuration.working"),
                  cancel: requestId.value ? cancel : undefined,
                  cancelDisabled: committed.value || cancelling.value,
                  cancelLabel: t("scaffold.cancel"),
              }
            : undefined,
    )
    const loadMessage = computed(() => (loading.value ? operationMessage.value : undefined))
    useOperationMessage(() => (props.workspaceLoadMessage && loading.value ? undefined : operationMessage.value))
    /** 提交边界来自宿主事件, 不从提示文本推断. */
    function phase(value: BridgePhase): void {
        if (value === "committing") committed.value = true
    }
    /** 仅恢复当前模式的本次编辑, 锁定期间拒绝切换, 不读取或写入宿主目标. */
    function selectMeasureMode(mode: TemplateMeasureMode): void {
        if (locked.value || !context.value || !canWrite.value) return
        selectTemplateMeasureMode(draft.value, mode, context.value)
    }
    /** 读取宿主当前目标与共享目录, 同目标新快照同步工作区; 自动读取保留既有待处理事实, 取消、迟到和换目标不授予写能力. */
    async function load(): Promise<void> {
        if (hasCurrentContext()) return
        const own = ++generation
        const original = props.project
        finishWarning()
        finishPeriodRemoval()
        clearForLoad()
        loading.value = true
        busy.value = true
        error.value = ""
        committed.value = false
        cancelling.value = false
        try {
            const catalog = props.bridge.request("scaffold.templates", {})
            requestId.value = catalog.id
            const values = await catalog.promise
            if (disposed || own !== generation || cancelling.value) return
            setCatalog(values)
            const pending = props.bridge.request("configuration.context", { target: "current" })
            requestId.value = pending.id
            const value = await pending.promise
            if (disposed || own !== generation || cancelling.value || !sameModelTarget(original, props.project) || !sameModelTarget(original, value.project))
                return
            bindRead(value)
        } catch (cause) {
            if (!disposed && own === generation && !(cause instanceof BridgeError && cause.code === "CANCELLED"))
                error.value = hostText(cause instanceof Error ? cause.message : t("scaffold.failed"))
        } finally {
            if (own === generation) {
                requestId.value = ""
                busy.value = false
                loading.value = false
            }
        }
    }
    /** 显式重读当前模板来源并替换编辑, 不写模型或重放其他动作; 失败/取消/换目标/迟到均不覆盖输入. */
    async function reloadMeasures(): Promise<void> {
        const previous = context.value
        if (!previous || locked.value) return
        const own = ++generation
        busy.value = true
        committed.value = false
        cancelling.value = false
        error.value = ""
        try {
            const pending = props.bridge.request("configuration.context", { target: "current" })
            requestId.value = pending.id
            const value = await pending.promise
            if (disposed || own !== generation || cancelling.value) return
            if (!sameConfigurationTarget(previous, value)) throw new BridgeError("STALE_CONFIGURATION_TARGET", t("configuration.measureTargetChanged"))
            bindRead(value, true)
        } catch (cause) {
            if (!disposed && own === generation && !(cause instanceof BridgeError && cause.code === "CANCELLED"))
                error.value = hostText(cause instanceof Error ? cause.message : t("scaffold.failed"))
        } finally {
            if (own === generation) {
                requestId.value = ""
                busy.value = false
            }
        }
    }
    /** 发起取消仍等待同一请求终态, 迟到取消异常不得覆盖后续操作. */
    async function cancel(): Promise<void> {
        if (!requestId.value || committed.value || cancelling.value) return
        const own = generation,
            id = requestId.value
        cancelling.value = true
        try {
            await props.bridge.request("request.cancel", { requestId: id }).promise
        } catch (cause) {
            if (!disposed && own === generation && requestId.value === id) error.value = hostText(cause instanceof Error ? cause.message : t("scaffold.failed"))
        }
    }
    /** 操作失败后按 original 的完整目标核验保存状态; 返回本次模板动作的新增警告, own 过期不发布, 换目标或回读失败撤销旧写能力且保留原错. */
    async function readback(own: number, original: ConfigurationContext, includeWarnings = false): Promise<string[] | undefined> {
        if (disposed || own !== generation) return
        try {
            const pending = props.bridge.request("configuration.context", { target: "current" })
            requestId.value = pending.id
            const value = await pending.promise
            if (!disposed && own === generation) {
                if (!sameConfigurationTarget(original, value)) throw new BridgeError("STALE_CONFIGURATION_TARGET", t("configuration.measureTargetChanged"))
                bind(value)
                emit("updated", value.project)
                return includeWarnings ? measureWarnings(original, value) : []
            }
        } catch {
            // 在途 busy 持续阻止写入; 仅回读失败才撤销旧上下文, 不让同一恢复提示因临时空值再次弹出.
            if (!disposed && own === generation) context.value = undefined
        }
    }
    /** 应用独立配置段. 先读取权威上下文并核验目标, 刷新失败或取消时结束本次操作.
     * @param operation 本次应用的配置段, 其他草稿不参与校验.
     * @param udfCanSubmit 发起动作时 UDF 步骤的目录校验结果, 宿主提交前再次核验精确选择.
     */
    async function apply(operation: ConfigurationOperation, udfCanSubmit?: boolean): Promise<void> {
        const previous = context.value
        if (!previous || !canApply(operation, udfCanSubmit)) return
        const requestedMeasureMode = draft.value.measuresMode
        const measureRevision = draft.value.measureConfigurationRevision
        const own = ++generation
        busy.value = true
        committed.value = false
        cancelling.value = false
        error.value = ""
        try {
            const checking = props.bridge.request("configuration.context", { target: "current" })
            requestId.value = checking.id
            const current = await checking.promise
            if (disposed || own !== generation || cancelling.value) return
            if (!sameConfigurationTarget(current, previous)) throw new BridgeError("STALE_BASELINE", "模型已变化, 请重新读取配置目标")
            // 只在本地上下文更新目录与基线, 不先发布父级 props 触发另一次 load 打断本轮操作.
            const periodBaseRemoved = bind(current)
            if (operation === "auxiliary" && current.project.baselineId !== previous.project.baselineId) {
                error.value = t("configuration.auxiliaryBaselineChanged")
                emit("updated", current.project)
                return
            }
            if (
                operation === "measures" &&
                ((requestedMeasureMode === "config" && !current.canUseMeasureConfig) ||
                    measureRevision !== (current.measureConfigurationRevision ?? null) ||
                    isTemplateMeasureDraftStale(draft.value, current))
            ) {
                error.value = t("configuration.measureConfigurationChanged")
                emit("updated", current.project)
                return
            }
            if (!canWrite.value || (operation === "sample" && !current.canGenerateSample) || (operation === "measures" && !canApplyMeasureMode(current))) {
                emit("updated", current.project)
                return
            }
            const inventory = current.project.model.periodMeasures ?? []
            const periodBaseChanged = operation === "periods" && periodBaseRemoved
            if (operation === "periods" && !periodBaseChanged && !canApplyPeriods(draft.value.periods, inventory)) {
                emit("updated", current.project)
                return
            }
            const request = configurationRequest(draft.value, locale.value, operation)
            const currentDates = operation === "auxiliary" ? dwmqhyDateTables(current.details, undefined, draft.value.templateQueries) : []
            const auxiliaryIssue =
                operation === "auxiliary"
                    ? auxiliaryTableIssue({
                          ...draft.value,
                          templateQueryDefinitions: auxiliaryQueries.value,
                          dwmqhyDates: currentDates,
                          calculationGroupTables: current.details.tables,
                      })
                    : undefined
            if (operation === "auxiliary" && !auxiliaryIssue)
                Object.assign(request, auxiliaryTableRequest(auxiliaryQueries.value, draft.value, currentDates, current.details.tables))
            const problem = periodBaseChanged
                ? fieldIssue("calendar", "periodBaseMeasures", "PeriodBaseGenerated")
                : (auxiliaryIssue ??
                  validateConfiguration({
                      ...request,
                      sample: request.sample ?? null,
                      measures: request.measures ?? null,
                      calendar: request.calendar ?? null,
                      periods: request.periods ?? null,
                      udfs: request.udfs ?? null,
                      details: current.details,
                      periodDefinitions: definitions.value,
                  }))
            if (problem) {
                issue.value = problem
                emit("updated", current.project)
                busy.value = false
                await nextTick()
                if (disposed || own !== generation) return
                const field = root.value?.querySelector<HTMLElement>('[data-scaffold-invalid="true"]')
                const control = field?.querySelector<HTMLElement>(
                    'input:not([type="hidden"]):not(:disabled),textarea:not(:disabled),button:not(:disabled),[tabindex="0"]',
                )
                control?.scrollIntoView?.({ block: "center", inline: "nearest" })
                control?.focus({ preventScroll: true })
                return
            }
            if (
                operation === "calendar" &&
                request.calendar &&
                current.details.calendarCapabilities?.some((item) => item.tableName === request.calendar!.tableName && item.mode === "replace")
            ) {
                const calendar: typeof request.calendar = JSON.parse(JSON.stringify(request.calendar))
                request.calendar = calendar
                const preview = props.bridge.request("calendar.preview", {
                    context: { kind: "model", targetId: current.targetId, baselineId: current.project.baselineId },
                    calendar,
                    locale: locale.value,
                })
                requestId.value = preview.id
                const result = await preview.promise
                if (disposed || own !== generation || cancelling.value || !props.active || props.section !== "calendar") return
                if (result.contextBaseline !== current.project.baselineId) throw new BridgeError("STALE_BASELINE", t("configuration.measureTargetChanged"))
                if (result.relationshipConflicts?.length) {
                    requestId.value = ""
                    relationshipWarning.value = { table: calendar.tableName, conflicts: result.relationshipConflicts }
                    const choices = await new Promise<CalendarRelationshipResolution[] | undefined>((resolve) => {
                        resolveWarning = resolve
                    })
                    if (!choices || disposed || own !== generation || cancelling.value || !props.active) return
                    request.calendarRelationships = choices
                }
            }
            const removals = deselectedPeriodNames(request.periods, inventory)
            if (removals.length) {
                requestId.value = ""
                periodRemoval.value = removals
                const confirmed = await new Promise<boolean>((resolve) => {
                    resolvePeriodRemoval = resolve
                })
                if (!confirmed || disposed || own !== generation || cancelling.value || !props.active || props.section !== "calendar") return
                request.allowPeriodRemoval = true
            }
            const pending = props.bridge.request(
                "configuration.apply",
                { targetId: current.targetId, baselineId: current.project.baselineId, section: props.section, request },
                undefined,
                phase,
            )
            requestId.value = pending.id
            const value = await pending.promise
            if (disposed || own !== generation) return
            if (!sameConfigurationTarget(current, value)) throw new BridgeError("STALE_CONFIGURATION_TARGET", t("configuration.measureTargetChanged"))
            bind(
                value,
                false,
                operation === "measures" && isModelUpdateComplete(value.project) && value.measureConfiguration?.mode === requestedMeasureMode
                    ? requestedMeasureMode
                    : undefined,
                isModelUpdateComplete(value.project) ? operation : undefined,
            )
            emit("updated", value.project)
            await nextTick()
            const partial = hasPendingModelUpdate(value.project)
            if (partial) error.value = modelRecoveryMessage(value.project)
            else if (isModelUpdateComplete(value.project)) {
                showApplied(operation, current, value, request)
            }
        } catch (cause) {
            if (!disposed && own === generation) {
                const warnings = await readback(own, previous, operation === "measures")
                if (!disposed && own === generation && !(cause instanceof BridgeError && cause.code === "CANCELLED"))
                    error.value = [hostText(cause instanceof Error ? cause.message : t("scaffold.failed")), ...(warnings ?? [])].join("\n")
            }
        } finally {
            if (own === generation) {
                requestId.value = ""
                busy.value = false
            }
        }
    }
    /** 后续保存恢复不重放配置, 终态仍以宿主上下文回读为准. */
    async function finish(discard = false): Promise<void> {
        const current = context.value
        const measureRecovery = props.section === "measures"
        if (
            locked.value ||
            !current ||
            !hasPendingModelUpdate(current.project) ||
            (requiresModelVerification(current.project) && !(discard && isConnectedDesktopProject(current.project)))
        )
            return
        const own = ++generation
        busy.value = true
        committed.value = false
        cancelling.value = false
        error.value = ""
        try {
            const pending = props.bridge.request(
                discard ? "configuration.discard" : "configuration.complete",
                { targetId: current.targetId, baselineId: current.project.baselineId },
                undefined,
                phase,
            )
            requestId.value = pending.id
            const value = await pending.promise
            if (disposed || own !== generation) return
            if (!sameConfigurationTarget(current, value)) throw new BridgeError("STALE_CONFIGURATION_TARGET", t("configuration.measureTargetChanged"))
            bind(value)
            emit("updated", value.project)
            if (hasPendingModelUpdate(value.project)) error.value = modelRecoveryMessage(value.project)
            else {
                showRecovered(current, value, discard, measureRecovery)
            }
        } catch (cause) {
            if (!disposed && own === generation) {
                const warnings = await readback(own, current, measureRecovery)
                if (!disposed && own === generation && !(cause instanceof BridgeError && cause.code === "CANCELLED"))
                    error.value = [hostText(cause instanceof Error ? cause.message : t("scaffold.failed")), ...(warnings ?? [])].join("\n")
            }
        } finally {
            if (own === generation) {
                requestId.value = ""
                busy.value = false
            }
        }
    }
    watch(
        [
            () => props.project.projectId,
            () => props.project.projectPath,
            () => props.project.baselineId,
            () => props.project.connection?.kind,
            () => props.project.connection?.instanceId,
            () => props.project.connection?.modelId,
            () => saveStateKey(props.project),
            () => revision.value,
        ],
        () => {
            void load()
        },
        { immediate: true },
    )
    watch(
        () => [
            props.active,
            props.section,
            props.project.projectId,
            props.project.baselineId,
            props.project.connection?.instanceId,
            props.project.connection?.modelId,
        ],
        () => {
            finishWarning()
            finishPeriodRemoval()
        },
        { flush: "sync" },
    )
    onBeforeUnmount(() => {
        finishWarning()
        finishPeriodRemoval()
        disposed = true
        generation++
        if (requestId.value && !committed.value) void props.bridge.request("request.cancel", { requestId: requestId.value }).promise.catch(() => undefined)
    })
    return {
        context,
        auxiliaryQueries,
        dwmqhyDates,
        calculationGroupTables,
        draft,
        definitions,
        visited,
        prefix,
        formLocked,
        locked,
        visibleError,
        relationshipWarning,
        finishWarning,
        periodRemoval,
        finishPeriodRemoval,
        canWrite,
        previewContext,
        canApply,
        load,
        loadMessage,
        apply,
        reloadMeasures,
        selectMeasureMode,
        finish,
        t,
        childBusy,
        dialog,
    }
}
