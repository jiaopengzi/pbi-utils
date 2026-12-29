/**
 * FilePath    : pbi-utils\web\tests\features\code\CodeBlock.test.ts
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 验证代码文本边界, 复制原文, 更新和长度降级.
 */
import { expect, it, vi } from "vitest"
import { mount } from "@vue/test-utils"
import CodeBlock from "@/features/code/CodeBlock.vue"
import { normalizeLanguage, paintCode } from "@/features/code/highlight"
import { ElMessage } from "element-plus"

it("白名单别名和未知语言不混淆", () => {
    expect(["DAX", "m", "pq", "powerquery", "TMDL", "html", ""].map(normalizeLanguage)).toEqual(["dax", "m", "m", "m", "tmdl", "plaintext", "plaintext"])
})
it("危险字符始终为数据, 更新不嵌套标签, 复制保持原文", async () => {
    const code = "SUM('中文'[金额])\n// </code><img src=x onerror=alert(1)><script>x</script>&\""
    const writeText = vi.fn().mockResolvedValue(undefined)
    vi.spyOn(navigator.clipboard, "writeText").mockImplementation(writeText)
    const wrapper = mount(CodeBlock, { props: { code, language: "dax" } })
    expect(wrapper.get("code").element.textContent).toBe(code)
    expect(wrapper.find("img, script").exists()).toBe(false)
    expect(wrapper.get("pre").attributes("data-lang")).toBe("dax")
    expect(wrapper.get("button").text()).toBe("复制 DAX")
    await wrapper.get("button").trigger("click")
    expect(writeText).toHaveBeenCalledWith(code)
    expect(wrapper.get("button").text()).toBe("复制 DAX")
    expect(wrapper.find('small[role="status"]').exists()).toBe(false)
    expect(document.body.querySelector('[role="alert"]')?.textContent).toContain("已复制")
    await wrapper.setProps({ code: "let x = #date(2024, 2, 29) in x", language: "pq" })
    expect(wrapper.get("pre").attributes("data-lang")).toBe("m")
    expect(wrapper.get("button").text()).toBe("复制 M")
    expect(wrapper.get("code").text()).toBe("let x = #date(2024, 2, 29) in x")
    wrapper.unmount()
    ElMessage.closeAll()
    vi.restoreAllMocks()
})
it("超长文本保持原文且不运行高亮", () => {
    const node = document.createElement("code")
    const text = "<img>".repeat(7000)
    paintCode(node, text, "dax")
    expect(node.textContent).toBe(text)
    expect(node.children.length).toBe(0)
})

it("三种语言预览共用主题, 保留 CRLF 和危险字符, 重绘清除旧节点", () => {
    const node = document.createElement("code")
    const cases = [
        ["dax", "VAR 中文变量 = 1.5e-3\r\nRETURN 自定义.计算('O''Brien'[金额]]净额], \"字\"\"符\") -- <img>"],
        ["m", 'let #"源" = #date(2026, 10, 13), 文本 = Text.From("<script>") in #"源"'],
        ["tmdl", "table '销售'\r\n\tmeasure '总额' = SUM('销售'[金额])\r\n\t\tformatString: 0.00"],
    ]
    for (const [language, code] of cases) {
        paintCode(node, code!, language!)
        expect(node.textContent).toBe(code)
        expect(node.querySelector(".pbi-code-keyword")).not.toBeNull()
        expect(node.querySelector(".pbi-code-function")).not.toBeNull()
        expect(node.querySelector("script, img, span span")).toBeNull()
    }
    paintCode(node, '<img src="x">', "html")
    expect(node.textContent).toBe('<img src="x">')
    expect(node.childElementCount).toBe(0)
})

