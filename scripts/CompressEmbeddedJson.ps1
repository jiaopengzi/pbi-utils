# FilePath    : pbi-utils\scripts\CompressEmbeddedJson.ps1
# Author      : jiaopengzi
# Blog        : https://jiaopengzi.com
# Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
# Description : 供 Infrastructure 编译时无损压缩只读 JSON 资源, 保留源文件全部字节.

<# .SYNOPSIS 在指定 MSBuild 中间目录生成 Brotli 文件. 输入或压缩失败直接抛错, 不交付部分文件. #>
param([Parameter(Mandatory)][string]$OutputDirectory)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$directory = [IO.Directory]::CreateDirectory($OutputDirectory)
foreach ($relative in @('../contracts/bridge.schema.json', '../src/PbiUtils.Infrastructure/Documentation/catalog.json')) {
    $path = Join-Path $PSScriptRoot $relative
    $target = Join-Path $directory.FullName ([IO.Path]::GetFileName($path) + '.br')
    $temporary = $target + '.' + [Guid]::NewGuid().ToString('N')
    try {
        $file = [IO.File]::Open($temporary, 'CreateNew', 'Write', 'None')
        try {
            $encoder = [IO.Compression.BrotliStream]::new($file, [IO.Compression.CompressionLevel]::SmallestSize)
            try { $encoder.Write([IO.File]::ReadAllBytes($path)) }
            finally { $encoder.Dispose() }
        } finally { $file.Dispose() }
        [IO.File]::Move($temporary, $target, $true)
    } finally {
        if ([IO.File]::Exists($temporary)) { [IO.File]::Delete($temporary) }
    }
}
