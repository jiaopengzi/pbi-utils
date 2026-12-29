#!/usr/bin/env bash
# FilePath    : pbi-utils\.github\scripts\publish-github-release.sh
# Author      : jiaopengzi
# Blog        : https://jiaopengzi.com
# Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
# Description : 逐个发布并核验 GitHub 双安装包, 补齐缺项且保留所有历史版本.

# 工作流已核验标签、发布说明和两个 ZIP. 只操作本次标签, 身份冲突或公开下载不符时非零退出.
set -euo pipefail

# 仅接收固定的本地错误原因, 避免回显凭据和远端响应.
fail() { echo "::error::GitHub release rejected: $1." >&2; exit 1; }

tag_pattern='^v(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)(-(alpha|beta|rc)[1-9][0-9]*)?$'
[[ "${RELEASE_TAG:-}" =~ $tag_pattern ]] || fail 'invalid tag'
preview=false
if [[ "$RELEASE_TAG" == *-* ]]; then preview=true; fi
[[ "${PRERELEASE:-}" == "$preview" ]] || fail 'unexpected prerelease flag'
[[ "${GITHUB_REPOSITORY:-}" =~ ^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$ && -n "${GH_TOKEN:-}" ]] || fail 'invalid repository or missing token'
[[ -s release-notes.md ]] || fail 'missing release notes'

api="repos/$GITHUB_REPOSITORY/releases/tags/$RELEASE_TAG"
base_url="https://github.com/$GITHUB_REPOSITORY/releases/download/$RELEASE_TAG"
archives=("pbi-utils-$RELEASE_TAG-win-x64-without-dotnet.zip" "pbi-utils-$RELEASE_TAG-win-x64-with-dotnet.zip")
for name in "${archives[@]}"; do
  path="release-zip/$name"
  [[ -f "$path" && -s "$path" && ! -L "$path" ]] || fail 'missing installer ZIP'
  size="$(stat --format=%s "$path")"
  (( size > 0 && size <= 100000000 )) || fail 'invalid installer ZIP size'
done

state="$(mktemp -d "$RUNNER_TEMP/pbi-utils-github-release.XXXXXX")"
trap 'rm -rf -- "$state"' EXIT
metadata="$state/release.json"
release_id=''

# 读取当前响应中的发布身份, 记录初次 id 并拒绝后续替换. 附件可缺失, 不允许重名或额外附件.
validate_release() {
  jq -se --arg tag "$RELEASE_TAG" --argjson preview "$PRERELEASE" --arg id "$release_id" \
    --arg light "${archives[0]}" --arg full "${archives[1]}" '
    length == 1 and (.[0] |
      (.id | type == "number" and . > 0 and . == floor) and ($id == "" or (.id | tostring) == $id) and
      .tag_name == $tag and .name == $tag and .draft == false and .prerelease == $preview and
      (.assets | type == "array" and all(.[]; .name == $light or .name == $full) and
        (length == (unique_by(.name) | length))))' "$metadata" >/dev/null || fail 'unexpected release identity or assets'
  release_id="$(jq -j '.id' "$metadata")"
}

# 参数为精确 ZIP 名. 核对附件身份、长度和同源地址后, 无令牌公开下载并逐字节比较, 任一不符即停止.
verify_asset() {
  local name="$1" url="$base_url/$1" path="release-zip/$1" size
  size="$(stat --format=%s "$path")"
  jq -ce --arg name "$name" --arg url "$url" --argjson size "$size" \
    '.assets[] | select(.name == $name and .size == $size and .browser_download_url == $url and
      (.id | type == "number" and . > 0 and . == floor)) | {id,name,size,browser_download_url}' \
    "$metadata" >> "$state/assets.jsonl" || fail 'unexpected asset identity, size or public URL'
  curl --fail --silent --show-error --location --proto '=https' --proto-redir '=https' \
    --connect-timeout 15 --max-time 300 --max-filesize "$size" "$url" -o "$state/$name"
  cmp "$path" "$state/$name" || fail 'public ZIP differs from the verified installer ZIP'
  sha256sum "$state/$name"
}

# 对比本次逐个核验的附件与当前响应, 拒绝补传或编辑说明期间已有附件被删除或替换.
validate_verified_assets() {
  jq -e --slurpfile verified "$state/assets.jsonl" \
    '($verified | length == 2 and (unique_by(.id) | length) == 2) and
      (.assets | sort_by(.name) | map({id,name,size,browser_download_url})) == ($verified | sort_by(.name))' \
    "$metadata" >/dev/null || fail 'verified assets changed during publication'
}

# 每次 gh 调用仅提交一个文件. 仅明确的 404 允许首次创建, 首包缺失或失败时不继续补传.
created=false
if ! gh api "$api" > "$metadata" 2> "$state/lookup-error"; then
  grep -q '(HTTP 404)$' "$state/lookup-error" || fail 'release lookup failed'
  flags=()
  if [[ "$PRERELEASE" == true ]]; then flags+=(--prerelease --latest=false); fi
  gh release create "$RELEASE_TAG" "release-zip/${archives[0]}" --verify-tag --repo "$GITHUB_REPOSITORY" \
    --title "$RELEASE_TAG" --notes-file release-notes.md "${flags[@]}"
  created=true
  gh api "$api" > "$metadata"
fi
validate_release

# 先核验所有已有附件, 再逐个补传. 任何命令或回读失败即停止, 下次重跑只补缺失文件.
missing=()
for name in "${archives[@]}"; do
  present="$(jq -j --arg name "$name" 'any(.assets[]; .name == $name)' "$metadata")"
  if [[ "$present" == true ]]; then
    verify_asset "$name"
  elif [[ "$created" == true && "$name" == "${archives[0]}" ]]; then
    fail 'missing initial installer ZIP'
  else
    missing+=("$name")
  fi
done
for name in "${missing[@]}"; do
  gh release upload "$RELEASE_TAG" "release-zip/$name" --repo "$GITHUB_REPOSITORY"
  gh api "$api" > "$metadata"
  validate_release
  verify_asset "$name"
done

# 公开下载可能持续数分钟. 即使无需编辑说明, 也核对下载期间发行版与附件没有被替换.
validate_verified_assets
notes_match="$(jq -j --rawfile notes release-notes.md '.body == $notes' "$metadata")"
if [[ "$notes_match" == false ]]; then
  gh release edit "$RELEASE_TAG" --notes-file release-notes.md --repo "$GITHUB_REPOSITORY"
fi
gh api "$api" > "$metadata"
validate_release
validate_verified_assets
jq -e --rawfile notes release-notes.md '.body == $notes' "$metadata" >/dev/null || fail 'release notes changed during finalization'
echo "Verified GitHub release: https://github.com/$GITHUB_REPOSITORY/releases/tag/$RELEASE_TAG"
