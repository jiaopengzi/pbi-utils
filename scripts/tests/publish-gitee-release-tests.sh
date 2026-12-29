#!/usr/bin/env bash
# FilePath    : pbi-utils\scripts\tests\publish-gitee-release-tests.sh
# Author      : jiaopengzi
# Blog        : https://jiaopengzi.com
# Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
# Description : 用隔离的 Gitee API 和公开下载替身验证双包发布、专属说明、迟到任务和旧附件清理.

set -euo pipefail
publisher="$PWD/.github/scripts/publish-gitee-release.sh"
[[ -f "$publisher" ]] || { echo 'Run this test from the repository root.' >&2; exit 1; }
root="$(mktemp -d "${TMPDIR:-/tmp}/pbi-utils-gitee-tests.XXXXXX")"
trap 'cd / && rm -rf -- "$root"' EXIT
cd "$root"
mkdir bin release-zip
tag=v2.10.0
light="pbi-utils-$tag-win-x64-without-dotnet.zip"
bundled="pbi-utils-$tag-win-x64-with-dotnet.zip"
printf 'light' > "release-zip/$light"
printf 'bundled' > "release-zip/$bundled"
printf '### Changed\n\n- 发布说明\n\n### Setup SHA256\n\n```text\n%064d\n```\n' 1 > release-notes.md
cp release-notes.md shared-notes.md
cp release-notes.md expected-gitee-notes.md
printf '\n%s\n' '受存储容量限制，Gitee 仅保留 v2 最新版的安装包 ZIP。v1 发行版及其附件不受影响。历史版本的安装包可从 [GitHub Releases](https://github.com/jiaopengzi/pbi-utils/releases) 下载。' >> expected-gitee-notes.md

# 替身仅处理本脚本约定的请求, 参数使用 curl 的选项, 写响应文件并输出 HTTP 状态码.
# 未识别的目标、写入重试和公开下载携带令牌均为测试自身失败, 即使产品预期失败也不能通过.
mock_curl() {
  local method=GET url='' output='' payload='' authorized=false retries=0 path status=200
  local api='https://gitee.com/api/v5/repos/jiaopengzi/pbi-utils'
  local public='https://gitee.com/jiaopengzi/pbi-utils/releases/download'
  while (( $# )); do
    case "$1" in
      --request|-X) method="$2"; shift ;;
      --output|-o) output="$2"; shift ;;
      --header|-H) if [[ "$2" == "Authorization: Bearer $GITEE_TOKEN" ]]; then authorized=true; fi; shift ;;
      --data-binary) payload="${2#@}"; shift ;;
      --retry) retries="$2"; shift ;;
      https://*) url="$1" ;;
    esac
    shift
  done
  [[ -n "$output" && ( "$method" == GET || "$retries" == 0 ) ]] || return 1
  if [[ "$url" == "$public/$RELEASE_TAG/"* ]]; then
    [[ "$method" == GET && "$authorized" == false ]] || return 1
    local name="${url##*/}"
    printf 'DOWNLOAD %s\n' "$name" >> requests
    cp "release-zip/$name" "$output"
    if [[ "$name" == "$CORRUPT" ]]; then printf 'X' | dd of="$output" conv=notrunc 2>/dev/null; fi
    printf '200'
    return
  fi
  [[ "$url" == "$api/"* && "$authorized" == true ]] || return 1
  path="${url#"$api"}"
  printf '%s %s\n' "$method" "$path" >> requests
  if [[ "$method $path" == "GET /releases/tags/$RELEASE_TAG" ]]; then
    jq --arg tag "$RELEASE_TAG" '[.[] | select(.tag_name == $tag)][0]' remote.json > "$output"
  elif [[ "$method $path" == 'POST /releases' ]]; then
    jq -e --arg commit "$RELEASE_COMMIT" '.prerelease == true and .target_commitish == $commit' "$payload" >/dev/null
    jq '. + {id: 201, assets: []}' "$payload" > "$output"
    jq --slurpfile item "$output" '. + $item' remote.json > next.json
    mv next.json remote.json
    status=201
  elif [[ "$method $path" == 'PATCH /releases/201' ]]; then
    if [[ "$FAULT" == patch ]]; then
      status=503
    else
      # 模拟服务端接受发布状态但遗漏新说明. 必须以随后独立回读的正文为准.
      jq --slurpfile update "$payload" --arg fault "$FAULT" '
        (.[] | select(.id == 201)) += ($update[0] | if $fault == "notes" then del(.body) else . end)' remote.json > next.json
      mv next.json remote.json
      jq '.[] | select(.id == 201)' remote.json > "$output"
    fi
  elif [[ "$method $path" =~ ^GET\ /releases\?per_page=100\&page=([1-9][0-9]*)$ ]]; then
    jq --argjson p "${BASH_REMATCH[1]}" '
      .[($p-1)*100:$p*100] | map(.assets |= map({name,browser_download_url}))' remote.json > "$output"
  elif [[ "$method $path" =~ ^GET\ /releases/([0-9]+)/attach_files\?per_page=100\&page=([1-9][0-9]*)$ ]]; then
    jq -e --argjson id "${BASH_REMATCH[1]}" --argjson p "${BASH_REMATCH[2]}" '
      .[] | select(.id == $id) | .assets[($p-1)*100:$p*100]' remote.json > "$output"
  elif [[ "$method $path" =~ ^DELETE\ /releases/([0-9]+)/attach_files/([0-9]+)$ ]]; then
    local release="${BASH_REMATCH[1]}" file="${BASH_REMATCH[2]}"
    status=204
    if [[ "$FAULT" == delete ]]; then
      status=503
    elif [[ "$FAULT" != unchanged ]]; then
      jq --argjson rid "$release" --argjson aid "$file" '
        (.[] | select(.id == $rid) | .assets) |= map(select(.id != $aid))' remote.json > next.json
      mv next.json remote.json
    fi
    : > "$output"
  else
    return 1
  fi
  printf '%s' "$status"
}