it("TMDL 预览区分结构、计算项及动态格式的 DAX 和查询的 M, 保留 CRLF、引用与 HTML 字面文本", () => {
    const node = document.createElement("code")
    const code = [
        "table Unit",
        "\tcalculationGroup",
        "\t\tcalculationItem 'A''B' = SELECTEDMEASURE ()",
        "\t\t\tformatStringDefinition =",
        '\t\t\t\t\tLocal.Format ( [Sales.unit], "a""<img>" )',
        "\t\t\tordinal: 1",
        'expression Query = Text.From("x")',
    ].join("\r\n")
    paintCode(node, code, "tmdl")
    expect(node.textContent).toBe(code)
    const texts = (selector: string) => Array.from(node.querySelectorAll(selector), (token) => token.textContent)
    expect(texts(".pbi-code-keyword")).toContain("formatStringDefinition")
    expect(texts(".pbi-code-property")).toContain("ordinal")
    expect(texts(".pbi-code-name")).toContain("'A''B'")
    expect(texts(".pbi-code-dax.pbi-code-function")).toEqual(["SELECTEDMEASURE", "Local.Format"])
    expect(texts(".pbi-code-dax.pbi-code-name")).toContain("[Sales.unit]")
    expect(texts(".pbi-code-dax.pbi-code-string")).toContain('"a""<img>"')
    expect(texts(".pbi-code-m.pbi-code-function")).toContain("Text.From")
    expect(node.querySelector("img, script")).toBeNull()
})

it("计算组的选择表达式和嵌套动态格式使用 DAX, 显式 expression 属性沿所属对象选择 DAX 或 M", () => {
    const node = document.createElement("code")
    const code = [
        "table T",
        "\tcalculationGroup",
        "\t\tmultipleOrEmptySelectionExpression = SELECTEDMEASURE ()",
        "\t\t\tformatStringDefinition = SELECTEDMEASUREFORMATSTRING ()",
        "\t\tnoSelectionExpression =",
        "\t\t\t\tBLANK ()",
        '\t\t\tformatStringDefinition = "无选择"',
        "\tmeasure X",
        "\t\texpression = [Sales.unit]",
        "expression Shared",
        "\texpression = Text.From(1)",
    ].join("\n")
    paintCode(node, code, "tmdl")
    const texts = (selector: string) => Array.from(node.querySelectorAll(selector), (token) => token.textContent)
    expect(texts(".pbi-code-keyword")).toEqual([
        "table",
        "calculationGroup",
        "multipleOrEmptySelectionExpression",
        "formatStringDefinition",
        "noSelectionExpression",
        "formatStringDefinition",
        "measure",
        "expression",
    ])
    expect(texts(".pbi-code-property")).toEqual(["expression", "expression"])
    expect(texts(".pbi-code-dax.pbi-code-function")).toEqual(["SELECTEDMEASURE", "SELECTEDMEASUREFORMATSTRING", "BLANK"])
    expect(texts(".pbi-code-dax.pbi-code-string")).toEqual(['"无选择"'])
    expect(texts(".pbi-code-dax.pbi-code-name")).toEqual(["[Sales.unit]"])
    expect(texts(".pbi-code-m.pbi-code-function")).toEqual(["Text.From"])
})

