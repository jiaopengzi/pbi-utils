#!/usr/bin/env bash
# FilePath    : pbi-utils\scripts\tests\publish-github-release-tests.sh
# Author      : jiaopengzi
# Blog        : https://jiaopengzi.com
# Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
# Description : 用本地 GitHub 与公开下载替身验证双安装包串行发布、补传和冲突拒绝.

# 从仓库根用 Git Bash 或 Linux Bash 运行. 在子 shell 内加载真实发布脚本, 所有网络命令均由函数接管.
set -euo pipefail
publisher="$(cd "$(dirname "$0")/../.." && pwd)/.github/scripts/publish-github-release.sh"
sandbox="$(mktemp -d "${TMPDIR:-/tmp}/pbi-utils-github-tests.XXXXXX")"
trap 'rm -rf -- "$sandbox"' EXIT
export GH_TOKEN='fixture-only' GITHUB_REPOSITORY='fixture/pbi-utils'

# 按夹具目录返回当前标签与附件列表, 故意将两个附件逆序返回. 仅明确的缺失提供 404.
fixture_metadata() {
  if [[ "$scenario" == forbidden ]]; then echo 'gh: Forbidden (HTTP 403)' >&2; return 1; fi
  if [[ ! -f remote/notes ]]; then echo 'gh: Not Found (HTTP 404)' >&2; return 1; fi
  local first=0 second=0
  if [[ -f "remote/$light" ]]; then first="$(stat --format=%s "remote/$light")"; fi
  if [[ -f "remote/$full" ]]; then second="$(stat --format=%s "remote/$full")"; fi
  jq -n --arg tag "$RELEASE_TAG" --argjson preview "$PRERELEASE" --rawfile notes remote/notes \
    --arg url "$public" --arg light "$light" --arg full "$full" --argjson first "$first" --argjson second "$second" --arg test "$scenario" '
    def asset($id; $name; $size): {id:$id, name:$name, size:$size, browser_download_url:($url + "/" + $name)};
    {id:41,tag_name:$tag,name:$tag,prerelease:$preview,draft:false,body:$notes,
      assets:[if $second > 0 then asset(2; $full; $second) else empty end,
              if $first > 0 then asset(1; $light; $first) else empty end]}
    | if $test == "duplicate" then .assets += [.assets[0]]
      elif $test == "extra" then .assets += [asset(3; "other.zip"; 1)]
      elif $test == "wrong-url" then .assets[0].browser_download_url = "https://example.invalid/wrong.zip"
      elif $test == "wrong-tag" then .tag_name = "v1.0.0"
      elif $test == "draft" then .draft = true
      elif $test == "replace-first" and $second > 0 then .assets[1].id = 56
      elif $test == "swapped" and (.body | startswith("New")) then .id = 42
      elif $test == "asset-swapped" and (.body | startswith("New")) then .assets[0].id = 55
      else . end'
}

# 模拟 gh 参数及文件副作用, 每次调用按顺序留痕. 拒绝其他命令、跨标签写入和覆盖已有附件.
gh() {
  if [[ "$1" == api ]]; then
    [[ "$#" == 2 && "$2" == "repos/$GITHUB_REPOSITORY/releases/tags/$RELEASE_TAG" ]] || return 90
    fixture_metadata
    return
  fi
  [[ "$1" == release && "$3" == "$RELEASE_TAG" ]] || return 91
  local operation="$2" source flags=''
  printf '%s\n' "$operation" >> trace
  shift 3
  case "$operation" in
    create|upload)
      # 每条命令恰好一个 ZIP. 第二个文件参数会破坏串行顺序, 必须在模拟写入前拒绝.
      source="$1"
      [[ "$source" == "release-zip/$light" || "$source" == "release-zip/$full" ]] || return 92
      [[ ! -f "remote/${source##*/}" ]] || return 93
      shift
      if [[ "$operation" == create ]]; then
        if [[ "$PRERELEASE" == true ]]; then flags=' --prerelease --latest=false'; fi
        [[ "$*" == "--verify-tag --repo $GITHUB_REPOSITORY --title $RELEASE_TAG --notes-file release-notes.md$flags" ]] || return 95
        cp release-notes.md remote/notes
      else
        [[ "$*" == "--repo $GITHUB_REPOSITORY" ]] || return 96
      fi
      printf 'send %s\n' "${source##*/}" >> trace
      if [[ "$scenario" == missing-first || ( "$scenario" == incomplete && "$source" == "release-zip/$full" ) ]]; then return 0; fi
      if [[ "$scenario" == retry && "$operation" == upload && ! -f rerun ]]; then return 94; fi
      cp "$source" remote/
      if [[ "$scenario" == interrupted ]]; then return 94; fi
      ;;
    edit)
      [[ "$*" == "--notes-file release-notes.md --repo $GITHUB_REPOSITORY" ]] || return 97
      if [[ "$scenario" != stale ]]; then cp release-notes.md remote/notes; fi
      ;;
    *) return 98 ;;
  esac
}