# 只把替身放在测试子进程的搜索路径首位, 清空所有真实令牌及用户级 shell 配置.
{
  printf '%s\n' '#!/usr/bin/env bash' 'set -euo pipefail' "trap 'if (( \$? )); then touch mock.failed; fi' EXIT"
  declare -f mock_curl
  printf '%s\n' 'mock_curl "$@"'
} > bin/curl
chmod +x bin/curl
# Git Bash 下原生 jq.exe 默认输出 CRLF. 为隔离子进程提供与 Ubuntu 运行器一致的 LF.
printf '%s\n' 'if [[ "$OSTYPE" == msys* || "$OSTYPE" == cygwin* ]]; then jq() { command jq -b "$@"; }; fi' > test-env.sh
export PATH="$root/bin:$PATH"
[[ "$(type -P curl)" == "$root/bin/curl" ]]

# 包的可见名称与下载字节独立, 列表顺序刻意混排. 非 v2 包、其他标签同款文件和说明附件均须保留.
jq -n --arg tag "$tag" --arg light "$light" --arg bundled "$bundled" --rawfile notes release-notes.md '
  def asset($id; $name; $size): {id:$id, name:$name, size:$size};
  def release($id; $tag; $assets):
    {id:$id, tag_name:$tag, name:$tag, prerelease:true, body:$notes,
     assets:($assets | map(. + {browser_download_url:("https://gitee.com/jiaopengzi/pbi-utils/releases/download/"+$tag+"/"+.name)}))};
  [release(101; "v1.0.0.1"; [asset(401; "pbi-utils-1.0.0.1-setup.exe"; 9), asset(402; "pbi-utils-1.0.0.1-portable.zip"; 5)]),
   release(102; "v2.9.0"; [asset(501; "pbi-utils-v2.9.0-win-x64-without-dotnet.zip"; 5),
                          asset(502; "pbi-utils-v2.9.0-win-x64-with-dotnet.zip"; 7),
                          asset(503; "pbi-utils-v2.9.1-win-x64-with-dotnet.zip"; 7), asset(504; "notes.pdf"; 1)]),
   release(103; "v2.10.0-rc10"; [asset(601; "pbi-utils-v2.10.0-rc10-win-x64-without-dotnet.zip"; 5)]),
   release(104; "v1.1.0"; [asset(701; "pbi-utils-v1.1.0-win-x64-with-dotnet.zip"; 7)]),
   release(201; $tag; [asset(802; $bundled; 7), asset(801; $light; 5)])]' > baseline.json

