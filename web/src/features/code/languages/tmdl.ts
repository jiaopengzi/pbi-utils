/**
 * FilePath    : pbi-utils\web\src\features\code\languages\tmdl.ts
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 为 TMDL 缩进属性和内嵌 DAX, M, 原始表达式提供本地词法高亮.
 */
import { LanguageSupport, StreamLanguage, type StreamParser, type StringStream } from "@codemirror/language"
import { embeddedToken, type EmbeddedExpression, type ExpressionLanguage } from "./tmdlEmbedded"
import {
    consumeQuoted,
    createLexicalState,
    daxThemeTag,
    powerQueryThemeTag,
    themedTokenTable,
    tmdlControlTag,
    tmdlDaxVariableTag,
    tmdlEnumTag,
    tmdlExpressionTag,
    tmdlPropertyTag,
    tmdlPropertyValueTag,
    tmdlThemeTag,
    tmdlUnresolvedTag,
    type LexicalState,
} from "./tokens"

/** 保留当前父对象的缩进和分区源语言, 不构造 TOM 对象或验证属性. */
interface ObjectContext {
    indent: number
    type: string
    sourceLanguage: ExpressionLanguage
}

/** 当前行的结构信息, 用于区分对象名称, 属性名称和表达式赋值. */
interface LineStructure {
    headFrom: number
    headTo: number
    headToken: "keyword" | "tmdlProperty"
    operatorAt: number
    valueToken: "tmdlPropertyValue" | "tmdlEnum" | "number" | "tmdlExpression"
    language: ExpressionLanguage | null
    minimumIndent: number
}

/** TMDL 词法状态只跟踪可见结构, 不承担完整语义或缩进校验. */
interface TmdlState {
    contexts: ObjectContext[]
    expression: EmbeddedExpression | null
    structure: LineStructure | null
    lineExpression: boolean
    closingFence: boolean
    indentUnit: number
    lexical: LexicalState
}

// 这些子对象没有名称, 对象关键字之后可直接给默认 DAX 表达式赋值.
const unnamedDaxObjects = new Set([
    "formatstringdefinition",
    "detailrowsdefinition",
    "datacoveragedefinition",
    "calculationexpression",
    "multipleoremptyselectionexpression",
    "noselectionexpression",
])
const daxDefaults = new Set(["measure", "function", "column", "calculationitem", "calculationgroupexpression", "tablepermission", ...unnamedDaxObjects])
const objectTypes = new Set([
    ...daxDefaults,
    ..."database model table partition expression namedexpression relationship hierarchy level role columnpermission perspective perspectivetable perspectivecolumn perspectivemeasure perspectivehierarchy culture translation datasource annotation extendedproperty jsonextendedproperty stringextendedproperty calculationgroup refreshpolicy basicrefreshpolicy kpi variation alternateof changedproperty querygroup linguisticmetadata externalmodelrolemember".split(
        " ",
    ),
])
const daxProperties = new Set("statusexpression targetexpression trendexpression filterexpression".split(" "))
const mProperties = new Set(["sourceexpression", "pollingexpression"])

// TOM 的冒号属性按属性类型着色. 文本可以是纯数字, 也可以恰好与枚举或对象同名.
const enumProperties = new Set(
    (
        "alignment compatibilityMode contentType crossFilteringBehavior dataSourceVariablesOverrideBehavior dataType dataView defaultDataView " +
        "defaultDirectLakeIndexingBehavior defaultMode defaultPowerBIDataSourceVersion directLakeBehavior directLakeIndexingBehavior encodingHint " +
        "expressionContext fromCardinality fullTextIndexingBehavior hideMembers impersonationMode incrementalGranularity isolation joinOnDateBehavior " +
        "kind memberType metadataAccessPolicy metadataPermission mode modelPermission policyType readWriteMode rollingWindowGranularity " +
        "securityFilteringBehavior selectionExpressionBehavior sourceType stringIndexingBehavior summarization summarizeBy timeUnit toCardinality " +
        "type unicodeCharacterBehavior valueFilterBehavior"
    )
        .toLowerCase()
        .split(" "),
)
const integerProperties = new Set(
    (
        "alternateSourcePrecedence artifactType compatibilityLevel dataSourceDefaultMaxConnections disableAutoExists displayOrdinal incrementalPeriods " +
        "incrementalPeriodsOffset language maxConnections maxParallelismPerQuery maxParallelismPerRefresh ordinal precedence rollingWindowPeriods tableDetailPosition timeout"
    )
        .toLowerCase()
        .split(" "),
)
const scriptCommands = new Set(["createorreplace", "ref"])

/**
 * 选择冒号属性在 Desktop 中的值类别, 同名的对象或枚举字面量在文本属性中仍按文本显示.
 * @param name 当前属性的小写名称.
 * @returns 整数, 枚举或普通属性值的标签.
 */
