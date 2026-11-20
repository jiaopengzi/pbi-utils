/**
 * FilePath    : pbi-utils\web\tests\features\code\TmdlColors.test.ts
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 用实际预览节点的前景色核对 Power BI Desktop 浅色 TMDL 主题.
 */
import { expect, it } from "vitest"
import { dirname, resolve } from "node:path"
import { fileURLToPath } from "node:url"
import { compile } from "sass-embedded"
import { paintCode } from "@/features/code/highlight"

it("Unit 预览按 Power BI Desktop 的浅色 TMDL 主题区分对象名, 属性值, 枚举和内嵌 DAX", () => {
    const source = [
        "table Unit",
        "\tmeasure Example = VAR Result = 42 RETURN ABS ( Result )",
        "\tmeasure Extra = Local.Foo () + STDEV.P ( [Amount] )",
        "\tcolumn Ordinal",
        "\t\tdataType: int64",
        "\t\tisHidden",
        "\t\tlineageTag: 7440b7fe-e725-469a-9a2c-0dfc150c10df",
        "\t\tsortByColumn: Ordinal",
        "\tpartition Unit = calculationGroup",
        "\t\tmode: import",
        "expression Query = if true then 1 else null",
    ].join("\n")
    const style = document.createElement("style")
    style.textContent = compile(resolve(dirname(fileURLToPath(import.meta.url)), "../../../src/features/code/editor.scss")).css
    const node = document.createElement("code")
    document.head.append(style)
    document.body.append(node)
    try {
        paintCode(node, source, "tmdl")
        const tokens = [...node.querySelectorAll("span")]
        /** 读取同一文本在不同语法位置的全部前景色, 允许相邻的空白由编辑语言共同着色. */
        const colors = (word: string) => tokens.filter((token) => token.textContent.trim() === word).map((token) => getComputedStyle(token).color)
        expect(colors("column")).toEqual(["rgb(128, 0, 0)"])
        expect(colors("Ordinal")).toEqual(["rgb(175, 0, 219)", "rgb(38, 127, 153)"])
        expect(colors("dataType")).toEqual(["rgb(0, 16, 128)"])
        expect(colors("isHidden")).toEqual(["rgb(0, 16, 128)"])
        expect(colors("7440b7fe-e725-469a-9a2c-0dfc150c10df")).toEqual(["rgb(38, 127, 153)"])
        expect(colors("int64")).toEqual(["rgb(0, 0, 255)"])
        expect(colors("import")).toEqual(["rgb(0, 0, 255)"])
        expect(colors("calculationGroup")).toEqual(["rgb(121, 94, 38)"])
        expect(colors("RETURN")).toEqual(["rgb(0, 0, 255)"])
        expect(colors("Result")).toEqual(["rgb(0, 128, 128)", "rgb(0, 128, 128)"])
        expect(colors("42")).toEqual(["rgb(9, 134, 88)"])
        expect(colors("ABS")).toEqual(["rgb(49, 101, 187)"])
        expect(colors("Local.Foo")).toEqual(["rgb(95, 95, 95)"])
        expect(colors("STDEV.P")).toEqual(["rgb(49, 101, 187)"])
        expect(colors("if")).toEqual(["rgb(175, 0, 219)"])
        expect(colors("null")).toEqual(["rgb(0, 0, 255)"])
    } finally {
        node.remove()
        style.remove()
    }
})
