#!/usr/bin/env bash
# FilePath    : pbi-utils\.github\scripts\publish-gitee-release.sh
# Author      : jiaopengzi
# Blog        : https://jiaopengzi.com
# Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
# Description : 准备或复用 Gitee 双包发行版, 核验公开下载及专属说明并清理旧版 v2 安装 ZIP.

# prepare 输出待上传文件名数组, check-upload 只读复核矩阵项, verify 统一验收和清理.
# 三阶段共用 RELEASE_TAG、PRERELEASE、RELEASE_COMMIT、GITEE_TOKEN、GITHUB_OUTPUT 及已核验的双包和说明.
# 后两阶段绑定 PREPARED_RELEASE_ID, 矩阵项还需 UPLOAD_ARCHIVE. 写入失败不自动重试.
set -euo pipefail

# 参数为固定输入错误原因; 不回显凭据或任意输入值, 以退出码 2 在请求前明确失败.
reject_input() { echo "::error::Gitee release input rejected: $1."; exit 2; }
[[ "$#" == 1 ]] || reject_input 'exactly one phase is required'
phase="$1"
[[ "$phase" == prepare || "$phase" == check-upload || "$phase" == verify ]] || reject_input 'unknown release phase'
# CI 已核验完整发布规范, 附件使用完整标签.
current_tag='^v(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)(-(alpha|beta|rc)([1-9][0-9]*))?$'
[[ "${RELEASE_TAG:-}" =~ $current_tag ]] || reject_input 'release tag is invalid'
preview=false
if [[ "$RELEASE_TAG" == *-* ]]; then preview=true; fi
[[ "${PRERELEASE:-}" == "$preview" ]] || reject_input 'prerelease does not match tag'
[[ "${RELEASE_COMMIT:-}" =~ ^[0-9a-f]{40}$ ]] || reject_input 'release commit must be a resolved commit SHA'
[[ -n "${GITEE_TOKEN:-}" ]] || reject_input 'Gitee token is missing'
[[ -n "${GITHUB_OUTPUT:-}" && -f "$GITHUB_OUTPUT" && -w "$GITHUB_OUTPUT" && ! -L "$GITHUB_OUTPUT" ]] || reject_input 'GitHub output must be an existing writable regular file'
if [[ "$phase" != prepare ]]; then
  [[ "${PREPARED_RELEASE_ID:-}" =~ ^[1-9][0-9]*$ ]] || reject_input 'prepared release id is required'
fi
api='https://gitee.com/api/v5/repos/jiaopengzi/pbi-utils'
download_root='https://gitee.com/jiaopengzi/pbi-utils/releases/download'
archives=("pbi-utils-$RELEASE_TAG-win-x64-without-dotnet.zip" "pbi-utils-$RELEASE_TAG-win-x64-with-dotnet.zip")
if [[ "$phase" == check-upload ]]; then
  [[ "${UPLOAD_ARCHIVE:-}" == "${archives[0]}" || "${UPLOAD_ARCHIVE:-}" == "${archives[1]}" ]] \
    || reject_input 'matrix archive does not match this release'
fi
for name in "${archives[@]}"; do
  archive="release-zip/$name"
  [[ -f "$archive" && -s "$archive" && ! -L "$archive" ]] || reject_input 'verified archive file is missing or empty'
  (( $(stat --format=%s "$archive") <= 100000000 )) || reject_input 'ZIP exceeds the Gitee 100M attachment limit'
done
[[ -s release-notes.md ]] || reject_input 'release notes file is missing or empty'
state="$(mktemp -d "$RUNNER_TEMP/pbi-utils-gitee-release.XXXXXX")"
trap 'code=$?; if (( code != 0 )); then echo "::error::Gitee synchronization failed (method=${request_method:-unavailable}, path=${request_path:-unavailable}, HTTP ${status:-unavailable}); inspect remote state before rerunning only the failed job."; fi; rm -rf -- "$state"; exit "$code"' EXIT

# 每次都从已核验的共享说明生成 Gitee 正文, 保留原文和两份 EXE 的 SHA256.
# 不修改 GitHub 使用的文件, 也不从远端旧正文追加, 确保重复发布只出现一次容量说明.
gitee_notes="$state/gitee-notes.md"
cat release-notes.md > "$gitee_notes"
printf '\n%s\n' '受存储容量限制，Gitee 仅保留 v2 最新版的安装包 ZIP。v1 发行版及其附件不受影响。历史版本的安装包可从 [GitHub Releases](https://github.com/jiaopengzi/pbi-utils/releases) 下载。' >> "$gitee_notes"

