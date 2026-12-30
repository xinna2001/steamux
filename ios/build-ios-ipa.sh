#!/usr/bin/env bash
set -euo pipefail

# Native iOS ARM64 builder for SteaMux (com.xinna.steamux)
# Compiles C11 binary inspectors + engine host bridge and de-mocked SwiftUI hall + direct-touch sandboxes.

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd "${SCRIPT_DIR}/.." && pwd)"
VERSION_TOOL="${REPO_ROOT}/scripts/compute_build_version.py"

RAW_VERSION="${STEAMUX_VERSION:-$(cat "${REPO_ROOT}/VERSION" | tr -d '[:space:]')}"
MARKETING_VER="$(python3 "${VERSION_TOOL}" "${RAW_VERSION}" --field marketing_version)"
DISPLAY_VER="$(python3 "${VERSION_TOOL}" "${RAW_VERSION}" --field display_version)"
BUILD_NUM="${STEAMUX_BUILD_NUMBER:-$(python3 "${VERSION_TOOL}" "${RAW_VERSION}" --field build_number)}"

OUT_IPA="${1:?Usage: build-ios-ipa.sh <output-path/SteaMux-1.0.0-ios-arm64.ipa>}"
SDK_PATH="$(xcrun --sdk iphoneos --show-sdk-path)"

WORK="$(mktemp -d)"
trap 'rm -rf "${WORK}"' EXIT

APP_DIR="${WORK}/Payload/SteaMuxiOS.app"
mkdir -p "${APP_DIR}"

cp "${SCRIPT_DIR}/SteaMuxiOS/Info.plist" "${APP_DIR}/Info.plist"
/usr/libexec/PlistBuddy -c "Set :CFBundleShortVersionString ${MARKETING_VER}" "${APP_DIR}/Info.plist"
/usr/libexec/PlistBuddy -c "Set :CFBundleVersion ${BUILD_NUM}" "${APP_DIR}/Info.plist"
/usr/libexec/PlistBuddy -c "Set :SteaMuxDisplayVersion ${DISPLAY_VER}" "${APP_DIR}/Info.plist"
echo -n "APPL????" > "${APP_DIR}/PkgInfo"

echo "[1/4] Rendering Spatial Obsidian AppIcons via CoreGraphics..."
swift "${REPO_ROOT}/scripts/gen_steamux_icon.swift" ios-appdir "${APP_DIR}"

echo "[2/4] Compiling C11 Binary Verifiers & Engine Bridge (arm64-apple-ios16.0)..."
xcrun --sdk iphoneos clang -O2 -std=c11 -Wall -Wextra \
  -isysroot "${SDK_PATH}" \
  -target arm64-apple-ios16.0 \
  -I "${SCRIPT_DIR}/SteaMuxiOS" \
  -c "${SCRIPT_DIR}/SteaMuxiOS/SteaMuxEngineBridge.c" \
  -o "${WORK}/SteaMuxEngineBridge.o"

echo "[3/4] Compiling Native SwiftUI SteaMux Hall, Real Verifiers & Direct-Touch Harnesses (arm64-apple-ios16.0)..."
xcrun --sdk iphoneos swiftc -O \
  -sdk "${SDK_PATH}" \
  -target arm64-apple-ios16.0 \
  -parse-as-library \
  -import-objc-header "${SCRIPT_DIR}/SteaMuxiOS/SteaMuxEngineBridge.h" \
  -framework UIKit -framework SwiftUI -framework Foundation -framework Security -framework CryptoKit -framework WebKit -framework CoreGraphics -framework UniformTypeIdentifiers \
  "${SCRIPT_DIR}/SteaMuxiOS/SteaMuxModels.swift" \
  "${SCRIPT_DIR}/SteaMuxiOS/SteaMuxSecurityAndNet.swift" \
  "${SCRIPT_DIR}/SteaMuxiOS/SteaMuxTouchSandboxViews.swift" \
  "${SCRIPT_DIR}/SteaMuxiOS/SteaMuxAppViews.swift" \
  "${WORK}/SteaMuxEngineBridge.o" \
  -o "${APP_DIR}/SteaMuxiOS"

chmod 755 "${APP_DIR}/SteaMuxiOS"
codesign --force --sign - "${APP_DIR}"

echo "[4/4] Packaging IPA archive (${OUT_IPA})..."
mkdir -p "$(dirname "${OUT_IPA}")"
OUT_ABS="$(cd "$(dirname "${OUT_IPA}")" && pwd)/$(basename "${OUT_IPA}")"
pushd "${WORK}" >/dev/null
zip -qr "${OUT_ABS}" Payload
popd >/dev/null

ls -lh "${OUT_ABS}"
