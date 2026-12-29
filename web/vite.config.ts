/**
 * FilePath    : pbi-utils\web\vite.config.ts
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 配置 Vue 构建, 环境专用 CSP, 显式 mock 开关与前端测试.
 */

import { defineConfig } from "vitest/config"
import vue from "@vitejs/plugin-vue"
import { fileURLToPath, URL } from "node:url"
import { readFileSync } from "node:fs"
import { randomBytes } from "node:crypto"
import { availableParallelism } from "node:os"
import AutoImport from "unplugin-auto-import/vite"
import Components from "unplugin-vue-components/vite"
import { ElementPlusResolver } from "unplugin-vue-components/resolvers"
import { createBuildLogger } from "./scripts/build-logger.ts"
import { isCiEnvironment } from "./scripts/ci.ts"
import { createTestResultsReporter } from "./scripts/test-results.ts"
import { createChunkSizeGuard, productionChunkGroups } from "./scripts/chunking.ts"
import { createFrontendLicenseManifest } from "./scripts/frontend-licenses.ts"

// 每次构建只生成一次样式授权标记, HTML 与编辑器使用同一值; 不放宽脚本或网络策略.
const editorStyleNonce = randomBytes(16).toString("base64")

/** 配置生产 CSP 与仅开发使用的 HMR 例外, mock 仅由显式模式开启. */
export default defineConfig(({ command, mode }) => {
    const ci = isCiEnvironment()
    const processors = availableParallelism()
    // 正式构建是独立Vite CLI; 诊断直接标记进程失败, 不让通用横幅覆盖原始异常.
    const buildLogger = command === "build" ? createBuildLogger() : undefined
    return {
        customLogger: buildLogger,
        plugins: [
            createChunkSizeGuard(),
            createFrontendLicenseManifest(),
            vue({ template: { compilerOptions: { comments: false } } }),
            // 参考 blog-client v1.0.0, 按需加载组件和 SCSS; 显式保留 Vue API 导入.
            // 程序式消息和确认框与模板组件统一使用品牌 SCSS, 避免混入默认 CSS.
            AutoImport({ resolvers: [ElementPlusResolver({ importStyle: "sass" })], dts: false }),
            Components({ dirs: [], resolvers: [ElementPlusResolver({ importStyle: "sass" })], dts: false }),
            {
                name: "local-csp",
                /** 根据构建模式注入 CSP; 生产禁止远程连接与内联脚本. */
                transformIndexHtml: (html: string) =>
                    html.replace(
                        "__CSP__",
                        command === "serve"
                            ? "default-src 'self'; script-src 'self'; style-src 'self' 'unsafe-inline'; connect-src 'self' ws://127.0.0.1:5173; img-src 'self' data: blob:; object-src 'none'; base-uri 'none'; frame-src 'none'"
                            : `default-src 'self'; script-src 'self'; style-src 'self' 'nonce-${editorStyleNonce}'; style-src-attr 'unsafe-inline'; connect-src 'none'; img-src 'self' data: blob:; object-src 'none'; base-uri 'none'; frame-src 'none'`,
                    ),
            },
        ],
        resolve: { alias: { "@": fileURLToPath(new URL("./src", import.meta.url)) } },
        // 按需组件共用 ES 入口, 预构建避免首次导航触发依赖重优化和过期模块.
        optimizeDeps: {
            include: [
                "element-plus/es",
                // 按需组件的样式入口在模板转换后出现, 预先列入避免冷启动第一次导航重优化.
                ...[
                    "alert",
                    "autocomplete",
                    "base",
                    "breadcrumb-item",
                    "breadcrumb",
                    "button",
                    "card",
                    "checkbox-group",
                    "checkbox",
                    "color-picker",
                    "collapse-item",
                    "collapse",
                    "config-provider",
                    "descriptions-item",
                    "descriptions",
                    "dialog",
                    "divider",
                    "dropdown",
                    "dropdown-item",
                    "dropdown-menu",
                    "empty",
                    "form-item",
                    "form",
                    "input-number",
                    "input",
                    "message-box",
                    "message",
                    "option",
                    "option-group",
                    "select",
                    "skeleton",
                    "statistic",
                    "step",
                    "steps",
                    "switch",
                    "tab-pane",
                    "table-column",
                    "table",
                    "tabs",
                    "tag",
                    "tooltip",
                ].map((component) => `element-plus/es/components/${component}/style/index`),
                "element-plus/es/components/date-picker/style/index",
                "element-plus/es/components/progress/style/index",
                "element-plus/es/locale/lang/en",
                "element-plus/es/locale/lang/zh-cn",
            ],
        },
        server: { host: "127.0.0.1", port: 5173, strictPort: true },
        // 许可清单在 CSS 转换阶段读取来源映射, 发布仍不输出源码映射文件.
        dev: { sourcemap: { css: command === "build" } },
        css: {
            // CI 在主线程预处理样式, 不按运行器的逻辑处理器数量创建额外 worker.
            ...(ci ? { preprocessorMaxWorkers: 0 } : {}),
            preprocessorOptions: {
                scss: {
                    api: "modern-compiler",
                    /** 仅按需 Element Plus 入口加载其品牌变量; 本地样式只需断点, 避免重复求值完整组件变量表. */
                    additionalData: (source: string, filename: string) =>
                        filename.replaceAll("\\", "/").includes("/node_modules/element-plus/")
                            ? `@use "@/ui/theme" as *;\n${source}`
                            : `@use "@/app/responsive" as *;\n${source}`,
                },
            },
        },
        build: {
            minify: "oxc",
            chunkSizeWarningLimit: 500,
            // 沿用 SPA 按资源类型输出的组织方式, 本地宿主不需要 HTTP gzip 或 API 代理.
            rolldownOptions: {
                // PLUGIN_TIMINGS 只在构建超过 3 秒且插件耗时超过链接阶段 100 倍时出现, 结果取决于机器速度与负载;
                // 发布门禁只保留确定性诊断, 其余警告仍由构建日志器判为失败, 插件耗时另用 node --cpu-prof 分析.
                checks: { bundlerTimings: false },
                output: {
                    // 依赖层及纯字典各自缓存, 不改变原页面/编辑器的挂载与执行入口.
                    codeSplitting: { groups: productionChunkGroups },
                    entryFileNames: "static/js/[name]-[hash].js",
                    chunkFileNames: "static/js/[name]-[hash].js",
                    assetFileNames: "static/[ext]/[name]-[hash].[ext]",
                },
            },
        },
        define: {
            // TMDL 配色与后台 UDF 扫描共用完整内置名, 构建时嵌入固定名单.
            "import.meta.env.DAX_BUILTINS": JSON.stringify(readFileSync(new URL("../contracts/dax-builtins.txt", import.meta.url), "utf8")),
            // 模拟与测试在构建配置阶段读取后台模板; 不暴露仓库其他路径, 正式包从宿主获取真实目录.
            "import.meta.env.MOCK_UNIT_TMDL": JSON.stringify(
                command === "serve" && (mode === "mock" || mode === "test")
                    ? readFileSync(
                          new URL("../src/PbiUtils.Infrastructure/SampleData/Assets/pbip/demo/demo.SemanticModel/definition/tables/Unit.tmdl", import.meta.url),
                          "utf8",
                      )
                    : "",
            ),
            __MOCK_BRIDGE__: JSON.stringify(command === "serve" && mode === "mock"),
            __EDITOR_STYLE_NONCE__: JSON.stringify(editorStyleNonce),
        },
        // 每个 worker 复用 jsdom 加载, 每个测试文件仍创建独立 VM 和窗口.
        test: {
            pool: "vmThreads",
            // CI 仅并行独立文件, 文件内仍串行, 首错后停止派发. 高核本机提前完成 Vue 通道以便预生成安装包.
            maxWorkers: Math.min(processors, ci ? 3 : processors >= 24 ? 6 : 4),
            ...(ci ? { maxConcurrency: 1, bail: 1 } : {}),
            // 测试文件之间检查堆用量并按阈值回收 worker; 进程实际驻留内存另计.
            vmMemoryLimit: "768MiB",
            // 完整门禁中与 C# 测试并行时单条用例耗时会成倍增加; 统一超时只用于防止挂起, 不作为性能断言.
            testTimeout: 15000,
            environment: "jsdom",
            include: ["tests/**/*.test.ts"],
            setupFiles: ["tests/setup.ts"],
            silent: false,
            allowOnly: false,
            passWithNoTests: false,
            dangerouslyIgnoreUnhandledErrors: false,
            reporters: ["default", createTestResultsReporter()],
            // jsdom 预打包使用 async-validator 自带的浏览器 ESM 入口. Node 的 CJS 默认导出会多一层 default,
            // 导致 Element Plus 表单无法构造校验器, 也不会产生应由诊断守卫精确核对的警告.
            alias: [{ find: /^async-validator$/, replacement: "async-validator/dist-web/index.js" }],
            // 仅在测试中预打包依赖, 每个 VM 仍独立求值. 模板与显式导入共用 Element Plus 实例,
            // 编辑器和语言扩展也须一起解析, 避免重复加载 EditorState 或高亮标签导致身份判断失败.
            deps: {
                optimizer: {
                    client: {
                        enabled: true,
                        include: [
                            "element-plus",
                            "element-plus/es",
                            "@codemirror/commands",
                            "@codemirror/lang-markdown",
                            "@codemirror/language",
                            "@codemirror/search",
                            "@codemirror/state",
                            "@codemirror/view",
                            "@lezer/highlight",
                        ],
                    },
                },
            },
            server: { deps: { inline: ["element-plus"] } },
        },
    }
})
