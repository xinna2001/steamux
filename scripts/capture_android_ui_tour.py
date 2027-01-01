#!/usr/bin/env python3
"""Real Android Emulator UI Tour Capturer for SteaMux APK.

Installs the signed release APK on a booted Android Emulator via adb, navigates
through the core SteaMux screens using UIAutomator XML bounds lookup, and saves
full-resolution PNG screenshots + a JSON manifest for dual-platform visual audit.
"""

from __future__ import annotations

import argparse
import glob
import json
import pathlib
import re
import subprocess
import time
import xml.etree.ElementTree as ET

BOUNDS_RE = re.compile(r"\[(\d+),(\d+)\]\[(\d+),(\d+)\]")


def adb(*args: str, check: bool = True, timeout: float = 30.0) -> subprocess.CompletedProcess[bytes]:
    try:
        return subprocess.run(["adb", *args], check=check, capture_output=True, timeout=timeout)
    except subprocess.TimeoutExpired:
        if check:
            raise
        return subprocess.CompletedProcess(["adb", *args], returncode=124, stdout=b"", stderr=b"timeout")


def adb_shell(cmd: str, check: bool = True, timeout: float = 25.0) -> str:
    res = adb("shell", cmd, check=check, timeout=timeout)
    return res.stdout.decode("utf-8", errors="replace").strip()


def wait_boot_ready(timeout_sec: int = 120) -> None:
    adb("wait-for-device", check=False, timeout=30.0)
    deadline = time.time() + timeout_sec
    while time.time() < deadline:
        if adb_shell("getprop sys.boot_completed", check=False, timeout=10.0) == "1":
            break
        time.sleep(2)
    adb_shell("settings put global window_animation_scale 0", check=False)
    adb_shell("settings put global transition_animation_scale 0", check=False)
    adb_shell("settings put global animator_duration_scale 0", check=False)
    adb_shell("input keyevent 82", check=False)
    adb_shell("wm dismiss-keyguard", check=False)
    time.sleep(1.5)


