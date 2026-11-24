<!--
 * FilePath    : pbi-utils\web\src\features\scaffold\MeasureFormField.vue
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 用 Element Plus 表单项在度量值字段下方显示错误, 并关联实际输入控件.
-->
<script setup lang="ts">
import ScaffoldField from "./ScaffoldField.vue"
import type { MeasureTextField } from "./validationSections"
import type { ScaffoldValidationIssue } from "./validationTypes"

/** row 指定列表中的行, 省略时绑定详情草稿. problem 与提交时定位的问题共用表单项的反馈. */
defineProps<{ field: MeasureTextField | "name" | "dataCategory" | "measures"; row?: number; label?: string; problem?: ScaffoldValidationIssue }>()
</script>
<template>
    <ScaffoldField :tag="row === undefined ? 'div' : 'td'" :field="field" :row="row" :problem="problem">
        <template #form-item="{ message, errorId }">
            <!-- 清空消息时立即开始离场, 让离场节点保留原文及其实际换行高度. -->
            <el-form-item
                :prop="row === undefined ? field : `rows.${row - 1}.${field}`"
                :label="label"
                :error="message"
                :show-message="!!message"
                class="measure-form-field"
            >
                <slot />
                <template #error="{ error }">
                    <div :id="errorId" class="el-form-item__error" role="alert"><span>{{ error }}</span></div>
                </template>
            </el-form-item>
        </template>
    </ScaffoldField>
</template>