# 由阶段、预期状态及可选的故障、损坏文件名和矩阵文件名运行真实脚本. 入参错误必须在请求前被拒绝.
run_phase() {
  local phase="$1" expected="$2" result=success preview=false code=0
  if [[ "$tag" == *-* ]]; then preview=true; fi
  : > outputs
  : > requests
  env -i PATH="$PATH" BASH_ENV="$PWD/test-env.sh" GITEE_TOKEN=offline-test-token GITHUB_OUTPUT="$PWD/outputs" RUNNER_TEMP="$PWD" \
    RELEASE_TAG="$tag" RELEASE_COMMIT=0123456789abcdef0123456789abcdef01234567 PRERELEASE="$preview" \
    PREPARED_RELEASE_ID=201 FAULT="${3:-}" CORRUPT="${4:-}" UPLOAD_ARCHIVE="${5:-}" bash "$publisher" "$phase" > log 2>&1 || code=$?
  if (( code == 2 )); then result=rejected; elif (( code != 0 )); then result=failure; fi
  if [[ "$result" != "$expected" || -e mock.failed || ( "$result" == rejected && -s requests ) ||
        ( "$result" != rejected && ! -s requests ) ]] ||
    grep -q 'offline-test-token' log outputs || ! cmp --silent shared-notes.md release-notes.md; then
    cat log requests >&2
    echo "FAIL $phase, expected $expected, got $result" >&2
    exit 1
  fi
}

# 按实际矩阵输入核对缺包列表. 参数为本轮应上传的文件名, 无参数时不得启动上传任务.
expect_uploads() {
  grep -Fxq 'release_id=201' outputs
  sed -n 's/^upload_archives=//p' outputs | jq -e --args '. == $ARGS.positional' "$@" >/dev/null
  [[ "$(wc -l < outputs)" == 2 ]]
  if grep -q '^DELETE ' requests; then exit 1; fi
}

# 检查失败及迟到的发布请求没有任何远端写入, 发现写请求时列出请求链并失败.
expect_read_only() {
  if grep -Eq '^(POST|PATCH|DELETE) ' requests; then cat requests >&2; exit 1; fi
}

jq 'map(select(.id != 201))' baseline.json > remote.json
run_phase prepare success
expect_uploads "$light" "$bundled"
[[ "$(grep -Fxc 'POST /releases' requests)" == 1 ]]
jq -e --rawfile notes expected-gitee-notes.md 'any(.[]; .id == 201 and .body == $notes)' remote.json >/dev/null
for archive in "$light" "$bundled"; do
  run_phase check-upload success '' '' "$archive"
  grep -Fxq 'upload=true' outputs
  expect_read_only
done
for invalid in '' "../$light" "pbi-utils-v2.9.0-win-x64-with-dotnet.zip"; do
  run_phase check-upload rejected '' '' "$invalid"
  [[ ! -s outputs ]]
done
for missing in 801 802; do
  jq --argjson missing "$missing" '(.[] | select(.id == 201) | .assets) |= map(select(.id != $missing))' baseline.json > remote.json
  run_phase prepare success
  if [[ "$missing" == 801 ]]; then archive="$light"; else archive="$bundled"; fi
  expect_uploads "$archive"
  [[ "$(grep -c '^DOWNLOAD ' requests)" == 1 ]]
  run_phase check-upload success '' '' "$archive"
  grep -Fxq 'upload=true' outputs
  expect_read_only
  run_phase verify failure
  expect_read_only
done
cp baseline.json remote.json
run_phase prepare success
expect_uploads
expect_read_only
echo 'PASS Gitee prepare creates once and resumes each missing upload'

# 单独重跑超时的矩阵项时, 原上传可能已成功. 仅回读自己的 ZIP, 另一项可同时上传.
for archive in "$light" "$bundled"; do
  run_phase check-upload success '' '' "$archive"
  grep -Fxq 'upload=false' outputs
  [[ "$(grep -c '^DOWNLOAD ' requests)" == 1 ]]
  grep -Fxq "DOWNLOAD $archive" requests
  expect_read_only
  run_phase check-upload failure '' "$archive" "$archive"
  [[ ! -s outputs ]]
  expect_read_only
done
echo 'PASS Gitee matrix retries verify their own ZIP and reject inconsistent bytes'

for corrupt in "$light" "$bundled"; do
  for phase in prepare verify; do
    run_phase "$phase" failure '' "$corrupt"
    grep -Fxq "DOWNLOAD $corrupt" requests
    expect_read_only
  done
done
jq '(.[] | select(.id == 201) | .id) = 299' baseline.json > remote.json
run_phase check-upload failure '' '' "$light"
expect_read_only
run_phase verify failure
expect_read_only
cp baseline.json remote.json
for fault in patch notes; do
  run_phase verify failure "$fault"
  [[ "$(grep -c '^PATCH ' requests)" == 1 && "$(grep -c '^DELETE ' requests)" == 0 ]]
done
grep -q 'final release notes do not match' log
echo 'PASS Gitee upload integrity, release identity and verified notes protect old assets'