# 参数为固定的响应分类原因, 只输出当前方法、路径和状态, 不输出令牌或远端正文; 总是明确失败.
reject_response() {
  echo "::error::Gitee response rejected (method=$request_method, path=$request_path, HTTP $status): $1."
  exit 1
}

# 向固定 Gitee API 发起一次请求, 参数为方法、相对路径、输出文件和可选 JSON 文件.
# 只读取 HTTP 状态, 不输出令牌或响应正文; GET 对暂时性网络/服务错误有界重试, 写请求不自动重试.
request() {
  local method="$1" path="$2" output="$3" payload="${4:-}"
  request_method="$method"
  request_path="$path"
  local args=(--silent --show-error --connect-timeout 15 --max-time 180 --request "$method"
    --header "Authorization: Bearer $GITEE_TOKEN" --output "$output" --write-out '%{http_code}')
  if [[ "$method" == GET ]]; then args+=(--retry 2 --retry-delay 3 --retry-max-time 240 --retry-connrefused); fi
  if [[ -n "$payload" ]]; then args+=(--header 'Content-Type: application/json' --data-binary "@$payload"); fi
  status="$(curl "${args[@]}" "$api$path")"
}

# shellcheck source=.github/scripts/gitee-release-retention.sh
source "$(dirname "$0")/gitee-release-retention.sh"

# 核对响应中发行版的精确标签、名称、正文类型和 ID. 复用时等两包都验明后再同步说明与预发布状态.
validate_release() {
  jq -es --arg tag "$RELEASE_TAG" 'length == 1 and (.[0] |
    (.id | type == "number" and . > 0 and floor == . and . < 9007199254740992) and
    .tag_name == $tag and .name == $tag and .draft != true and
    (.body | type == "string") and (.prerelease | type == "boolean"))' "$state/release.json" >/dev/null 2>&1 \
    || reject_response 'release identity or metadata is invalid'
  release_id="$(jq -r '.id' "$state/release.json")"
  [[ "$release_id" =~ ^[1-9][0-9]*$ ]] || reject_response 'invalid release id'
  if [[ "$phase" != prepare && "$release_id" != "$PREPARED_RELEASE_ID" ]]; then
    reject_response 'release id changed after preparation'
  fi
}

# 输入为精确 ZIP 文件名. 核对唯一同名附件、大小、同源下载地址和实际字节, 下载不携带 API 令牌.
verify_asset() {
  local name="$1" path="release-zip/$1" url="$download_root/$RELEASE_TAG/$1" bytes
  bytes="$(stat --format=%s "$path")"
  jq -e --arg name "$name" --arg url "$url" --argjson size "$bytes" \
    'any(.[]; .name == $name and .size == $size and .browser_download_url == $url)' \
    "$state/assets.json" >/dev/null || reject_response 'attachment name, size or URL does not match the release'
  request_method=GET
  request_path="$url"
  status="$(curl --fail --silent --show-error --location --proto '=https' --proto-redir '=https' \
    --connect-timeout 15 --max-time 900 --retry 2 --retry-delay 3 --retry-max-time 1200 --retry-connrefused \
    --max-filesize "$bytes" --output "$state/verified.zip" --write-out '%{http_code}' "$url")"
  [[ "$status" == 200 ]] || reject_response 'public attachment download failed'
  cmp --silent "$path" "$state/verified.zip" || reject_response 'public attachment differs from the verified archive'
}

# 比较当前发行版与本轮 Gitee 专属说明, 仅忽略末尾 LF. 有差异返回非零, 两包均核验后才可更新.
matches_notes() {
  jq -e --rawfile notes "$gitee_notes" '(.body | sub("\n+$"; "")) == ($notes | sub("\n+$"; ""))' \
    "$state/release.json" >/dev/null
}

# 上传前防止旧任务恢复已清理的附件, 复验时在任何写入前也要核对版本和 release id.
inspect_releases
request GET "/releases/tags/$RELEASE_TAG" "$state/release.json"
if [[ "$status" == 200 ]]; then
  # Gitee 对不存在的标签也会返回 HTTP 200 + literal null, 无效 JSON 不能按缺失处理.
  jq -es 'length == 1' "$state/release.json" >/dev/null 2>&1 || reject_response 'invalid release lookup'
  if jq -e '. == null' "$state/release.json" >/dev/null; then status=404; fi
