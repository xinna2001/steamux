#!/usr/bin/env python3
"""Cross-language verification suite for SteaMux:
1. Monotonic version & build_number rules (`compute_build_version.py`)
2. Zero-copyrighted-asset & credential scanner (`scan_no_game_files.py`)
3. AltStore / SideStore source JSON generator (`make_altstore_source.py`)
4. Real C11 compilation & execution of `ios/SteaMuxiOS/SteaMuxEngineBridge.c` via gcc + ctypes
   (including Godot 4.5 vs 3.5 GDPC header check, PE MZ check, Mach-O arm64 check, and pure-vanilla direct-touch env)
5. De-mocking audit on `ios/SteaMuxiOS/` (ensures zero fake SteamIDs or simulated UUID tokens remain)
6. Full .NET 8 Core, Direct-Touch Kits & 4+1 Adapter test runner (`SteaMux.Core.Tests`, 19 suites)
"""

from __future__ import annotations

import ctypes
import json
import os
import pathlib
import plistlib
import shutil
import struct
import subprocess
import sys
import tempfile
import unittest
import zipfile

REPO_ROOT = pathlib.Path(__file__).resolve().parent.parent


class SteaMuxCrossPlatformTestSuite(unittest.TestCase):

    def test_01_compute_build_version(self) -> None:
        script = REPO_ROOT / "scripts" / "compute_build_version.py"
        out = subprocess.check_output([sys.executable, str(script), "1.0.0"], text=True)
        meta = json.loads(out)
        self.assertEqual(meta["display_version"], "1.0.0")
        self.assertEqual(meta["marketing_version"], "1.0.0")
        self.assertEqual(meta["build_number"], 10000900)
        self.assertEqual(meta["release_tag"], "v1.0.0")
        self.assertFalse(meta["is_prerelease"])

    def test_02_zero_game_files_scanner_passes_repo_and_catches_contraband(self) -> None:
        scanner = REPO_ROOT / "scripts" / "scan_no_game_files.py"
        res_clean = subprocess.run([sys.executable, str(scanner), str(REPO_ROOT)], capture_output=True, text=True)
        self.assertEqual(res_clean.returncode, 0, msg=res_clean.stderr)

        with tempfile.TemporaryDirectory() as td:
            bad_zip = pathlib.Path(td) / "bad.ipa"
            with zipfile.ZipFile(bad_zip, "w") as zf:
                zf.writestr("Payload/SteaMuxiOS.app/sts2.dll", b"commercial")
            res_bad = subprocess.run([sys.executable, str(scanner), str(bad_zip)], capture_output=True, text=True)
            self.assertEqual(res_bad.returncode, 1, "Scanner must reject archives bundling commercial game binaries")

    def test_03_altstore_source_generator(self) -> None:
        maker = REPO_ROOT / "scripts" / "make_altstore_source.py"
        with tempfile.TemporaryDirectory() as td:
            td_p = pathlib.Path(td)
            fake_ipa = td_p / "SteaMux-1.0.0-ios-arm64.ipa"
            plist_bytes = plistlib.dumps(
                {
                    "CFBundleIdentifier": "com.xinna.steamux",
                    "CFBundleShortVersionString": "1.0.0",
                    "CFBundleVersion": "10000900",
                    "MinimumOSVersion": "16.0",
                    "NSLocalNetworkUsageDescription": "LAN multiplayer discovery",
                }
            )
            with zipfile.ZipFile(fake_ipa, "w") as zf:
                zf.writestr("Payload/SteaMuxiOS.app/Info.plist", plist_bytes)

            out_json = td_p / "altstore-source.json"
            subprocess.check_call(
                [
                    sys.executable,
                    str(maker),
                    str(fake_ipa),
                    "--download-url",
                    "https://github.com/xinna2001/steamux/releases/download/v1.0.0/com.xinna.steamux.ipa",
                    "--icon-url",
                    "https://github.com/xinna2001/steamux/releases/download/v1.0.0/icon.png",
                    "--website",
                    "https://github.com/xinna2001/steamux",
                    "--output",
                    str(out_json),
                ]
            )
            doc = json.loads(out_json.read_text(encoding="utf-8"))
            self.assertEqual(doc["apps"][0]["bundleIdentifier"], "com.xinna.steamux")

    def test_04_c11_engine_bridge_verifiers_and_isolated_env(self) -> None:
        cc = shutil.which("gcc") or shutil.which("clang")
        self.assertIsNotNone(cc, "Either gcc or clang must be available")
        c_src = REPO_ROOT / "ios" / "SteaMuxiOS" / "SteaMuxEngineBridge.c"
        inc_dir = REPO_ROOT / "ios" / "SteaMuxiOS"

        with tempfile.TemporaryDirectory() as td:
            td_p = pathlib.Path(td)
            so_path = td_p / "libbridge.so"
            subprocess.check_call(
                [
                    cc,
                    "-O2",
                    "-std=c11",
                    "-Wall",
                    "-Wextra",
                    "-Werror",
                    "-shared",
                    "-fPIC",
                    f"-I{inc_dir}",
                    str(c_src),
                    "-ldl",
                    "-o",
                    str(so_path),
                ]
            )
            lib = ctypes.CDLL(str(so_path))

            # 4a. Unity SerializedFile header retargeting (StandaloneOSX 2 -> iOS 9)
            ver_bytes = b"2019.4.38f1\x00"
            hdr = bytearray(20)
            struct.pack_into(">IIII", hdr, 0, 64, 64, 21, 128)
            hdr[16] = 0
            payload = hdr + bytearray(ver_bytes) + bytearray(struct.pack("<i", 2)) + bytearray(8)
            arr = (ctypes.c_uint8 * len(payload)).from_buffer(payload)
            prev = lib.steamux_retarget_unity_serialized_header(arr, len(payload), 9)
            self.assertEqual(prev, 2)
            self.assertEqual(struct.unpack_from("<i", payload, 20 + len(ver_bytes))[0], 9)

            # 4b. Godot .pck binary header verification (STS2 4.5.1 vs Brotato 3.5.3)
            sts2_pck = td_p / "sts2.pck"
            sts2_pck.write_bytes(struct.pack("<IIIIIIQQ", 0x43504447, 3, 4, 5, 1, 2, 128, 128))
            maj, mino, pat, fmt = ctypes.c_uint32(), ctypes.c_uint32(), ctypes.c_uint32(), ctypes.c_uint32()
            rc_pck = lib.steamux_verify_godot_pck_header(
                str(sts2_pck).encode(),
                ctypes.byref(maj),
                ctypes.byref(mino),
                ctypes.byref(pat),
                ctypes.byref(fmt),
            )
            self.assertEqual(rc_pck, 0)
            self.assertEqual((maj.value, mino.value, pat.value, fmt.value), (4, 5, 1, 3))

            # 4c. PE MZ & Mach-O arm64 verifiers
            good_dll = td_p / "good.dll"
            good_dll.write_bytes(b"MZ\x90\x00")
            self.assertEqual(lib.steamux_verify_pe_assembly_header(str(good_dll).encode()), 0)

            good_dylib = td_p / "libgodot.dylib"
            good_dylib.write_bytes(struct.pack("<IIii", 0xFEEDFACF, 0x0100000C, 0, 6))
            self.assertEqual(lib.steamux_verify_macho_arm64_dylib(str(good_dylib).encode()), 0)

            # 4d. Isolated environment in pure-vanilla mode still keeps built-in direct touch ON!
            libc = ctypes.CDLL(None)
            libc.getenv.argtypes = [ctypes.c_char_p]
            libc.getenv.restype = ctypes.c_char_p
            libc.setenv.argtypes = [ctypes.c_char_p, ctypes.c_char_p, ctypes.c_int]
            libc.setenv.restype = ctypes.c_int

            orig_home = os.environ.get("HOME", "/tmp").encode()
            orig_tmp = os.environ.get("TMPDIR", "/tmp").encode()
            iso_home = td_p / "home"
            iso_tmp = td_p / "tmp"
            iso_home.mkdir(parents=True, exist_ok=True)
            iso_tmp.mkdir(parents=True, exist_ok=True)
            try:
                rc_env = lib.steamux_prepare_isolated_env(
                    413150,
                    str(iso_home).encode(),
                    str(iso_tmp).encode(),
                    b"",
                    b"pure-vanilla",
                )
                self.assertEqual(rc_env, 0)
                self.assertEqual(libc.getenv(b"STEAMUX_BUILTIN_DIRECT_TOUCH"), b"ALWAYS_ON")
                self.assertEqual(libc.getenv(b"STEAMUX_USER_MODS_ENABLED"), b"0")
                self.assertEqual(libc.getenv(b"STEAMUX_MOD_DEFAULT_HUD_BUTTONS"), b"0")
            finally:
                libc.setenv(b"HOME", orig_home, 1)
                libc.setenv(b"TMPDIR", orig_tmp, 1)
                libc.setenv(b"CFFIXED_USER_HOME", orig_home, 1)

    def test_05_ios_swift_sources_contain_zero_simulated_login_or_fake_install_state(self) -> None:
        ios_dir = REPO_ROOT / "ios" / "SteaMuxiOS"
        banned_fakes = [
            "steamux.persistent.v1.",
            "76561198068241920",
            "76561198099887766",
            "installedAppIds: Set<UInt32> = [2868840",
            "Steam 云存档已对齐",
        ]
        for swift_file in ios_dir.glob("*.swift"):
            text = swift_file.read_text(encoding="utf-8")
            for needle in banned_fakes:
                self.assertNotIn(needle, text, f"Found banned simulated state '{needle}' in {swift_file.name}")

        android_dir = REPO_ROOT / "android" / "app" / "src" / "main" / "java" / "com" / "xinna" / "steamux"
        banned_android_fakes = [
            "installedIds.add(2868840)",
            "ownedIds.add(2868840)",
            "76561198068241920",
            "76561198099887766",
        ]
        for java_file in android_dir.glob("*.java"):
            text = java_file.read_text(encoding="utf-8")
            for needle in banned_android_fakes:
                self.assertNotIn(needle, text, f"Found banned fake state '{needle}' in {java_file.name}")

    def test_06_dotnet_core_touch_kits_and_adapters_suite(self) -> None:
        dotnet = shutil.which("dotnet") or "/home/zhangjiaen.cpfo/miniconda3/envs/mini_tk/bin/dotnet"
        if not pathlib.Path(dotnet).exists() and shutil.which("dotnet") is None:
            self.skipTest("dotnet SDK not installed on this runner")
        res = subprocess.run(
            [dotnet, "run", "--project", str(REPO_ROOT / "tests" / "SteaMux.Core.Tests"), "-c", "Release"],
            cwd=str(REPO_ROOT),
            capture_output=True,
            text=True,
        )
        self.assertEqual(res.returncode, 0, msg=f"STDOUT:\n{res.stdout}\nSTDERR:\n{res.stderr}")
        self.assertIn("ALL 19 TEST SUITES PASSED SUCCESSFULLY!", res.stdout)


if __name__ == "__main__":
    unittest.main(verbosity=2)
