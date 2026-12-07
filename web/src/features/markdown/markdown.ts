/**
 * FilePath    : pbi-utils\web\src\features\markdown\markdown.ts
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : Markdown 解析和白名单净化, 受控渲染无属性换行及离线静态图片.
 */
import { Marked } from "marked"
import DOMPurify from "dompurify"

/** 转义原文与属性, 原始 HTML 只能显示为文字, 不能成为活动节点. */
function escapeHtml(value: string): string {
    return value.replace(/[&<>"']/g, (character) => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" })[character]!)
}

/** 返回无凭据的绝对 HTTP(S) 地址; 浏览器打开时保留查询和片段. */
function webLink(value: string): string | undefined {
    if (!/^https?:\/\//i.test(value) || /[\\\r\n\t]/.test(value)) return
    try {
        const url = new URL(value)
        if (!url.username && !url.password) return url.href
    } catch {
        return
    }
}

/** 为一次文档渲染创建独立解析器和标题身份集合, 不让其他文档或消息的重复标题影响本次锚点.
 * @param headingPrefix 调用方的标题锚点前缀, 输出时按属性文本转义.
 * @param images 当前包的离线静态 PNG 映射, 省略时不渲染任何图片.
 * @returns 限制原始 HTML 和外部媒体的同步解析器; 标题锚点只在当前文档内使用.
 */
function createMarkdown(headingPrefix: string, images?: Readonly<Record<string, string>>, imageSources?: string[]): Marked {
    const headings = new Set<string>()
    const entity = document.createElement("textarea")
    let remaining = 4 * 1024 * 1024
    /** 只从宿主交付的本包映射取静态 PNG, 限制重复引用放大的 HTML, 缺图保留说明. */
    function image(source: string, alt: string): string {
        const data = images?.[source]
        if (
            typeof data !== "string" ||
            data.length > (imageSources ? 2_796_226 : remaining) ||
            !/^data:image\/png;base64,iVBORw0KGgo[A-Za-z0-9+/]*={0,2}$/.test(data)
        )
            return escapeHtml(alt)
        if (imageSources) {
            const index = imageSources.push(data) - 1
            return `<img data-markdown-image="${index}" alt="${escapeHtml(alt)}" loading="lazy">`
        }
        remaining -= data.length
        return '<img src="' + data + '" alt="' + escapeHtml(alt) + '" loading="lazy">'
    }
    /** 只读取图片标签的带引号 src 和 alt, 不把原标签交给 DOM 或复制事件、样式和 srcset. */
    function htmlImages(text: string): string {
        if (!images) return escapeHtml(text)
        return text
            .split(/(<img\b[^<>]{1,4096}>)/gi)
            .map((part, index) => {
                if (index % 2 === 0) return escapeHtml(part)
                const attributes = new Map<string, string>()
                for (const match of part.matchAll(/\s([\w:-]+)\s*=\s*(?:"([^"]*)"|'([^']*)')/g)) {
                    attributes.set(match[1]!.toLowerCase(), match[2] ?? match[3]!)
                }
                return image(attributes.get("src") ?? "", attributes.get("alt") ?? "")
            })
            .join("")
    }
    return new Marked({
        gfm: true,
        breaks: false,
        async: false,
        renderer: {
            heading({ tokens, depth }) {
                // 使用解析器自有的纯文本渲染器; 它已绑定当前解析器, 可递归取出加粗/斜体/链接等嵌套文字.
                const text = this.parser.parseInline(tokens, this.parser.textRenderer)
                const base =
                    text
                        .toLowerCase()
                        .trim()
                        .replace(/[^\p{L}\p{N}_ -]/gu, "")
                        .replace(/ /g, "-") || "section"
                let slug = base
                let suffix = 0
                while (headings.has(slug)) slug = `${base}-${++suffix}`
                headings.add(slug)
                return `<h${depth} id="${escapeHtml(headingPrefix + slug)}">${this.parser.parseInline(tokens)}</h${depth}>\n`
            },
            /** 仅转换完整的无属性换行词元, 兼容文档中的 </br>, 其余 HTML 沿用既有处理. */
            html(token) {
                const inRawBlock = "inRawBlock" in token && token.inRawBlock
                if (!inRawBlock && /^(?:<br\s*\/?>|<\/br\s*>)$/i.test(token.text.trim())) return "<br>"
                return htmlImages(token.text)
            },
            image({ href, text }) {
                return image(href, text)
            },
            checkbox({ checked }) {
                return checked ? "[x] " : "[ ] "
            },
            link({ href, title, tokens }) {
                const text = this.parser.parseInline(tokens)
                // Marked 保留地址中的 HTML 字符引用. 先解码单个实体, 再核验并重新转义属性.
                const destination = href.replace(/&(?:#[0-9]{1,7}|#x[0-9a-f]{1,6}|[a-z][a-z0-9]{1,31});/gi, (reference) => {
                    entity.innerHTML = reference
                    return entity.value
                })
                const fragment = /^#[\p{L}\p{N}_.%~-]+$/u.test(destination)
                const url = fragment ? destination : webLink(destination)
                if (!url) return text
                const tooltip = title ? ' title="' + escapeHtml(title) + '"' : ""
                const target = fragment ? "" : ' target="_blank"'
                return '<a href="' + escapeHtml(url) + '"' + tooltip + target + ' rel="noopener noreferrer">' + text + "</a>"
            },
        },
    })
}

/** 将文档解析为可显示 HTML, 再经显式标签/属性白名单净化; 不请求资源或改变模型.
 * @param source README 或函数说明原文.
 * @param headingPrefix 标题锚点前缀, 供当前显示组件隔离局部标题查找.
 * @param images 可选的已核验包图片映射, 缺图只保留说明.
 * @param imageSources 分批读取时收集已核验图片地址, HTML 仅输出可绑定到地址的索引.
 * @returns 净化的排版与离线图片, 不执行原始标签或加载外部媒体.
 */
export function renderMarkdown(
    source: string,
    headingPrefix = "markdown-heading-",
    images?: Readonly<Record<string, string>>,
    imageSources?: string[],
): string {
    const html = createMarkdown(headingPrefix, images, imageSources).parse(source, { async: false })
    return DOMPurify.sanitize(html, {
        ALLOWED_TAGS: [
            "p",
            "br",
            "hr",
            "h1",
            "h2",
            "h3",
            "h4",
            "h5",
            "h6",
            "strong",
            "em",
            "del",
            "blockquote",
            "ul",
            "ol",
            "li",
            "pre",
            "code",
            "table",
            "thead",
            "tbody",
            "tr",
            "th",
            "td",
            "a",
            ...(images ? ["img"] : []),
        ],
        ALLOWED_ATTR: [
            "href",
            "title",
            "rel",
            "target",
            "class",
            "start",
            "align",
            "id",
            ...(images ? ["src", "alt", "loading"] : []),
            ...(imageSources ? ["data-markdown-image"] : []),
        ],
        ALLOW_DATA_ATTR: false,
        ALLOW_ARIA_ATTR: false,
    })
}
