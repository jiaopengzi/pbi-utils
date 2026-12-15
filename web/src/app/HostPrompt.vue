<!--
 * FilePath    : pbi-utils\web\src\app\HostPrompt.vue
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 按宿主消息类型分开展示范围、顺序和风险, 不解析业务名称或渲染 HTML.
-->
<script setup lang="ts">
import { computed } from "vue"
import { useI18n } from "@/composables/i18n/useI18n"
import UiIcon from "@/ui/UiIcon.vue"

/** message 为宿主消息键, args 是原始插值, data 携带完整对象数组. 未专门排版的通知沿用字典正文. */
const props = defineProps<{ message: string; args: Record<string, string | number>; data: Record<string, unknown> }>()
const { t } = useI18n()
const items = computed(() => {
    const names = props.message === "hostDialog.deleteTablesMessage" ? props.data.tables : props.data.names
    return Array.isArray(names) ? names.filter((item): item is string => typeof item === "string") : []
})
const location = computed(() => {
    if (props.message === "hostDialog.reportSaveMessage") return props.args.path
    if (["hostDialog.sampleClearMessage", "hostDialog.sampleOverwriteMessage", "documentation.overwriteMessage"].includes(props.message))
        return props.args.directory
    return undefined
})
const isCalendar = computed(() => ["configuration.calendarReplaceMessage", "configuration.calendarRelationsConfirm"].includes(props.message))
const cautionKeys: Record<string, string> = {
    "configuration.auxiliaryReplaceMessage": "auxRisk",
    "configuration.calendarReplaceMessage": "calendarRisk",
    "configuration.calendarRelationsConfirm": "calendarRisk",
    "hostDialog.deleteTablesMessage": "tableRisk",
    "hostDialog.reportSaveMessage": "reportRisk",
    "hostDialog.sampleClearMessage": "clearRisk",
    "hostDialog.resetDataMessage": "backup",
    "hostDialog.resetDataFinalMessage": "draftLoss",
    "hostDialog.closeMessage": "closeLoss",
    "hostDialog.resetDataFailed": "checkReset",
    "hostDialog.toolMessage": "toolRisk",
}
const caution = computed(() => cautionKeys[props.message])
</script>
<template>
    <p class="prompt-intro">{{ t(message, { ...args, itemCount: items.length }) }}</p>
    <div v-if="location" class="prompt-path"><UiIcon name="folder-open" monochrome /><span>{{ location }}</span></div>
    <ul v-if="items.length" class="prompt-items">
        <li v-for="(name, i) in items" :key="i" :class="{ 'wide-name': name.length > 24 }">{{ name }}</li>
    </ul>
    <ol v-if="message === 'hostDialog.reportSaveMessage'" class="prompt-steps">
        <li>{{ t("hostDialog.commitAndSave") }}</li>
        <li>{{ t("hostDialog.updateReferences") }}</li>
    </ol>
    <p v-else-if="message === 'configuration.auxiliaryReplaceMessage'">{{ t("hostDialog.extraColumns") }}</p>
    <p v-else-if="message === 'hostDialog.deleteTablesMessage'">{{ t("hostDialog.tableDependencies") }}</p>
    <dl v-else-if="isCalendar || message === 'hostDialog.resetDataMessage'" class="prompt-facts">
        <template v-if="isCalendar">
            <dt>{{ t("hostDialog.calendarName") }}</dt>
            <dd>{{ args.table }}</dd>
            <dt>{{ t("hostDialog.columns") }}</dt>
            <dd>{{ t("hostDialog.replaceFields") }}</dd>
            <template v-if="message === 'configuration.calendarRelationsConfirm'">
                <dt>{{ t("hostDialog.relationships") }}</dt>
                <dd>{{ t("hostDialog.relationshipChanges", args) }}</dd>
            </template>
        </template>
        <template v-else>
            <dt>{{ t("hostDialog.removed") }}</dt>
            <dd>{{ t("hostDialog.resetScope") }}</dd>
            <dt>{{ t("hostDialog.retained") }}</dt>
            <dd>{{ t("hostDialog.resetKept") }}</dd>
            <dt>{{ t("hostDialog.unaffected") }}</dt>
            <dd>{{ t("hostDialog.resetExternal") }}</dd>
        </template>
    </dl>
    <div v-else-if="message === 'configuration.upgradeMessage'" class="prompt-level">
        <span>{{ args.from }}</span><UiIcon name="arrow-right" monochrome /><strong>{{ args.to }}</strong>
    </div>
    <p v-else-if="message === 'hostDialog.closeMessage'">{{ t("hostDialog.closeWait") }}</p>
    <p v-else-if="message === 'hostDialog.resetDataFailed'">{{ t("hostDialog.resetReason") }}</p>
    <p v-else-if="message === 'hostDialog.toolMessage'">{{ t("hostDialog.toolScope") }}</p>
    <p v-if="caution" class="prompt-caution"><UiIcon name="info" monochrome /><span>{{ t("hostDialog." + caution) }}</span></p>
</template>
<style scoped lang="scss">
.wide-name {
    grid-column: 1 / -1;
}
.prompt-intro {
    white-space: pre-wrap;
}
.prompt-path,
.prompt-level,
.prompt-facts {
    padding: 12px 16px;
    border-radius: 6px;
    background: var(--canvas);
    margin: 0;
}
.prompt-path,
.prompt-level {
    display: flex;
    gap: 12px;
    color: var(--brand-primary);
    .ui-icon {
        flex: none;
        margin-top: 4px;
    }
}
.prompt-path span {
    white-space: pre-wrap;
    user-select: text;
    font: 13px/1.8 var(--font-code);
    min-width: 0;
}
.prompt-level {
    font-size: 16px;
    font-variant-numeric: tabular-nums;
}
.prompt-facts {
    display: grid;
    grid-template-columns: fit-content(32%) minmax(0, 1fr);
    gap: 10px 18px;
    dt {
        color: var(--muted);
    }
    dd {
        margin: 0;
        white-space: pre-wrap;
    }
}
.prompt-steps {
    list-style: none;
    margin: 0;
    padding: 0;
    display: grid;
    gap: 9px;
    li {
        display: flex;
        gap: 10px;
        counter-increment: step;
        &::before {
            content: counter(step);
            flex: none;
            width: 21px;
            height: 21px;
            margin-top: 1px;
            border-radius: 50%;
            text-align: center;
            font-size: 12px;
            font-weight: 600;
            line-height: 21px;
            background: var(--primary-soft);
            color: var(--brand-primary);
        }
    }
}
</style>
