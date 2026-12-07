/**
 * FilePath    : pbi-utils\web\tests\features\scaffold\UdfDetailImages.test.ts
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 通过实际包详情和可控桥接回执验证正文优先、按需图片、精确身份和迟到取消.
 */
import { afterEach, expect, it, vi } from "vitest"
import { DOMWrapper, flushPromises, mount } from "@vue/test-utils"
import { markRaw } from "vue"
import { ElMessage, ElSelect } from "element-plus"
import { BridgeClient, type Transport } from "@/bridge/client"
import { MockTransport } from "@/bridge/mock"
import UdfStep from "@/features/scaffold/UdfStep.vue"
import UdfTagDialog from "@/features/scaffold/UdfTagDialog.vue"
import UdfLocalBrowser from "@/features/scaffold/UdfLocalBrowser.vue"
import type { LocalUdfEntry, UdfPackage } from "@/features/scaffold/contracts"

const url = "https://raw.githubusercontent.com/owner/assets/main/chart.png"
const png = "data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII="
const readme = `# Usage\n\n<img alt="Chart" src="${url}" />`
type Request = { id: string; method: string; params: Record<string, unknown> }
const cleanup: (() => void)[] = []
/** 读取实际挂到页面的详情, 缺失时由调用方定位断言失败. */
function dialog() {
    return new DOMWrapper(document.querySelector<HTMLElement>(".udf-detail-dialog")!)
}
afterEach(() => {
    cleanup.splice(0).forEach((close) => close())
    ElMessage.closeAll()
})

/** 保留真实模拟目录的版本、哈希和依赖, 仅替换 README 并暂缓带图响应. 取消后仍可投递旧结果. */
async function fixture(source = readme) {
    const mock = new MockTransport()
    const requests: Request[] = []
    const held: { id: string; pkg: UdfPackage }[] = []
    let receive: ((event: MessageEvent) => void) | undefined
    const send = (data: object) => receive?.(new MessageEvent("message", { data: { protocolVersion: 1, ...data } }))
    mock.addEventListener("message", (event) => {
        const data = event.data as { id: string; result?: { package?: UdfPackage } }
        if (!data.result?.package) {
            receive?.(event)
            return
        }
        const pkg = { ...data.result.package, readme: source }
        if (requests.find((item) => item.id === data.id)?.params.includeReadmeImages === true) held.push({ id: data.id, pkg })
        else send({ id: data.id, result: { package: pkg } })
    })
    const transport: Transport = {
        addEventListener(_type, listener) {
            receive = listener
        },
        removeEventListener() {
            receive = undefined
        },
        postMessage(value) {
            const request = value as Request
            requests.push(structuredClone(request))
            if (request.method === "request.cancel") {
                send({ id: request.id, result: { accepted: true } })
                return
            }
            // oxlint-disable-next-line unicorn/require-post-message-target-origin
            mock.postMessage(value)
        },
    }
    const bridge = markRaw(new BridgeClient(transport))
    const wrapper = mount(UdfStep, { attachTo: document.body, global: { stubs: { transition: false } }, props: { bridge, disabled: false, modelValue: [] } })
    cleanup.push(() => {
        if (wrapper.exists()) wrapper.unmount()
        bridge.dispose()
    })
    await flushPromises()
    await wrapper.get('[data-test="udf-refresh"]').trigger("click")
    await flushPromises()
    const card = wrapper.get('[data-package="mock.sample"]')
    /** 从真实卡片打开详情, 不等待被挂起的图片. */
    async function open() {
        await card.get("footer button").trigger("click")
        await flushPromises()
        expect(dialog().find(".udf-detail-document").exists()).toBe(true)
    }
    /** 返回指定在途请求的图片和可选漂移字段, 不改动初次普通回执. */
    async function release(index: number, patch: Partial<UdfPackage> = {}) {
        const { id, pkg } = held[index]!
        send({ id, result: { package: { ...pkg, readmeImages: { [url]: png }, ...patch } } })
        await flushPromises()
    }
    return { wrapper, requests, held, card, open, release, send }
}