def dump_ui_nodes() -> list[dict[str, object]]:
    for _ in range(3):
        adb_shell("uiautomator dump /sdcard/steamux_ui.xml", check=False, timeout=15.0)
        raw = adb_shell("cat /sdcard/steamux_ui.xml", check=False, timeout=10.0)
        idx = raw.find("<?xml")
        if idx >= 0:
            raw = raw[idx:]
        if "<hierarchy" in raw:
            try:
                root = ET.fromstring(raw)
                nodes: list[dict[str, object]] = []
                for elem in root.iter("node"):
                    bounds = elem.attrib.get("bounds", "")
                    m = BOUNDS_RE.fullmatch(bounds)
                    if not m:
                        continue
                    x1, y1, x2, y2 = map(int, m.groups())
                    if x2 <= x1 or y2 <= y1:
                        continue
                    nodes.append(
                        {
                            "text": elem.attrib.get("text", ""),
                            "desc": elem.attrib.get("content-desc", ""),
                            "clickable": elem.attrib.get("clickable", "") == "true",
                            "bounds": (x1, y1, x2, y2),
                            "center": ((x1 + x2) // 2, (y1 + y2) // 2),
                        }
                    )
                return nodes
            except ET.ParseError:
                pass
        time.sleep(0.6)
    return []


def tap_by_label(substrings: list[str], *, prefer_bottom: bool = False) -> tuple[int, int] | None:
    nodes = dump_ui_nodes()
    matches: list[dict[str, object]] = []
    for exact_pass in (True, False):
        for sub in substrings:
            sub_low = sub.lower()
            for n in nodes:
                txt = str(n["text"]).strip().lower()
                dsc = str(n["desc"]).strip().lower()
                hit = (txt == sub_low or dsc == sub_low) if exact_pass else (sub_low in txt or sub_low in dsc)
                if hit:
                    matches.append(n)
            if matches:
                break
        if matches:
            break
    if not matches:
        print(f"[android-ui-tour] tap_by_label MISS: {substrings}", flush=True)
        return None
    if prefer_bottom:
        matches.sort(key=lambda item: item["center"][1], reverse=True)  # type: ignore[index]
    chosen = matches[0]
    cx, cy = chosen["center"]  # type: ignore[misc]
    print(f"[android-ui-tour] tap {substrings[0]} -> ({cx}, {cy})", flush=True)
    adb_shell(f"input tap {cx} {cy}", check=False)
    time.sleep(1.0)
    return (cx, cy)


def screencap(out_path: pathlib.Path) -> dict[str, object]:
    data = b""
    for _ in range(3):
        res = adb("exec-out", "screencap", "-p", check=False, timeout=20.0)
        if res.returncode == 0 and len(res.stdout) >= 1024 and res.stdout[:8] == b"\x89PNG\r\n\x1a\n":
            data = res.stdout
            break
        adb_shell("screencap -p /sdcard/steamux_cap.png", check=False, timeout=20.0)
        pull = adb("pull", "/sdcard/steamux_cap.png", str(out_path), check=False, timeout=20.0)
        if pull.returncode == 0 and out_path.is_file():
            cand = out_path.read_bytes()
            if len(cand) >= 1024 and cand[:8] == b"\x89PNG\r\n\x1a\n":
                data = cand
                break
        time.sleep(1.0)
    if len(data) < 1024 or data[:8] != b"\x89PNG\r\n\x1a\n":
        raise RuntimeError(f"Invalid PNG screencap for {out_path.name} ({len(data)} bytes)")
    out_path.write_bytes(data)
    width = int.from_bytes(data[16:20], "big")
    height = int.from_bytes(data[20:24], "big")
    print(f"[android-ui-tour] saved {out_path.name} ({width}x{height}, {len(data)} bytes)", flush=True)
    return {"file": out_path.name, "bytes": len(data), "width": width, "height": height}


def main() -> int:
    ap = argparse.ArgumentParser(description=__doc__)
    ap.add_argument("--apk", required=True, help="Path or glob to signed SteaMux APK")
    ap.add_argument("--out-dir", required=True, type=pathlib.Path, help="Output directory for screenshots")
    args = ap.parse_args()

    apk_matches = sorted(glob.glob(args.apk))
    if not apk_matches:
        raise SystemExit(f"APK not found for pattern: {args.apk}")
    apk_path = apk_matches[0]

    out_dir: pathlib.Path = args.out_dir
    out_dir.mkdir(parents=True, exist_ok=True)

    wait_boot_ready()
    adb("install", "-r", apk_path, timeout=90.0)

    adb_shell("am force-stop com.xinna.steamux", check=False)
    adb_shell("am start -W -n com.xinna.steamux/.MainActivity", timeout=30.0)
    # Allow async Steam CDN posters to warm into memory cache
    time.sleep(3.5)

    shots: list[dict[str, object]] = []
    shots.append(screencap(out_dir / "android-01-poster-wall.png"))

    tap_by_label(["切换网格图标视图"])
    time.sleep(1.5)
    shots.append(screencap(out_dir / "android-02-squircle-grid-5games.png"))

    tap_by_label(["切换海报墙视图"])
    time.sleep(1.2)
    if tap_by_label(["杀戮尖塔 2", "杀戮尖塔"]):
        time.sleep(1.2)
        shots.append(screencap(out_dir / "android-03-game-detail-sts2.png"))

        if tap_by_label(["导入与设置"]):
            shots.append(screencap(out_dir / "android-04-import-and-settings-honest.png"))
            if tap_by_label(["备份与恢复"]):
                shots.append(screencap(out_dir / "android-05-backups-sheet-dimmed.png"))
                if not tap_by_label(["关闭弹层"]):
                    adb_shell("input keyevent 4", check=False)
                    time.sleep(0.8)

            # Seed 2 synthetic snapshots via DUMP-protected ADB receiver (no adb root, fail-closed if real saves exist)
            adb_shell(
                "am broadcast -n com.xinna.steamux/.SteaMuxAdbTourReceiver --es op seed_empty",
                check=False,
                timeout=15.0,
            )
            time.sleep(1.0)
            if tap_by_label(["备份与恢复"]):
                time.sleep(0.8)
                shots.append(screencap(out_dir / "android-05b-backups-populated.png"))
                if tap_by_label(["恢复"]):
                    time.sleep(0.8)
                    shots.append(screencap(out_dir / "android-05c-restore-confirm.png"))
                    if not tap_by_label(["取消", "关闭弹层"]):
                        adb_shell("input keyevent 4", check=False)
                        time.sleep(0.7)
                else:
                    if not tap_by_label(["关闭弹层"]):
                        adb_shell("input keyevent 4", check=False)
                        time.sleep(0.7)

            adb_shell(
                "am broadcast -n com.xinna.steamux/.SteaMuxAdbTourReceiver --es op preview_scoped_zip",
                check=False,
                timeout=15.0,
            )
            time.sleep(0.9)
            shots.append(screencap(out_dir / "android-05d-save-import-confirm-scoped.png"))
            if not tap_by_label(["取消", "关闭弹层"]):
                adb_shell("input keyevent 4", check=False)
                time.sleep(0.7)

            adb_shell(
                "am broadcast -n com.xinna.steamux/.SteaMuxAdbTourReceiver --es op clean_tour",
                check=False,
                timeout=15.0,
            )
            time.sleep(0.6)

            adb_shell("input keyevent 4", check=False)
            time.sleep(0.8)

        if not tap_by_label(["游戏库"]):
            adb_shell("input keyevent 4", check=False)
            time.sleep(0.8)

    adb_shell("input swipe 540 1800 540 650 320", check=False)
    time.sleep(1.0)
    shots.append(screencap(out_dir / "android-06-poster-wall-lower.png"))

    if tap_by_label(["土豆兄弟"]):
        time.sleep(1.2)
        shots.append(screencap(out_dir / "android-07-game-detail-brotato-dlc.png"))
        if not tap_by_label(["游戏库"]):
            adb_shell("input keyevent 4", check=False)
        time.sleep(0.8)

    adb_shell("input swipe 540 1800 540 650 320", check=False)
    time.sleep(1.0)
    if tap_by_label(["卡牌生存: 奇幻森林", "卡牌生存：奇幻森林", "奇幻森林"]):
        time.sleep(1.2)
        shots.append(screencap(out_dir / "android-08-game-detail-cardsurvival.png"))
        if not tap_by_label(["游戏库"]):
            adb_shell("input keyevent 4", check=False)
        time.sleep(0.8)

    tap_by_label(["账号与设置"], prefer_bottom=True)
    shots.append(screencap(out_dir / "android-09-account-and-settings.png"))

    # Capture centered minimalist Steam Login Card (04) & Offline Retry Banner + Version Update Card (19)
    adb_shell("am broadcast -n com.xinna.steamux/.SteaMuxAdbTourReceiver --es op open_login_card", check=False, timeout=15.0)
    time.sleep(0.9)
    shots.append(screencap(out_dir / "android-09b-steam-login-card.png"))
    if not tap_by_label(["关闭弹层"]):
        adb_shell("input keyevent 4", check=False)
    time.sleep(0.7)

    adb_shell(
        "am broadcast -n com.xinna.steamux/.SteaMuxAdbTourReceiver --es op open_login_card --es offline true",
        check=False,
        timeout=15.0,
    )
    time.sleep(0.9)
    shots.append(screencap(out_dir / "android-09c-steam-login-offline-retry.png"))
    if not tap_by_label(["关闭弹层"]):
        adb_shell("input keyevent 4", check=False)
    time.sleep(0.7)

    adb_shell("am broadcast -n com.xinna.steamux/.SteaMuxAdbTourReceiver --es op open_self_update_card", check=False, timeout=15.0)
    time.sleep(0.9)
    shots.append(screencap(out_dir / "android-09d-self-update-card.png"))
    if not tap_by_label(["关闭弹层"]):
        adb_shell("input keyevent 4", check=False)
    time.sleep(0.7)

    # Capture STS2 Workshop Browse with multi-dimensional sort chips, avatars & pagination + Stardew Nexus Mods!
    adb_shell("am broadcast -n com.xinna.steamux/.SteaMuxAdbTourReceiver --es op open_workshop_preview", check=False, timeout=15.0)
    time.sleep(1.0)
    shots.append(screencap(out_dir / "android-10b-sts2-workshop-mods.png"))
    adb_shell("input keyevent 4", check=False)
    time.sleep(0.6)
    adb_shell("input keyevent 4", check=False)
    time.sleep(0.6)

    # Capture Stardew Valley Uninstalled Detail (no 一键更新) + Direct Nexus Mods Search List!
    tap_by_label(["游戏库"], prefer_bottom=True)
    time.sleep(0.9)
    if tap_by_label(["星露谷物语"]):
        time.sleep(1.0)
        shots.append(screencap(out_dir / "android-10-stardew-detail-uninstalled.png"))
        if tap_by_label(["Mod 配置"]):
            time.sleep(0.9)
            if tap_by_label(["浏览 Nexus 模组"]):
                time.sleep(3.5)
                shots.append(screencap(out_dir / "android-11-stardew-nexus-mods.png"))

    manifest = {
        "apk": pathlib.Path(apk_path).name,
        "count": len(shots),
        "screenshots": shots,
    }
    (out_dir / "android-tour-manifest.json").write_text(
        json.dumps(manifest, indent=2, ensure_ascii=False) + "\n",
        encoding="utf-8",
    )
    print(f"[android-ui-tour] Captured {len(shots)} real emulator screenshots into {out_dir}", flush=True)
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
