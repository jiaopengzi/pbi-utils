/**
 * FilePath    : pbi-utils\web\src\composables\app\useRemoteConnection.ts
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 一次性远程连接上下文、认证目标与秘密清理生命周期.
 */
import { computed, onBeforeUnmount, onMounted, reactive, ref, shallowRef, watch, type TemplateRef } from "vue"
import { BridgeError, type BridgeClient, type Methods, type ProjectSnapshot, type RemoteConnectionForm, type RemoteConnectionValues } from "@/bridge/client"
import { useI18n } from "@/composables/i18n/useI18n"
import { useFeedback, useOperationMessage } from "@/composables/ui/useFeedback"

export type RemoteConnectionProps = {
    bridge: BridgeClient
    active?: boolean
    disabled?: boolean
    operationLocked?: boolean
    beforeConnect?: () => Promise<void> | undefined
}
export type RemoteConnectionEmit = { (event: "connected", ...args: [value: ProjectSnapshot]): void; (event: "busy", ...args: [value: boolean]): void }

type FormRead = { id: string; promise: Promise<RemoteConnectionForm> }
// 同一宿主文档只保留最新 formId. 新实例必须等待旧读取排空, 防止宿主乱序替换上下文.
const formReads = new WeakMap<BridgeClient, FormRead>()

