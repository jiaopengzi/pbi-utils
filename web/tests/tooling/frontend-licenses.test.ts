/**
 * FilePath    : pbi-utils\web\tests\tooling\frontend-licenses.test.ts
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 用真实 Vite 构建核对前端产物的第三方归属和内容哈希.
 */
import { expect, it } from "vitest"
import { spawnSync } from "node:child_process"
import { createHash } from "node:crypto"
import { mkdirSync, mkdtempSync, readFileSync, readdirSync, realpathSync, rmSync, writeFileSync } from "node:fs"
import { createRequire } from "node:module"
import { tmpdir } from "node:os"
import path from "node:path"
import { fileURLToPath, pathToFileURL } from "node:url"

/** 核验夹具是本轮创建的临时根直接子目录, 身份变化时停止删除. */
function removeFixture(root: string, temp: string): void {
    const owned = realpathSync(root)
    if (path.dirname(owned).toLowerCase() !== temp.toLowerCase() || !path.basename(owned).startsWith("pbi-frontend-licenses-"))
        throw new Error("前端许可夹具清理身份越界")
    rmSync(owned, { recursive: true })
}

it("仅记录本轮有产物贡献的包、预加载代码与实际写出的文件哈希", () => {
    const web = path.resolve(path.dirname(fileURLToPath(import.meta.url)), "../..")
    const temp = realpathSync(tmpdir())
    const root = mkdtempSync(path.join(temp, "pbi-frontend-licenses-"))
    const out = path.join(root, "out")
    const config = path.join(root, "vite.config.mts")
    try {
        const sass = createRequire(import.meta.url).resolve("sass-embedded")
        for (const [name, files] of Object.entries({
            retained: { "index.js": 'export default "retained-marker"' },
            erased: { "index.js": 'export const unused = "erased-marker"' },
            "only-style": { "theme.css": ".only-style { color: red }" },
            "nested-style": { "theme.css": ".nested-style { color: green }" },
            "sass-style": { "theme.scss": ".sass-style { color: blue }" },
            "only-asset": { "icon.svg": '<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 1 1"><path d="M0 0h1v1H0z"/></svg>' },
            "sass-embedded": { "index.js": `export { initAsyncCompiler } from ${JSON.stringify(pathToFileURL(sass).href)}` },
        })) {
            const directory = path.join(root, "node_modules", name)
            mkdirSync(directory, { recursive: true })
            writeFileSync(path.join(directory, "package.json"), JSON.stringify({ name, version: "1.2.3", type: "module", main: "index.js" }))
            for (const [file, code] of Object.entries(files)) writeFileSync(path.join(directory, file), code)
        }
        writeFileSync(path.join(root, "index.html"), '<script type="module" src="/entry.js"></script>')
        writeFileSync(
            path.join(root, "entry.js"),
            `import label from "retained"
import { unused } from "erased"
import "only-style/theme.css"
import "./local.css"
import "./local.scss"
import icon from "only-asset/icon.svg?no-inline"
globalThis.fixture = [label, icon]`,
        )
        writeFileSync(path.join(root, "local.css"), '@import "nested-style/theme.css";')
        writeFileSync(path.join(root, "local.scss"), '@use "sass-style/theme.scss";')
        writeFileSync(
            config,
            `import factory from ${JSON.stringify(pathToFileURL(path.join(web, "vite.config.ts")).href)}
export default env => {
    const config = factory(env)
    return { ...config, root: ${JSON.stringify(root)}, publicDir: false,
        css: { ...config.css, preprocessorOptions: { scss: { api: 'modern-compiler' } } },
        build: { ...config.build, outDir: ${JSON.stringify(out)}, emptyOutDir: true, sourcemap: true,
            rolldownOptions: { ...config.build.rolldownOptions, output: { ...config.build.rolldownOptions.output,
                codeSplitting: { groups: [{ name: 'isolated-style', test: /only-style/, priority: 100 }, ...config.build.rolldownOptions.output.codeSplitting.groups] } } } } }
}`,
        )
        const build = spawnSync(process.execPath, [path.join(web, "node_modules/vite/bin/vite.js"), "build", "--config", config], {
            cwd: root,
            encoding: "utf8",
            timeout: 30000,
            windowsHide: true,
            env: { ...process.env, NODE_ENV: "production" },
        })
        if (build.error) throw build.error
        expect(build.status, build.stdout + build.stderr).toBe(0)
        const report = JSON.parse(readFileSync(path.join(out, "frontend-licenses.json"), "utf8")) as {
            schemaVersion: number
            packages: { name: string; version: string }[]
            assets: { path: string; sha256: string }[]
        }
        expect(report.schemaVersion).toBe(1)
        expect(report.packages.filter(({ version }) => version === "1.2.3")).toEqual(
            ["nested-style", "only-asset", "only-style", "retained", "sass-style"].map((name) => ({ name, version: "1.2.3" })),
        )
        const vite = JSON.parse(readFileSync(path.join(web, "node_modules/vite/package.json"), "utf8")) as { version: string }
        expect(report.packages).toContainEqual({ name: "vite", version: vite.version })
        const files = readdirSync(out, { recursive: true, withFileTypes: true })
            .filter((entry) => entry.isFile() && entry.name !== "frontend-licenses.json")
            .map((entry) => path.relative(out, path.join(entry.parentPath, entry.name)).replaceAll("\\", "/"))
            .toSorted()
        expect(files.some((file) => file.endsWith(".js.map"))).toBe(true)
        expect(files.some((file) => file.includes("isolated-style") && file.endsWith(".css"))).toBe(true)
        expect(files.some((file) => file.includes("isolated-style") && file.endsWith(".js"))).toBe(false)
        expect(report.assets).toEqual(
            files.map((file) => ({
                path: file,
                sha256: createHash("sha256")
                    .update(readFileSync(path.join(out, file)))
                    .digest("hex"),
            })),
        )
    } finally {
        removeFixture(root, temp)
    }
})
