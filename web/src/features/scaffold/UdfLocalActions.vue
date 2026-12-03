<!--
 * FilePath    : pbi-utils\web\src\features\scaffold\UdfLocalActions.vue
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 本地函数详情右上角的新建、编辑和删除操作, 提示与键盘名称使用同一文案.
-->
<script setup lang="ts">
import { computed } from "vue"
import UiIcon from "@/ui/UiIcon.vue"
import { useI18n } from "@/composables/i18n/useI18n"

type Action = "create" | "edit" | "delete"
/** 禁用时同时阻止操作和提示, 临时操作锁仅控制禁用外观, 具体动作交给详情调用方. */
defineProps<{ disabled?: boolean; operationLocked?: boolean }>()
const emit = defineEmits<{ action: [value: Action] }>()
const { t } = useI18n()
const items = computed(() => [
    { action: "create" as const, icon: "plus", label: t("scaffold.newFunction") },
    { action: "edit" as const, icon: "pencil", label: t("scaffold.edit") },
    { action: "delete" as const, icon: "trash-2", label: t("scaffold.delete") },
])
</script>
<template>
    <div class="udf-local-actions">
        <el-tooltip v-for="item in items" :key="item.action" :content="item.label" placement="top" :disabled="disabled">
            <el-button
                :aria-label="item.label"
                :disabled="disabled"
                :class="{ 'operation-lock': operationLocked }"
                :data-action="item.action"
                :type="item.action === 'delete' ? 'danger' : 'default'"
                plain
                circle
                @click="!disabled && emit('action', item.action)"
                ><UiIcon :name="item.icon" monochrome
            /></el-button>
        </el-tooltip>
    </div>
</template>
<style scoped lang="scss">
.udf-local-actions {
    display: inline-flex;
    gap: 8px;
    .el-button {
        // 圆按钮默认内边距会挤压 18px 图标的包裹层, 让按钮自身的 flex 布局居中完整图标.
        padding: 0;
    }
    .el-button + .el-button {
        margin-left: 0;
    }
}
</style>