/** 管理一次性远程连接上下文、认证目标与秘密清理生命周期; props 为当前响应式输入, emit 转发权威结果, formRoot 为视图提供的只读根节点引用, 用于提交及卸载前清空真实密码输入, 返回视图绑定与操作; 请求失败保留原错误和输入. */
export function useRemoteConnection(props: RemoteConnectionProps, emit: RemoteConnectionEmit, formRoot: TemplateRef<HTMLElement>) {
    const { t, hostText } = useI18n()
    const { showFeedback } = useFeedback()
    const context = shallowRef<RemoteConnectionForm>()
    const form = reactive<RemoteConnectionValues>({
        server: "",
        database: "",
        authenticationMode: "current",
        userName: "",
        password: "",
        remember: true,
        rememberPassword: false,
        recentId: "",
    })
    const loading = ref(false)
    const checking = ref(false)
    const connecting = ref(false)
    const cancelling = ref(false)
    const error = ref("")
    const requestId = ref<string>()
    const recent = computed(() => context.value?.recent ?? [])
    const selectedRecent = computed(() => recent.value.find((item) => item.id === form.recentId))
    const xmla = computed(() => form.server.includes("://"))
    const explicitWindows = computed(() => !xmla.value && form.authenticationMode === "windows")
    const active = computed(() => props.active !== false)
    const blocked = computed(() => !active.value || loading.value || props.disabled === true)
    const preserveAppearance = computed(() => (loading.value || props.operationLocked) && (!props.disabled || props.operationLocked))
    const validValues = computed(
        () =>
            !!form.server.trim() &&
            !!form.database.trim() &&
            (!explicitWindows.value || (!!form.userName.trim() && (!!form.password || !!selectedRecent.value?.hasSavedPassword))),
    )
    const canSubmit = computed(() => !!context.value?.formId && validValues.value)
    let filling = false
    let edited = false
    let mounted = false
    let visit = 0
    let needsContext = true
    let formRead: FormRead | undefined
    let pendingValues: RemoteConnectionValues | undefined

    useOperationMessage(() =>
        connecting.value
            ? {
                  message: t("connection.connectingRemote"),
                  cancel: () => void cancel(),
                  cancelLabel: t("connection.cancel"),
                  cancelDisabled: cancelling.value || !requestId.value,
              }
            : undefined,
    )

    /** 清理状态和实际输入节点; 历史密码始终只在后端读取. */
    function clearSecret() {
        form.password = ""
        for (const input of formRoot.value?.querySelectorAll<HTMLInputElement>('input[type="password"]') ?? []) input.value = ""
    }
    /** XMLA 仅使用当前身份, 不带入指定账号; 关闭记住连接时同步撤销保存密码. */
    function enforceAuthentication() {
        if (xmla.value) form.authenticationMode = "current"
        if (!explicitWindows.value) {
            form.userName = ""
            clearSecret()
        }
        if (!explicitWindows.value || !form.remember) form.rememberPassword = false
    }
    /** 只回填非秘密资料, 每次选择清理新输入密码. */
    function selectRecent(id: string) {
        const item = recent.value.find((entry) => entry.id === id)
        edited = true
        filling = true
        Object.assign(form, {
            recentId: item?.id ?? "",
            server: item?.server ?? "",
            database: item?.database ?? "",
            authenticationMode: item?.authenticationMode ?? "current",
            userName: item?.userName ?? "",
            rememberPassword: !!item?.hasSavedPassword,
        })
        clearSecret()
        filling = false
        enforceAuthentication()
    }
    watch(
        [() => form.server, () => form.database, () => form.authenticationMode, () => form.userName],
        () => {
            if (filling) return
            edited = true
            clearSecret()
            const item = selectedRecent.value
            if (
                item &&
                (form.server.trim().toLowerCase() !== item.server.toLowerCase() ||
                    form.database.trim() !== item.database ||
                    form.authenticationMode !== item.authenticationMode ||
                    form.userName.trim().toLowerCase() !== (item.userName ?? "").toLowerCase())
            ) {
                form.recentId = ""
                form.rememberPassword = false
            }
            enforceAuthentication()
        },
        { flush: "sync" },
    )
    watch(() => form.remember, enforceAuthentication)
    watch(
        [() => form.remember, () => form.rememberPassword, () => form.password],
        () => {
            if (!filling) edited = true
        },
        { flush: "sync" },
    )

    /** 每次请求使用独立标识, 取消通知不会提前解锁或重放原连接. */
    async function call<M extends "remote.mutate" | "project.connectRemote">(method: M, params: Methods[M]["params"]) {
        const request = props.bridge.request(method, params)
        requestId.value = request.id
        return await request.promise
    }
    /** 用户主动读取或提交时锁定来源与导航, 进入页面的自动核验不传播导航锁. */
    function setBusy(value: boolean) {
        loading.value = value
        emit("busy", value)
    }
    /** 替换一次性上下文. 保留用户已输入的数据, 仅在首次空白表单回填有效的最近记录. */
    function applyContext(value: RemoteConnectionForm, initial = false) {
        context.value = value
        if (initial && !edited && value.recent[0]) selectRecent(value.recent[0].id)
        else if (form.recentId && !selectedRecent.value) {
            form.recentId = ""
            form.rememberPassword = false
        } else if (selectedRecent.value && !selectedRecent.value.hasSavedPassword) form.rememberPassword = false
    }

    /** 仅当前可见的一轮表单可采用权威上下文或反馈请求结果. */
    function current(expectedVisit: number): boolean {
        return mounted && active.value && expectedVisit === visit
    }

    /** 读取非秘密元数据. 先排空旧表单读取, 忽略离开后送达的上下文或错误. */
    async function readContext(expectedVisit: number, initial = false): Promise<void> {
        const bridge = props.bridge
        const previous = formReads.get(bridge)
        if (previous) await previous.promise.catch(() => undefined)
        if (!current(expectedVisit)) return
        let request: FormRead | undefined
        try {
            request = bridge.request("remote.form", {})
            formReads.set(bridge, request)
            formRead = request
            const value = await request.promise
            if (current(expectedVisit)) applyContext(value, initial)
        } catch (failure) {
            if (current(expectedVisit)) error.value = failure instanceof Error ? failure.message : t("connection.failed")
        } finally {
            if (formReads.get(bridge) === request) formReads.delete(bridge)
            if (formRead === request) formRead = undefined
        }
    }

    /** 自动核验期间表单可编辑. 用户显式重试继续使用既有导航锁. */
    async function loadForm(automatic = false): Promise<void> {
        if (blocked.value || checking.value) return
        const expectedVisit = visit
        if (automatic) checking.value = true
        else setBusy(true)
        error.value = ""
        try {
            await readContext(expectedVisit, !context.value)
        } finally {
            if (automatic) {
                if (current(expectedVisit)) checking.value = false
            } else if (mounted) setBusy(false)
        }
    }

    /** 在进入页面且无显式操作时发起一次真实核验. 失败留给用户重试. */
    function checkWhenAvailable(): void {
        if (!mounted || blocked.value || checking.value || !needsContext) return
        needsContext = false
        void loadForm(true)
    }
    /** 删除或清密码只能使用本次展示记录的 ID, 不携带账号、目标或秘密. */
    async function mutate(action: "delete" | "clearPassword") {
        const formContext = context.value
        if (blocked.value || !formContext?.formId || !selectedRecent.value || (action === "clearPassword" && !selectedRecent.value.hasSavedPassword)) return
        const expectedVisit = visit
        setBusy(true)
        error.value = ""
        clearSecret()
        try {
            const value = await call("remote.mutate", { formId: formContext.formId, action, recordId: form.recentId })
            if (current(expectedVisit)) {
                applyContext(value)
                showFeedback({ message: t(action === "delete" ? "hostDialog.deleted" : "hostDialog.passwordCleared"), type: "success" })
            }
        } catch (failure) {
            if (current(expectedVisit)) {
                error.value = failure instanceof Error ? failure.message : t("connection.failed")
                // 失败的变更也不能继续复用已经消费的上下文; 只重新读取, 不重复业务动作.
                context.value = { ...formContext, formId: "" }
            }
        } finally {
            requestId.value = undefined
            if (mounted) setBusy(false)
        }
    }
    /** 连接只提交一次; 立即清秘密, 所有终态后重新取上下文供下一次手工操作. */
    async function connect() {
        if (blocked.value || !canSubmit.value || !context.value) return
        const expectedVisit = visit
        const formId = context.value.formId
        const values = { ...form, server: form.server.trim(), database: form.database.trim(), userName: form.userName.trim() }
        pendingValues = values
        context.value = { ...context.value, formId: "" }
        setBusy(true)
        connecting.value = true
        error.value = ""
        cancelling.value = false
        clearSecret()
        try {
            const preparation = props.beforeConnect?.()
            if (preparation) await preparation
            if (!current(expectedVisit)) return
            const request = call("project.connectRemote", { formId, values: { ...values } })
            values.password = ""
            const snapshot = await request
            if (current(expectedVisit)) emit("connected", snapshot)
        } catch (failure) {
            if (current(expectedVisit)) {
                const message = failure instanceof Error ? failure.message : t("connection.failed")
                if (failure instanceof BridgeError && failure.code === "CANCELLED") showFeedback({ message, type: "info" })
                else error.value = message
            }
        } finally {
            values.password = ""
            pendingValues = undefined
            clearSecret()
            connecting.value = false
            cancelling.value = false
            requestId.value = undefined
            if (current(expectedVisit)) await readContext(expectedVisit)
            if (mounted) setBusy(false)
        }
    }
    /** 取消仅发送一次并等待原连接终态; 失败允许重试取消, 保留真实状态. */
    async function cancel() {
        const id = requestId.value
        if (!id || cancelling.value) return
        const expectedVisit = visit
        cancelling.value = true
        try {
            await props.bridge.request("request.cancel", { requestId: id }).promise
        } catch (failure) {
            if (current(expectedVisit) && requestId.value === id) {
                cancelling.value = false
                error.value = failure instanceof Error ? failure.message : t("connection.cancelFailed")
            }
        }
    }
    /** 离开后撤销页面的上下文, 立即清空秘密并请求取消, 原请求终态负责排空. */
    function leave() {
        visit++
        context.value = undefined
        error.value = ""
        checking.value = false
        clearSecret()
        if (pendingValues) pendingValues.password = ""
        if (formRead) {
            void props.bridge.request("request.cancel", { requestId: formRead.id }).promise.catch(() => undefined)
            formRead = undefined
        }
        void cancel()
    }

    watch(
        active,
        (visible) => {
            if (visible) {
                needsContext = true
                checkWhenAvailable()
            } else leave()
        },
        { flush: "sync" },
    )
    watch(blocked, checkWhenAvailable, { flush: "post" })
    onMounted(() => {
        mounted = true
        checkWhenAvailable()
    })
    onBeforeUnmount(() => {
        mounted = false
        leave()
    })
    return {
        context,
        form,
        loading,
        checking,
        connecting,
        error,
        recent,
        selectedRecent,
        xmla,
        explicitWindows,
        blocked,
        preserveAppearance,
        validValues,
        canSubmit,
        selectRecent,
        loadForm,
        mutate,
        connect,
        clearSecret,
        t,
        hostText,
    }
}
