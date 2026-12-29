/**
 * FilePath    : pbi-utils\web\scripts\check-oxc.ts
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 运行指定的 Oxc 检查, 仅 CI 限制为单线程, 保留工具输出与失败退出码.
 */

import { spawnSync } from "node:child_process"
import { readFileSync } from "node:fs"
import { fileURLToPath } from "node:url"
import { isCiEnvironment } from "./ci.ts"

const [tool, ...args] = process.argv.slice(2)
if (tool !== "oxfmt" && tool !== "oxlint") throw new Error("检查工具必须是 oxfmt 或 oxlint")

// 使用已安装依赖声明的 Node 入口, 避免 Windows 的 .cmd 与其他平台 shell 对参数的不同解析.
const manifest = new URL(import.meta.resolve(`${tool}/package.json`))
const { bin } = JSON.parse(readFileSync(manifest, "utf8"))
const entry = fileURLToPath(new URL(bin[tool], manifest))
if (isCiEnvironment()) args.unshift("--threads=1")
const result = spawnSync(process.execPath, [entry, ...args], { stdio: "inherit", windowsHide: true })
if (result.error) throw result.error
process.exitCode = result.status ?? 1
