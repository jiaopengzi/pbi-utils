/**
 * FilePath    : pbi-utils\src\PbiUtils.Infrastructure\Documentation\filter.js
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 为公开静态文档增强本地搜索, 通过原生锚点保留无脚本导航.
 */
(() => {
    const input = document.getElementById("search")
    const matches = document.getElementById("matches")
    const directory = [...document.querySelectorAll("aside li")]
    const menu = document.getElementById("directory")
    const compact = window.matchMedia("(max-width: 48rem)")
    /** 窄屏默认收起目录; 选择分组后腾出阅读空间. */
    function sizeMenu() {
        menu.open = !compact.matches
    }
    sizeMenu()
    compact.addEventListener("change", sizeMenu)
    window.addEventListener("hashchange", () => {
        if (compact.matches) menu.open = false
    })
    // 默认正文含导出者本地时间; 按同一绝对时间显示阅读者系统的年月日和 24 小时时分秒.
    const time = document.querySelector("footer time")
    const instant = new Date(time.dateTime)
    const pad = value => String(value).padStart(2, "0")
    time.textContent = String(instant.getFullYear()).padStart(4, "0") + "-" + pad(instant.getMonth() + 1) + "-" + pad(instant.getDate())
        + " " + pad(instant.getHours()) + ":" + pad(instant.getMinutes()) + ":" + pad(instant.getSeconds())

    const topLink = document.querySelector(".back-top")
    if ("IntersectionObserver" in window) {
        const observer = new IntersectionObserver(([header]) => { topLink.hidden = header.isIntersecting })
        observer.observe(document.getElementById("top"))
    }
    const sections = [...document.querySelectorAll("main section")].map((section, index) => ({
        section,
        item: directory[index],
        rows: [...section.querySelectorAll("tbody tr")].map(row => {
            const name = row.cells[0].textContent
            return { row, name, key: name.toLowerCase(), summary: row.cells[1].textContent.toLowerCase() }
        })
    }))
    /** 只将原函数名内的字面命中标为 mark, 保留大小写和符号; 清空或仅简介命中时恢复纯文本. */
    function highlight(cell, name, key, query) {
        let match = query ? key.indexOf(query) : -1
        if (match === -1) {
            if (cell.childElementCount) cell.textContent = name
            return
        }
        const parts = document.createDocumentFragment()
        let start = 0
        while (match !== -1) {
            const mark = document.createElement("mark")
            mark.textContent = name.slice(match, match + query.length)
            parts.append(name.slice(start, match), mark)
            start = match + query.length
            match = key.indexOf(query, start)
        }
        parts.append(name.slice(start))
        cell.replaceChildren(parts)
    }
    let lastQuery
    /** 仅筛选已渲染的名称与简介, 同步每组数量及唯一函数总数, 空查询恢复全文. */
    function filter() {
        const query = input.value.trim().toLowerCase()
        if (query === lastQuery) return
        lastQuery = query
        const names = new Set()
        for (const { section, item, rows } of sections) {
            let count = 0
            for (const { row, name, key, summary } of rows) {
                row.hidden = !key.includes(query) && !summary.includes(query)
                if (!row.hidden) {
                    highlight(row.cells[0], name, key, query)
                    count++
                    names.add(name)
                }
            }
            section.hidden = item.hidden = count === 0
            item.querySelector("span").textContent = String(count)
        }
        matches.textContent = names.size ? names.size + " 个函数" : "没有匹配的函数"
    }
    let pendingSearch
    let composing = false
    /** 合并连续输入的筛选; now 为真或输入为空时立即更新, 不留下待执行的筛选. */
    function updateSearch(now = false) {
        clearTimeout(pendingSearch)
        if (now || !input.value.trim()) filter()
        else pendingSearch = setTimeout(filter, 250)
    }

    document.getElementById("searchbar").hidden = false
    input.addEventListener("compositionstart", () => {
        composing = true
        clearTimeout(pendingSearch)
    })
    input.addEventListener("compositionend", () => {
        composing = false
        updateSearch()
    })
    input.addEventListener("input", event => {
        if (!composing && !event.isComposing) updateSearch()
    })
    input.addEventListener("keydown", event => {
        if (event.key === "Enter" && !composing && !event.isComposing) updateSearch(true)
    })
    filter()
})()
