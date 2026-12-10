/**
 * FilePath    : pbi-utils\web\src\features\scaffold\themeMeasureOrigin.ts
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 跟踪本次项目的主题行, 不向模型或配置文件添加来源字段.
 */
import { toRaw } from "vue"
import type { TemplateMeasureDefinition } from "./contracts"
import { nameKey } from "./validationRules"

const themeRows = new WeakSet<TemplateMeasureDefinition>()

/** 标记已确认添加或更新的原行. 改名、排序和重新挂载保留来源, 删除再新增的普通行不会继承标记. */
export function markThemeMeasure(row: TemplateMeasureDefinition): void {
    themeRows.add(toRaw(row))
}

/** 判断行是否来自本项目的主题操作, 同时支持 Vue 代理和普通对象. */
export function isThemeMeasure(row: TemplateMeasureDefinition): boolean {
    return themeRows.has(toRaw(row))
}

/** 创建完成后按宿主同一份固定名称补记手填行, 包括本次未启用的模板段, 仅在开始下一个项目时移除. */
export function markNamedThemeMeasures(rows: TemplateMeasureDefinition[], names: string[]): void {
    const keys = new Set(names.map(nameKey))
    for (const row of rows) if (keys.has(nameKey(row.name))) markThemeMeasure(row)
}
