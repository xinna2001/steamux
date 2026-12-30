#!/usr/bin/env python3
"""Cross-language verification suite for SteaMux:
1. Monotonic version & build_number rules (`compute_build_version.py`)
2. Zero-copyrighted-asset & credential scanner (`scan_no_game_files.py`)
3. AltStore / SideStore source JSON generator (`make_altstore_source.py`)
4. Real C11 compilation & execution of `ios/SteaMuxiOS/SteaMuxEngineBridge.c` via gcc + ctypes
5. Full .NET 8 Core & 4-Adapter test runner (`SteaMux.Core.Tests`)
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
        self.assertEqual(meta["release_title"], "SteaMux-1.0.0")
        self.assertFalse(meta["is_prerelease"])

        out_beta = subprocess.check_output([sys.executable, str(script), "1.0.0-beta2"], text=True)
        meta_beta = json.loads(out_beta)
        self.assertEqual(meta_beta["build_number"], 10000101)
        self.assertTrue(meta_beta["is_prerelease"])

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
            self.assertEqual(doc["apps"][0]["versions"][0]["version"], "1.0.0")
            self.assertEqual(doc["apps"][0]["versions"][0]["buildVersion"], "10000900")
            self.assertIn("NSLocalNetworkUsageDescription", doc["apps"][0]["appPermissions"]["privacy"])

    def test_04_c11_engine_bridge_compiles_and_retargets_unity_header(self) -> None:
        cc = shutil.which("gcc") or shutil.which("clang")
        self.assertIsNotNone(cc, "Either gcc or clang must be available")
        c_src = REPO_ROOT / "ios" / "SteaMuxiOS" / "SteaMuxEngineBridge.c"
        inc_dir = REPO_ROOT / "ios" / "SteaMuxiOS"

        with tempfile.TemporaryDirectory() as td:
            so_path = pathlib.Path(td) / "libbridge.so"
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
            lib.steamux_retarget_unity_serialized_header.argtypes = [
                ctypes.POINTER(ctypes.c_uint8),
                ctypes.c_size_t,
                ctypes.c_int32,
            ]
            lib.steamux_retarget_unity_serialized_header.restype = ctypes.c_int

            ver_bytes = b"2019.4.38f1\x00"
            hdr = bytearray(20)
            struct.pack_into(">IIII", hdr, 0, 64, 64, 21, 128)
            hdr[16] = 0  # little-endian metadata
            payload = hdr + bytearray(ver_bytes) + bytearray(struct.pack("<i", 2)) + bytearray(8)
            arr = (ctypes.c_uint8 * len(payload)).from_buffer(payload)

            prev = lib.steamux_retarget_unity_serialized_header(arr, len(payload), 9)
            self.assertEqual(prev, 2, "Previous targetPlatform must be StandaloneOSX (2)")
            new_tp = struct.unpack_from("<i", payload, 20 + len(ver_bytes))[0]
            self.assertEqual(new_tp, 9, "Retargeted targetPlatform must be iOS (9)")

    def test_05_dotnet_core_and_four_adapters_suite(self) -> None:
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
        self.assertIn("ALL 13 TEST SUITES PASSED SUCCESSFULLY!", res.stdout)


if __name__ == "__main__":
    unittest.main(verbosity=2)