it("TMDL 的桌面配色分类随词元进入 Markdown 围栏, 独立 DAX 和 M 保留各自的主题", () => {
    const node = document.createElement("code")
    const code = [
        "table Unit",
        "\tcolumn 单位",
        "\t\tlineageTag: 7440b7fe-e725-469a-9a2c-0dfc150c10df",
        "\t\tsortByColumn: Ordinal",
        "\t\tdataType: string",
        "\tcolumn Ordinal",
        "\t\tdataType: int64",
        "\t\tisHidden",
        "\tpartition Unit = calculationGroup",
        "\t\tmode: import",
        '\tmeasure M = VAR Result = 1 RETURN IF ( TRUE (), Result, [Missing] ) & "s"',
        "expression Shared = let x = if true and false then Text.From(1) else null in x",
    ].join("\n")
    const texts = (selector: string) => Array.from(node.querySelectorAll(".pbi-code-tmdl" + selector), (token) => token.textContent)
    for (const [language, source] of [
        ["tmdl", code],
        ["markdown", "```tmdl\n" + code + "\n```"],
    ] as const) {
        paintCode(node, source, language)
        expect(node.textContent).toBe(source)
        expect(texts(".pbi-code-name:not(.pbi-code-dax)")).toContain("单位")
        expect(texts(".pbi-code-keyword")).toContain("column")
        expect(texts(".pbi-code-property")).toEqual(["lineageTag", "sortByColumn", "dataType", "dataType", "isHidden", "mode"])
        expect(texts(".pbi-code-property-value")).toEqual(["7440b7fe-e725-469a-9a2c-0dfc150c10df", "Ordinal"])
        expect(texts(".pbi-code-enum")).toEqual(["string", "int64", "import"])
        expect(texts(".pbi-code-expression")).toEqual(["calculationGroup"])
        expect(texts(".pbi-code-dax.pbi-code-variable")).toEqual(["Result", "Result"])
        expect(texts(".pbi-code-dax.pbi-code-function")).toEqual(["IF", "TRUE"])
        expect(texts(".pbi-code-dax.pbi-code-unresolved")).toEqual(["[Missing]"])
        expect(texts(".pbi-code-dax.pbi-code-number")).toEqual(["1"])
        expect(texts(".pbi-code-dax.pbi-code-string")).toEqual(['"s"'])
        expect(texts(".pbi-code-m.pbi-code-control")).toEqual(["if", "then", "else"])
        expect(texts(".pbi-code-m.pbi-code-operator")).toContain("and")
    }
    paintCode(node, 'VAR Result = 1 RETURN Result & "s"', "dax")
    expect(node.querySelector(".pbi-code-dax")).not.toBeNull()
    expect(node.querySelector(".pbi-code-tmdl, .pbi-code-variable")).toBeNull()
    paintCode(node, "if true then 1 else 0", "m")
    expect(node.querySelector(".pbi-code-m")).not.toBeNull()
    expect(node.querySelector(".pbi-code-tmdl, .pbi-code-control")).toBeNull()
})

it("嵌套 DAX 参数及下一个度量的同名未绑定标识不继承先前的 VAR", () => {
    const node = document.createElement("code")
    const code = "table T\n\tmeasure A = VAR OuterVar = 0 RETURN IF ( TRUE, VAR InnerVar = OuterVar RETURN innervar, InnerVar )\n\tmeasure B = OuterVar"
    paintCode(node, code, "tmdl")
    const texts = (selector: string) => Array.from(node.querySelectorAll(selector), (token) => token.textContent)
    expect(texts(".pbi-code-variable")).toEqual(["OuterVar", "InnerVar", "OuterVar", "innervar"])
    expect(texts(".pbi-code-unresolved")).toEqual(["InnerVar", "OuterVar"])
    expect(texts(".pbi-code-function")).toContain("TRUE")
})

it("TMDL 按内置完整名称区分函数和未绑定调用, 独立 DAX 继续按调用位置着色", () => {
    const node = document.createElement("code")
    const expression = "aBs ( 1 ) + Stdev.P ( [Amount] ) + Collapse ( Local.Foo ( 2 ), ROWS ) + INFO.Missing ( 3 ) + COLLAPSE.Custom ()"
    const functions = (selector: string) => Array.from(node.querySelectorAll(".pbi-code-function" + selector), (token) => token.textContent)
    paintCode(node, "measure Example = " + expression, "tmdl")
    expect(functions(":not(.pbi-code-unresolved)")).toEqual(["aBs", "Stdev.P", "Collapse"])
    expect(functions(".pbi-code-unresolved")).toEqual(["Local.Foo", "INFO.Missing", "COLLAPSE.Custom"])
    paintCode(node, expression, "dax")
    expect(functions(":not(.pbi-code-unresolved)")).toEqual(["aBs", "Stdev.P", "Collapse", "Local.Foo", "INFO.Missing", "COLLAPSE.Custom"])
})

it("TMDL 识别独立函数页的内置调用, 仍标出嵌套的同前缀自定义函数", () => {
    const node = document.createElement("code")
    paintCode(node, "measure Example = COUNTROWS ( TopNSkip ( 5, 0, DEPENDON ( TopNSkip.Custom () ), [Amount] ) )", "tmdl")
    const functions = Array.from(node.querySelectorAll(".pbi-code-function"))
    expect(functions.map((token) => token.textContent)).toEqual(["COUNTROWS", "TopNSkip", "DEPENDON", "TopNSkip.Custom"])
    expect(functions.filter((token) => token.classList.contains("pbi-code-unresolved")).map((token) => token.textContent)).toEqual(["TopNSkip.Custom"])
})
