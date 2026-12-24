/**
 * FilePath    : pbi-utils\web\tests\features\scaffold\udfLocalExportFixture.ts
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 本地函数导出的模拟宿主、挂载和预览夹具.
 */
import { afterEach, vi } from "vitest"
import { DOMWrapper, flushPromises, mount } from "@vue/test-utils"
import { markRaw } from "vue"
import { BridgeClient } from "@/bridge/client"
import { MockTransport } from "@/bridge/mock"
import UdfLibrary from "@/features/scaffold/UdfLibrary.vue"
import type { LocalUdfExport } from "@/features/scaffold/contracts"
import * as messages from "@/ui/message"

type Request = { method: string; id: string; params: Record<string, unknown> }
const cleanup: (() => void)[] = []
afterEach(() => cleanup.splice(0).forEach((close) => close()))
export const button = "[data-test=udf-local-export]"
export const preview = "[data-test=udf-local-export-preview]"
export const plan: LocalUdfExport = {
    needsManifest: false,
    suggestedPackageIds: [],
    suggestedPackageAuthors: {},
    suggestedPackageDescriptions: {},
    directory: "D:\\Libraries\\Text",
    packages: [
        {
            packageId: "Acme.Text",
            version: "2.0.0",
            manifestChanges: [],
            functions: [{ name: "Acme.Text.Trim", version: "1.1.0" }],
            prerequisites: [],
            installationOrder: [{ source: "local", packageId: "Acme.Text", version: "2.0.0", functions: ["Acme.Text.Trim"] }],
            indexMode: "append",
            indexMarkdown: "Trim documentation",
            candidates: [
                {
                    name: "Acme.Text.Trim",
                    version: "1.1.0",
                    previousVersion: "1.1.0",
                    latestStable: "1.2.0",
                    versions: ["2.0.0-beta", "1.2.0", "1.1.0"],
                    status: "kept",
                    autoIncluded: false,
                    dependencies: [],
                },
            ],
        },
    ],
    files: ["src/lib/functions.tmdl", "src/README.md"],
    overwriteFiles: [],
    unchangedFiles: [],
    removedFiles: [],
    issues: [],
    digest: "a".repeat(64),
}

/** 只延后导出相关回包, 其余请求复用显式模拟宿主. */
export class ExportTransport extends MockTransport {
    exports: Request[] = []
    cancelled: unknown[] = []
    private receive?: (event: MessageEvent) => void
    override addEventListener(type: "message", handler: (event: MessageEvent) => void): void {
        this.receive = handler
        super.addEventListener(type, handler)
    }
    override postMessage(value: unknown): void {
        const request = value as Request
        if (request.method.startsWith("udf.localExport")) {
            this.exports.push(request)
            return
        }
        if (request.method === "request.cancel") this.cancelled.push(request.params)
        // oxlint-disable-next-line unicorn/require-post-message-target-origin -- 模拟 WebView2 传输.
        super.postMessage(value)
    }
    /** 向最后一次发送的请求返回目录预览、终态或错误. */
    async reply(error?: { code: string; message: string }, result = plan): Promise<void> {
        const id = this.exports.at(-1)!.id
        this.receive!(new MessageEvent("message", { data: { protocolVersion: 1, id, ...(error ? { error } : { result }) } }))
        await flushPromises()
    }
    /** 提交阶段由宿主单独通知, 有意将终态延迟至原超时之后. */
    committing(): void {
        const requestId = this.exports.at(-1)!.id
        this.receive!(new MessageEvent("message", { data: { protocolVersion: 1, requestPhase: { requestId, phase: "committing" } } }))
    }
}

/** 使用真实 UDF 组件和桥接, 不连接模型. 设置本地条目及跨包引用, 另一个版本为预发行. */
export async function fixture(transport: MockTransport, browseOnly = false, empty = false) {
    const bridge = markRaw(new BridgeClient(transport))
    await bridge.request("udf.catalogRefresh", { source: "daxlib" }).promise
    if (!empty) {
        const local = await bridge.request("udf.localSave", {
            definition: {
                schemaVersion: 1,
                name: "Acme.Text.Trim",
                version: "1.1.0",
                tmdl: "function 'Acme.Text.Trim' = () => 1",
                description: "",
                dependencies: [],
            },
        }).promise
        await bridge.request("udf.localSave", { definition: { ...local.definition, version: "2.0.0-beta" } }).promise
        await bridge.request("udf.localSave", {
            definition: {
                ...local.definition,
                name: "Acme.Color.Name",
                tmdl: "function 'Acme.Color.Name' = () => Acme.Text.Trim ()",
                dependencies: [
                    { source: "local", packageId: local.id, function: local.definition.name, version: local.definition.version, baseline: local.baseline },
                ],
            },
        }).promise
    }
    const wrapper = mount(UdfLibrary, { attachTo: document.body, props: { bridge, browseOnly } })
    cleanup.push(() => {
        wrapper.unmount()
        bridge.dispose()
    })
    await flushPromises()
    const feedback = vi.spyOn(messages, "showMessage")
    return { wrapper, feedback, bridge, request: vi.spyOn(bridge, "request") }
}

/** 读取共享弹窗中实际可点击的确认或取消按钮. */
export function action(name: "confirm" | "cancel") {
    return new DOMWrapper(document.querySelector<HTMLButtonElement>(`[data-test=udf-local-export-${name}]`)!)
}
