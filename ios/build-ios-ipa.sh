#!/usr/bin/env bash
set -euo pipefail

# Native iOS ARM64 builder for SteaMux (com.xinna.steamux)
# Compiles the real Godot 4.5.1 + Mono + SteamKit2 + 0Harmony + ASTC encoder + FMOD + Spine 4.2
# runtime host and the 19-screen SteaMux Spatial Obsidian UI into a zero-game-asset IPA.

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd "${SCRIPT_DIR}/.." && pwd)"
HOST_ROOT="${SCRIPT_DIR}/sts2-host"
VERSION_TOOL="${REPO_ROOT}/scripts/compute_build_version.py"

RAW_VERSION="${STEAMUX_VERSION:-$(cat "${REPO_ROOT}/VERSION" | tr -d '[:space:]')}"
MARKETING_VER="$(python3 "${VERSION_TOOL}" "${RAW_VERSION}" --field marketing_version)"
BUILD_NUM="${STEAMUX_BUILD_NUMBER:-$(python3 "${VERSION_TOOL}" "${RAW_VERSION}" --field build_number)}"

OUT_IPA="${1:?Usage: build-ios-ipa.sh <output-path/SteaMux-1.0.0-ios-arm64.ipa>}"
mkdir -p "$(dirname "${OUT_IPA}")"
OUT_ABS="$(cd "$(dirname "${OUT_IPA}")" && pwd)/$(basename "${OUT_IPA}")"

pushd "${HOST_ROOT}" >/dev/null

mkdir -p .local .work/logs
cat > .local/signing.json <<'JSON'
{
  "bundle": "com.xinna.steamux",
  "team": "",
  "name": "SteaMux"
}
JSON

export STS2_APP_VERSION="${MARKETING_VER}"
export STS2_APP_BUILD="${BUILD_NUM}"

echo "[1/5] Checking Xcode & iOS SDK..."
./setup.sh --check

echo "[2/5] Preparing pinned Godot 4.5.1 / .NET / FMOD / Spine / ASTC toolchain & host export..."
./setup.sh --prepare-only

echo "[3/5] Running full host & platform unit test suites..."
./scripts/test.sh

echo "[4/5] Building AOT+Interpreter Mono arm64 iOS IPA (com.xinna.steamux v${MARKETING_VER} build ${BUILD_NUM})..."
./scripts/build-mono.sh --unsigned

echo "[5/5] Verifying zero copyrighted game assets inside built IPA..."
./tools/python/bin/python3 ./tools/scan_no_game_files.py ./analysis/full-game-mono/FullGame.ipa

cp -f ./analysis/full-game-mono/FullGame.ipa "${OUT_ABS}"
popd >/dev/null

ls -lh "${OUT_ABS}"
