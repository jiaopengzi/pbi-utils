/**
 * FilePath    : pbi-utils\web\tests\tooling\ci-parallelism.test.ts
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 从实际 Vite 配置核对 CI 和本机测试并发上限与 CI 构建约束.
 */

import { spawnSync } from "node:child_process"
import { availableParallelism } from "node:os"
import { expect, it } from "vitest"

const scenarios = [
    { ci: undefined, github: undefined, serial: false },
    { ci: "", github: "  ", serial: false },
    { ci: "  FaLse ", github: "0", serial: false },
    { ci: "0", github: "FALSE", serial: false },
    { ci: "true", github: undefined, serial: true },
    { ci: "false", github: "true", serial: true },
    { ci: "1", github: "0", serial: true },
    { ci: undefined, github: " runner ", serial: true },
]

// 由同一独立 Node 进程逐项读取真实配置, 保持文件 URL 语义, 不修改测试进程使用的 CI 标记.
const probe = `
    import configure from "./vite.config.ts"
    const results = []
    for (const { ci, github } of JSON.parse(process.argv[1])) {
        if (ci === undefined) delete process.env.CI
        else process.env.CI = ci
        if (github === undefined) delete process.env.GITHUB_ACTIONS
        else process.env.GITHUB_ACTIONS = github
        const { test } = configure({ command: "serve", mode: "test" })
        const { css } = configure({ command: "build", mode: "production" })
        const { pool, maxWorkers, fileParallelism, maxConcurrency, bail } = test
        results.push({ pool, maxWorkers, fileParallelism, maxConcurrency, bail, preprocessorMaxWorkers: css.preprocessorMaxWorkers })
    }
    console.log(JSON.stringify(results))
`

it("CI 或 GITHUB_ACTIONS 有效时仅并行测试文件, 保留首错停止和串行样式预处理", () => {
    const result = spawnSync(process.execPath, ["--input-type=module", "-e", probe, JSON.stringify(scenarios)], {
        encoding: "utf8",
        windowsHide: true,
        timeout: 10000,
    })
    if (result.error) throw result.error
    expect(result.status, result.stderr).toBe(0)
    const results: unknown[] = JSON.parse(result.stdout)
    expect(results).toHaveLength(scenarios.length)
    for (const [index, { ci, github, serial }] of scenarios.entries()) {
        expect(results[index], `CI=${ci}, GITHUB_ACTIONS=${github}`).toEqual(
            serial
                ? { pool: "vmThreads", maxWorkers: Math.min(3, availableParallelism()), maxConcurrency: 1, bail: 1, preprocessorMaxWorkers: 0 }
                : { pool: "vmThreads", maxWorkers: availableParallelism() >= 24 ? 6 : Math.min(4, availableParallelism()) },
        )
    }
})

/** 使用真实格式检查入口检查给定文件, 返回输出与退出状态, 不修改宿主的 CI 环境. */
function checkFormat(file: string) {
    return spawnSync(process.execPath, ["scripts/check-oxc.ts", "oxfmt", "--check", file], {
        encoding: "utf8",
        windowsHide: true,
        timeout: 10000,
        env: { ...process.env, CI: "false", GITHUB_ACTIONS: "true" },
    })
}

it("CI 下的格式检查仅用一个线程, 并传回工具的失败状态", () => {
    const passed = checkFormat("scripts/ci.ts")
    expect(passed.status, passed.stderr).toBe(0)
    expect(passed.stdout).toMatch(/using 1 threads?\b/)
    const missing = checkFormat("scripts/does-not-exist-for-ci-test.ts")
    expect(missing.status, missing.stderr).toBe(2)
})
