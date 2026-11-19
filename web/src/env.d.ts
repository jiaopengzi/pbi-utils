/**
 * FilePath    : pbi-utils\web\src\env.d.ts
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 声明构建注入的显式 mock 开关及编辑器样式授权标记.
 */

declare const __MOCK_BRIDGE__: boolean
declare const __EDITOR_STYLE_NONCE__: string

/** 仅测试与显式模拟模式注入同一后端计算组模板的原文. */
interface ImportMetaEnv {
    readonly MOCK_UNIT_TMDL: string
}