# 第二页才出现较高版本, 旧任务不得复活已删除的安装包或误删新版.
jq '. + [range(1;96) as $n | {id:(1000+$n), tag_name:"v2.0.\($n)", name:"v2.0.\($n)", prerelease:false, assets:[]}]
      + [{id:500, tag_name:"v2.10.1-alpha1", name:"v2.10.1-alpha1", prerelease:true, assets:[]}]' baseline.json > remote.json
run_phase prepare success
grep -Fxq 'skip=true' outputs
grep -Fxq 'GET /releases?per_page=100&page=2' requests
expect_read_only
run_phase check-upload failure '' '' "$bundled"
expect_read_only
run_phase verify failure
expect_read_only
echo 'PASS Gitee stale jobs respect later release pages'

# 最后一个旧包的下载地址不属于本标签时, 排在它之前的合法旧包也不应提前删除.
jq '(.[] | select(.id == 103) | .assets[0].browser_download_url) = "https://example.invalid/other.zip"' baseline.json > remote.json
run_phase verify failure
grep -Fxq 'GET /releases/103/attach_files?per_page=100&page=1' requests
if grep -q '^DELETE ' requests; then exit 1; fi
for fault in delete unchanged; do
  cp baseline.json remote.json
  run_phase verify failure "$fault"
  grep -q '^DELETE ' requests
  if [[ "$fault" == delete ]]; then [[ "$(grep -c '^DELETE ' requests)" == 1 ]]; fi
done
echo 'PASS Gitee deletion failure is not retried and false success fails read-back'

# 旧版唯一的产品附件位于第二页, 验证删除前完整枚举及删除后回读, 并比较所有保留附件.
jq '(.[] | select(.id == 103) | .assets) |=
    ([range(100) as $n | {id:(3000+$n), name:"notes-\($n).txt", size:1,
      browser_download_url:"https://gitee.com/jiaopengzi/pbi-utils/releases/download/v2.10.0-rc10/notes-\($n).txt"}] + .)' baseline.json > remote.json
jq --rawfile notes expected-gitee-notes.md '(.[] | select(.id == 201)) += {prerelease:false,body:$notes} |
    .[].assets |= map(select(.id != 501 and .id != 502 and .id != 601))' remote.json > expected.json
run_phase verify success
grep -Fxq "DOWNLOAD $light" requests
grep -Fxq "DOWNLOAD $bundled" requests
grep -Fxq 'GET /releases/103/attach_files?per_page=100&page=2' requests
[[ "$(grep -c '^DELETE ' requests)" == 3 ]]
if grep -Eq '^GET /releases/(101|104)/attach_files' requests; then exit 1; fi
jq -e --slurpfile expected expected.json '. == $expected[0]' remote.json >/dev/null
run_phase verify success
expect_read_only
echo 'PASS Gitee cleanup removes only old v2 installer ZIPs and preserves v1 and unrelated files'

# 同一数字版本的预发布按轮次数值排序. rc10 比 rc2 新, 并且重跑 rc2 时不能补回已清理的 ZIP.
cp "release-zip/$light" "release-zip/pbi-utils-$tag-rc10-win-x64-without-dotnet.zip"
cp "release-zip/$bundled" "release-zip/pbi-utils-$tag-rc10-win-x64-with-dotnet.zip"
jq 'map(select(.id == 103 or .id == 201)) | .[] |=
    (if .id == 103 then walk(if type == "string" then gsub("rc10";"rc2") else . end)
     else walk(if type == "string" then gsub("v2[.]10[.]0";"v2.10.0-rc10") else . end) end)' baseline.json > remote.json
tag=v2.10.0-rc10
run_phase verify success
grep -Fxq 'DELETE /releases/103/attach_files/601' requests
# 已有预发布版只缺 Gitee 专属说明. 复验后补一次, 再次重试不得重复追加或改写历史说明.
[[ "$(grep -Fxc 'PATCH /releases/201' requests)" == 1 ]]
run_phase verify success
expect_read_only
jq -e --rawfile notes expected-gitee-notes.md --rawfile shared shared-notes.md '
  any(.[]; .id == 201 and .body == $notes and .prerelease) and any(.[]; .id == 103 and .body == $shared)' remote.json >/dev/null
echo 'PASS Gitee-only capacity notice is idempotent and leaves shared and historical release notes unchanged'
tag=v2.10.0-rc2
cp "release-zip/$light" "release-zip/pbi-utils-$tag-win-x64-without-dotnet.zip"
cp "release-zip/$bundled" "release-zip/pbi-utils-$tag-win-x64-with-dotnet.zip"
run_phase prepare success
grep -Fxq 'skip=true' outputs
expect_read_only
echo 'PASS Gitee prerelease revisions are ordered numerically'