# 模拟匿名公开下载, 仅允许当前标签的精确同源 URL, 可注入等长损坏内容.
curl() {
  local url="${@: -3:1}" output="${@: -1}" name
  [[ "${@: -2:1}" == '-o' && "$*" != *"$GH_TOKEN"* ]] || return 99
  [[ "$url" == "$public/$light" || "$url" == "$public/$full" ]] || return 100
  name="${url##*/}"
  printf 'get %s\n' "$name" >> trace
  cp "remote/$name" "$output"
  if [[ "$scenario" == corrupt && "$name" == "$full" ]]; then printf 'BAD!' > "$output"; fi
  if [[ "$scenario" == corrupt-first && "$name" == "$light" ]]; then printf 'error' > "$output"; fi
}

# 参数为场景名、预期结果及按顺序发生的写入/下载. 失败时打印该场景日志, 任何多余写入也使测试失败.
exercise() (
  local scenario="$1" expected="$2" code
  shift 2
  mkdir "$sandbox/$scenario"
  cd "$sandbox/$scenario"
  mkdir release-zip remote
  export RUNNER_TEMP="$PWD" RELEASE_TAG='v2.1.0-rc10' PRERELEASE=true
  if [[ "$scenario" == stable ]]; then RELEASE_TAG='v2.1.0'; PRERELEASE=false; fi
  local light="pbi-utils-$RELEASE_TAG-win-x64-without-dotnet.zip"
  local full="pbi-utils-$RELEASE_TAG-win-x64-with-dotnet.zip"
  local public="https://github.com/$GITHUB_REPOSITORY/releases/download/$RELEASE_TAG"
  printf 'New release\n' > release-notes.md
  printf 'light' > "release-zip/$light"
  if [[ "$scenario" != missing ]]; then printf 'full' > "release-zip/$full"; fi
  case "$scenario" in
    stable|preview|forbidden|missing|retry|missing-first) ;;
    *) printf 'Old notes\n' > remote/notes ;;
  esac
  case "$scenario" in
    complete|stale|swapped|asset-swapped) cp "release-zip/$light" "release-zip/$full" remote/ ;;
    partial|corrupt|wrong-url|duplicate|extra|wrong-tag) cp "release-zip/$full" remote/ ;;
  esac
  if [[ "$scenario" == complete ]]; then cp release-notes.md remote/notes; fi
  : > trace
  : > expected
  for event in "$@"; do
    event="${event/light/$light}"
    printf '%s\n' "${event/full/$full}" >> expected
  done
  set +e
  ( source "$publisher" ) > log 2>&1
  code=$?
  if [[ "$scenario" == retry ]]; then
    # 第二个文件上传失败后, 另一次运行应复用原发行版和首包, 不重复创建或重传.
    if [[ "$code" != 94 || ! -f "remote/$light" || -f "remote/$full" ]]; then cat log >&2; exit 1; fi
    : > rerun
    ( source "$publisher" ) >> log 2>&1
    code=$?
  fi
  set -e
  if [[ "$expected" == pass && "$code" != 0 || "$expected" == fail && "$code" == 0 ]] || ! diff -u expected trace; then
    echo "FAILED $scenario: expected $expected, exit $code" >&2
    cat log >&2
    exit 1
  fi
  if [[ "$expected" == pass ]]; then
    cmp release-notes.md remote/notes
    cmp "release-zip/$light" "remote/$light"
    cmp "release-zip/$full" "remote/$full"
  fi
)

exercise stable pass create 'send light' 'get light' upload 'send full' 'get full'
exercise preview pass create 'send light' 'get light' upload 'send full' 'get full'
exercise empty pass upload 'send light' 'get light' upload 'send full' 'get full' edit
exercise partial pass 'get full' upload 'send light' 'get light' edit
exercise retry pass create 'send light' 'get light' upload 'send full' 'get light' upload 'send full' 'get full'
exercise complete pass 'get light' 'get full'
exercise corrupt fail 'get full'
exercise missing-first fail create 'send light'
exercise corrupt-first fail upload 'send light' 'get light'
exercise interrupted fail upload 'send light'
exercise incomplete fail upload 'send light' 'get light' upload 'send full'
exercise replace-first fail upload 'send light' 'get light' upload 'send full' 'get full'
exercise stale fail 'get light' 'get full' edit
exercise swapped fail 'get light' 'get full' edit
exercise asset-swapped fail 'get light' 'get full' edit
for invalid in missing forbidden duplicate extra wrong-url wrong-tag draft; do exercise "$invalid" fail; done
echo 'PASS GitHub dual installer ZIP publication and retry'
