#!/bin/bash
# Packages Barback.app into a .dmg (design.md §8.5).
set -euo pipefail
cd "$(dirname "$0")/.."
source Scripts/_common.sh

if [ ! -d "$APP_BUNDLE" ]; then
  echo "$APP_BUNDLE not found — run Scripts/build.sh first (with matching \$ARCHS)" >&2
  exit 1
fi

STAGE="$(mktemp -d)"
trap 'rm -rf "$STAGE"' EXIT
cp -R "$APP_BUNDLE" "$STAGE/"
ln -s /Applications "$STAGE/Applications"

# GitHub Actions 等虚拟化 macOS 环境中 Spotlight 偶发占用临时镜像导致 hdiutil 报 Resource busy，
# 短间隔重试可稳定避开瞬态争抢。
DMG_CREATED=0
for attempt in 1 2 3 4 5; do
  rm -f "$DMG_PATH"
  if /usr/bin/hdiutil create -volname "$APP_NAME" -srcfolder "$STAGE" -ov -format UDZO "$DMG_PATH"; then
    DMG_CREATED=1
    break
  fi
  echo "警告: hdiutil create 第 ${attempt} 次失败，3 秒后重试…" >&2
  sleep 3
done
if [ "$DMG_CREATED" -ne 1 ]; then
  echo "错误: hdiutil create 连续重试失败，无法生成 DMG" >&2
  exit 1
fi
echo "==> Created $DMG_PATH"
