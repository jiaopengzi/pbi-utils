#!/usr/bin/env bash
# FilePath    : pbi-utils\.github\scripts\gitee-release-retention.sh
# Author      : jiaopengzi
# Blog        : https://jiaopengzi.com
# Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
# Description : 仅由 publish-gitee-release.sh 加载, 分页核对 Gitee 发行版并清理旧 v2 安装 ZIP.

# 读取固定 API 相对路径的全部页到 JSON 数组文件. 拒绝截断、重复 ID 和异常响应, 不在分页期间修改远端.
read_list() {
  local path="$1" output="$2" page count
  : > "$state/pages.jsonl"
  for ((page = 1; page <= 20; page++)); do
    request GET "$path?per_page=100&page=$page" "$state/page.json"
    [[ "$status" == 200 ]] || reject_response 'list lookup failed'
    jq -es 'length == 1 and (.[0] | type == "array" and length <= 100)' "$state/page.json" >/dev/null 2>&1 \
      || reject_response 'expected one page of at most 100 entries'
    count="$(jq 'length' "$state/page.json")"
    jq -c '.[]' "$state/page.json" >> "$state/pages.jsonl"
    if (( count < 100 )); then
      jq -s '.' "$state/pages.jsonl" > "$output"
      jq -e 'all(.[]; .id | type == "number" and floor == . and . > 0 and . < 9007199254740992)
        and (unique_by(.id) | length) == length' "$output" >/dev/null 2>&1 \
        || reject_response 'list contains invalid or duplicate IDs'
      return
    fi
  done
  reject_response 'pagination limit exceeded'
}

# 将合法标签按数字版本、正式版 > rc > beta > alpha、数字轮次生成固定宽度的可比较键.
# 输入非法或超出 ReleaseAutomation 的范围时返回非零, 不让外部任意字符串进入算术求值.
release_key() {
  [[ "$1" =~ $current_tag ]] || return 1
  local major="${BASH_REMATCH[1]}" minor="${BASH_REMATCH[2]}" patch="${BASH_REMATCH[3]}"
  local stage revision="${BASH_REMATCH[6]:-0}"
  case "${BASH_REMATCH[5]}" in
    '') stage=4 ;;
    rc) stage=3 ;;
    beta) stage=2 ;;
    alpha) stage=1 ;;
  esac
  (( ${#major} <= 5 && ${#minor} <= 5 && ${#patch} <= 5 && ${#revision} <= 10 )) || return 1
  (( major <= 65534 && minor <= 65534 && patch <= 65534 && revision <= 2147483647 )) || return 1
  printf '%05d%05d%05d%d%010d' "$major" "$minor" "$patch" "$stage" "$revision"
}

# 准备时跳过迟到的旧标签, 上传前与最终核验时要求当前标签和 ID 仍唯一且没有更高版本.
# 历史清理候选只收集更低 v2 发行版, 不接触 v1、草稿、源码或其他命名的附件.
inspect_releases() {
  local current key id tag candidate
  current="$(release_key "$RELEASE_TAG")" || reject_input 'release version is out of range'
  read_list '/releases' "$state/releases.json"
  jq -e 'all(.[]; (.tag_name | type == "string") and (.draft == null or (.draft | type == "boolean")))
    and (unique_by(.tag_name) | length) == length' "$state/releases.json" >/dev/null \
    || reject_response 'invalid or duplicate release tags'
  if [[ "$phase" != prepare ]]; then
    jq -e --arg tag "$RELEASE_TAG" --argjson id "$PREPARED_RELEASE_ID" \
      'any(.[]; .tag_name == $tag and .id == $id and .draft != true)' "$state/releases.json" >/dev/null \
      || reject_response 'verified release missing from release list'
  fi

  # 列表通常包含源码及附件摘要. 有同名候选或缺少摘要时, 再以独立附件列表确认 ID 和 URL.
  jq -r '.[] | select(.draft != true) | .tag_name as $tag |
    [.id, $tag, ((.assets == null) or any(.assets[]; .name == ("pbi-utils-" + $tag + "-win-x64-with-dotnet.zip")
      or .name == ("pbi-utils-" + $tag + "-win-x64-without-dotnet.zip")))] | @tsv' \
    "$state/releases.json" > "$state/tags"
  : > "$state/older"
  while IFS=$'\t' read -r id tag candidate; do
    key="$(release_key "$tag")" || continue
    if [[ "$key" > "$current" ]]; then
      [[ "$phase" == prepare ]] || reject_response 'newer release found after preparation'
      printf 'skip=true\n' >> "$GITHUB_OUTPUT"
      echo "Skipping Gitee upload for $RELEASE_TAG; newer release $tag exists."
      exit 0
    fi
    if [[ "$key" < "$current" && "$tag" == v2.* && "$candidate" == true ]]; then
      printf '%s\t%s\n' "$id" "$tag" >> "$state/older"
    fi
  done < "$state/tags"
}

# 仅在两份公开下载、发布说明和发布状态都通过核验后调用. 先核对所有候选再逐个删除,
# 只提交已验证的发行版和附件数字 ID, 写请求不重试, 回读失败时由下次任务重新核验剩余项.
prune_old_installers() {
  local id tag asset name
  inspect_releases
  : > "$state/deletions"
  while IFS=$'\t' read -r id tag; do
    [[ "$id" != "$PREPARED_RELEASE_ID" && "$tag" == v2.* && "$tag" != "$RELEASE_TAG" ]] \
      || reject_response 'unsafe release selected for cleanup'
    read_list "/releases/$id/attach_files" "$state/history.json"
    jq -r --arg tag "$tag" --arg id "$id" --arg root "$download_root" '
      .[] | select(.name == ("pbi-utils-" + $tag + "-win-x64-without-dotnet.zip") or
                   .name == ("pbi-utils-" + $tag + "-win-x64-with-dotnet.zip")) |
      if .browser_download_url != ($root + "/" + $tag + "/" + .name) then error("URL mismatch")
      else [$id, .id, .name] | @tsv end' "$state/history.json" >> "$state/deletions" \
        || reject_response 'old installer does not match its release URL'
  done < "$state/older"
  while IFS=$'\t' read -r id asset name; do
    request DELETE "/releases/$id/attach_files/$asset" "$state/deleted.json"
    [[ "$status" == 204 || "$status" == 200 ]] || reject_response 'old installer deletion failed'
    read_list "/releases/$id/attach_files" "$state/remaining.json"
    jq -e --argjson asset "$asset" --arg name "$name" 'all(.[]; .id != $asset and .name != $name)' \
      "$state/remaining.json" >/dev/null || reject_response 'old installer still exists after deletion'
    echo "Removed older Gitee installer: $name"
  done < "$state/deletions"
}