it("刷新、浏览、勾选和依赖核验不取图, 打开先展示正文并允许安装, 图片回执只补图片", async () => {
    const { wrapper, requests, held, card, open, release } = await fixture()
    await card.get('input[type="checkbox"]').setValue(true)
    await flushPromises()
    expect(wrapper.emitted("update:modelValue")).toBeDefined()
    expect(requests.some((item) => item.params.includeReadmeImages === true)).toBe(false)
    requests.length = 0
    await open()
    const reads = requests.filter((item) => item.params.action === "package")
    expect(reads).toHaveLength(2)
    expect(reads[0]!.params.includeReadmeImages).not.toBe(true)
    expect(reads[1]!.params).toMatchObject({
        source: "daxlib",
        packageId: "mock.sample",
        version: reads[0]!.params.version,
        catalogBaseline: reads[0]!.params.catalogBaseline,
        includeReadmeImages: true,
    })
    expect(held).toHaveLength(1)
    expect(dialog().get(".udf-detail-document h1").text()).toBe("Usage")
    expect(dialog().find(".udf-detail-document img").exists()).toBe(false)
    expect(dialog().get(".udf-install-action").attributes("disabled")).toBeUndefined()
    await dialog().get(".udf-install-action").trigger("click")
    await flushPromises()
    expect(document.querySelector(".udf-install-dialog .cm-content")?.textContent).toContain("createOrReplace")
    await release(0, { description: "Replacement summary" })
    expect(dialog().get(".udf-detail-document img").attributes("src")).toBe(png)
    expect(dialog().text()).not.toContain("Replacement summary")
    expect(document.querySelector(".udf-install-dialog .cm-content")?.textContent).toContain("createOrReplace")
})

it.each([{ id: "other.package" }, { version: "9.0.0" }, { hash: "d".repeat(64) }])("不同身份 %o 的图片不可进入当前正文", async (patch) => {
    const { open, release } = await fixture()
    await open()
    await release(0, patch)
    expect(dialog().get(".udf-detail-document h1").text()).toBe("Usage")
    expect(dialog().find(".udf-detail-document img").exists()).toBe(false)
})

it.each([false, true])("关闭取消在途读取, 重新打开后拒绝旧图 (切换版本 %s)", async (switchVersion) => {
    const { wrapper, requests, held, card, open, release } = await fixture()
    await open()
    const first = held[0]!
    await dialog().get(".el-dialog__headerbtn").trigger("click")
    await vi.waitFor(() => expect(requests.some((r) => r.method === "request.cancel" && r.params.requestId === first.id)).toBe(true))
    if (switchVersion) {
        await card.get(".udf-package-version button").trigger("click")
        await flushPromises()
        await wrapper.getComponent(UdfTagDialog).getComponent(ElSelect).setValue("0.9.0")
        await new DOMWrapper(document.querySelector<HTMLButtonElement>(".udf-tag-dialog .el-button--primary")!).trigger("click")
        await flushPromises()
        expect(card.get(".udf-package-version button").text()).toBe("0.9.0")
    }
    await open()
    expect(held).toHaveLength(2)
    await release(0)
    expect(dialog().find(".udf-detail-document img").exists()).toBe(false)
    await release(1)
    expect(dialog().get(".udf-detail-document img").attributes("src")).toBe(png)
})

it("卸载取消在途图片读取, 迟到回执不重新创建详情", async () => {
    const { wrapper, requests, held, open, release } = await fixture()
    await open()
    wrapper.unmount()
    expect(requests.some((r) => r.method === "request.cancel" && r.params.requestId === held[0]!.id)).toBe(true)
    await release(0)
    expect(document.querySelector(".udf-detail-dialog")).toBeNull()
})