fi
if [[ "$status" == 404 && "$phase" == prepare ]]; then
  jq -e --arg tag "$RELEASE_TAG" 'all(.[]; .tag_name != $tag)' "$state/releases.json" >/dev/null \
    || reject_response 'release list conflicts with lookup'
  # 正式版在附件核验前以预发布创建, 避免暴露一个缺包的正式发行版.
  jq -n --arg tag "$RELEASE_TAG" --arg commit "$RELEASE_COMMIT" --rawfile body "$gitee_notes" \
    '{tag_name:$tag,name:$tag,body:$body,target_commitish:$commit,prerelease:true}' > "$state/create.json"
  request POST '/releases' "$state/release.json" "$state/create.json"
  [[ "$status" == 200 || "$status" == 201 ]] || reject_response 'release creation failed'
elif [[ "$status" != 200 ]]; then
  reject_response 'release lookup failed'
fi
validate_release
read_list "/releases/$release_id/attach_files" "$state/assets.json"
jq -e --arg light "${archives[0]}" --arg full "${archives[1]}" \
  'all(.[]; .name == $light or .name == $full) and (unique_by(.name) | length) == length' \
  "$state/assets.json" >/dev/null || reject_response 'unexpected or duplicate release attachments'

# GitHub 可只重跑失败的矩阵项, 此时 prepare 的旧结果不能证明附件仍然缺失.
# 只核验自己的文件, 不等待另一个并发上传. 全部缺包判断通过后才输出, 查询出错不能按缺包处理.
if [[ "$phase" == check-upload ]]; then
  archives=("$UPLOAD_ARCHIVE")
fi
missing=()
for name in "${archives[@]}"; do
  exists="$(jq -r --arg name "$name" 'any(.[]; .name == $name)' "$state/assets.json")"
  if [[ "$exists" == true ]]; then
    verify_asset "$name"
  elif [[ "$phase" != verify && "$exists" == false ]]; then
    missing+=("$name")
  else
    reject_response 'one or both installer ZIPs are missing'
  fi
done
if [[ "$phase" == prepare ]]; then
  upload_archives="$(jq -cn --args '$ARGS.positional' "${missing[@]}")"
  printf 'release_id=%s\nupload_archives=%s\n' "$release_id" "$upload_archives" >> "$GITHUB_OUTPUT"
  echo "Prepared Gitee release: release_id=$release_id"
  exit 0
elif [[ "$phase" == check-upload ]]; then
  if (( ${#missing[@]} )); then upload=true; else upload=false; fi
  printf 'upload=%s\n' "$upload" >> "$GITHUB_OUTPUT"
  exit 0
fi

# Gitee PATCH 要求 tag/name/body. 正文已一致时保留原始行尾, 然后独立回读身份、说明及附件.
if ! matches_notes || ! jq -e --argjson preview "$PRERELEASE" '.prerelease == $preview' "$state/release.json" >/dev/null; then
  jq --argjson preview "$PRERELEASE" --rawfile notes "$gitee_notes" \
    '{tag_name,name,body:(if (.body | sub("\n+$"; "")) == ($notes | sub("\n+$"; "")) then .body else $notes end),
      prerelease:$preview}' "$state/release.json" > "$state/final.json"
  request PATCH "/releases/$release_id" "$state/final-response.json" "$state/final.json"
  [[ "$status" == 200 ]] || reject_response 'release finalization failed'
fi
request GET "/releases/tags/$RELEASE_TAG" "$state/release.json"
[[ "$status" == 200 ]] || reject_response 'final release read-back failed'
validate_release
matches_notes || reject_response 'final release notes do not match'
jq -e --argjson preview "$PRERELEASE" '.prerelease == $preview' "$state/release.json" >/dev/null \
  || reject_response 'final release prerelease flag does not match'
read_list "/releases/$release_id/attach_files" "$state/final-assets.json"
jq -e --slurpfile before "$state/assets.json" \
  'def identity: sort_by(.id) | map({id,name,size,browser_download_url}); identity == ($before[0] | identity)' \
  "$state/final-assets.json" >/dev/null || reject_response 'verified attachments changed before cleanup'
prune_old_installers
echo "Verified Gitee release: https://gitee.com/jiaopengzi/pbi-utils/releases/tag/$RELEASE_TAG"
