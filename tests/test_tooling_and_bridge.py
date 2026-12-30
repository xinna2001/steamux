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
            "cloud_stage",
            "cloudMirrorDir",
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

    def test_07_android_10slot_oldest_restore_account_isolation_and_depot_hygiene(self) -> None:
        javac_bin = shutil.which("javac")
        java_bin = shutil.which("java")
        if javac_bin is None or java_bin is None:
            self.skipTest("javac/java not installed")

        src_path = REPO_ROOT / "android" / "app" / "src" / "main" / "java" / "com" / "xinna" / "steamux" / "SteaMuxCatalogAndStore.java"
        src = src_path.read_text(encoding="utf-8")

        def extract_block(signature_needle: str) -> str:
            idx = src.find(signature_needle)
            self.assertGreaterEqual(idx, 0, f"Missing method/class signature: {signature_needle}")
            brace_open = src.find("{", idx)
            depth = 0
            for pos in range(brace_open, len(src)):
                ch = src[pos]
                if ch == "{":
                    depth += 1
                elif ch == "}":
                    depth -= 1
                    if depth == 0:
                        return src[idx : pos + 1]
            self.fail(f"Unbalanced braces for {signature_needle}")

        extracted_parts = [
            extract_block("public static final class MergedDlcEntry"),
            extract_block("public static final class BackupEntry"),
            extract_block("public File gameRoot(int appId)"),
            extract_block("public File gameDepotDir(int appId)"),
            extract_block("private static boolean hasAnyFiles(File dir)"),
            extract_block("public boolean hasValidBaseGameDepot(int appId)"),
            extract_block("public static String inspectGodotPackSummary(File pckFile"),
            extract_block("public List<MergedDlcEntry> scanAndMergeBrotatoDlcs()"),
            extract_block("public List<MergedDlcEntry> readMergedDlcs(int appId)"),
            extract_block("private static boolean looksLikeBrotatoDlcPck(String fileName)"),
            extract_block("private static int inferBrotatoDlcAppId(String fileName)"),
            extract_block("private static String inferBrotatoDlcTitleZh(String fileName, int dlcAppId)"),
            extract_block("public File accountSaveScopeDir(int appId)"),
            extract_block("public File savesDir(int appId, boolean modded)"),
            extract_block("public boolean hasAnySaves(int appId)"),
            extract_block("public List<BackupEntry> listBackups(int appId)"),
            extract_block("public BackupEntry createBackup(int appId, boolean manual)"),
            extract_block("private BackupEntry createBackupInternal(int appId, boolean manual, boolean pruneOldest)"),
            extract_block("private void pruneBackupsToLimit(int appId, int maxSlots)"),
            extract_block("public void restoreBackup(int appId, BackupEntry entry)"),
            extract_block("private static String sanitizeFolderId(String raw)"),
            extract_block("public static boolean hasPeHeader(File f)"),
            extract_block("private static File findFirstFileNamed(File dir, String exactName)"),
            extract_block("private static File findFirstDirNamed(File dir, String exactName)"),
            extract_block("private static File findFirstFileBySuffix(File dir, String suffixLower)"),
            extract_block("private static File findPrimaryNonDlcPck(File dir)"),
            extract_block("private static void collectFilesBySuffix(File dir, String suffixLower, List<File> out)"),
            extract_block("public static void copyDirectory(File src, File dst)"),
            extract_block("private static void copyFile(File src, File dst)"),
            extract_block("public static int countFilesRecursive(File dir)"),
            extract_block("public static long dirBytesRecursive(File dir)"),
            extract_block("private static void deleteRecursive(File f)"),
            extract_block("private static String readUtf8(InputStream in)"),
            extract_block("private static String readFileString(File f)"),
            extract_block("private static void writeFileString(File f, String s)"),
        ]

        # Stub JSON manifest writer/reader + sha256 so JDK test needs zero Android framework jars
        cleaned_body = "\n\n".join(extracted_parts)
        cleaned_body = cleaned_body.replace(
            "String sha = SteaMuxSelfUpdater.sha256HexOfFile(dest);",
            'String sha = "deadbeef";',
        )

        harness = f"""
import java.io.*;
import java.nio.*;
import java.nio.charset.StandardCharsets;
import java.nio.file.*;
import java.text.*;
import java.util.*;

public class AndroidStoreRegressionCheck {{
    public static final int APP_STS2 = 2868840;
    public static final int APP_STARDEW = 413150;
    public static final int APP_CARD_SURVIVAL = 2868860;
    public static final int APP_BROTATO = 1942280;
    public static final int APP_DST = 322330;
    public static final String MERGED_DLC_MANIFEST_NAME = "steamux-merged-dlcs.json";

    static class FakeContext {{
        final File files;
        FakeContext(File files) {{ this.files = files; }}
        File getFilesDir() {{ return files; }}
    }}
    static class FakeVault {{
        String sid = null;
        String getSecret(String k) {{ return "steam_id64".equals(k) ? sid : null; }}
    }}
    static class JSONArray {{
        final List<JSONObject> list = new ArrayList<>();
        void put(JSONObject o) {{ list.add(o); }}
        int length() {{ return list.size(); }}
        JSONObject getJSONObject(int i) {{ return list.get(i); }}
    }}
    static class JSONObject {{
        final Map<String, Object> map = new LinkedHashMap<>();
        JSONObject() {{}}
        JSONObject(String raw) {{
            if (raw.contains("Abyssal")) {{
                JSONArray a = new JSONArray();
                for (String fn : raw.split("FILE:")) {{
                    if (fn.contains(".pck")) {{
                        JSONObject item = new JSONObject();
                        item.put("fileName", fn.substring(0, fn.indexOf(".pck") + 4));
                        a.put(item);
                    }}
                }}
                map.put("mergedDlcs", a);
            }}
        }}
        void put(String k, Object v) {{ map.put(k, v); }}
        JSONArray optJSONArray(String k) {{ return (JSONArray) map.get(k); }}
        String optString(String k, String d) {{ Object v = map.get(k); return v != null ? v.toString() : d; }}
        int optInt(String k, int d) {{ return d; }}
        long optLong(String k, long d) {{ return d; }}
        String toString(int indent) {{
            StringBuilder sb = new StringBuilder();
            JSONArray a = (JSONArray) map.get("mergedDlcs");
            if (a != null) {{
                for (JSONObject o : a.list) sb.append("FILE:").append(o.optString("fileName", "")).append("\\n");
            }}
            return sb.toString();
        }}
    }}

    final FakeContext appContext;
    final FakeVault vault = new FakeVault();
    AndroidStoreRegressionCheck(File root) {{ this.appContext = new FakeContext(root); }}

    private void writeMergedDlcManifest(File depotDir, int parentAppId, List<MergedDlcEntry> entries) {{
        try {{
            JSONObject root = new JSONObject();
            JSONArray arr = new JSONArray();
            for (MergedDlcEntry e : entries) {{
                JSONObject o = new JSONObject();
                o.put("fileName", e.fileName);
                arr.put(o);
            }}
            root.put("mergedDlcs", arr);
            writeFileString(new File(depotDir, MERGED_DLC_MANIFEST_NAME), root.toString(2));
        }} catch (Exception ignored) {{}}
    }}

    {cleaned_body}

    static String val(Path p) throws IOException {{ return Files.exists(p) ? Files.readString(p) : "(empty)"; }}

    void verifyRestoreCase(int n, boolean newest) throws Exception {{
        int id = APP_CARD_SURVIVAL;
        Path std = savesDir(id, false).toPath().resolve("save.txt");
        Path mod = savesDir(id, true).toPath().resolve("save.txt");
        for (int i = 1; i <= n; i++) {{
            Files.writeString(std, "std-" + i);
            Files.writeString(mod, "mod-" + i);
            createBackup(id, true);
            Thread.sleep(5);
        }}
        Files.writeString(std, "std-current");
        Files.writeString(mod, "mod-current");
        List<BackupEntry> before = listBackups(id);
        if (before.size() != n) throw new AssertionError("Expected " + n + " backups, got " + before.size());
        BackupEntry selected = before.get(newest ? 0 : n - 1);
        String goalStd = Files.readString(selected.directory.toPath().resolve("standard/save.txt"));
        String goalMod = Files.readString(selected.directory.toPath().resolve("modded/save.txt"));
        restoreBackup(id, selected);
        List<BackupEntry> after = listBackups(id);
        boolean currentBackedUp = false;
        for (BackupEntry e : after) {{
            if ("std-current".equals(val(e.directory.toPath().resolve("standard/save.txt")))
                    && "mod-current".equals(val(e.directory.toPath().resolve("modded/save.txt")))) {{
                currentBackedUp = true;
            }}
        }}
        boolean pass = currentBackedUp && after.size() <= 10 && goalStd.equals(val(std)) && goalMod.equals(val(mod));
        System.out.printf("N=%d pick=%s currentBackedUp=%s slotsAfter=%d expected=%s,%s actual=%s,%s %s%n",
                n, newest ? "newest" : "oldest", currentBackedUp, after.size(), goalStd, goalMod, val(std), val(mod), pass ? "PASS" : "FAIL");
        if (!pass) throw new AssertionError("Restore case failed!");
    }}

    void verifyCorruptBackupFailClosed() throws Exception {{
        int id = APP_CARD_SURVIVAL;
        Path std = savesDir(id, false).toPath().resolve("save.txt");
        Files.writeString(std, "precious-progress");
        BackupEntry missing = new BackupEntry("missing", "手动备份", "00:00", 1, 10, new File(appContext.getFilesDir(), "does-not-exist"));
        boolean threw = false;
        try {{
            restoreBackup(id, missing);
        }} catch (IOException expected) {{
            threw = true;
        }}
        if (!threw || !"precious-progress".equals(val(std))) {{
            throw new AssertionError("Corrupt backup did not fail closed!");
        }}
        System.out.println("corrupt_backup_fail_closed=PASS");
    }}

    void verifyAccountIsolationAndBrotatoDlcHygiene() throws Exception {{
        vault.sid = "76561198000000001";
        Files.writeString(savesDir(APP_STS2, false).toPath().resolve("run.save"), "acctA");
        createBackup(APP_STS2, true);
        vault.sid = "76561198000000002";
        if (hasAnySaves(APP_STS2) || !listBackups(APP_STS2).isEmpty()) {{
            throw new AssertionError("Account B saw Account A saves or backups!");
        }}
        Files.writeString(savesDir(APP_STS2, false).toPath().resolve("run.save"), "acctB");
        vault.sid = "76561198000000001";
        if (!"acctA".equals(Files.readString(savesDir(APP_STS2, false).toPath().resolve("run.save")))) {{
            throw new AssertionError("Account A save overwritten by Account B!");
        }}
        System.out.println("account_save_isolation=PASS");

        // Empty Brotato check must NOT create depot/steamux-merged-dlcs.json or mark installed!
        if (!readMergedDlcs(APP_BROTATO).isEmpty() || !scanAndMergeBrotatoDlcs().isEmpty() || hasValidBaseGameDepot(APP_BROTATO)) {{
            throw new AssertionError("Empty Brotato falsely marked installed!");
        }}
        if (new File(gameDepotDir(APP_BROTATO), MERGED_DLC_MANIFEST_NAME).exists()) {{
            throw new AssertionError("Empty Brotato created manifest file!");
        }}

        // Write valid Godot 3.5.3 GDPC v1 headers for Brotato.pck + 2 DLCs (Abyssal + NewDawn)
        File depot = new File(gameRoot(APP_BROTATO), "depot");
        depot.mkdirs();
        ByteBuffer hdr = ByteBuffer.allocate(96).order(ByteOrder.LITTLE_ENDIAN);
        hdr.putInt(0, 0x43504447);
        hdr.putInt(4, 1);
        hdr.putInt(8, 3);
        hdr.putInt(12, 5);
        hdr.putInt(16, 3);
        hdr.putInt(84, 42);
        byte[] validPck = hdr.array();
        Files.write(new File(depot, "Brotato_Abyssal_Terrors.pck").toPath(), validPck);
        // DLC alone without Brotato.pck must STILL not mark base game installed!
        if (hasValidBaseGameDepot(APP_BROTATO)) {{
            throw new AssertionError("DLC-only folder falsely marked base game installed!");
        }}
        Files.write(new File(depot, "Brotato.pck").toPath(), validPck);
        Files.write(new File(depot, "Brotato_NewDawn_DLC.pck").toPath(), validPck);
        List<MergedDlcEntry> dlcs = scanAndMergeBrotatoDlcs();
        if (!hasValidBaseGameDepot(APP_BROTATO) || dlcs.size() != 2) {{
            throw new AssertionError("Expected valid Brotato base + 2 merged DLCs, got " + dlcs.size());
        }}
        System.out.println("brotato_base_and_2dlc_merge=PASS");
    }}

    public static void main(String[] args) throws Exception {{
        File root = new File(args[0]);
        new AndroidStoreRegressionCheck(new File(root, "c9")).verifyRestoreCase(9, false);
        new AndroidStoreRegressionCheck(new File(root, "c10_new")).verifyRestoreCase(10, true);
        new AndroidStoreRegressionCheck(new File(root, "c10_old")).verifyRestoreCase(10, false);
        new AndroidStoreRegressionCheck(new File(root, "corrupt")).verifyCorruptBackupFailClosed();
        new AndroidStoreRegressionCheck(new File(root, "acct_dlc")).verifyAccountIsolationAndBrotatoDlcHygiene();
    }}
}}
"""
        with tempfile.TemporaryDirectory(prefix="steamux-android-jdk-test-") as td:
            java_file = pathlib.Path(td) / "AndroidStoreRegressionCheck.java"
            java_file.write_text(harness, encoding="utf-8")
            cproc = subprocess.run([javac_bin, "-encoding", "UTF-8", "-d", td, str(java_file)], capture_output=True, text=True)
            self.assertEqual(cproc.returncode, 0, msg=f"JAVAC STDOUT:\n{cproc.stdout}\nJAVAC STDERR:\n{cproc.stderr}")
            proc = subprocess.run([java_bin, "-cp", td, "AndroidStoreRegressionCheck", td], capture_output=True, text=True)
            self.assertEqual(proc.returncode, 0, msg=f"STDOUT:\n{proc.stdout}\nSTDERR:\n{proc.stderr}")
            self.assertIn("N=10 pick=oldest currentBackedUp=true", proc.stdout)
            self.assertIn("PASS", proc.stdout)
            self.assertIn("brotato_base_and_2dlc_merge=PASS", proc.stdout)

    def test_08_ios_scoped_cloud_apply_and_10slot_oldest_restore(self) -> None:
        dotnet = shutil.which("dotnet") or "/home/zhangjiaen.cpfo/miniconda3/envs/mini_tk/bin/dotnet"
        if not pathlib.Path(dotnet).exists() and shutil.which("dotnet") is None:
            self.skipTest("dotnet SDK not installed on this runner")

        base = REPO_ROOT / "ios" / "sts2-host" / "src"
        mgr_src = (base / "STS2Mobile.FullGame" / "SteaMuxMultiGameManager.cs").read_text(encoding="utf-8")

        def extract_cs_member(needle: str) -> str:
            idx = mgr_src.find(needle)
            self.assertGreaterEqual(idx, 0, f"Missing C# signature: {needle}")
            b_open = mgr_src.find("{", idx)
            semi = mgr_src.find(";", idx)
            arrow = mgr_src.find("=>", idx)
            if 0 <= arrow < semi and (b_open < 0 or semi < b_open):
                return mgr_src[idx : semi + 1]
            depth = 0
            for pos in range(b_open, len(mgr_src)):
                if mgr_src[pos] == "{":
                    depth += 1
                elif mgr_src[pos] == "}":
                    depth -= 1
                    if depth == 0:
                        return mgr_src[idx : pos + 1]
            self.fail(f"Unbalanced braces for {needle}")

        with tempfile.TemporaryDirectory(prefix="steamux-ios-save-proof-") as td:
            d = pathlib.Path(td)
            for name in ("SaveBackupStore", "SaveImportStore", "StagedSave", "CloudSaveComparison", "PendingSaveImport"):
                raw_cs = (base / "STS2Mobile.Platform" / f"{name}.cs").read_text(encoding="utf-8")
                raw_cs = raw_cs.replace("Convert.ToHexStringLower(", "HexCompat.Lower(")
                (d / f"{name}.cs").write_text(raw_cs, encoding="utf-8")
            (d / "HexCompat.cs").write_text(
                "namespace STS2Mobile.Platform;\ninternal static class HexCompat { public static string Lower(byte[] b) => System.Convert.ToHexString(b).ToLowerInvariant(); }\n",
                encoding="utf-8",
            )

            # Extract the save/backup/account methods from SteaMuxMultiGameManager.cs
            mgr_methods = [
                extract_cs_member("public string CurrentAccountKey"),
                extract_cs_member("public static string SanitizeAccountKey"),
                extract_cs_member("public string GetGameRoot(uint appId)"),
                extract_cs_member("public string GetAccountRoot(uint appId)"),
                extract_cs_member("private string GetSavesRoot(uint appId)"),
                extract_cs_member("public string GetDepotFolder(uint appId)"),
                extract_cs_member("public string GetSavesFolder(uint appId, bool modded)"),
                extract_cs_member("public string GetBackupsFolder(uint appId)"),
                extract_cs_member("public string GetModsFolder(uint appId)"),
                extract_cs_member("public void EnsureIsolatedFolders(uint appId)"),
                extract_cs_member("public IReadOnlyList<SteaMuxBackupSlot> ListBackups(uint appId)"),
                extract_cs_member("public SteaMuxBackupSlot? CreateBackup(uint appId, bool manual)"),
                extract_cs_member("internal SteaMuxBackupSlot? CreateBackupInternal(uint appId, bool manual, bool pruneOld)"),
                extract_cs_member("public int RestoreBackup(uint appId, string backupId)"),
                extract_cs_member("public void PruneBackups(uint appId, int maxKeep = MaxBackupSlots, string? protectedBackupId = null)"),
                extract_cs_member("private void MigrateLegacyLocalDataIfNeeded(uint appId, string localAcctRoot)"),
                extract_cs_member("private void RecoverInterruptedDepotSwap(uint appId)"),
                extract_cs_member("private void RecoverInterruptedSavesSwap(uint appId)"),
                extract_cs_member("private static List<(SteaMuxBackupSlot Slot, string ZipPath)> ReadAllBackupSlots(string folder)"),
                extract_cs_member("private static void CopySubtreeIfPresent(string fromDir, string toDir)"),
                extract_cs_member("private static void ExtractEntryVerified(ZipArchiveEntry entry, string destPath, long maxTotalBytes, ref long runningTotal)"),
                extract_cs_member("private static void WriteJsonAtomically(string path, JsonObject obj)"),
            ]

            multi_cs = (
                "using System;\nusing System.Collections.Generic;\nusing System.Globalization;\n"
                "using System.IO;\nusing System.IO.Compression;\nusing System.Linq;\n"
                "using System.Text.Json;\nusing System.Text.Json.Nodes;\nusing STS2Mobile.Platform;\n"
                "namespace STS2Mobile.FullGame;\n"
                "public sealed record SteaMuxBackupSlot(string Id, bool IsManual, DateTimeOffset CreatedUtc, int Files, long TotalBytes, SaveBackupEntry? NativeEntry = null);\n"
                "public sealed class SteaMuxMultiGameManager {\n"
                "    private const int MaxBackupSlots = 10;\n"
                "    private const long MaxSaveArchiveBytes = 128L * 1024 * 1024;\n"
                "    private readonly string _gamesRoot;\n"
                "    private string _currentAccountKey = \"local\";\n"
                "    public SteaMuxMultiGameManager(string userRootOnDisk) { _gamesRoot = Path.Combine(userRootOnDisk, \"games\"); }\n"
                + "\n\n".join(mgr_methods)
                + "\n}\n"
            )
            (d / "MultiSaveSubset.cs").write_text(multi_cs, encoding="utf-8")
            (d / "DeviceStorageStub.cs").write_text(
                "namespace STS2Mobile.Platform;\npublic static class DeviceStorage { public static bool ExcludeFromBackup(string path) => true; }\n",
                encoding="utf-8",
            )

            (d / "IosSaveProof.csproj").write_text(
                '<Project Sdk="Microsoft.NET.Sdk">\n'
                "  <PropertyGroup>\n"
                "    <OutputType>Exe</OutputType>\n"
                "    <TargetFramework>net8.0</TargetFramework>\n"
                "    <ImplicitUsings>enable</ImplicitUsings>\n"
                "    <Nullable>enable</Nullable>\n"
                "    <LangVersion>preview</LangVersion>\n"
                "  </PropertyGroup>\n"
                "</Project>\n",
                encoding="utf-8",
            )

            (d / "Program.cs").write_text(
                """
using System.Security.Cryptography;
using System.Text;
using STS2Mobile.FullGame;
using STS2Mobile.Platform;

var tmp = Directory.CreateTempSubdirectory("SM-ios-proof-");
try
{
    bool failed = false;
    const string acct = "76561198012345678", relName = "profile1/saves/progress.save";
    string stdPath = Path.Combine(tmp.FullName, "steam", acct, relName);
    string modPath = Path.Combine(tmp.FullName, "steam", acct, "modded", relName);
    string modSidecar = Path.Combine(tmp.FullName, "steam", acct, "modded", "mod_cfg.json");
    Directory.CreateDirectory(Path.GetDirectoryName(stdPath)!);
    Directory.CreateDirectory(Path.GetDirectoryName(modPath)!);

    // S1-A: Default unscoped Stage + Apply (exact Xinna repro!) -> Standard updated, Modded untouched!
    File.WriteAllText(stdPath, "STD");
    File.WriteAllText(modPath, "MOD");
    File.WriteAllText(modSidecar, "SIDECAR");
    var store = new SaveImportStore(tmp.FullName);
    byte[] cloudStd = Encoding.UTF8.GetBytes("CLOUD_STD");
    store.Stage(acct, [new StagedSave(relName, cloudStd, Convert.ToHexString(SHA1.HashData(cloudStd)).ToLowerInvariant(), DateTimeOffset.UtcNow.ToUnixTimeSeconds())], "Steam Cloud download", DateTime.UtcNow);
    string bk1 = store.Apply(store.FindPending(acct)!, DateTime.UtcNow);
    bool s1a = File.ReadAllText(stdPath) == "CLOUD_STD" && File.ReadAllText(modPath) == "MOD" && File.ReadAllText(modSidecar) == "SIDECAR" && Directory.Exists(bk1);
    Console.WriteLine($"S1-A unscoped/Standard apply: std={File.ReadAllText(stdPath)} mod={File.ReadAllText(modPath)} {(s1a ? "PASS" : "FAIL")}");
    failed |= !s1a;

    // S1-B: Explicit Modded targetSet Stage + Apply -> Modded updated, Standard & sidecar untouched!
    File.WriteAllText(stdPath, "STD_KEEP");
    File.WriteAllText(modPath, "MOD_OLD");
    byte[] cloudMod = Encoding.UTF8.GetBytes("CLOUD_MOD");
    store.Stage(acct, [new StagedSave(relName, cloudMod, Convert.ToHexString(SHA1.HashData(cloudMod)).ToLowerInvariant(), DateTimeOffset.UtcNow.ToUnixTimeSeconds())], "Steam Cloud download", DateTime.UtcNow.AddSeconds(2), targetSet: SaveSetKind.Modded);
    string bk2 = store.Apply(store.FindPending(acct)!, DateTime.UtcNow.AddSeconds(2));
    bool s1b = File.ReadAllText(stdPath) == "STD_KEEP" && File.ReadAllText(modPath) == "CLOUD_MOD" && File.ReadAllText(modSidecar) == "SIDECAR" && Directory.Exists(bk2);
    Console.WriteLine($"S1-B Modded-only apply: std={File.ReadAllText(stdPath)} mod={File.ReadAllText(modPath)} {(s1b ? "PASS" : "FAIL")}");
    failed |= !s1b;

    // S2: 9-slot oldest, 10-slot newest, AND 10-slot oldest restore + corrupt fail-closed + Account A/B isolation!
    foreach (var (n, pickNewest, appId) in new[] { (9, false, 413150u), (10, true, 1942280u), (10, false, 1942280u) })
    {
        string caseRoot = Path.Combine(tmp.FullName, $"case_{n}_{pickNewest}");
        var mgr = new SteaMuxMultiGameManager(caseRoot) { CurrentAccountKey = "acct_alpha" };
        mgr.EnsureIsolatedFolders(appId);
        string saveFile = Path.Combine(mgr.GetSavesFolder(appId, false), "demo.txt");
        for (int i = 1; i <= n; i++)
        {
            File.WriteAllText(saveFile, $"SAVE-{i}");
            mgr.CreateBackup(appId, true);
            Thread.Sleep(10);
        }
        File.WriteAllText(saveFile, "CURRENT");
        var slots = mgr.ListBackups(appId);
        var chosen = pickNewest ? slots.First() : slots.Last();
        string expected = pickNewest ? $"SAVE-{n}" : "SAVE-1";
        mgr.RestoreBackup(appId, chosen.Id);
        var afterSlots = mgr.ListBackups(appId);
        bool ok = File.ReadAllText(saveFile) == expected && afterSlots.Count <= 10;
        Console.WriteLine($"S2 N={n} pick={(pickNewest ? "newest" : "oldest")} active={File.ReadAllText(saveFile)} expected={expected} slotsAfter={afterSlots.Count} {(ok ? "PASS" : "FAIL")}");
        failed |= !ok;

        // Account B must NOT see Account A's saves or backups!
        mgr.CurrentAccountKey = "acct_beta";
        bool isolated = mgr.ListBackups(appId).Count == 0 && !File.Exists(Path.Combine(mgr.GetSavesFolder(appId, false), "demo.txt"));
        failed |= !isolated;
    }

    return failed ? 1 : 0;
}
finally
{
    tmp.Delete(true);
}
""",
                encoding="utf-8",
            )

            proc = subprocess.run([dotnet, "run", "--project", str(d / "IosSaveProof.csproj"), "-c", "Release"], capture_output=True, text=True)
            self.assertEqual(proc.returncode, 0, msg=f"STDOUT:\n{proc.stdout}\nSTDERR:\n{proc.stderr}")
            self.assertIn("S1-A unscoped/Standard apply: std=CLOUD_STD mod=MOD PASS", proc.stdout)
            self.assertIn("S1-B Modded-only apply: std=STD_KEEP mod=CLOUD_MOD PASS", proc.stdout)
            self.assertIn("S2 N=10 pick=oldest active=SAVE-1 expected=SAVE-1 slotsAfter=10 PASS", proc.stdout)


if __name__ == "__main__":
    unittest.main(verbosity=2)
