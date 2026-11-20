/**
 * FilePath    : pbi-utils\web\src\features\code\languages\tmdlEmbedded.ts
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 复用 DAX/M 词法并区分 TMDL 表达式内的变量, 未绑定引用和控制词.
 */
import type { StringStream } from "@codemirror/language"
import { daxToken } from "./dax"
import { powerQueryToken } from "./powerQuery"
import type { LexicalState } from "./tokens"

export type ExpressionLanguage = "dax" | "m" | "raw"

/** 每个表达式块独立持有词法状态及已声明变量, 在缩进或反引号边界释放. */
export interface EmbeddedExpression {
    language: ExpressionLanguage
    minimumIndent: number
    fenced: boolean
    lexical: LexicalState
    variableScopes: Set<string>[]
    afterVar: boolean
}

const controlWords = new Set(["if", "then", "else", "try", "catch", "otherwise"])
const logicalOperators = new Set(["and", "or", "not"])
const daxBuiltins = new Set(import.meta.env.DAX_BUILTINS.trim().split(/\s+/))

/**
 * 保留原始块或调用共享 DAX/M 词法器; 当前 TMDL 预览没有模型绑定, 只识别表达式内显式声明的变量.
 * @param stream 当前行的输入流.
 * @param expression 包含当前表达式语言, 跨行词法及变量的状态.
 * @returns 内嵌语言及词元主题标签, 原始块返回表达式标签, 空白返回空值.
 */
export function embeddedToken(stream: StringStream, expression: EmbeddedExpression): string | null {
    if (expression.language === "raw") {
        stream.skipToEnd()
        return "tmdlExpression"
    }
    if (expression.language === "m") {
        const token = powerQueryToken(stream, expression.lexical)
        const word = stream.current()
        if ((token === "keyword" || token === "identifier" || token === "function") && controlWords.has(word)) return "keyword control m"
        if (token === "keyword" && logicalOperators.has(word)) return "operator m"
        return token && `${token} m`
    }
    const token = daxToken(stream, expression.lexical)
    if (!token || token === "comment") return token && `${token} dax`
    const word = stream.current().toUpperCase()
    const scopes = expression.variableScopes
    const scope = scopes.at(-1)!
    if (token === "identifier" && expression.afterVar) scope.add(word)
    expression.afterVar = token === "keyword" && word === "VAR"
    if (token === "punctuation") {
        if (word === "(" || word === "{") scopes.push(new Set())
        else if ((word === ")" || word === "}") && scopes.length > 1) scopes.pop()
        else if (word === "," && scopes.length > 1) scope.clear()
    }
    if (token === "identifier") return scopes.some((names) => names.has(word)) ? "identifier variable dax" : "identifier unresolved dax"
    if (token === "name") return "name unresolved dax"
    if (token === "function" && !daxBuiltins.has(word)) return "function unresolved dax"
    if (token === "literal") return "function dax"
    return `${token} dax`
}
