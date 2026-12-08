<!--
 * FilePath    : pbi-utils\web\src\app\LocalDateTableList.vue
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 展示日期表分组及对应的报表位置或关系字段, 无定位信息时仍显示表名.
-->
<script setup lang="ts">
import { computed } from "vue"
import { useI18n } from "@/composables/i18n/useI18n"

const props = defineProps<{ title: string; note?: string; items: { table: string; reason: string; references: string[] }[] }>()
const { t } = useI18n()
const heading = computed(() => t(props.title, { count: props.items.length }))
</script>
<template>
    <section v-if="items.length" class="local-date-list">
        <h3>{{ heading }}</h3>
        <p v-if="note">{{ note }}</p>
        <ul>
            <li v-for="item in items" :key="item.table">
                <strong>{{ item.table }}</strong><span v-if="item.reason"> · {{ item.reason }}</span>
                <div v-for="(reference, index) in item.references" :key="index">{{ reference }}</div>
            </li>
        </ul>
    </section>
</template>
<style scoped lang="scss">
.local-date-list {
    margin-top: 16px;
    overflow-wrap: anywhere;
    line-height: 1.7;
    h3 {
        margin: 0;
        font-size: inherit;
    }
    p,
    ul {
        margin: 4px 0 0;
    }
    ul {
        padding-left: 20px;
    }
    li {
        margin-top: 8px;
    }
}
</style>
