/**
 * FilePath    : pbi-utils\web\src\env.d.ts
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 声明构建注入的显式 mock 开关及编辑器样式授权标记.
 */

declare const __MOCK_BRIDGE__: boolean
declare const __EDITOR_STYLE_NONCE__: string

/** 构建时从仓库内固定文件读取的编辑器输入. */
interface ImportMetaEnv {
    /** 所有模式共用后台 UDF 扫描使用的 DAX 内置函数名单. */
    readonly DAX_BUILTINS: string
    /** 仅测试与显式模拟模式注入后台计算组模板的原文. */
    readonly MOCK_UNIT_TMDL: string
}