it("远端详情内确认换版, 取消旧图并按新版本读取图片和安装脚本", async () => {
    const { wrapper, requests, held, card, open, release } = await fixture()
    await open()
    const oldImage = held[0]!
    const versionButton = dialog().find('button[aria-label="mock.sample 的版本"]')
    expect(versionButton.exists()).toBe(true)
    await versionButton.trigger("click")
    await flushPromises()
    await wrapper.getComponent(UdfTagDialog).getComponent(ElSelect).setValue("0.9.0")
    await new DOMWrapper(document.querySelector<HTMLButtonElement>(".udf-tag-dialog .el-button--primary")!).trigger("click")
    await flushPromises()
    expect(dialog().get('button[aria-label="mock.sample 的版本"]').text()).toBe("0.9.0")
    expect(card.get(".udf-package-version button").text()).toBe("0.9.0")
    expect(held).toHaveLength(2)
    expect(held[1]!.pkg.version).toBe("0.9.0")
    expect(requests.some((r) => r.method === "request.cancel" && r.params.requestId === oldImage.id)).toBe(true)
    await release(0)
    expect(dialog().find(".udf-detail-document img").exists()).toBe(false)
    await release(1)
    expect(dialog().get(".udf-detail-document img").attributes("src")).toBe(png)
    await dialog().get(".udf-install-action").trigger("click")
    await flushPromises()
    expect(requests.findLast((item) => item.params.action === "tmdl")?.params.version).toBe("0.9.0")
})

it("图片读取失败仍可读正文并关闭详情", async () => {
    const { open, held, send } = await fixture()
    await open()
    send({ id: held[0]!.id, error: { code: "READ_FAILED", message: "Image unavailable" } })
    await flushPromises()
    expect(dialog().get(".udf-detail-document h1").text()).toBe("Usage")
    expect(dialog().find(".udf-detail-document img").exists()).toBe(false)
    expect(dialog().get(".el-dialog__headerbtn").attributes("disabled")).toBeUndefined()
})

it("空白 README 使用包说明, 不额外请求图片", async () => {
    const { open, requests } = await fixture("  ")
    await open()
    expect(dialog().get(".udf-detail-document").text()).toContain("Browser simulation")
    expect(requests.some((item) => item.params.includeReadmeImages === true)).toBe(false)
})

it("本地详情补读下一批图片并保留首批, 总大小超过单次文档预算仍显示两批", async () => {
    const prefix = "images/Local.Pages-1.0.0/"
    const first = prefix + "001.png",
        second = prefix + "002.png"
    const image = png.replace(/=+$/u, "A".repeat(2_200_000))
    const entry: LocalUdfEntry = {
        id: "local-pages",
        baseline: "current",
        definition: {
            schemaVersion: 1,
            name: "Local.Pages",
            version: "1.0.0",
            tmdl: "function 'Local.Pages' = () => 1",
            description: `![First](${first})\n\n![Second](${second})`,
            dependencies: [],
        },
    }
    const readDetail = vi.fn(async (_entry, _include, offset?: number) =>
        offset === undefined ? { ...entry, readmeImages: { [first]: image }, readmeImageNextOffset: 1 } : { ...entry, readmeImages: { [second]: image } },
    )
    const wrapper = mount(UdfLocalBrowser, {
        attachTo: document.body,
        global: { stubs: { transition: false } },
        props: { items: [entry], query: "", selections: [], browseOnly: true, disabled: false, readDetail },
    })
    cleanup.push(() => wrapper.unmount())
    await wrapper.get('button[aria-label="函数包详情 Local.Pages"]').trigger("click")
    await flushPromises()
    expect(dialog().findAll("img[alt='First']")).toHaveLength(1)
    const more = dialog().find('[data-test="udf-readme-more-images"]')
    expect(more.exists()).toBe(true)
    await more.trigger("click")
    await flushPromises()
    expect(readDetail).toHaveBeenLastCalledWith(expect.objectContaining({ baseline: "current" }), true, 1)
    const rendered = dialog().findAll(".udf-markdown img")
    expect(rendered.map((node) => node.attributes("alt"))).toEqual(["First", "Second"])
    expect(rendered.map((node) => node.attributes("src")?.length)).toEqual([image.length, image.length])
    expect(dialog().find('[data-test="udf-readme-more-images"]').exists()).toBe(false)
})
