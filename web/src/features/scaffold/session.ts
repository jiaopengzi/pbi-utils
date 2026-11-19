/**
 * FilePath    : pbi-utils\web\src\features\scaffold\session.ts
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 保留当前文档的新建工程草稿、步骤与已创建目标展示, 不持久化路径授权.
 */
import { ref, shallowRef, toRef } from "vue"
import type { BridgeClient } from "@/bridge/client"
import type { AppLocale } from "@/i18n"
import type { DraftIdentity, PbipTemplateInfo, ScaffoldPeriodTemplate, ScaffoldResult, TemplateDetails, TemplateQueryDefinition } from "./contracts"
import { createConfigurationDraft } from "../configuration/draft"
const scaffoldSessions = new WeakMap<BridgeClient, ReturnType<typeof createScaffoldSession>>()
/** 创建只含数据的会话状态, 不保留已卸载组件的 DOM, 请求或监听器. */
function createScaffoldSession(locale: AppLocale) {
    const draft = createConfigurationDraft(locale)
    return {
        step: ref("template"),
        projectName: ref("MyPowerBIProject"),
        templateId: ref(""),
        templateSelectionInvalid: ref(false),
        git: ref(false),
        output: ref(""),
        visited: shallowRef(new Set(["template"])),
        templates: ref<PbipTemplateInfo[]>([]),
        templateQueries: ref<TemplateQueryDefinition[]>([]),
        selectedTemplateQueries: toRef(draft, "templateQueries"),
        templateQueryGroups: toRef(draft, "templateQueryGroups"),
        definitions: ref<ScaffoldPeriodTemplate[]>([]),
        templateDirectory: ref(""),
        draft,
        measuresLoaded: ref(false),
        details: shallowRef<TemplateDetails>(),
        identity: shallowRef<DraftIdentity>(),
        result: shallowRef<ScaffoldResult>(),
        gitCapability: shallowRef<{ available: boolean; reason?: string | null }>(),
        resultGitRequired: ref(false),
        publishedTargets: shallowRef(new Set<string>()),
        detailsTemplateIdentity: ref(""),
    }
}
/** 同一 BridgeClient 页面往返恢复数据, 新文档使用新桥接即获得独立状态. */
export function scaffoldSession(bridge: BridgeClient, locale: AppLocale) {
    let session = scaffoldSessions.get(bridge)
    if (!session) {
        session = createScaffoldSession(locale)
        scaffoldSessions.set(bridge, session)
    }
    return session
}