function propertyValueToken(name: string): LineStructure["valueToken"] {
    if (enumProperties.has(name)) return "tmdlEnum"
    if (integerProperties.has(name)) return "number"
    return "tmdlPropertyValue"
}

/**
 * 创建当前文档的 TMDL 状态.
 * @returns 独立缩进上下文及空表达式状态; 不读取文件或连接模型.
 */
function createTmdlState(): TmdlState {
    return { contexts: [], expression: null, structure: null, lineExpression: false, closingFence: false, indentUnit: 4, lexical: createLexicalState() }
}

/**
 * 深拷贝流解析状态, 使增量解析检查点不共享可变对象.
 * @param state 上一个解析检查点.
 * @returns 具有独立上下文, 表达式和字符串状态的副本.
 */
function copyTmdlState(state: TmdlState): TmdlState {
    return {
        ...state,
        contexts: state.contexts.map((context) => ({ ...context })),
        expression: state.expression
            ? { ...state.expression, lexical: { ...state.expression.lexical }, variableScopes: state.expression.variableScopes.map((names) => new Set(names)) }
            : null,
        structure: state.structure ? { ...state.structure } : null,
        lexical: { ...state.lexical },
    }
}

/**
 * 按对象或属性选择表达式语言; 未知或原始内容保持文本标签.
 * @param name 当前对象或属性的小写名称.
 * @param object 当前行是否为对象声明.
 * @param parent 可见的最近父对象.
 * @returns DAX, M 或原始文本语言; 分区源类型声明返回空值.
 */
function expressionLanguage(name: string, object: boolean, parent?: ObjectContext): ExpressionLanguage | null {
    if (object) {
        if (name === "partition" || name === "datasource" || name === "columnpermission" || name === "changedproperty") return null
        if (daxDefaults.has(name)) return "dax"
        if (name === "expression" || name === "namedexpression") return "m"
        return "raw"
    }
    if (mProperties.has(name)) return "m"
    if (daxProperties.has(name)) return "dax"
    if (name === "source") return parent?.type === "partition" ? parent.sourceLanguage : "raw"
    if (name === "expression") {
        if (parent?.type === "expression" || parent?.type === "namedexpression") return "m"
        if (parent?.type === "partition") return parent.sourceLanguage
        return "dax"
    }
    return "raw"
}

/**
 * 根据可见缩进准备当前行; 反引号结束和缩进回退均先释放内嵌词法状态.
 * @param stream 位于行首的输入流.
 * @param state 当前文档状态.
 * @returns 无返回值; 更新当前行的词法分发信息.
 */
