/**
 * FilePath    : pbi-utils\scripts\PackBrandIcon.mjs
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 将品牌 ICO 中较大的 32 位 DIB 帧无损封装为 PNG, 不改变尺寸、像素或帧顺序.
 */
import { readFileSync, writeFileSync } from "node:fs"
import { crc32, deflateSync } from "node:zlib"

/** 将四字符块名和二进制正文封装成带长度和 CRC 的 PNG 块. */
function chunk(type, bytes) {
    const result = Buffer.alloc(bytes.length + 12)
    result.writeUInt32BE(bytes.length)
    result.write(type, 4)
    bytes.copy(result, 8)
    result.writeUInt32BE(crc32(result.subarray(4, -4)), bytes.length + 8)
    return result
}

/** 将已核验的方形 DIB 从底向上的 BGRA 转为顶向下的 RGBA, 每行使用无滤波 PNG 编码. */
function png(frame, size) {
    const header = Buffer.alloc(13)
    header.writeUInt32BE(size)
    header.writeUInt32BE(size, 4)
    header[8] = 8
    header[9] = 6
    const lines = Buffer.alloc(size * (4 * size + 1))
    for (let y = 0; y < size; y++) {
        for (let x = 0; x < size; x++) {
            const src = 40 + ((size - 1 - y) * size + x) * 4
            const dst = y * (4 * size + 1) + 1 + x * 4
            lines[dst] = frame[src + 2]
            lines[dst + 1] = frame[src + 1]
            lines[dst + 2] = frame[src]
            lines[dst + 3] = frame[src + 3]
        }
    }
    return Buffer.concat([
        Buffer.from("89504e470d0a1a0a", "hex"),
        chunk("IHDR", header),
        chunk("IDAT", deflateSync(lines, { level: 9 })),
        chunk("IEND", Buffer.alloc(0)),
    ])
}

/** 只接受品牌导出命令生成的七帧无压缩 ICO, 不支持的格式或截断输入在写文件前失败. */
function pack(source) {
    const sizes = [16, 24, 32, 48, 64, 128, 256]
    if (source.readUInt32LE() !== 65536 || source.readUInt16LE(4) !== sizes.length) throw new Error("需要七帧品牌 ICO")
    const header = Buffer.from(source.subarray(0, 6 + 16 * sizes.length))
    const frames = [header]
    let offset = header.length
    for (const [index, size] of sizes.entries()) {
        const entry = 6 + index * 16
        const start = source.readUInt32LE(entry + 12)
        const frame = source.subarray(start, start + source.readUInt32LE(entry + 8))
        if (
            (source[entry] || 256) !== size || (source[entry + 1] || 256) !== size ||
            frame.length !== 40 + size * (size * 4 + Math.ceil(size / 32) * 4) ||
            frame.readUInt32LE() !== 40 || frame.readUInt32LE(4) !== size || frame.readUInt32LE(8) !== size * 2 ||
            frame.readUInt16LE(14) !== 32 || frame.readUInt32LE(16) !== 0
        ) throw new Error(`第 ${index + 1} 帧不是预期的 ${size}px 32 位 DIB`)
        const bytes = size >= 48 ? png(frame, size) : frame
        header.writeUInt32LE(bytes.length, entry + 8)
        header.writeUInt32LE(offset, entry + 12)
        frames.push(bytes)
        offset += bytes.length
    }
    return Buffer.concat(frames)
}

const [input, output] = process.argv.slice(2)
if (!input || !output) throw new Error("用法: node scripts/PackBrandIcon.mjs <原始 ICO> <目标 ICO>")
writeFileSync(output, pack(readFileSync(input)))