function prepareLine(stream: StringStream, state: TmdlState): void {
    const line = stream.string
    const indent = stream.indentation()
    state.lineExpression = false
    state.closingFence = false
    state.structure = null
    state.lexical = createLexicalState()
    if (state.expression) {
        if (state.expression.fenced && /^\s*```\s*$/.test(line)) {
            state.expression = null
            state.closingFence = true
            return
        }
        if (state.expression.fenced || !line.trim() || indent >= state.expression.minimumIndent) {
            state.lineExpression = true
            return
        }
        state.expression = null
    }
    const head = /^(\s*)([\p{L}_][\p{L}\p{N}_]*)/u.exec(line)
    if (!head || line.slice(head[1].length).startsWith("///")) return
    const name = head[2].toLowerCase()
    const separator = line.slice(head[0].length).trimStart()[0]
    const object = objectTypes.has(name) && separator !== ":" && (separator !== "=" || unnamedDaxObjects.has(name))
    const operatorAt = findValueOperator(line, head[0].length)
    const colonProperty = line[operatorAt] === ":"
    const parent = state.contexts.findLast((context) => context.indent < indent)
    const language = operatorAt >= 0 && !colonProperty ? expressionLanguage(name, object, parent) : null
    if (object) {
        state.contexts = state.contexts.filter((context) => context.indent < indent)
        if (parent && indent > parent.indent) state.indentUnit = indent - parent.indent
        const partitionType =
            operatorAt >= 0
                ? line
                      .slice(operatorAt + 1)
                      .trim()
                      .toLowerCase()
                : undefined
        state.contexts.push({ indent, type: name, sourceLanguage: partitionType === "m" ? "m" : partitionType === "calculated" ? "dax" : "raw" })
    }
    state.structure = {
        headFrom: head[1].length,
        headTo: head[0].length,
        headToken: object || scriptCommands.has(name) || (name === "source" && parent?.type === "partition" && !colonProperty) ? "keyword" : "tmdlProperty",
        operatorAt,
        valueToken: colonProperty ? propertyValueToken(name) : "tmdlExpression",
        language,
        minimumIndent: indent + state.indentUnit * (object ? 2 : 1),
    }
}

/**
 * 查找名称之后区分文本属性和表达式的分隔符, 跳过引号内的冒号及等号.
 * @param line 当前行原文.
 * @param from 已消费的对象或属性名称末尾.
 * @returns 未被引号包裹的第一个冒号或等号位置, 未找到时返回 -1.
 */
function findValueOperator(line: string, from: number): number {
    let quote: string | null = null
    for (let index = from; index < line.length; index++) {
        const character = line[index]
        if (quote) {
            if (character === quote) {
                if (line[index + 1] === quote) index++
                else quote = null
            }
        } else if (character === "'" || character === '"') quote = character
        else if (character === "=" || character === ":") return index
    }
    return -1
}

/**
 * 分类 TMDL 对象, 属性及表达式, 容忍编辑中缺失引号或结束反引号.
 * @param stream 当前行的输入流.
 * @param state 当前文档的缩进和表达式状态.
 * @returns 标准词元标签, 空白和未识别字符返回空值.
 */
function tmdlToken(stream: StringStream, state: TmdlState): string | null {
    if (stream.sol()) prepareLine(stream, state)
    if (state.closingFence) {
        if (stream.eatSpace()) return null
        stream.skipToEnd()
        return "punctuation"
    }
    if (state.lineExpression && state.expression) {
        if (!state.expression.fenced && /^\s*```\s*$/.test(stream.string.slice(stream.pos))) {
            if (stream.eatSpace()) return null
            stream.skipToEnd()
            state.expression.fenced = true
            return "punctuation"
        }
        return embeddedToken(stream, state.expression)
    }
    if (stream.eatSpace()) return null
    const structure = state.structure
    if (structure && structure.operatorAt >= 0 && stream.pos > structure.operatorAt) {
        stream.skipToEnd()
        return structure.valueToken
    }
    if (stream.match("///") || stream.match("//")) {
        stream.skipToEnd()
        return "comment"
    }
    if (structure && stream.pos === structure.headFrom) {
        stream.pos = structure.headTo
        return structure.headToken
    }
    if (structure && stream.pos === structure.operatorAt) {
        stream.next()
        if (structure.language) {
            state.expression = {
                language: structure.language,
                minimumIndent: structure.minimumIndent,
                fenced: false,
                lexical: createLexicalState(),
                variableScopes: [new Set()],
                afterVar: false,
            }
            state.lineExpression = true
        }
        return "operator"
    }
    if (stream.eat("'")) {
        state.lexical.quote = "'"
        state.lexical.quoteToken = "name"
        return consumeQuoted(stream, state.lexical)
    }
    if (stream.eat('"')) {
        state.lexical.quote = '"'
        state.lexical.quoteToken = "string"
        return consumeQuoted(stream, state.lexical)
    }
    const word = stream.match(/^[\p{L}\p{N}_][\p{L}\p{N}\p{M}\p{Pc}\p{Cf}-]*/u)
    if (Array.isArray(word)) {
        const name = word[0].toLowerCase()
        if (structure?.headToken === "keyword" && /^\s*ref\s+$/i.test(stream.string.slice(0, stream.start)) && objectTypes.has(name)) return "keyword"
        return "name"
    }
    if (stream.match(/^[=:]/)) return "operator"
    if (stream.match(/^[.(),[\]{}]/)) return "punctuation"
    stream.next()
    return null
}

/** TMDL 流解析器显式复制嵌入状态, 便于编辑时进行安全的增量重解析. */
export const tmdlParser: StreamParser<TmdlState> = {
    name: "tmdl",
    startState: createTmdlState,
    copyState: copyTmdlState,
    token: tmdlToken,
    tokenTable: {
        ...themedTokenTable(tmdlThemeTag),
        tmdlProperty: [tmdlPropertyTag, tmdlThemeTag],
        tmdlPropertyValue: [tmdlPropertyValueTag, tmdlThemeTag],
        tmdlEnum: [tmdlEnumTag, tmdlThemeTag],
        tmdlExpression: [tmdlExpressionTag, tmdlThemeTag],
        variable: tmdlDaxVariableTag,
        unresolved: tmdlUnresolvedTag,
        control: tmdlControlTag,
        dax: daxThemeTag,
        m: powerQueryThemeTag,
    },
    languageData: { commentTokens: { line: "///" } },
}

/** 可供 CodeMirror 编辑器和静态代码预览共用的 TMDL 语言. */
export const tmdlLanguage = StreamLanguage.define(tmdlParser)

/**
 * 创建 TMDL 编辑语言支持.
 * @returns 纯本地的 CodeMirror 扩展, 不连接模型或格式化内容.
 */
export function tmdl(): LanguageSupport {
    return new LanguageSupport(tmdlLanguage)
}
