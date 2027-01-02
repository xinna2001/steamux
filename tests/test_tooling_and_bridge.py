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

            good_host_ipa = pathlib.Path(td) / "good_host.ipa"
            with zipfile.ZipFile(good_host_ipa, "w") as zf:
                zf.writestr("Payload/FullGame.app/FullGame.pck", b"GDPC" + (b"\x00" * (6 * 1024 * 1024 + 512 * 1024)))
            res_good_host = subprocess.run([sys.executable, str(scanner), str(good_host_ipa)], capture_output=True, text=True)
            self.assertEqual(res_good_host.returncode, 0, msg=res_good_host.stderr)

            oversized_host_ipa = pathlib.Path(td) / "oversized_host.ipa"
            with zipfile.ZipFile(oversized_host_ipa, "w") as zf:
                zf.writestr("Payload/FullGame.app/FullGame.pck", b"GDPC" + (b"\x00" * (10 * 1024 * 1024 + 1024)))
            res_over = subprocess.run([sys.executable, str(scanner), str(oversized_host_ipa)], capture_output=True, text=True)
            self.assertEqual(res_over.returncode, 1, "Scanner must reject >10MB host packs")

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

        store_src = REPO_ROOT / "android" / "app" / "src" / "main" / "java" / "com" / "xinna" / "steamux" / "SteaMuxCatalogAndStore.java"

        stubs_and_harness = {
            "android/net/Uri.java": """
package android.net;
import java.io.File;
import java.util.*;
public class Uri {
    private final String path;
    private Uri(String path) { this.path = path; }
    public static Uri fromFile(File f) { return new Uri(f.getAbsolutePath()); }
    public String getPath() { return path; }
    public String getLastPathSegment() { return new File(path).getName(); }
    public String getScheme() { return "file"; }
    public String getHost() { return ""; }
    public List<String> getPathSegments() { return Collections.emptyList(); }
    public String getQueryParameter(String k) { return null; }
}
""",
            "android/os/StatFs.java": """
package android.os;
public class StatFs {
    public StatFs(String path) {}
    public long getAvailableBytes() { return 1024L * 1024L * 1024L; }
}
""",
            "android/content/Intent.java": """
package android.content;
public class Intent {}
""",
            "android/content/ContentResolver.java": """
package android.content;
import android.net.Uri;
import java.io.*;
import java.util.concurrent.*;
public class ContentResolver {
    public String slowPath;
    public int opens = 0;
    public int totalOpens = 0;
    public CountDownLatch waiting = new CountDownLatch(1);
    public CountDownLatch proceed = new CountDownLatch(1);
    public InputStream openInputStream(Uri uri) throws IOException {
        totalOpens++;
        if (slowPath != null && slowPath.equals(uri.getPath()) && ++opens == 2) {
            waiting.countDown();
            try {
                if (!proceed.await(8, TimeUnit.SECONDS)) throw new IOException("provider timeout");
            } catch (InterruptedException e) {
                throw new IOException(e);
            }
        }
        return new FileInputStream(uri.getPath());
    }
}
""",
            "android/content/SharedPreferences.java": """
package android.content;
import java.util.*;
public class SharedPreferences {
    public final Map<String, Object> map = new HashMap<>();
    public boolean contains(String k) { return map.containsKey(k); }
    public boolean getBoolean(String k, boolean d) { Object v = map.get(k); return v instanceof Boolean ? (Boolean) v : d; }
    public int getInt(String k, int d) { Object v = map.get(k); return v instanceof Integer ? (Integer) v : d; }
    public long getLong(String k, long d) { Object v = map.get(k); return v instanceof Long ? (Long) v : d; }
    public String getString(String k, String d) { Object v = map.get(k); return v instanceof String ? (String) v : d; }
    public Map<String, Object> getAll() { return new LinkedHashMap<>(map); }
    public Editor edit() { return new Editor(map); }
    public static class Editor {
        private final Map<String, Object> m;
        Editor(Map<String, Object> m) { this.m = m; }
        public Editor putBoolean(String k, boolean v) { m.put(k, v); return this; }
        public Editor putInt(String k, int v) { m.put(k, v); return this; }
        public Editor putLong(String k, long v) { m.put(k, v); return this; }
        public Editor putString(String k, String v) { m.put(k, v); return this; }
        public Editor remove(String k) { m.remove(k); return this; }
        public void apply() {}
        public boolean commit() { return true; }
    }
}
""",
            "android/content/pm/PackageInfo.java": """
package android.content.pm;
public class PackageInfo {
    public String versionName = "0.1.16-fix";
}
""",
            "android/content/pm/PackageManager.java": """
package android.content.pm;
import android.content.Intent;
import java.util.*;
public class PackageManager {
    public static class NameNotFoundException extends Exception {}
    public final Set<String> installed = new HashSet<>();
    public PackageInfo getPackageInfo(String pkg, int flags) throws NameNotFoundException {
        if (installed.contains(pkg)) return new PackageInfo();
        throw new NameNotFoundException();
    }
    public Intent getLaunchIntentForPackage(String pkg) {
        return installed.contains(pkg) ? new Intent() : null;
    }
}
""",
            "android/content/Context.java": """
package android.content;
import android.content.pm.PackageManager;
import java.io.File;
public class Context {
    public static final int MODE_PRIVATE = 0;
    public static final String CONNECTIVITY_SERVICE = "connectivity";
    private final File filesDir;
    public final PackageManager pm = new PackageManager();
    public final SharedPreferences prefs = new SharedPreferences();
    private final ContentResolver resolver = new ContentResolver();
    public Context(File filesDir) { this.filesDir = filesDir; filesDir.mkdirs(); }
    public Context getApplicationContext() { return this; }
    public File getFilesDir() { return filesDir; }
    public File getCacheDir() { File c = new File(filesDir, "cache"); c.mkdirs(); return c; }
    public PackageManager getPackageManager() { return pm; }
    public SharedPreferences getSharedPreferences(String name, int mode) { return prefs; }
    public ContentResolver getContentResolver() { return resolver; }
    public Object getSystemService(String name) { return null; }
}
""",
            "org/json/JSONArray.java": """
package org.json;
import java.util.*;
public class JSONArray {
    public final List<JSONObject> items = new ArrayList<>();
    public JSONArray() {}
    public JSONArray(String raw) {}
    public JSONArray put(JSONObject o) { items.add(o); return this; }
    public int length() { return items.size(); }
    public JSONObject getJSONObject(int i) { return items.get(i); }
    public JSONObject optJSONObject(int i) { return (i >= 0 && i < items.size()) ? items.get(i) : null; }
    public int optInt(int i) { return 0; }
}
""",
            "org/json/JSONObject.java": """
package org.json;
import java.util.*;
public class JSONObject {
    public final Map<String, Object> map = new LinkedHashMap<>();
    public JSONObject() {}
    public JSONObject(String raw) {
        if (raw == null) return;
        if (raw.contains("MERGED_DLC_ROW:")) {
            JSONArray a = new JSONArray();
            for (String line : raw.split("\\\\r?\\\\n")) {
                if (line.startsWith("MERGED_DLC_ROW:")) {
                    String[] p = line.substring("MERGED_DLC_ROW:".length()).split("\\\\|", -1);
                    if (p.length >= 2) {
                        JSONObject o = new JSONObject();
                        o.put("dlcAppId", Integer.parseInt(p[0]));
                        o.put("fileName", p[1]);
                        if (p.length >= 3) o.put("titleZh", p[2]);
                        a.put(o);
                    }
                }
            }
            map.put("mergedDlcs", a);
        }
        java.util.regex.Matcher m = java.util.regex.Pattern.compile("\\"([^\\"]+)\\"\\\\s*:\\\\s*\\"([^\\"]*)\\"").matcher(raw);
        while (m.find()) {
            if (!map.containsKey(m.group(1))) {
                map.put(m.group(1), m.group(2));
            }
        }
        java.util.regex.Matcher mb = java.util.regex.Pattern.compile("\\"([^\\"]+)\\"\\\\s*:\\\\s*(true|false)").matcher(raw);
        while (mb.find()) {
            if (!map.containsKey(mb.group(1))) {
                map.put(mb.group(1), Boolean.parseBoolean(mb.group(2)));
            }
        }
        java.util.regex.Matcher mn = java.util.regex.Pattern.compile("\\"([^\\"]+)\\"\\\\s*:\\\\s*(-?[0-9]+)").matcher(raw);
        while (mn.find()) {
            if (!map.containsKey(mn.group(1))) {
                try { map.put(mn.group(1), Long.parseLong(mn.group(2))); } catch (NumberFormatException ignored) {}
            }
        }
    }
    public boolean has(String k) { return map.containsKey(k); }
    public JSONObject put(String k, Object v) { map.put(k, v); return this; }
    public JSONObject optJSONObject(String k) { Object v = map.get(k); return v instanceof JSONObject ? (JSONObject) v : null; }
    public JSONArray optJSONArray(String k) { Object v = map.get(k); return v instanceof JSONArray ? (JSONArray) v : null; }
    public String optString(String k, String d) { Object v = map.get(k); return v != null ? v.toString() : d; }
    public int optInt(String k, int d) { Object v = map.get(k); return v instanceof Number ? ((Number) v).intValue() : d; }
    public long optLong(String k, long d) { Object v = map.get(k); return v instanceof Number ? ((Number) v).longValue() : d; }
    public double optDouble(String k, double d) { Object v = map.get(k); return v instanceof Number ? ((Number) v).doubleValue() : d; }
    public boolean optBoolean(String k, boolean d) { Object v = map.get(k); return v instanceof Boolean ? (Boolean) v : d; }
    @Override
    public String toString() { return toString(0); }
    public String toString(int indent) {
        StringBuilder sb = new StringBuilder("{");
        Object arr = map.get("mergedDlcs");
        if (arr instanceof JSONArray) {
            sb.append("\\n");
            for (JSONObject o : ((JSONArray) arr).items) {
                sb.append("MERGED_DLC_ROW:")
                  .append(o.optInt("dlcAppId", 2868390)).append("|")
                  .append(o.optString("fileName", "")).append("|")
                  .append(o.optString("titleZh", "")).append("\\n");
            }
        } else {
            boolean first = true;
            for (Map.Entry<String, Object> e : map.entrySet()) {
                if (!first) sb.append(",");
                first = false;
                Object val = e.getValue();
                sb.append("\\"").append(e.getKey()).append("\\":");
                if (val instanceof Boolean || val instanceof Number) {
                    sb.append(val);
                } else {
                    sb.append("\\"").append(String.valueOf(val)).append("\\"");
                }
            }
        }
        sb.append("}");
        return sb.toString();
    }
}
""",
            "com/xinna/steamux/SteaMuxKeystoreVault.java": """
package com.xinna.steamux;
import android.content.Context;
import java.util.*;
public class SteaMuxKeystoreVault {
    public enum ReadStatus { FOUND, NOT_FOUND, LOCKED_OR_ERROR }
    public static final class ReadResult {
        public final ReadStatus status;
        public final String value;
        public ReadResult(ReadStatus status, String value) { this.status = status; this.value = value; }
    }
    public static String activeSid = null;
    public static String switchTargetSid = null;
    public static int switchCountdown = -1;
    public static boolean simulateLocked = false;
    public static boolean simulateWriteFail = false;
    public static boolean simulateDeleteFail = false;
    private static final Map<String, String> extras = new HashMap<>();
    public static void resetTestVault() {
        activeSid = null;
        switchTargetSid = null;
        switchCountdown = -1;
        simulateLocked = false;
        simulateWriteFail = false;
        simulateDeleteFail = false;
        extras.clear();
    }
    public SteaMuxKeystoreVault(Context ctx) {}
    public ReadResult readSecretWithStatus(String k) {
        if (simulateLocked) return new ReadResult(ReadStatus.LOCKED_OR_ERROR, null);
        String v = getSecret(k);
        return v != null ? new ReadResult(ReadStatus.FOUND, v) : new ReadResult(ReadStatus.NOT_FOUND, null);
    }
    public String getSecret(String k) {
        if (simulateLocked) return null;
        if ("steam_id64".equals(k)) {
            if (switchCountdown > 0) {
                switchCountdown--;
                if (switchCountdown == 0 && switchTargetSid != null) {
                    activeSid = switchTargetSid;
                }
            }
            return activeSid;
        }
        return extras.get(k);
    }
    public boolean putSecret(String k, String v) {
        if (simulateWriteFail || simulateLocked) return false;
        if ("steam_id64".equals(k)) activeSid = v;
        else extras.put(k, v);
        return true;
    }
    public boolean removeSecret(String k) {
        if (simulateDeleteFail || simulateLocked) return false;
        if ("steam_id64".equals(k)) activeSid = null;
        else extras.remove(k);
        return true;
    }
}
""",
            "android/net/ConnectivityManager.java": """
package android.net;
public class ConnectivityManager {
    public Network getActiveNetwork() { return null; }
    public NetworkCapabilities getNetworkCapabilities(Network n) { return null; }
}
""",
            "android/net/Network.java": """
package android.net;
public class Network {}
""",
            "android/net/NetworkCapabilities.java": """
package android.net;
public class NetworkCapabilities {
    public static final int NET_CAPABILITY_INTERNET = 12;
    public boolean hasCapability(int c) { return true; }
}
""",
            "android/util/Base64.java": """
package android.util;
public class Base64 {
    public static final int DEFAULT = 0;
    public static final int NO_WRAP = 2;
    public static final int NO_PADDING = 1;
    public static final int URL_SAFE = 8;
    public static String encodeToString(byte[] input, int flags) {
        return java.util.Base64.getEncoder().encodeToString(input);
    }
    public static byte[] decode(String str, int flags) {
        return java.util.Base64.getDecoder().decode(str);
    }
}
""",
            "com/xinna/steamux/SteaMuxSelfUpdater.java": """
package com.xinna.steamux;
import java.io.*;
import java.security.MessageDigest;
import java.util.Locale;
public class SteaMuxSelfUpdater {
    public static String sha256HexOfFile(File f) throws Exception {
        MessageDigest md = MessageDigest.getInstance("SHA-256");
        try (FileInputStream in = new FileInputStream(f)) {
            byte[] b = new byte[8192];
            int n;
            while ((n = in.read(b)) != -1) md.update(b, 0, n);
        }
        StringBuilder sb = new StringBuilder();
        for (byte x : md.digest()) sb.append(String.format(Locale.US, "%02x", x & 0xff));
        return sb.toString();
    }
}
""",
            "com/xinna/steamux/SteaMuxApkFileProvider.java": """
package com.xinna.steamux;
import android.content.Context;
import java.io.File;
public class SteaMuxApkFileProvider {
    public static File sharedDir(Context ctx) {
        File d = new File(ctx.getFilesDir(), "shared");
        d.mkdirs();
        return d;
    }
}
""",
            "com/xinna/steamux/IsolatedEngineActivities.java": """
package com.xinna.steamux;
public class IsolatedEngineActivities {
    public static class Sts2EngineActivity {}
    public static class StardewEngineActivity {}
    public static class CardSurvivalEngineActivity {}
    public static class BrotatoEngineActivity {}
    public static class DstEngineActivity {}
}
""",
            "com/xinna/steamux/AndroidFullRegressionRunner.java": """
package com.xinna.steamux;
import android.content.ContentResolver;
import android.content.Context;
import android.net.Uri;
import java.io.*;
import java.nio.*;
import java.nio.charset.StandardCharsets;
import java.nio.file.*;
import java.util.*;
import java.util.concurrent.*;
import java.util.zip.*;

public class AndroidFullRegressionRunner {
    static byte[] validGodotPck(int fmtVer, int maj, int min, int pat) {
        if (fmtVer <= 1) {
            byte[] pathBytes = new byte[20];
            byte[] rawPath = "res://pack_info.txt".getBytes(StandardCharsets.UTF_8);
            System.arraycopy(rawPath, 0, pathBytes, 0, rawPath.length);
            byte[] payload = "godot35-payload!".getBytes(StandardCharsets.UTF_8); // 16 bytes
            int dirOffset = 88;
            int dataOffset = dirOffset + 4 + pathBytes.length + 8 + 8 + 16; // 144
            ByteBuffer bb = ByteBuffer.allocate(dataOffset + payload.length).order(ByteOrder.LITTLE_ENDIAN);
            bb.putInt(0, 0x43504447);
            bb.putInt(4, fmtVer);
            bb.putInt(8, maj);
            bb.putInt(12, min);
            bb.putInt(16, pat);
            bb.putInt(84, 1);
            bb.position(dirOffset);
            bb.putInt(pathBytes.length);
            bb.put(pathBytes);
            bb.putLong(dataOffset);
            bb.putLong(payload.length);
            bb.position(dataOffset);
            bb.put(payload);
            return bb.array();
        }
        ByteBuffer bb = ByteBuffer.allocate(108).order(ByteOrder.LITTLE_ENDIAN);
        bb.putInt(0, 0x43504447);
        bb.putInt(4, fmtVer);
        bb.putInt(8, maj);
        bb.putInt(12, min);
        bb.putInt(16, pat);
        return bb.array();
    }

    static byte[] missingDirGodotPck() {
        ByteBuffer bb = ByteBuffer.allocate(88).order(ByteOrder.LITTLE_ENDIAN);
        bb.putInt(0, 0x43504447);
        bb.putInt(4, 1);
        bb.putInt(8, 3);
        bb.putInt(12, 5);
        bb.putInt(16, 3);
        bb.putInt(84, 1); // declares 1 entry at offset 84, but file ends at byte 88!
        return bb.array();
    }

    static File makeZip(File path, Map<String, byte[]> entries) throws Exception {
        try (ZipOutputStream zos = new ZipOutputStream(new FileOutputStream(path))) {
            for (Map.Entry<String, byte[]> e : entries.entrySet()) {
                zos.putNextEntry(new ZipEntry(e.getKey()));
                zos.write(e.getValue());
                zos.closeEntry();
            }
        }
        return path;
    }

    static String val(Path p) throws IOException {
        return Files.isRegularFile(p) ? Files.readString(p) : "(empty)";
    }

    static void testSts2GameZipProtection(File base) throws Exception {
        // 1. Runner installed WITHOUT base depot must NOT report game as installed!
        Context cRunnerOnly = new Context(new File(base, "runner_only"));
        cRunnerOnly.pm.installed.add(SteaMuxCatalogAndStore.STS2_ENGINE_PACKAGE);
        SteaMuxCatalogAndStore sRunnerOnly = new SteaMuxCatalogAndStore(cRunnerOnly);
        if (!sRunnerOnly.isSts2EngineApkInstalled() || sRunnerOnly.isInstalled(SteaMuxCatalogAndStore.APP_STS2)) {
            throw new AssertionError("Runner-only without depot falsely marked APP_STS2 as installed!");
        }

        // 2. Seed valid STS2 depot and test empty_zip, notes_only, and notes_only_with_runner
        for (String mode : new String[]{"empty_zip", "notes_only", "notes_only_with_runner"}) {
            Context ctx = new Context(new File(base, "game_" + mode));
            if ("notes_only_with_runner".equals(mode)) {
                ctx.pm.installed.add(SteaMuxCatalogAndStore.STS2_ENGINE_PACKAGE);
            }
            SteaMuxCatalogAndStore store = new SteaMuxCatalogAndStore(ctx);
            File depot = new File(store.gameRoot(SteaMuxCatalogAndStore.APP_STS2), "depot");
            depot.mkdirs();
            byte[] pckBytes = validGodotPck(3, 4, 5, 1);
            byte[] dllBytes = new byte[]{0x4D, 0x5A, 0x10, 0x20};
            Files.write(new File(depot, "sts2.pck").toPath(), pckBytes);
            Files.write(new File(depot, "sts2.dll").toPath(), dllBytes);
            Files.writeString(new File(depot, "existing-marker.txt").toPath(), "keep-me");

            File zip = new File(base, mode + ".zip");
            Map<String, byte[]> map = new LinkedHashMap<>();
            if (!"empty_zip".equals(mode)) {
                map.put("notes.txt", "unrelated".getBytes(StandardCharsets.UTF_8));
            }
            makeZip(zip, map);

            boolean rejected = false;
            try {
                store.importGameZip(SteaMuxCatalogAndStore.APP_STS2, Uri.fromFile(zip));
            } catch (Exception expected) {
                rejected = true;
            }
            if (!rejected) throw new AssertionError("STS2 invalid game zip accepted in mode=" + mode);
            if (!"keep-me".equals(val(new File(depot, "existing-marker.txt").toPath()))
                    || new File(depot, "notes.txt").exists()
                    || !store.isInstalled(SteaMuxCatalogAndStore.APP_STS2)) {
                throw new AssertionError("STS2 existing depot corrupted in mode=" + mode);
            }
        }
        System.out.println("sts2_game_zip_protection=PASS");
    }

    static void testRestore10SlotsWithSourcePreserved(File base, int n, boolean newest) throws Exception {
        SteaMuxKeystoreVault.activeSid = null;
        SteaMuxKeystoreVault.switchCountdown = -1;
        SteaMuxCatalogAndStore store = new SteaMuxCatalogAndStore(new Context(base));
        int id = SteaMuxCatalogAndStore.APP_CARD_SURVIVAL;
        Path std = store.savesDir(id, false).toPath().resolve("save.json");
        Path mod = store.savesDir(id, true).toPath().resolve("save.json");
        for (int i = 1; i <= n; i++) {
            Files.writeString(std, "{\\"std\\":" + i + "}");
            Files.writeString(mod, "{\\"mod\\":" + i + "}");
            store.createBackup(id, true);
            Thread.sleep(5);
        }
        Files.writeString(std, "{\\"std\\":999}");
        Files.writeString(mod, "{\\"mod\\":999}");
        List<SteaMuxCatalogAndStore.BackupEntry> before = store.listBackups(id);
        if (before.size() != n) throw new AssertionError("Expected " + n + " backups, got " + before.size());
        SteaMuxCatalogAndStore.BackupEntry selected = before.get(newest ? 0 : n - 1);
        String goalStd = Files.readString(selected.directory.toPath().resolve("standard/save.json"));
        String goalMod = Files.readString(selected.directory.toPath().resolve("modded/save.json"));
        store.restoreBackup(id, selected);
        List<SteaMuxCatalogAndStore.BackupEntry> after = store.listBackups(id);
        boolean currentBackedUp = false;
        boolean sourcePresent = false;
        for (SteaMuxCatalogAndStore.BackupEntry e : after) {
            if ("{\\"std\\":999}".equals(val(e.directory.toPath().resolve("standard/save.json")))
                    && "{\\"mod\\":999}".equals(val(e.directory.toPath().resolve("modded/save.json")))) {
                currentBackedUp = true;
            }
            if (selected.id.equals(e.id)) {
                sourcePresent = true;
            }
        }
        if (!currentBackedUp || !sourcePresent || after.size() > 10
                || !goalStd.equals(val(std)) || !goalMod.equals(val(mod))) {
            throw new AssertionError("Restore failed for N=" + n + " newest=" + newest
                    + " currentBackedUp=" + currentBackedUp + " sourcePresent=" + sourcePresent);
        }
        System.out.printf("N=%d pick=%s currentBackedUp=%s sourcePresent=%s slotsAfter=%d PASS%n",
                n, newest ? "newest" : "oldest", currentBackedUp, sourcePresent, after.size());
    }

    static void testIncompleteAndTamperedBackupsFailClosed(File base) throws Exception {
        SteaMuxKeystoreVault.activeSid = null;
        SteaMuxCatalogAndStore store = new SteaMuxCatalogAndStore(new Context(base));
        int id = SteaMuxCatalogAndStore.APP_CARD_SURVIVAL;
        Path std = store.savesDir(id, false).toPath().resolve("save.json");
        Path mod = store.savesDir(id, true).toPath().resolve("save.json");
        Files.writeString(std, "{\\"live\\":1}");
        Files.writeString(mod, "{\\"live\\":2}");

        // Interrupted backup when 2nd file is unreadable (on non-root runner)
        mod.toFile().setReadable(false);
        try {
            if (!Files.isReadable(mod)) {
                boolean threw = false;
                try {
                    store.createBackup(id, true);
                } catch (Exception expected) {
                    threw = true;
                }
                if (!threw || !store.listBackups(id).isEmpty()) {
                    throw new AssertionError("Interrupted backup left visible snapshot in history!");
                }
            }
        } finally {
            mod.toFile().setReadable(true);
        }

        SteaMuxCatalogAndStore.BackupEntry good = store.createBackup(id, true);
        Files.writeString(std, "{\\"precious\\":1}");
        Files.writeString(mod, "{\\"precious\\":2}");

        // Tamper payload byte with same length -> SHA-256 verification must reject!
        Path backedStd = good.directory.toPath().resolve("standard/save.json");
        Files.writeString(backedStd, "{\\"live\\":9}");
        boolean tamperedRejected = false;
        try {
            store.restoreBackup(id, good);
        } catch (IOException expected) {
            tamperedRejected = true;
        }
        if (!tamperedRejected || !"{\\"precious\\":1}".equals(val(std)) || !"{\\"precious\\":2}".equals(val(mod))) {
            throw new AssertionError("Tampered backup did not fail closed!");
        }

        // .partial directory must never be listed or restorable
        File partialDir = new File(good.directory.getParentFile(), "20990101_000000_000_manual.partial");
        partialDir.mkdirs();
        for (SteaMuxCatalogAndStore.BackupEntry b : store.listBackups(id)) {
            if (b.id.endsWith(".partial")) throw new AssertionError(".partial directory leaked into listBackups!");
        }
        System.out.println("incomplete_and_tampered_backup_guard=PASS");
    }

    static void testAccountSwitchRaceAndGuestClaim(File base) throws Exception {
        Context ctx = new Context(base);
        SteaMuxCatalogAndStore store = new SteaMuxCatalogAndStore(ctx);
        int id = SteaMuxCatalogAndStore.APP_STARDEW;

        // 1. Unassigned guest save must NOT auto-appear under signed-in accounts, only via explicit claim!
        SteaMuxKeystoreVault.activeSid = null;
        Files.writeString(store.savesDir(id, false).toPath().resolve("farm.json"), "{\\"guest\\":true}");

        String acctA = "76561198000000001";
        String acctB = "76561198000000002";
        SteaMuxKeystoreVault.activeSid = acctA;
        if (store.hasAnySaves(id) || !store.hasUnassignedLocalSaves(id)) {
            throw new AssertionError("Guest saves leaked or not detected as unassigned!");
        }
        store.claimUnassignedLocalSavesToCurrentAccount(id);
        if (!"{\\"guest\\":true}".equals(val(store.savesDir(id, false).toPath().resolve("farm.json")))) {
            throw new AssertionError("Explicit guest claim did not copy into Account A!");
        }
        SteaMuxKeystoreVault.activeSid = acctB;
        if (store.hasAnySaves(id)) {
            throw new AssertionError("Account B saw claimed saves belonging to Account A!");
        }

        // 2. Seed Account A backup + Account B live saves, then test stale-entry & mid-restore account switch!
        SteaMuxKeystoreVault.activeSid = acctA;
        Files.writeString(store.savesDir(id, false).toPath().resolve("farm.json"), "{\\"owner\\":\\"A\\"}");
        Files.writeString(store.savesDir(id, true).toPath().resolve("farm.json"), "{\\"owner\\":\\"A-mod\\"}");
        SteaMuxCatalogAndStore.BackupEntry entryA = store.createBackup(id, true);

        SteaMuxKeystoreVault.activeSid = acctB;
        Path bStd = store.savesDir(id, false).toPath().resolve("farm.json");
        Path bMod = store.savesDir(id, true).toPath().resolve("farm.json");
        Files.writeString(bStd, "{\\"owner\\":\\"B\\"}");
        Files.writeString(bMod, "{\\"owner\\":\\"B-mod\\"}");

        boolean crossBlocked = false;
        try {
            store.restoreBackup(id, entryA);
        } catch (IOException expected) {
            crossBlocked = true;
        }
        if (!crossBlocked || !"{\\"owner\\":\\"B\\"}".equals(val(bStd)) || !store.listBackups(id).isEmpty()) {
            throw new AssertionError("Stale Account A backup contaminated Account B!");
        }

        for (int cd = 1; cd <= 6; cd++) {
            SteaMuxKeystoreVault.activeSid = acctA;
            SteaMuxKeystoreVault.switchTargetSid = acctB;
            SteaMuxKeystoreVault.switchCountdown = cd;
            try {
                store.restoreBackup(id, entryA);
            } catch (IOException ignored) {
                // Expected when switch happens mid-restore!
            }
            SteaMuxKeystoreVault.switchCountdown = -1;
            SteaMuxKeystoreVault.activeSid = acctB;
            if (!"{\\"owner\\":\\"B\\"}".equals(val(bStd)) || !"{\\"owner\\":\\"B-mod\\"}".equals(val(bMod))) {
                throw new AssertionError("Mid-restore account switch at countdown=" + cd + " contaminated Account B!");
            }
        }
        System.out.println("account_switch_race_and_guest_claim=PASS");
    }

    static void testSaveImportAtomicityAndModVerify(File base) throws Exception {
        SteaMuxKeystoreVault.activeSid = "76561198000000099";
        SteaMuxKeystoreVault.switchCountdown = -1;
        SteaMuxCatalogAndStore store = new SteaMuxCatalogAndStore(new Context(base));
        int id = SteaMuxCatalogAndStore.APP_CARD_SURVIVAL;
        Path stdFile = store.savesDir(id, false).toPath().resolve("AutoSave.json");
        Path modConflictDir = store.savesDir(id, true).toPath().resolve("occupied");
        Files.createDirectories(modConflictDir);
        Path modKeep = modConflictDir.resolve("keep.json");
        Files.writeString(stdFile, "{\\"std\\":\\"live\\"}");
        Files.writeString(modKeep, "{\\"mod\\":\\"live\\"}");

        // 1. Truncated JSON must be rejected with 0 backups & live untouched
        File badJson = new File(base, "AutoSave.json");
        Files.writeString(badJson.toPath(), "{");
        boolean badJsonRejected = false;
        try {
            store.importSaveZip(id, Uri.fromFile(badJson));
        } catch (IOException expected) {
            badJsonRejected = true;
        }
        if (!badJsonRejected || !"{\\"std\\":\\"live\\"}".equals(val(stdFile)) || !store.listBackups(id).isEmpty()) {
            throw new AssertionError("Truncated JSON was not rejected cleanly!");
        }

        // 2. Directory collision in 2nd scope (modded/occupied file vs existing modded/occupied/ dir)
        // must roll back completely WITHOUT mutating standard/ or creating orphan backups!
        Map<String, byte[]> conflictEntries = new LinkedHashMap<>();
        conflictEntries.put("standard/AutoSave.json", "{\\"std\\":\\"changed\\"}".getBytes(StandardCharsets.UTF_8));
        conflictEntries.put("modded/occupied", "{\\"mod\\":\\"bad\\"}".getBytes(StandardCharsets.UTF_8));
        File conflictZip = makeZip(new File(base, "conflict.zip"), conflictEntries);
        boolean conflictRejected = false;
        try {
            store.importSaveZip(id, Uri.fromFile(conflictZip));
        } catch (IOException expected) {
            conflictRejected = true;
        }
        if (!conflictRejected
                || !"{\\"std\\":\\"live\\"}".equals(val(stdFile))
                || !"{\\"mod\\":\\"live\\"}".equals(val(modKeep))
                || !store.listBackups(id).isEmpty()) {
            throw new AssertionError("Partial ZIP conflict mutated live saves or left backup!");
        }

        // 3. Single-scope Standard ZIP updates standard/ while preserving modded/!
        Map<String, byte[]> stdOnlyEntries = new LinkedHashMap<>();
        stdOnlyEntries.put("standard/AutoSave.json", "{\\"std\\":\\"imported\\"}".getBytes(StandardCharsets.UTF_8));
        File stdOnlyZip = makeZip(new File(base, "std_only.zip"), stdOnlyEntries);
        SteaMuxCatalogAndStore.ZipSaveInspection insp = store.inspectSaveZip(Uri.fromFile(stdOnlyZip));
        if (!insp.hasStandard || insp.hasModded) {
            throw new AssertionError("Standard-only ZIP inspection flags wrong!");
        }
        store.importSaveZip(id, Uri.fromFile(stdOnlyZip));
        if (!"{\\"std\\":\\"imported\\"}".equals(val(stdFile)) || !"{\\"mod\\":\\"live\\"}".equals(val(modKeep))) {
            throw new AssertionError("Standard-only ZIP did not preserve modded saves!");
        }

        // 4. Mod-only verification on Brotato writes active-mods.tsv and rejects missing mod IDs
        int brotato = SteaMuxCatalogAndStore.APP_BROTATO;
        Map<String, byte[]> modEntries = new LinkedHashMap<>();
        modEntries.put("mod_main.gd", "extends Node\\n".getBytes(StandardCharsets.UTF_8));
        File modZip = makeZip(new File(base, "better_hud.zip"), modEntries);
        store.importModZip(brotato, Uri.fromFile(modZip));
        List<SteaMuxCatalogAndStore.ModItem> mods = store.listInstalledMods(brotato);
        Set<String> validIds = new HashSet<>();
        validIds.add(mods.get(0).id);
        if (store.verifyAndSyncSelectedMods(brotato, validIds) != 1) {
            throw new AssertionError("verifyAndSyncSelectedMods did not verify Brotato mod!");
        }
        boolean missingModRejected = false;
        try {
            store.verifyAndSyncSelectedMods(brotato, Collections.singleton("non_existent_mod"));
        } catch (IOException expected) {
            missingModRejected = true;
        }
        if (!missingModRejected) {
            throw new AssertionError("verifyAndSyncSelectedMods accepted missing mod ID!");
        }

        // 5. Brotato empty & 2-DLC merge hygiene
        if (!store.readMergedDlcs(brotato).isEmpty() || store.hasValidBaseGameDepot(brotato)) {
            throw new AssertionError("Empty Brotato falsely marked installed!");
        }
        File depot = new File(store.gameRoot(brotato), "depot");
        depot.mkdirs();
        byte[] g35 = validGodotPck(1, 3, 5, 3);
        Files.write(new File(depot, "Brotato_Abyssal_Terrors.pck").toPath(), g35);
        if (store.hasValidBaseGameDepot(brotato)) {
            throw new AssertionError("DLC-only folder falsely marked Brotato installed!");
        }
        Files.write(new File(depot, "Brotato.pck").toPath(), g35);
        Files.write(new File(depot, "Brotato_NewDawn_DLC.pck").toPath(), g35);
        if (!store.hasValidBaseGameDepot(brotato) || store.scanAndMergeBrotatoDlcs().size() != 2) {
            throw new AssertionError("Brotato base + 2 DLC merge check failed!");
        }
        System.out.println("brotato_base_and_2dlc_merge=PASS");
    }

    static void deleteTreeQuiet(File f) {
        if (f == null || !f.exists()) return;
        if (f.isDirectory()) {
            File[] c = f.listFiles();
            if (c != null) for (File x : c) deleteTreeQuiet(x);
        }
        f.delete();
    }

    static Map<String, String> snapshotTree(File dir) throws Exception {
        Map<String, String> out = new TreeMap<>();
        if (!dir.isDirectory()) return out;
        Path root = dir.toPath();
        Files.walk(root).filter(Files::isRegularFile).forEach(p -> {
            try {
                out.put(root.relativize(p).toString().replace('\\\\', '/'),
                        Base64.getEncoder().encodeToString(Files.readAllBytes(p)));
            } catch (IOException ex) {
                throw new UncheckedIOException(ex);
            }
        });
        return out;
    }

    static void testBrotatoDamagedWithValidDlcAndDlcOrder(File base) throws Exception {
        byte[] g35 = validGodotPck(1, 3, 5, 3);
        for (boolean withValidDlc : new boolean[]{false, true}) {
            Context ctx = new Context(new File(base, withValidDlc ? "damaged_plus_dlc" : "damaged_only"));
            SteaMuxCatalogAndStore store = new SteaMuxCatalogAndStore(ctx);
            File depot = new File(store.gameRoot(SteaMuxCatalogAndStore.APP_BROTATO), "depot");
            depot.mkdirs();
            Files.write(new File(depot, "Brotato.pck").toPath(), g35);
            Files.writeString(new File(depot, "old-depot-marker.txt").toPath(), "must survive invalid imports");
            Map<String, String> before = snapshotTree(depot);

            Map<String, byte[]> entries = new LinkedHashMap<>();
            entries.put("Brotato.pck", Arrays.copyOf(g35, 16));
            if (withValidDlc) entries.put("Brotato_Abyssal_Terrors.pck", g35);
            File badZip = makeZip(new File(base, (withValidDlc ? "bad_plus_dlc" : "bad_only") + ".zip"), entries);
            boolean rejected = false;
            try {
                store.importGameZip(SteaMuxCatalogAndStore.APP_BROTATO, Uri.fromFile(badZip));
            } catch (IOException expected) {
                rejected = true;
            }
            Map<String, String> after = snapshotTree(depot);
            if (!rejected || !before.equals(after) || !store.hasValidBaseGameDepot(SteaMuxCatalogAndStore.APP_BROTATO)) {
                throw new AssertionError("Damaged Brotato.pck (withValidDlc=" + withValidDlc + ") was not rejected cleanly!");
            }
        }

        for (boolean baseFirst : new boolean[]{true, false}) {
            Context ctx = new Context(new File(base, baseFirst ? "base_then_dlc" : "dlc_then_base"));
            SteaMuxCatalogAndStore store = new SteaMuxCatalogAndStore(ctx);
            File depot = new File(store.gameRoot(SteaMuxCatalogAndStore.APP_BROTATO), "depot");
            Map<String, byte[]> baseMap = new LinkedHashMap<>();
            baseMap.put("Brotato.pck", g35);
            File baseZip = makeZip(new File(base, (baseFirst ? "b1" : "b2") + "_base.zip"), baseMap);
            Map<String, byte[]> dlcMap = new LinkedHashMap<>();
            dlcMap.put("Brotato_Abyssal_Terrors.pck", g35);
            File dlcZip = makeZip(new File(base, (baseFirst ? "b1" : "b2") + "_dlc.zip"), dlcMap);

            if (baseFirst) {
                store.importGameZip(SteaMuxCatalogAndStore.APP_BROTATO, Uri.fromFile(baseZip));
                store.importBrotatoDlcArchive(Uri.fromFile(dlcZip));
            } else {
                store.importBrotatoDlcArchive(Uri.fromFile(dlcZip));
                store.importGameZip(SteaMuxCatalogAndStore.APP_BROTATO, Uri.fromFile(baseZip));
            }
            File keptDlc = new File(depot, "Brotato_Abyssal_Terrors.pck");
            File manifest = new File(depot, SteaMuxCatalogAndStore.MERGED_DLC_MANIFEST_NAME);
            if (!store.hasValidBaseGameDepot(SteaMuxCatalogAndStore.APP_BROTATO)
                    || !keptDlc.isFile()
                    || !Arrays.equals(Files.readAllBytes(keptDlc.toPath()), g35)
                    || !manifest.isFile()
                    || store.readMergedDlcs(SteaMuxCatalogAndStore.APP_BROTATO).size() != 1) {
                throw new AssertionError("DLC order test failed for baseFirst=" + baseFirst);
            }
        }
        System.out.println("brotato_damaged_and_dlc_order=PASS");
    }

    static void testRc5BrotatoTruncatedPckAndMixedDlcAtomicity(File base) throws Exception {
        byte[] g35 = validGodotPck(1, 3, 5, 3);
        byte[] missingDir = missingDirGodotPck();

        // 1. All 6 Brotato invalid/truncated/mixed-DLC cases must leave existing depot + DLCs + manifest untouched!
        String[] cases = new String[]{
            "full_zip_bad_dlc",
            "append_bad_dlc_only",
            "append_valid_and_bad_dlcs",
            "full_zip_main_missing_directory",
            "full_zip_dlc_missing_directory",
            "append_dlc_missing_directory"
        };
        for (String mode : cases) {
            Context ctx = new Context(new File(base, mode));
            SteaMuxCatalogAndStore store = new SteaMuxCatalogAndStore(ctx);
            Map<String, byte[]> seed = new LinkedHashMap<>();
            seed.put("Brotato.pck", g35);
            seed.put("BrotatoAbyssalTerrors.pck", g35);
            store.importGameZip(SteaMuxCatalogAndStore.APP_BROTATO, Uri.fromFile(makeZip(new File(base, mode + "_seed.zip"), seed)));
            File depot = new File(store.gameRoot(SteaMuxCatalogAndStore.APP_BROTATO), "depot");
            Map<String, String> before = snapshotTree(depot);

            Map<String, byte[]> candidate = new LinkedHashMap<>();
            boolean additive = mode.startsWith("append_");
            if ("full_zip_bad_dlc".equals(mode)) {
                candidate.put("Brotato.pck", g35);
                candidate.put("BrotatoNewDawn.pck", "not-a-godot-pack".getBytes(StandardCharsets.UTF_8));
            } else if ("append_bad_dlc_only".equals(mode)) {
                candidate.put("BrotatoNewDawn.pck", "corrupt-dlc".getBytes(StandardCharsets.UTF_8));
            } else if ("append_valid_and_bad_dlcs".equals(mode)) {
                candidate.put("BrotatoNewDawn.pck", g35);
                candidate.put("BrotatoBroken_dlc.pck", "corrupt-second-dlc".getBytes(StandardCharsets.UTF_8));
            } else if ("full_zip_main_missing_directory".equals(mode)) {
                candidate.put("Brotato.pck", missingDir);
            } else if ("full_zip_dlc_missing_directory".equals(mode)) {
                candidate.put("Brotato.pck", g35);
                candidate.put("BrotatoNewDawn.pck", missingDir);
            } else if ("append_dlc_missing_directory".equals(mode)) {
                candidate.put("BrotatoNewDawn.pck", missingDir);
            }
            File candZip = makeZip(new File(base, mode + "_cand.zip"), candidate);
            boolean rejected = false;
            try {
                if (additive) store.importBrotatoDlcArchive(Uri.fromFile(candZip));
                else store.importGameZip(SteaMuxCatalogAndStore.APP_BROTATO, Uri.fromFile(candZip));
            } catch (IOException expected) {
                rejected = true;
            }
            Map<String, String> after = snapshotTree(depot);
            if (!rejected || !before.equals(after) || store.readMergedDlcs(SteaMuxCatalogAndStore.APP_BROTATO).size() != 1) {
                throw new AssertionError("RC5 Brotato guard failed in mode=" + mode + " rejected=" + rejected + " equal=" + before.equals(after));
            }
        }

        // 2. Nested DLC/Brotato_Abyssal_Terrors.pck preserved at its EXACT original path across subsequent base-only Brotato.pck re-import!
        Context nestedCtx = new Context(new File(base, "nested_dlc"));
        SteaMuxCatalogAndStore nestedStore = new SteaMuxCatalogAndStore(nestedCtx);
        File nestedDepot = new File(nestedStore.gameRoot(SteaMuxCatalogAndStore.APP_BROTATO), "depot");
        Map<String, byte[]> first = new LinkedHashMap<>();
        first.put("Brotato.pck", g35);
        first.put("DLC/Brotato_Abyssal_Terrors.pck", g35);
        nestedStore.importGameZip(SteaMuxCatalogAndStore.APP_BROTATO, Uri.fromFile(makeZip(new File(base, "nested_1.zip"), first)));
        Map<String, byte[]> second = new LinkedHashMap<>();
        second.put("Brotato.pck", g35);
        nestedStore.importGameZip(SteaMuxCatalogAndStore.APP_BROTATO, Uri.fromFile(makeZip(new File(base, "nested_2.zip"), second)));
        if (nestedStore.readMergedDlcs(SteaMuxCatalogAndStore.APP_BROTATO).size() != 1
                || !new File(nestedDepot, "DLC/Brotato_Abyssal_Terrors.pck").isFile()
                || new File(nestedDepot, "Brotato_Abyssal_Terrors.pck").exists()) {
            throw new AssertionError("Nested DLC was lost or duplicated at root on Android base reimport!");
        }

        // 3. RC6: Atomic commit of multiple valid DLCs + manifest (normal, second target read-only, manifest read-only)!
        byte[] g35v2 = validGodotPck(1, 3, 5, 4);
        for (String wmode : new String[]{"normal", "second_ro", "manifest_ro"}) {
            Context wctx = new Context(new File(base, "dlc_tx_" + wmode));
            SteaMuxCatalogAndStore wstore = new SteaMuxCatalogAndStore(wctx);
            Map<String, byte[]> wseed = new LinkedHashMap<>();
            wseed.put("Brotato.pck", g35);
            wseed.put("BrotatoNewDawn.pck", g35);
            wstore.importGameZip(SteaMuxCatalogAndStore.APP_BROTATO, Uri.fromFile(makeZip(new File(base, wmode + "_seed.zip"), wseed)));
            File wdepot = new File(wstore.gameRoot(SteaMuxCatalogAndStore.APP_BROTATO), "depot");
            File one = new File(wdepot, "BrotatoAbyssalTerrors.pck");
            File two = new File(wdepot, "BrotatoNewDawn.pck");
            File mf = new File(wdepot, SteaMuxCatalogAndStore.MERGED_DLC_MANIFEST_NAME);
            byte[] oldMf = Files.readAllBytes(mf.toPath());

            Map<String, byte[]> wupd = new LinkedHashMap<>();
            wupd.put("BrotatoAbyssalTerrors.pck", g35v2);
            wupd.put("BrotatoNewDawn.pck", g35v2);
            File updZip = makeZip(new File(base, wmode + "_upd.zip"), wupd);

            File blocked = "second_ro".equals(wmode) ? two : ("manifest_ro".equals(wmode) ? mf : null);
            if (blocked != null && (!blocked.setWritable(false, false) || blocked.canWrite())) {
                continue; // skip read-only check if running as root
            }
            boolean wrejected = false;
            String wreply = "";
            try {
                wreply = wstore.importBrotatoDlcArchive(Uri.fromFile(updZip));
            } catch (IOException expected) {
                wrejected = true;
            } finally {
                if (blocked != null) blocked.setWritable(true, true);
            }
            if ("normal".equals(wmode)) {
                if (wrejected || !one.isFile() || !Arrays.equals(Files.readAllBytes(one.toPath()), g35v2)
                        || !Arrays.equals(Files.readAllBytes(two.toPath()), g35v2)
                        || !Files.readString(mf.toPath()).contains("BrotatoAbyssalTerrors.pck")
                        || !wreply.contains("本次合并 2 个 DLC")) {
                    throw new AssertionError("Normal 2-DLC atomic commit failed: " + wreply);
                }
            } else {
                if (!wrejected || one.exists()
                        || !Arrays.equals(Files.readAllBytes(two.toPath()), g35)
                        || !Arrays.equals(Files.readAllBytes(mf.toPath()), oldMf)) {
                    throw new AssertionError("Read-only failure in " + wmode + " did not roll back byte-for-byte!");
                }
            }
        }

        // 4. RC7: >256 MiB (256 MiB + 1 B) equal-length first DLC overwritten before second DLC fails in read-only parent dir
        // must stream-rollback byte-for-byte without hitting any 256 MiB buffer cap!
        Context bigCtx = new Context(new File(base, "dlc_tx_over_256m"));
        SteaMuxCatalogAndStore bigStore = new SteaMuxCatalogAndStore(bigCtx);
        long over256m = (256L << 20) + 1L;
        File seedBigZip = new File(base, "over256_seed.zip");
        try (ZipOutputStream zos = new ZipOutputStream(new FileOutputStream(seedBigZip))) {
            zos.putNextEntry(new ZipEntry("Brotato.pck"));
            zos.write(g35);
            zos.closeEntry();
            zos.putNextEntry(new ZipEntry("BrotatoAbyssalTerrors.pck"));
            byte[] h1 = validGodotPck(1, 3, 5, 3);
            ByteBuffer.wrap(h1).order(ByteOrder.LITTLE_ENDIAN).putLong(120, over256m - 144L);
            zos.write(h1);
            byte[] zeros = new byte[65536];
            long rem = over256m - h1.length;
            while (rem > 0) { int c = (int) Math.min(zeros.length, rem); zos.write(zeros, 0, c); rem -= c; }
            zos.closeEntry();
        }
        bigStore.importGameZip(SteaMuxCatalogAndStore.APP_BROTATO, Uri.fromFile(seedBigZip));
        seedBigZip.delete();
        File bigDepot = new File(bigStore.gameRoot(SteaMuxCatalogAndStore.APP_BROTATO), "depot");
        File bigSub = new File(bigDepot, "DLC");
        bigSub.mkdirs();
        String beforeFirstSha = SteaMuxSelfUpdater.sha256HexOfFile(new File(bigDepot, "BrotatoAbyssalTerrors.pck"));
        String beforeMfSha = SteaMuxSelfUpdater.sha256HexOfFile(new File(bigDepot, SteaMuxCatalogAndStore.MERGED_DLC_MANIFEST_NAME));
        if (bigSub.setWritable(false, false) && !bigSub.canWrite()) {
            File updBigZip = new File(base, "over256_upd.zip");
            try (ZipOutputStream zos = new ZipOutputStream(new FileOutputStream(updBigZip))) {
                zos.putNextEntry(new ZipEntry("BrotatoAbyssalTerrors.pck"));
                byte[] h2 = validGodotPck(1, 3, 5, 4);
                ByteBuffer.wrap(h2).order(ByteOrder.LITTLE_ENDIAN).putLong(120, over256m - 144L);
                zos.write(h2);
                byte[] zeros = new byte[65536];
                long rem = over256m - h2.length;
                while (rem > 0) { int c = (int) Math.min(zeros.length, rem); zos.write(zeros, 0, c); rem -= c; }
                zos.closeEntry();
                zos.putNextEntry(new ZipEntry("DLC/BrotatoNewDawn.pck"));
                zos.write(g35v2);
                zos.closeEntry();
            }
            boolean bigRejected = false;
            try {
                bigStore.importBrotatoDlcArchive(Uri.fromFile(updBigZip));
            } catch (IOException expected) {
                bigRejected = true;
            } finally {
                bigSub.setWritable(true, true);
                updBigZip.delete();
            }
            String afterFirstSha = SteaMuxSelfUpdater.sha256HexOfFile(new File(bigDepot, "BrotatoAbyssalTerrors.pck"));
            String afterMfSha = SteaMuxSelfUpdater.sha256HexOfFile(new File(bigDepot, SteaMuxCatalogAndStore.MERGED_DLC_MANIFEST_NAME));
            if (!bigRejected || !beforeFirstSha.equals(afterFirstSha) || !beforeMfSha.equals(afterMfSha)
                    || new File(bigSub, "BrotatoNewDawn.pck").exists()) {
                throw new AssertionError("Over-256MiB equal-length DLC rollback failed!");
            }
        }
        deleteTreeQuiet(bigCtx.getFilesDir());
        System.out.println("rc5_brotato_pck_and_mixed_dlc=PASS");
    }

    static void testGuestClaimCollisionAndLegacyBackups(File base) throws Exception {
        SteaMuxKeystoreVault.activeSid = null;
        SteaMuxKeystoreVault.switchCountdown = -1;
        Context ctx = new Context(new File(base, "claim_and_legacy"));
        SteaMuxCatalogAndStore store = new SteaMuxCatalogAndStore(ctx);
        int id = SteaMuxCatalogAndStore.APP_CARD_SURVIVAL;

        // 1. Pre-manifest legacy backup under games/<id>/backups/<slot>/standard/AutoSave.json
        Path legacySlot = store.gameRoot(id).toPath().resolve("backups/20261201_010000_000_manual/standard");
        Files.createDirectories(legacySlot);
        Files.writeString(legacySlot.resolve("AutoSave.json"), "[1,3]");
        if (store.listBackups(id).size() != 1) {
            throw new AssertionError("Legacy unmanifested guest backup was not surfaced!");
        }
        SteaMuxKeystoreVault.activeSid = "10000000000000001";
        if (!store.hasUnassignedLegacyBackups(id) || store.exportUnassignedLegacyBackupsToZip(id) == null) {
            throw new AssertionError("Signed-in account could not detect/export unassigned legacy backup!");
        }

        // 2. Guest claim Mod directory collision must NOT mutate account standard saves or leave pre-backup!
        Context ctx2 = new Context(new File(base, "guest_collision"));
        SteaMuxCatalogAndStore store2 = new SteaMuxCatalogAndStore(ctx2);
        SteaMuxKeystoreVault.activeSid = null;
        Files.writeString(store2.savesDir(id, false).toPath().resolve("AutoSave.json"), "[1,1]");
        Files.writeString(store2.savesDir(id, true).toPath().resolve("occupied"), "data");
        SteaMuxKeystoreVault.activeSid = "10000000000000001";
        Files.writeString(store2.savesDir(id, false).toPath().resolve("AutoSave.json"), "[1,2]");
        Files.writeString(store2.savesDir(id, true).toPath().resolve("AutoSave.json"), "[2,2]");
        Path occDir = Files.createDirectories(store2.savesDir(id, true).toPath().resolve("occupied"));
        Files.writeString(occDir.resolve("keep.txt"), "preserve");
        boolean collisionRejected = false;
        try {
            store2.claimUnassignedLocalSavesToCurrentAccount(id);
        } catch (IOException expected) {
            collisionRejected = true;
        }
        if (!collisionRejected
                || !"[1,2]".equals(val(store2.savesDir(id, false).toPath().resolve("AutoSave.json")))
                || !"[2,2]".equals(val(store2.savesDir(id, true).toPath().resolve("AutoSave.json")))
                || !store2.listBackups(id).isEmpty()) {
            throw new AssertionError("Guest claim Mod collision mutated account saves or left backup!");
        }
        System.out.println("guest_claim_collision_and_legacy_backup=PASS");
    }

    static void testConcurrentOverlapChangingProviderAndLargeRoundtrip(File base) throws Exception {
        SteaMuxKeystoreVault.activeSid = "10000000000000001";
        SteaMuxKeystoreVault.switchCountdown = -1;
        int id = SteaMuxCatalogAndStore.APP_CARD_SURVIVAL;

        // 1 & 2: Overlap Standard + Mod imports AND changing ZIP provider after validation
        for (boolean mutateProvider : new boolean[]{false, true}) {
            Context ctx = new Context(new File(base, mutateProvider ? "provider_changed" : "overlap_imports"));
            SteaMuxCatalogAndStore store = new SteaMuxCatalogAndStore(ctx);
            Files.writeString(store.savesDir(id, false).toPath().resolve("AutoSave.json"), "[1,1]");
            Files.writeString(store.savesDir(id, true).toPath().resolve("AutoSave.json"), "[2,1]");

            Map<String, byte[]> m1 = new LinkedHashMap<>();
            m1.put("standard/AutoSave.json", "[1,2]".getBytes(StandardCharsets.UTF_8));
            File zipA = makeZip(new File(ctx.getFilesDir(), "A.zip"), m1);

            Map<String, byte[]> m2 = new LinkedHashMap<>();
            m2.put("modded/AutoSave.json", "[2,3]".getBytes(StandardCharsets.UTF_8));
            File zipB = makeZip(new File(ctx.getFilesDir(), "B.zip"), m2);

            ContentResolver resolver = ctx.getContentResolver();
            resolver.slowPath = zipA.getPath();
            ExecutorService pool = Executors.newFixedThreadPool(2);
            try {
                Future<Integer> fut = pool.submit(() -> store.importSaveZip(id, Uri.fromFile(zipA)));
                if (!resolver.waiting.await(5, TimeUnit.SECONDS)) {
                    throw new AssertionError("Expected second openInputStream barrier!");
                }
                try {
                    if (mutateProvider) {
                        Map<String, byte[]> broken = new LinkedHashMap<>();
                        broken.put("modded/AutoSave.json", "{".getBytes(StandardCharsets.UTF_8));
                        makeZip(zipA, broken);
                    } else {
                        store.importSaveZip(id, Uri.fromFile(zipB));
                    }
                } finally {
                    resolver.proceed.countDown();
                }
                boolean firstFailed = false;
                try {
                    fut.get();
                } catch (ExecutionException ex) {
                    firstFailed = true;
                }
                String actualStd = val(store.savesDir(id, false).toPath().resolve("AutoSave.json"));
                String actualMod = val(store.savesDir(id, true).toPath().resolve("AutoSave.json"));
                if (mutateProvider) {
                    if (!firstFailed || !"[1,1]".equals(actualStd) || !"[2,1]".equals(actualMod)) {
                        throw new AssertionError("Changed ZIP provider was not rejected cleanly: " + actualStd + "," + actualMod);
                    }
                } else {
                    if (firstFailed || !"[1,2]".equals(actualStd) || !"[2,3]".equals(actualMod)) {
                        throw new AssertionError("Overlapping Standard+Mod imports lost update: " + actualStd + "," + actualMod);
                    }
                }
            } finally {
                pool.shutdownNow();
            }
        }

        // 3: Single-read UI snapshot flow + generation guard
        Context snapCtx = new Context(new File(base, "single_read_ui"));
        SteaMuxCatalogAndStore snapStore = new SteaMuxCatalogAndStore(snapCtx);
        Files.writeString(snapStore.savesDir(id, false).toPath().resolve("AutoSave.json"), "[1,0]");
        Map<String, byte[]> uiMap = new LinkedHashMap<>();
        uiMap.put("standard/AutoSave.json", "[1,9]".getBytes(StandardCharsets.UTF_8));
        File uiZip = makeZip(new File(snapCtx.getFilesDir(), "ui.zip"), uiMap);
        snapCtx.getContentResolver().totalOpens = 0;
        SteaMuxCatalogAndStore.ZipSaveInspection uiInsp = snapStore.inspectSaveZipForAccount(id, "10000000000000001", Uri.fromFile(uiZip));
        // Overwrite original file on disk AFTER preview: importInspectedSaveZip must use the pinned snapshot without re-opening Uri!
        Files.writeString(uiZip.toPath(), "corrupted-after-preview");
        snapStore.importInspectedSaveZip(id, "10000000000000001", Uri.fromFile(uiZip), uiInsp);
        if (snapCtx.getContentResolver().totalOpens != 1
                || !"[1,9]".equals(val(snapStore.savesDir(id, false).toPath().resolve("AutoSave.json")))) {
            throw new AssertionError("UI snapshot import re-opened Uri or failed!");
        }

        // 4: 65 + 65 MiB (130 MiB) exported ZIP reinspection & reimport
        Context largeCtx = new Context(new File(base, "large_130m"));
        SteaMuxCatalogAndStore largeStore = new SteaMuxCatalogAndStore(largeCtx);
        int dstGame = SteaMuxCatalogAndStore.APP_DST;
        byte[] oneMiB = new byte[1024 * 1024];
        oneMiB[0] = 0x4B;
        for (boolean mod : new boolean[]{false, true}) {
            Path dir = Files.createDirectories(largeStore.savesDir(dstGame, mod).toPath().resolve("Cluster_1/Master/save/session/local"));
            for (int i = 0; i < 65; i++) {
                Files.write(dir.resolve(String.format(Locale.US, "%010d", i)), oneMiB);
            }
        }
        File exported130 = largeStore.exportSavesToZip(dstGame);
        SteaMuxCatalogAndStore.ZipSaveInspection largeInsp = largeStore.inspectSaveZip(Uri.fromFile(exported130));
        if (largeInsp.fileCount != 130 || largeStore.importSaveZip(dstGame, Uri.fromFile(exported130)) != 130) {
            throw new AssertionError("65+65 MiB exported ZIP failed reinspection or reimport!");
        }
        System.out.println("concurrent_provider_and_130m_roundtrip=PASS");
    }

    public static void main(String[] args) throws Exception {
        File root = new File(args[0]);
        testSts2GameZipProtection(new File(root, "sts2_game"));
        testRestore10SlotsWithSourcePreserved(new File(root, "r9"), 9, false);
        testRestore10SlotsWithSourcePreserved(new File(root, "r10_new"), 10, true);
        testRestore10SlotsWithSourcePreserved(new File(root, "r10_old"), 10, false);
        testIncompleteAndTamperedBackupsFailClosed(new File(root, "tamper"));
        testAccountSwitchRaceAndGuestClaim(new File(root, "acct_race"));
        testSaveImportAtomicityAndModVerify(new File(root, "import_mod"));
        testBrotatoDamagedWithValidDlcAndDlcOrder(new File(root, "brotato_rc4"));
        testRc5BrotatoTruncatedPckAndMixedDlcAtomicity(new File(root, "brotato_rc5"));
        testGuestClaimCollisionAndLegacyBackups(new File(root, "claim_rc4"));
        testConcurrentOverlapChangingProviderAndLargeRoundtrip(new File(root, "conc_rc4"));
        testSmapiDepsWrapperFlattenAndFailureRollback(new File(root, "smapi_rc8"));
        testV102AuthPersistenceTokenRenewalAndModUx(new File(root, "v102_auth_mod"));
    }

    static String makeFakeJwt(String sub, long expEpochSeconds) {
        String hdr = java.util.Base64.getUrlEncoder().withoutPadding()
                .encodeToString("{\\"alg\\":\\"none\\"}".getBytes(StandardCharsets.UTF_8));
        String pay = java.util.Base64.getUrlEncoder().withoutPadding()
                .encodeToString(("{\\"sub\\":\\"" + sub + "\\",\\"exp\\":" + expEpochSeconds + "}").getBytes(StandardCharsets.UTF_8));
        return hdr + "." + pay + ".sig";
    }

    static void testV102AuthPersistenceTokenRenewalAndModUx(File base) throws Exception {
        SteaMuxKeystoreVault.resetTestVault();
        SteaMuxCatalogAndStore.clearSessionStateForTests();
        SteaMuxNexusClient.clearSessionStateForTests();
        Context ctx = new Context(new File(base, "auth_env"));
        SteaMuxCatalogAndStore store = new SteaMuxCatalogAndStore(ctx);
        SteaMuxNexusClient nexus = new SteaMuxNexusClient(ctx);

        // 1. keepSignedIn = false -> SessionOnly in memory, cleared across cold restart
        int modeSession = store.saveAuthenticatedSteamSession("76561198011112222", "alice_steam", "tok_init", "rt_init", false);
        if (modeSession != SteaMuxCatalogAndStore.STEAM_AUTH_SESSION_ONLY
                || !store.isSteamSignedIn()
                || SteaMuxKeystoreVault.activeSid != null) {
            throw new AssertionError("keepSignedIn=false wrote to persistent vault or wrong state!");
        }
        SteaMuxNexusClient.AccountStatus nxSession = nexus.saveValidatedCredentials("nx_session_key_1234", "AliceNexus", true, false);
        if (nxSession.authState != SteaMuxNexusClient.AUTH_SESSION_ONLY || !nxSession.authorized) {
            throw new AssertionError("Nexus keepSignedIn=false did not report AUTH_SESSION_ONLY!");
        }
        // Simulate cold restart clearing process memory
        SteaMuxCatalogAndStore.clearSessionStateForTests();
        SteaMuxNexusClient.clearSessionStateForTests();
        if (store.isSteamSignedIn() || nexus.getAccountStatus().authorized) {
            throw new AssertionError("SessionOnly credentials survived simulated cold restart!");
        }

        // 2. Keystore write failure -> honest fallback to SessionOnly (never silently claims persistent save!)
        SteaMuxKeystoreVault.simulateWriteFail = true;
        int fallbackMode = store.saveAuthenticatedSteamSession("76561198011112222", "alice_steam", "tok_fb", "rt_fb", true);
        SteaMuxNexusClient.AccountStatus nxFallback = nexus.saveValidatedCredentials("nx_fb_key_1234", "AliceNexus", false, true);
        SteaMuxKeystoreVault.simulateWriteFail = false;
        if (fallbackMode != SteaMuxCatalogAndStore.STEAM_AUTH_SESSION_ONLY || !store.didSteamPersistenceFallback()
                || nxFallback.authState != SteaMuxNexusClient.AUTH_SESSION_ONLY || !nxFallback.persistenceFallback) {
            throw new AssertionError("Vault write failure did not fall back honestly to SessionOnly with warning flag!");
        }
        SteaMuxCatalogAndStore.clearSessionStateForTests();
        SteaMuxNexusClient.clearSessionStateForTests();

        // 3. keepSignedIn = true -> SavedPersistent + TemporarilyLocked same-instance unlock recovery + independent sign-out!
        long nowSec = System.currentTimeMillis() / 1000L;
        String expiredAccess = makeFakeJwt("76561198011112222", nowSec - 600L);
        String validRefresh = makeFakeJwt("76561198011112222", nowSec + 86400L * 180L);
        int savedMode = store.saveAuthenticatedSteamSession("76561198011112222", "alice_steam", expiredAccess, validRefresh, true);
        SteaMuxNexusClient.AccountStatus nxSaved = nexus.saveValidatedCredentials("nx_persisted_key_9999", "AliceNexus", true, true);
        if (savedMode != SteaMuxCatalogAndStore.STEAM_AUTH_SAVED_PERSISTENT || store.didSteamPersistenceFallback()
                || nxSaved.authState != SteaMuxNexusClient.AUTH_SAVED_PERSISTENT || nxSaved.persistenceFallback) {
            throw new AssertionError("Normal keepSignedIn=true did not persist cleanly!");
        }

        // Simulate device Keystore locked -> SAME store & nexus instances report TemporarilyLocked, then recover once unlocked!
        SteaMuxKeystoreVault.simulateLocked = true;
        if (store.getSteamAuthState() != SteaMuxCatalogAndStore.STEAM_AUTH_TEMPORARILY_LOCKED
                || nexus.getAccountStatus().authState != SteaMuxNexusClient.AUTH_TEMPORARILY_LOCKED) {
            throw new AssertionError("Locked Keystore did not report TEMPORARILY_LOCKED!");
        }
        SteaMuxKeystoreVault.simulateLocked = false;
        if (store.getSteamAuthState() != SteaMuxCatalogAndStore.STEAM_AUTH_SAVED_PERSISTENT
                || !store.isSteamSignedIn()
                || nexus.getAccountStatus().authState != SteaMuxNexusClient.AUTH_SAVED_PERSISTENT
                || !nexus.getAccountStatus().authorized) {
            throw new AssertionError("Same-instance unlock recovery failed on Android!");
        }

        // 4. Real AccessToken renewal via GenerateAccessTokenForApp/v1/ + expired RefreshToken re-auth prompt
        final String freshMintedAccess = makeFakeJwt("76561198011112222", nowSec + 3600L);
        SteaMuxAndroidSteamAuth.setTransportOverrideForTests((method, urlStr, formBody) -> {
            if (urlStr.contains("GenerateAccessTokenForApp")) {
                return new SteaMuxAndroidSteamAuth.HttpResponse(200, 1, "{\\"access_token\\":\\"" + freshMintedAccess + "\\"}");
            }
            return new SteaMuxAndroidSteamAuth.HttpResponse(500, 2, "{}");
        });
        String renewed = store.ensureFreshSteamAccessToken();
        if (!freshMintedAccess.equals(renewed)) {
            throw new AssertionError("Expected renewed AccessToken, got: " + renewed);
        }

        // Independent sign-out: signing out Nexus must leave Steam signed in!
        nexus.signOut();
        if (nexus.getAccountStatus().authorized || !store.isSteamSignedIn()) {
            throw new AssertionError("Nexus sign-out affected Steam session!");
        }
        nexus.saveValidatedCredentials("nx_persisted_key_9999", "AliceNexus", true, true);

        // Expired/revoked RefreshToken (EResult 27 Expired) clears Steam tokens, keeps last account name, and leaves Nexus untouched!
        String nearExpiredAccess = makeFakeJwt("76561198011112222", nowSec + 10L);
        store.saveAuthenticatedSteamSession("76561198011112222", "alice_steam", nearExpiredAccess, validRefresh, true);
        SteaMuxAndroidSteamAuth.setTransportOverrideForTests((method, urlStr, formBody) ->
                new SteaMuxAndroidSteamAuth.HttpResponse(401, 27, "{}"));
        String afterRevoke = store.ensureFreshSteamAccessToken();
        SteaMuxAndroidSteamAuth.setTransportOverrideForTests(null);
        if (afterRevoke != null || store.isSteamSignedIn() || !store.consumeSteamTokenExpiredFlag()
                || !"alice_steam".equals(store.getLastSteamAccountName())
                || !nexus.getAccountStatus().authorized) {
            throw new AssertionError("Revoked Steam RefreshToken did not trigger clean re-auth or touched Nexus!");
        }

        // 5. Concise incomplete mod error ("模组包不完整，已保留旧版") & isModRecoveryPending == true while marker unreadable
        int app = SteaMuxCatalogAndStore.APP_STARDEW;
        Map<String, byte[]> goodMod = new LinkedHashMap<>();
        goodMod.put("Good/manifest.json", "{\\"Name\\":\\"Good\\",\\"Version\\":\\"1.0.0\\",\\"UniqueID\\":\\"Good.Mod\\",\\"EntryDll\\":\\"g.dll\\"}".getBytes(StandardCharsets.UTF_8));
        goodMod.put("Good/g.dll", new byte[]{0x4D, 0x5A, 1});
        store.importModZipFile(app, makeZip(new File(base, "good.zip"), goodMod), null, 0);

        Map<String, byte[]> badMod = new LinkedHashMap<>();
        badMod.put("Good/manifest.json", "{\\"Name\\":\\"Good\\",\\"Version\\":\\"2.0.0\\",\\"UniqueID\\":\\"Good.Mod\\",\\"EntryDll\\":\\"missing.dll\\"}".getBytes(StandardCharsets.UTF_8));
        String errMsg = "";
        try {
            store.importModZipFile(app, makeZip(new File(base, "bad_inc.zip"), badMod), null, 0);
        } catch (IOException ex) {
            errMsg = ex.getMessage();
        }
        if (errMsg == null || !errMsg.startsWith("模组包不完整，已保留旧版")) {
            throw new AssertionError("Expected concise '模组包不完整，已保留旧版' error, got: " + errMsg);
        }

        File pendingMarker = new File(new File(store.gameRoot(app), "mods"), ".steamux-pending-tx.txt");
        Files.writeString(pendingMarker.toPath(), "STATE=PENDING\\nBATCH=b1\\nCREATED=\\nUPGRADED=Good.Mod\\n");
        if (pendingMarker.setReadable(false, false) && !pendingMarker.canRead()) {
            try {
                if (!store.isModRecoveryPending(app)) {
                    throw new AssertionError("isModRecoveryPending returned false while pending tx marker was unreadable!");
                }
            } finally {
                pendingMarker.setReadable(true, true);
            }
        }
        pendingMarker.delete();

        // 6. RC2: Atomic single-record Nexus & Steam switch + delete failure honesty + 401 revoked key cleanup!
        nexus.saveValidatedCredentials("nx_key_A_123456", "Sample A", true, true);
        store.saveAuthenticatedSteamSession("76561198011112222", "SampleSteamA", freshMintedAccess, validRefresh, true);

        // Read-only vault during switch (both write & delete fail): MUST preserve Sample A consistently across active & fresh instances!
        SteaMuxKeystoreVault.simulateWriteFail = true;
        SteaMuxKeystoreVault.simulateDeleteFail = true;
        SteaMuxNexusClient.AccountStatus roSwitch = nexus.saveValidatedCredentials("nx_key_B_999999", "Sample B", false, true);
        int roSteamSwitch = store.saveAuthenticatedSteamSession("76561198099998888", "SampleSteamB", freshMintedAccess, validRefresh, true);
        boolean nxDelOk = nexus.signOut();
        boolean stDelOk = store.signOutSteam();
        SteaMuxKeystoreVault.simulateWriteFail = false;
        SteaMuxKeystoreVault.simulateDeleteFail = false;
        SteaMuxNexusClient freshNexus = new SteaMuxNexusClient(ctx);
        SteaMuxCatalogAndStore freshStore = new SteaMuxCatalogAndStore(ctx);
        if (nxDelOk || stDelOk
                || roSwitch.authState != SteaMuxNexusClient.AUTH_SAVED_PERSISTENT || !roSwitch.persistenceFallback
                || roSteamSwitch != SteaMuxCatalogAndStore.STEAM_AUTH_SAVED_PERSISTENT
                || !"Sample A".equals(freshNexus.getAccountStatus().userName) || !freshNexus.getAccountStatus().isPremium
                || !"76561198011112222".equals(freshStore.getSteamId64()) || !"SampleSteamA".equals(freshStore.getSteamAccountLabel())) {
            throw new AssertionError("RC2 Android read-only switch or failed signOut caused split/dishonest identity!");
        }

        // Revoked Nexus API key returning HTTP 401 on re-validation MUST clear stale stored binding!
        SteaMuxNexusClient.setTransportOverrideForTests((u, k) -> new SteaMuxNexusClient.HttpResponse(401, "{}"));
        boolean caught401 = false;
        try {
            nexus.validateAndSaveApiKey("nx_key_A_123456", true);
        } catch (IOException expected) {
            caught401 = true;
        }
        SteaMuxNexusClient.setTransportOverrideForTests(null);
        if (!caught401 || nexus.getAccountStatus().authorized || new SteaMuxNexusClient(ctx).getAccountStatus().authorized) {
            throw new AssertionError("RC2 Android 401 revoked Nexus API key left stale local binding intact!");
        }

        // 7. RC2: End-to-end SteaMuxAndroidWorkshopDownloader topological install (direct UGC prerequisite + encrypted SteamPipe DepotManifest + ownership denial)!
        store.saveAuthenticatedSteamSession("76561198011112222", "SampleSteamA", freshMintedAccess, validRefresh, true);
        final byte[] depotKey = new byte[32];
        for (int i = 0; i < 32; i++) depotKey[i] = (byte) (0x21 + i);

        // Build direct UGC ZIP for prerequisite child 3428910011 ("BaseLib")
        ByteArrayOutputStream childZipBos = new ByteArrayOutputStream();
        try (ZipOutputStream zos = new ZipOutputStream(childZipBos)) {
            zos.putNextEntry(new ZipEntry("mod_manifest.json"));
            zos.write("{\\"id\\":\\"BaseLib\\",\\"name\\":\\"BaseLib\\",\\"version\\":\\"1.2.0\\"}".getBytes(StandardCharsets.UTF_8));
            zos.closeEntry();
            zos.putNextEntry(new ZipEntry("BaseLib.dll"));
            zos.write(new byte[]{0x4D, 0x5A, 0x11, 0x22});
            zos.closeEntry();
        }
        final byte[] childUgcBytes = childZipBos.toByteArray();

        // Build encrypted-filename SteamPipe DepotManifest + AES-256 ZIP chunk for root 3429150220 ("Minty Spire 2")
        final byte[] rootManifestFilePlain = "{\\"id\\":\\"MintySpire2\\",\\"name\\":\\"Minty Spire 2\\",\\"version\\":\\"2.0.1\\"}".getBytes(StandardCharsets.UTF_8);
        final byte[] rootFileSha1 = java.security.MessageDigest.getInstance("SHA-1").digest(rootManifestFilePlain);
        final int rootAdler = SteaMuxAndroidWorkshopDownloader.computeSteamAdlerHash(rootManifestFilePlain, 0, rootManifestFilePlain.length);
        final byte[] chunkSha = new byte[20];
        for (int i = 0; i < 20; i++) chunkSha[i] = (byte) (0xA0 + i);

        ByteArrayOutputStream chunkZipBos = new ByteArrayOutputStream();
        try (ZipOutputStream zos = new ZipOutputStream(chunkZipBos)) {
            zos.putNextEntry(new ZipEntry("0"));
            zos.write(rootManifestFilePlain);
            zos.closeEntry();
        }
        final byte[] encryptedChunkBytes = aesEncryptSteamForTest(chunkZipBos.toByteArray(), depotKey);
        final String encryptedFileNameB64 = java.util.Base64.getEncoder().encodeToString(
                aesEncryptSteamForTest("MintySpire2/mod_manifest.json\\0".getBytes(StandardCharsets.UTF_8), depotKey));
        final byte[] depotManifestZipBytes = buildTestDepotManifestZip(
                encryptedFileNameB64, rootManifestFilePlain.length, rootFileSha1, chunkSha, rootAdler, encryptedChunkBytes.length);

        SteaMuxAndroidWorkshopDownloader.setTestTransportFactory((c, sid, acct, accTok, refTok) ->
                new SteaMuxAndroidWorkshopDownloader.WorkshopTransport() {
                    @Override
                    public List<SteaMuxAndroidWorkshopDownloader.ResolvedItemMeta> fetchPublishedDetails(int aId, List<String> ids) {
                        List<SteaMuxAndroidWorkshopDownloader.ResolvedItemMeta> out = new ArrayList<>();
                        for (String qid : ids) {
                            if ("3429150220".equals(qid)) {
                                out.add(new SteaMuxAndroidWorkshopDownloader.ResolvedItemMeta(
                                        "3429150220", aId, "Minty Spire 2", "", 7788990011L,
                                        Collections.singletonList("3428910011")));
                            } else if ("3428910011".equals(qid)) {
                                out.add(new SteaMuxAndroidWorkshopDownloader.ResolvedItemMeta(
                                        "3428910011", aId, "BaseLib", "https://images.steamusercontent.com/ugc/baselib.zip", 0L,
                                        Collections.<String>emptyList()));
                            }
                        }
                        return out;
                    }
                    @Override
                    public byte[] downloadDirectUgcUrl(String fileUrl) { return childUgcBytes; }
                    @Override
                    public byte[] requestDepotDecryptionKey(int aId, int dId, String title) throws Exception {
                        if (aId == 999999) {
                            throw new SteaMuxAndroidWorkshopDownloader.WorkshopOwnershipException("未拥有游戏");
                        }
                        return depotKey;
                    }
                    @Override
                    public List<SteaMuxAndroidWorkshopDownloader.CdnServerCandidate> fetchSteamPipeServers(Integer cellId) {
                        if (cellId == null) {
                            // Default cell returns only China-only / HTTP servers -> forces APAC cell fallback!
                            return Arrays.asList(
                                    new SteaMuxAndroidWorkshopDownloader.CdnServerCandidate("cn.steamcontent.com", true, 443, false, true, 1f, Collections.<Integer>emptyList()),
                                    new SteaMuxAndroidWorkshopDownloader.CdnServerCandidate("plain.steamcontent.com", false, 80, false, false, 1f, Collections.<Integer>emptyList()));
                        }
                        if (cellId == 33) {
                            return Collections.singletonList(
                                    new SteaMuxAndroidWorkshopDownloader.CdnServerCandidate("tyo1.steamcontent.com", true, 443, false, false, 5f, Collections.<Integer>emptyList()));
                        }
                        return Collections.emptyList();
                    }
                    @Override
                    public long requestManifestCode(int aId, int dId, long mId, String br) { return 55667788L; }
                    @Override
                    public String requestCdnAuthToken(int aId, int dId, String host) { return "?token=ok"; }
                    @Override
                    public byte[] downloadCdnBytes(String httpsUrl) throws Exception {
                        if (!httpsUrl.startsWith("https://tyo1.steamcontent.com/depot/")) {
                            throw new IOException("Unexpected CDN host: " + httpsUrl);
                        }
                        if (!httpsUrl.contains("token=ok")) {
                            throw new IOException("Auth token required");
                        }
                        if (httpsUrl.contains("/manifest/")) return depotManifestZipBytes;
                        if (httpsUrl.contains("/chunk/")) return encryptedChunkBytes;
                        throw new IOException("Unknown path: " + httpsUrl);
                    }
                    @Override
                    public void close() {}
                });
        try {
            List<String> installedWs = SteaMuxAndroidWorkshopDownloader.downloadAndInstallWorkshopMod(
                    ctx, store, SteaMuxCatalogAndStore.APP_STS2, "3429150220", null);
            Map<String, Integer> wsStates = store.getAllWorkshopModStates(SteaMuxCatalogAndStore.APP_STS2);
            if (installedWs.size() != 2
                    || !"BaseLib".equals(installedWs.get(0))
                    || !"Minty Spire 2".equals(installedWs.get(1))
                    || !Integer.valueOf(1).equals(wsStates.get("3428910011"))
                    || !Integer.valueOf(1).equals(wsStates.get("3429150220"))) {
                throw new AssertionError("RC2 Android Workshop downloader topological install failed: " + installedWs + " states=" + wsStates);
            }

            // RC3-A: Disabling prerequisite BaseLib (3428910011) MUST mark dependent Minty Spire 2 (3429150220) as state 2 (missing/disabled prerequisite)!
            store.setSingleModEnabled(SteaMuxCatalogAndStore.APP_STS2, "BaseLib", false);
            Map<String, Integer> wsAfterBaseOff = store.getAllWorkshopModStates(SteaMuxCatalogAndStore.APP_STS2);
            if (!Integer.valueOf(3).equals(wsAfterBaseOff.get("3428910011"))
                    || !Integer.valueOf(2).equals(wsAfterBaseOff.get("3429150220"))) {
                throw new AssertionError("RC3 disabling prerequisite did not mark root state=2: " + wsAfterBaseOff);
            }

            // RC3-B: Explicit Master OFF + BaseLib OFF MUST stay preserved after reinstalling Workshop graph!
            store.setModsMasterEnabled(SteaMuxCatalogAndStore.APP_STS2, false);
            SteaMuxAndroidWorkshopDownloader.downloadAndInstallWorkshopMod(
                    ctx, store, SteaMuxCatalogAndStore.APP_STS2, "3429150220", null);
            if (store.isModsMasterEnabled(SteaMuxCatalogAndStore.APP_STS2)
                    || store.isSingleModSelected(SteaMuxCatalogAndStore.APP_STS2, "BaseLib")) {
                throw new AssertionError("RC3 Workshop reinstall overrode user Master OFF or BaseLib OFF!");
            }
            store.setModsMasterEnabled(SteaMuxCatalogAndStore.APP_STS2, true);
            store.setSingleModEnabled(SteaMuxCatalogAndStore.APP_STS2, "BaseLib", true);
        } finally {
            SteaMuxAndroidWorkshopDownloader.setTestTransportFactory(null);
        }

        // RC3-C: Multi-item Workshop atomic rollback (2000 v1 + 1000 v1 -> upgrade to v2 where 1000 fails transfer -> BOTH stay v1 + config kept),
        // pre-download ownership check (0 prerequisites committed on depot rejection), cycle rejection, and plain-text payload rejection!
        Context wsAtomicCtx = new Context(new File(base, "rc3_ws_atomic"));
        SteaMuxCatalogAndStore wsAtomicStore = new SteaMuxCatalogAndStore(wsAtomicCtx);
        wsAtomicStore.saveAuthenticatedSteamSession("76561198011111111", "SampleSteamA", freshMintedAccess, validRefresh, true);
        final Map<String, SteaMuxAndroidWorkshopDownloader.ResolvedItemMeta> mockMeta = new LinkedHashMap<>();
        final Map<String, byte[]> mockUgc = new HashMap<>();
        final String[] failId = new String[]{""};
        final boolean[] denyDepot = new boolean[]{false};
        final List<String> wsCalls = new ArrayList<>();
        SteaMuxAndroidWorkshopDownloader.setTestTransportFactory((c, sid, acct, accTok, refTok) ->
                new SteaMuxAndroidWorkshopDownloader.WorkshopTransport() {
                    @Override
                    public List<SteaMuxAndroidWorkshopDownloader.ResolvedItemMeta> fetchPublishedDetails(int aId, List<String> ids) {
                        List<SteaMuxAndroidWorkshopDownloader.ResolvedItemMeta> out = new ArrayList<>();
                        for (String id : ids) {
                            SteaMuxAndroidWorkshopDownloader.ResolvedItemMeta m = mockMeta.get(id);
                            if (m != null) out.add(m);
                        }
                        return out;
                    }
                    @Override
                    public byte[] downloadDirectUgcUrl(String fileUrl) throws Exception {
                        String id = fileUrl.substring(fileUrl.lastIndexOf('/') + 1);
                        wsCalls.add(id);
                        if (id.equals(failId[0])) throw new IOException("interrupted");
                        return mockUgc.get(id);
                    }
                    @Override
                    public byte[] requestDepotDecryptionKey(int aId, int dId, String title) throws Exception {
                        wsCalls.add("auth");
                        if (denyDepot[0]) throw new SteaMuxAndroidWorkshopDownloader.WorkshopOwnershipException("denied");
                        return depotKey;
                    }
                    @Override public List<SteaMuxAndroidWorkshopDownloader.CdnServerCandidate> fetchSteamPipeServers(Integer cell) { return Collections.emptyList(); }
                    @Override public long requestManifestCode(int a, int d, long m, String b) { return 0L; }
                    @Override public String requestCdnAuthToken(int a, int d, String h) { return ""; }
                    @Override public byte[] downloadCdnBytes(String u) { return new byte[0]; }
                    @Override public void close() {}
                });
        try {
            // 1) Prerequisite 2000 + depot root 1000 with ownership denial -> 0 items installed & 0 UGC downloads!
            ByteArrayOutputStream b1 = new ByteArrayOutputStream();
            try (ZipOutputStream z = new ZipOutputStream(b1)) {
                z.putNextEntry(new ZipEntry("mod_manifest.json"));
                z.write("{\\"id\\":\\"QA.base\\",\\"name\\":\\"base\\",\\"version\\":\\"1\\"}".getBytes(StandardCharsets.UTF_8));
                z.closeEntry();
                z.putNextEntry(new ZipEntry("payload.txt"));
                z.write("1".getBytes(StandardCharsets.UTF_8));
                z.closeEntry();
            }
            mockUgc.put("2000", b1.toByteArray());
            mockMeta.put("2000", new SteaMuxAndroidWorkshopDownloader.ResolvedItemMeta("2000", SteaMuxCatalogAndStore.APP_STS2, "base", "https://qa.steamcontent.com/ugc/2000", 0L, Collections.<String>emptyList()));
            mockMeta.put("1000", new SteaMuxAndroidWorkshopDownloader.ResolvedItemMeta("1000", SteaMuxCatalogAndStore.APP_STS2, "root", "", 77L, Collections.singletonList("2000")));
            denyDepot[0] = true;
            boolean ownDenied = false;
            try {
                SteaMuxAndroidWorkshopDownloader.downloadAndInstallWorkshopMod(wsAtomicCtx, wsAtomicStore, SteaMuxCatalogAndStore.APP_STS2, "1000", null);
            } catch (SteaMuxAndroidWorkshopDownloader.WorkshopOwnershipException expected) {
                ownDenied = true;
            }
            if (!ownDenied || !wsAtomicStore.getAllWorkshopModStates(SteaMuxCatalogAndStore.APP_STS2).isEmpty() || wsCalls.contains("2000")) {
                throw new AssertionError("RC3 ownership denial left prerequisite installed or downloaded: calls=" + wsCalls + " states=" + wsAtomicStore.getAllWorkshopModStates(SteaMuxCatalogAndStore.APP_STS2));
            }

            // 2) Install base v1 + root v1, then interrupt root v2 -> BOTH base and root MUST remain v1!
            denyDepot[0] = false;
            ByteArrayOutputStream r1 = new ByteArrayOutputStream();
            try (ZipOutputStream z = new ZipOutputStream(r1)) {
                z.putNextEntry(new ZipEntry("mod_manifest.json"));
                z.write("{\\"id\\":\\"QA.root\\",\\"name\\":\\"root\\",\\"version\\":\\"1\\"}".getBytes(StandardCharsets.UTF_8));
                z.closeEntry();
                z.putNextEntry(new ZipEntry("payload.txt"));
                z.write("1".getBytes(StandardCharsets.UTF_8));
                z.closeEntry();
            }
            mockUgc.put("1000", r1.toByteArray());
            mockMeta.put("1000", new SteaMuxAndroidWorkshopDownloader.ResolvedItemMeta("1000", SteaMuxCatalogAndStore.APP_STS2, "root", "https://qa.steamcontent.com/ugc/1000", 0L, Collections.singletonList("2000")));
            SteaMuxAndroidWorkshopDownloader.downloadAndInstallWorkshopMod(wsAtomicCtx, wsAtomicStore, SteaMuxCatalogAndStore.APP_STS2, "1000", null);
            File basePayload = new File(wsAtomicStore.gameRoot(SteaMuxCatalogAndStore.APP_STS2), "mods/QA.base/payload.txt");
            File baseCfg = new File(wsAtomicStore.gameRoot(SteaMuxCatalogAndStore.APP_STS2), "mods/QA.base/config.json");
            java.nio.file.Files.write(baseCfg.toPath(), "player-choice".getBytes(StandardCharsets.UTF_8));

            ByteArrayOutputStream b2 = new ByteArrayOutputStream();
            try (ZipOutputStream z = new ZipOutputStream(b2)) {
                z.putNextEntry(new ZipEntry("mod_manifest.json"));
                z.write("{\\"id\\":\\"QA.base\\",\\"name\\":\\"base\\",\\"version\\":\\"2\\"}".getBytes(StandardCharsets.UTF_8));
                z.closeEntry();
                z.putNextEntry(new ZipEntry("payload.txt"));
                z.write("2".getBytes(StandardCharsets.UTF_8));
                z.closeEntry();
            }
            mockUgc.put("2000", b2.toByteArray());
            failId[0] = "1000";
            boolean interruptedCaught = false;
            try {
                SteaMuxAndroidWorkshopDownloader.downloadAndInstallWorkshopMod(wsAtomicCtx, wsAtomicStore, SteaMuxCatalogAndStore.APP_STS2, "1000", null);
            } catch (IOException expected) {
                interruptedCaught = true;
            }
            if (!interruptedCaught
                    || !"1".equals(new String(java.nio.file.Files.readAllBytes(basePayload.toPath()), StandardCharsets.UTF_8))
                    || !"player-choice".equals(new String(java.nio.file.Files.readAllBytes(baseCfg.toPath()), StandardCharsets.UTF_8))) {
                throw new AssertionError("RC3 interrupted Workshop upgrade committed partial prerequisite v2!");
            }

            // 3) Cycle 3000 <-> 4000 MUST be rejected with 0 downloads!
            wsCalls.clear();
            failId[0] = "";
            mockMeta.put("3000", new SteaMuxAndroidWorkshopDownloader.ResolvedItemMeta("3000", SteaMuxCatalogAndStore.APP_STS2, "cycA", "https://qa.steamcontent.com/ugc/3000", 0L, Collections.singletonList("4000")));
            mockMeta.put("4000", new SteaMuxAndroidWorkshopDownloader.ResolvedItemMeta("4000", SteaMuxCatalogAndStore.APP_STS2, "cycB", "https://qa.steamcontent.com/ugc/4000", 0L, Collections.singletonList("3000")));
            boolean cycleBlocked = false;
            try {
                SteaMuxAndroidWorkshopDownloader.downloadAndInstallWorkshopMod(wsAtomicCtx, wsAtomicStore, SteaMuxCatalogAndStore.APP_STS2, "3000", null);
            } catch (IOException expected) {
                cycleBlocked = true;
            }
            if (!cycleBlocked || !wsCalls.isEmpty()) {
                throw new AssertionError("RC3 Workshop cycle was not rejected before download!");
            }

            // 4) Arbitrary plain-text direct UGC ("NOT_A_MOD") MUST be rejected!
            mockMeta.put("5000", new SteaMuxAndroidWorkshopDownloader.ResolvedItemMeta("5000", SteaMuxCatalogAndStore.APP_STS2, "plain", "https://qa.steamcontent.com/ugc/5000", 0L, Collections.<String>emptyList()));
            mockUgc.put("5000", "NOT_A_MOD".getBytes(StandardCharsets.UTF_8));
            boolean plainBlocked = false;
            try {
                SteaMuxAndroidWorkshopDownloader.downloadAndInstallWorkshopMod(wsAtomicCtx, wsAtomicStore, SteaMuxCatalogAndStore.APP_STS2, "5000", null);
            } catch (IOException expected) {
                plainBlocked = true;
            }
            if (!plainBlocked || wsAtomicStore.getAllWorkshopModStates(SteaMuxCatalogAndStore.APP_STS2).containsKey("5000")) {
                throw new AssertionError("RC3 arbitrary plain-text UGC was not rejected!");
            }
        } finally {
            SteaMuxAndroidWorkshopDownloader.setTestTransportFactory(null);
        }

        // RC3-D: keepSignedIn=false when delete fails MUST keep surviving old account A (never claim SessionOnly B while A survives)!
        SteaMuxKeystoreVault.resetTestVault();
        SteaMuxCatalogAndStore.clearSessionStateForTests();
        SteaMuxNexusClient.clearSessionStateForTests();
        Context survCtx = new Context(new File(base, "rc3_survive_env"));
        SteaMuxCatalogAndStore survStore = new SteaMuxCatalogAndStore(survCtx);
        SteaMuxNexusClient survNx = new SteaMuxNexusClient(survCtx);
        survStore.saveAuthenticatedSteamSession("76561198011111111", "SteamOldA", freshMintedAccess, validRefresh, true);
        survNx.saveValidatedCredentials("nxOldKeyA_12345", "NexusOldA", true, true);
        SteaMuxKeystoreVault.simulateDeleteFail = true;
        int stSurvMode = survStore.saveAuthenticatedSteamSession("76561198022222222", "SteamNewB", freshMintedAccess, validRefresh, false);
        SteaMuxNexusClient.AccountStatus nxSurvSt = survNx.saveValidatedCredentials("nxNewKeyB_67890", "NexusNewB", false, false);
        SteaMuxKeystoreVault.simulateDeleteFail = false;
        if (stSurvMode != SteaMuxCatalogAndStore.STEAM_AUTH_SAVED_PERSISTENT
                || !survStore.didSteamOldAuthSurvive()
                || !"76561198011111111".equals(survStore.getSteamId64())
                || !"SteamOldA".equals(survStore.getSteamAccountLabel())) {
            throw new AssertionError("RC3 Steam keepSignedIn=false with deleteFail falsely switched to B while A survived!");
        }
        if (nxSurvSt.authState != SteaMuxNexusClient.AUTH_SAVED_PERSISTENT
                || !nxSurvSt.oldAuthSurvived
                || !"NexusOldA".equals(survNx.getAccountStatus().userName)
                || !survNx.getAccountStatus().isPremium) {
            throw new AssertionError("RC3 Nexus keepSignedIn=false with deleteFail falsely switched to B while A survived!");
        }

        // RC4-A: Two-thread stale Steam token renewal race:
        // Hang A's renewAccessToken in flight -> signOutSteam() OR switch to B -> release A's 200 / 401 / 503 response ->
        // MUST NEVER resurrect A after sign-out, NEVER overwrite B back to A, NEVER wipe B on A's 401, and NEVER set expired flag!
        for (String targetState : new String[]{"signed_out", "switched_persistent_B", "switched_session_B"}) {
            for (int httpCode : new int[]{200, 401, 503}) {
                SteaMuxKeystoreVault.resetTestVault();
                SteaMuxCatalogAndStore.clearSessionStateForTests();
                Context raceCtx = new Context(new File(base, "rc4_renew_race_" + targetState + "_" + httpCode));
                final SteaMuxCatalogAndStore raceStore = new SteaMuxCatalogAndStore(raceCtx);
                String expiredA = makeFakeJwt("76561198011111111", nowSec - 600);
                String refreshA = makeFakeJwt("76561198011111111", nowSec + 86400 * 30);
                String mintedLateA = makeFakeJwt("76561198011111111", nowSec + 7200);
                String freshB = makeFakeJwt("76561198022222222", nowSec + 7200);
                String refreshB = makeFakeJwt("76561198022222222", nowSec + 86400 * 30);
                raceStore.saveAuthenticatedSteamSession("76561198011111111", "AcctA", expiredA, refreshA, true);

                final java.util.concurrent.CountDownLatch enteredHttp = new java.util.concurrent.CountDownLatch(1);
                final java.util.concurrent.CountDownLatch releaseHttp = new java.util.concurrent.CountDownLatch(1);
                SteaMuxAndroidSteamAuth.setTransportOverrideForTests((method, url, form) -> {
                    enteredHttp.countDown();
                    releaseHttp.await(5, java.util.concurrent.TimeUnit.SECONDS);
                    if (httpCode == 200) {
                        return new SteaMuxAndroidSteamAuth.HttpResponse(200, 1, "{\\"response\\":{\\"access_token\\":\\"" + mintedLateA + "\\"}}");
                    } else if (httpCode == 401) {
                        return new SteaMuxAndroidSteamAuth.HttpResponse(401, 5, "{\\"response\\":{}}");
                    } else {
                        return new SteaMuxAndroidSteamAuth.HttpResponse(503, -1, "Service Unavailable");
                    }
                });

                final String[] workerReturn = new String[]{"UNSET"};
                Thread renewThread = new Thread(() -> workerReturn[0] = raceStore.ensureFreshSteamAccessToken());
                renewThread.start();
                if (!enteredHttp.await(5, java.util.concurrent.TimeUnit.SECONDS)) {
                    throw new AssertionError("Renewal thread did not enter HTTP transport!");
                }

                if ("signed_out".equals(targetState)) {
                    if (!raceStore.signOutSteam() || raceStore.isSteamSignedIn()) {
                        throw new AssertionError("signOutSteam failed while renewal was in flight!");
                    }
                } else if ("switched_persistent_B".equals(targetState)) {
                    raceStore.saveAuthenticatedSteamSession("76561198022222222", "AcctB", freshB, refreshB, true);
                } else {
                    raceStore.saveAuthenticatedSteamSession("76561198022222222", "AcctB", freshB, refreshB, false);
                }

                releaseHttp.countDown();
                renewThread.join(5000L);
                SteaMuxAndroidSteamAuth.setTransportOverrideForTests(null);

                if (workerReturn[0] != null || raceStore.consumeSteamTokenExpiredFlag()) {
                    throw new AssertionError("Stale renewal returned non-null or set expired notice in " + targetState + " / " + httpCode + ": ret=" + workerReturn[0]);
                }
                if ("signed_out".equals(targetState)) {
                    if (raceStore.isSteamSignedIn() || raceStore.getSteamId64() != null) {
                        throw new AssertionError("Stale " + httpCode + " resurrected signed-out A: " + raceStore.getSteamAccountLabel());
                    }
                } else {
                    if (!"76561198022222222".equals(raceStore.getSteamId64())
                            || !"AcctB".equals(raceStore.getSteamAccountLabel())
                            || !refreshB.equals(raceStore.getSteamRefreshTokenForWorkshop())) {
                        throw new AssertionError("Stale " + httpCode + " corrupted switched account B in " + targetState + ": sid=" + raceStore.getSteamId64() + " label=" + raceStore.getSteamAccountLabel());
                    }
                }
            }
        }

        // RC4-B: STS2 Workshop ZIP validation (reject README-only, corrupt mod_manifest.json, plain .dat) +
        // 1-to-1 workshopFileId supersede when manifest ID changes on valid upgrade!
        Context wsContentCtx = new Context(new File(base, "rc4_ws_content"));
        SteaMuxCatalogAndStore wsContentStore = new SteaMuxCatalogAndStore(wsContentCtx);
        Map<String, byte[]> goodStsV1 = new LinkedHashMap<>();
        goodStsV1.put("mod_manifest.json", "{\\"id\\":\\"QA.root\\",\\"name\\":\\"Root v1\\",\\"version\\":\\"1.0.0\\"}".getBytes(StandardCharsets.UTF_8));
        goodStsV1.put("payload.txt", "v1".getBytes(StandardCharsets.UTF_8));
        wsContentStore.importWorkshopZipFile(SteaMuxCatalogAndStore.APP_STS2, makeZip(new File(base, "sts_v1.zip"), goodStsV1), "1000", "Root");
        File oldRootCfg = new File(wsContentStore.gameRoot(SteaMuxCatalogAndStore.APP_STS2), "mods/QA.root/config.json");
        java.nio.file.Files.write(oldRootCfg.toPath(), "keep-cfg".getBytes(StandardCharsets.UTF_8));
        wsContentStore.setSingleModEnabled(SteaMuxCatalogAndStore.APP_STS2, "QA.root", false);

        Map<String, Map<String, byte[]>> badStsArchives = new LinkedHashMap<>();
        Map<String, byte[]> readmeOnly = new LinkedHashMap<>();
        readmeOnly.put("README.md", "# Not a mod".getBytes(StandardCharsets.UTF_8));
        badStsArchives.put("readme", readmeOnly);
        Map<String, byte[]> badManifest = new LinkedHashMap<>();
        badManifest.put("mod_manifest.json", "{corrupt-json".getBytes(StandardCharsets.UTF_8));
        badStsArchives.put("bad_manifest", badManifest);
        Map<String, byte[]> plainDat = new LinkedHashMap<>();
        plainDat.put("random.dat", "arbitrary bytes".getBytes(StandardCharsets.UTF_8));
        badStsArchives.put("plain_dat", plainDat);

        for (Map.Entry<String, Map<String, byte[]>> badCase : badStsArchives.entrySet()) {
            boolean rejected = false;
            try {
                wsContentStore.importWorkshopZipFile(
                        SteaMuxCatalogAndStore.APP_STS2,
                        makeZip(new File(base, "bad_" + badCase.getKey() + ".zip"), badCase.getValue()),
                        "1000",
                        "Bad");
            } catch (IOException expected) {
                rejected = true;
            }
            List<SteaMuxCatalogAndStore.ModItem> afterBad = wsContentStore.listInstalledMods(SteaMuxCatalogAndStore.APP_STS2);
            if (!rejected || afterBad.size() != 1 || !"QA.root".equals(afterBad.get(0).id)
                    || new File(wsContentStore.gameRoot(SteaMuxCatalogAndStore.APP_STS2), "mods/ws_1000").exists()) {
                throw new AssertionError("RC4 accepted invalid STS2 archive or created duplicate ws_1000 for case=" + badCase.getKey() + " mods=" + afterBad.size());
            }
        }

        // Valid upgrade of workshop item 1000 whose manifest ID renames QA.root -> QA.renamed MUST atomically supersede QA.root,
        // preserve config.json + disabled toggle, and leave strictly 1 mod for workshopFileId=1000!
        Map<String, byte[]> renamedStsV2 = new LinkedHashMap<>();
        renamedStsV2.put("mod_manifest.json", "{\\"id\\":\\"QA.renamed\\",\\"name\\":\\"Root v2\\",\\"version\\":\\"2.0.0\\"}".getBytes(StandardCharsets.UTF_8));
        renamedStsV2.put("payload.txt", "v2".getBytes(StandardCharsets.UTF_8));
        wsContentStore.importWorkshopZipFile(SteaMuxCatalogAndStore.APP_STS2, makeZip(new File(base, "sts_v2_renamed.zip"), renamedStsV2), "1000", "Root v2");
        List<SteaMuxCatalogAndStore.ModItem> afterRename = wsContentStore.listInstalledMods(SteaMuxCatalogAndStore.APP_STS2);
        File newRenamedCfg = new File(wsContentStore.gameRoot(SteaMuxCatalogAndStore.APP_STS2), "mods/QA.renamed/config.json");
        if (afterRename.size() != 1
                || !"QA.renamed".equals(afterRename.get(0).id)
                || afterRename.get(0).enabled
                || new File(wsContentStore.gameRoot(SteaMuxCatalogAndStore.APP_STS2), "mods/QA.root").exists()
                || !newRenamedCfg.isFile()
                || !"keep-cfg".equals(new String(java.nio.file.Files.readAllBytes(newRenamedCfg.toPath()), StandardCharsets.UTF_8))) {
            throw new AssertionError("RC4 Workshop manifest rename did not maintain 1-to-1 mapping + config + disabled toggle!");
        }

        // RC5-A: Crash recovery during Workshop manifest ID rename (Old -> New, with Old disabled):
        // Window 1: Post-commit crash (pending tx cleared, .steamux-rb-Old.rollback still on disk) -> two cold opens MUST keep ONLY New (disabled) and delete Old's .rollback!
        Context postCrashCtx = new Context(new File(base, "rc5_rename_postcommit_crash"));
        SteaMuxCatalogAndStore postCrashStore = new SteaMuxCatalogAndStore(postCrashCtx);
        postCrashStore.importWorkshopZipFile(SteaMuxCatalogAndStore.APP_STS2, makeZip(new File(base, "rc5_old1.zip"), goodStsV1), "1000", "Root");
        postCrashStore.setSingleModEnabled(SteaMuxCatalogAndStore.APP_STS2, "QA.root", false);
        File postModsRoot = new File(postCrashStore.gameRoot(SteaMuxCatalogAndStore.APP_STS2), "mods");
        File oldBackupCopy = new File(base, "rc5_saved_old_dir");
        // Snapshot Old before rename, run rename to New, then plant .steamux-rb-QA.root.rollback back on disk + stale old pref to simulate halt right after pendingTxFile.delete()!
        postCrashStore.importWorkshopZipFile(SteaMuxCatalogAndStore.APP_STS2, makeZip(new File(base, "rc5_new1.zip"), renamedStsV2), "1000", "Root v2");
        File plantedOldRb = new File(postModsRoot, ".steamux-rb-QA.root.rollback");
        plantedOldRb.mkdirs();
        java.nio.file.Files.write(new File(plantedOldRb, "mod_manifest.json").toPath(), "{\\"id\\":\\"QA.root\\",\\"name\\":\\"Root v1\\",\\"version\\":\\"1.0.0\\"}".getBytes(StandardCharsets.UTF_8));
        java.nio.file.Files.write(new File(plantedOldRb, "payload.txt").toPath(), "v1".getBytes(StandardCharsets.UTF_8));
        java.nio.file.Files.write(new File(plantedOldRb, "steamux-mod.json").toPath(), "{\\"id\\":\\"QA.root\\",\\"workshopFileId\\":\\"1000\\"}".getBytes(StandardCharsets.UTF_8));
        postCrashCtx.prefs.map.put("mod_on_" + SteaMuxCatalogAndStore.APP_STS2 + "_QA.root", Boolean.FALSE);
        for (int coldIdx = 1; coldIdx <= 2; coldIdx++) {
            SteaMuxCatalogAndStore coldStore = new SteaMuxCatalogAndStore(postCrashCtx);
            List<SteaMuxCatalogAndStore.ModItem> coldMods = coldStore.listInstalledMods(SteaMuxCatalogAndStore.APP_STS2);
            if (coldMods.size() != 1
                    || !"QA.renamed".equals(coldMods.get(0).id)
                    || coldMods.get(0).enabled
                    || coldStore.isSingleModSelected(SteaMuxCatalogAndStore.APP_STS2, "QA.renamed")
                    || new File(postModsRoot, "QA.root").exists()
                    || plantedOldRb.exists()) {
                throw new AssertionError("RC5 post-commit rename crash resurrected Old or lost disabled toggle on cold open #" + coldIdx + ": mods=" + coldMods.size());
            }
        }

        // Window 2: Pre-commit crash after Old's toggle was deleted from prefs & New staged to live, while STATE=PENDING remains ->
        // cold open MUST roll back to ONLY Old AND restore Old's disabled=false toggle!
        Context preCrashCtx = new Context(new File(base, "rc5_rename_precommit_crash"));
        SteaMuxCatalogAndStore preCrashStore = new SteaMuxCatalogAndStore(preCrashCtx);
        preCrashStore.importWorkshopZipFile(SteaMuxCatalogAndStore.APP_STS2, makeZip(new File(base, "rc5_old2.zip"), goodStsV1), "1000", "Root");
        preCrashStore.setSingleModEnabled(SteaMuxCatalogAndStore.APP_STS2, "QA.root", false);
        File preModsRoot = new File(preCrashStore.gameRoot(SteaMuxCatalogAndStore.APP_STS2), "mods");
        File preLiveOld = new File(preModsRoot, "QA.root");
        File preRbOld = new File(preModsRoot, ".steamux-rb-QA.root.rollback");
        if (!preLiveOld.renameTo(preRbOld)) throw new AssertionError("Failed to move QA.root to .rollback for pre-commit test");
        File preLiveNew = new File(preModsRoot, "QA.renamed");
        preLiveNew.mkdirs();
        java.nio.file.Files.write(new File(preLiveNew, "mod_manifest.json").toPath(), "{\\"id\\":\\"QA.renamed\\",\\"name\\":\\"Root v2\\",\\"version\\":\\"2.0.0\\"}".getBytes(StandardCharsets.UTF_8));
        java.nio.file.Files.write(new File(preLiveNew, "payload.txt").toPath(), "v2".getBytes(StandardCharsets.UTF_8));
        java.nio.file.Files.write(new File(preLiveNew, "steamux-mod.json").toPath(), "{\\"id\\":\\"QA.renamed\\",\\"batchId\\":\\"tx_rc5_pre\\",\\"workshopFileId\\":\\"1000\\",\\"supersedesCsv\\":\\"QA.root\\"}".getBytes(StandardCharsets.UTF_8));
        // Simulate Old's pref already deleted & New's pref written before halt!
        preCrashCtx.prefs.map.remove("mod_on_" + SteaMuxCatalogAndStore.APP_STS2 + "_QA.root");
        preCrashCtx.prefs.map.put("mod_on_" + SteaMuxCatalogAndStore.APP_STS2 + "_QA.renamed", Boolean.FALSE);
        java.nio.file.Files.write(
                new File(preModsRoot, ".steamux-pending-tx.txt").toPath(),
                ("STATE=PENDING\\nAPP=" + SteaMuxCatalogAndStore.APP_STS2 + "\\nBATCH=tx_rc5_pre\\nCREATED=QA.renamed\\nUPGRADED=QA.root\\nPREFS=QA.renamed:-,QA.root:0\\n").getBytes(StandardCharsets.UTF_8));
        for (int coldIdx = 1; coldIdx <= 2; coldIdx++) {
            SteaMuxCatalogAndStore coldStore = new SteaMuxCatalogAndStore(preCrashCtx);
            List<SteaMuxCatalogAndStore.ModItem> coldMods = coldStore.listInstalledMods(SteaMuxCatalogAndStore.APP_STS2);
            if (coldMods.size() != 1
                    || !"QA.root".equals(coldMods.get(0).id)
                    || coldMods.get(0).enabled
                    || coldStore.isSingleModSelected(SteaMuxCatalogAndStore.APP_STS2, "QA.root")
                    || preLiveNew.exists()
                    || preRbOld.exists()
                    || preCrashCtx.prefs.map.containsKey("mod_on_" + SteaMuxCatalogAndStore.APP_STS2 + "_QA.renamed")) {
                throw new AssertionError("RC5 pre-commit rename crash failed to restore Old disabled=false on cold open #" + coldIdx);
            }
        }

        // RC4-C: STS2 multi-item Workshop update declaring has_dll=true where EITHER prerequisite OR root omits its declared <id>.dll
        // MUST reject the entire batch and retain BOTH v1 DLLs + player config.json!
        for (String missingWhich : new String[]{"missing-base", "missing-root"}) {
            Context pairCtx = new Context(new File(base, "rc4_pair_" + missingWhich));
            SteaMuxCatalogAndStore pairStore = new SteaMuxCatalogAndStore(pairCtx);
            Map<String, byte[]> baseV1 = new LinkedHashMap<>();
            baseV1.put("mod_manifest.json", "{\\"id\\":\\"Base\\",\\"name\\":\\"Base\\",\\"version\\":\\"1\\",\\"has_dll\\":true,\\"has_pck\\":false}".getBytes(StandardCharsets.UTF_8));
            baseV1.put("Base.dll", "text-test-1".getBytes(StandardCharsets.UTF_8));
            Map<String, byte[]> rootV1 = new LinkedHashMap<>();
            rootV1.put("mod_manifest.json", "{\\"id\\":\\"Root\\",\\"name\\":\\"Root\\",\\"version\\":\\"1\\",\\"has_dll\\":true,\\"has_pck\\":false}".getBytes(StandardCharsets.UTF_8));
            rootV1.put("Root.dll", "text-test-1".getBytes(StandardCharsets.UTF_8));
            pairStore.importWorkshopZipBatch(SteaMuxCatalogAndStore.APP_STS2, Arrays.asList(
                    new SteaMuxCatalogAndStore.WorkshopBatchItem(makeZip(new File(pairCtx.getFilesDir(), "b1.zip"), baseV1), "2000", "Base", Collections.<String>emptyList()),
                    new SteaMuxCatalogAndStore.WorkshopBatchItem(makeZip(new File(pairCtx.getFilesDir(), "r1.zip"), rootV1), "1000", "Root", Collections.singletonList("2000"))));
            File rootCfgFile = new File(pairStore.gameRoot(SteaMuxCatalogAndStore.APP_STS2), "mods/Root/config.json");
            java.nio.file.Files.write(rootCfgFile.toPath(), "player".getBytes(StandardCharsets.UTF_8));

            Map<String, byte[]> baseV2 = new LinkedHashMap<>();
            baseV2.put("mod_manifest.json", "{\\"id\\":\\"Base\\",\\"name\\":\\"Base\\",\\"version\\":\\"2\\",\\"has_dll\\":true,\\"has_pck\\":false}".getBytes(StandardCharsets.UTF_8));
            if (!"missing-base".equals(missingWhich)) {
                baseV2.put("Base.dll", "text-test-2".getBytes(StandardCharsets.UTF_8));
            }
            Map<String, byte[]> rootV2 = new LinkedHashMap<>();
            rootV2.put("mod_manifest.json", "{\\"id\\":\\"Root\\",\\"name\\":\\"Root\\",\\"version\\":\\"2\\",\\"has_dll\\":true,\\"has_pck\\":false}".getBytes(StandardCharsets.UTF_8));
            if (!"missing-root".equals(missingWhich)) {
                rootV2.put("Root.dll", "text-test-2".getBytes(StandardCharsets.UTF_8));
            }
            boolean incRejected = false;
            try {
                pairStore.importWorkshopZipBatch(SteaMuxCatalogAndStore.APP_STS2, Arrays.asList(
                        new SteaMuxCatalogAndStore.WorkshopBatchItem(makeZip(new File(pairCtx.getFilesDir(), "b2.zip"), baseV2), "2000", "Base", Collections.<String>emptyList()),
                        new SteaMuxCatalogAndStore.WorkshopBatchItem(makeZip(new File(pairCtx.getFilesDir(), "r2.zip"), rootV2), "1000", "Root", Collections.singletonList("2000"))));
            } catch (IOException expected) {
                incRejected = true;
            }
            File baseDll = new File(pairStore.gameRoot(SteaMuxCatalogAndStore.APP_STS2), "mods/Base/Base.dll");
            File rootDll = new File(pairStore.gameRoot(SteaMuxCatalogAndStore.APP_STS2), "mods/Root/Root.dll");
            SteaMuxCatalogAndStore reopenedPair = new SteaMuxCatalogAndStore(pairCtx);
            Map<String, Integer> reopenedStates = reopenedPair.getAllWorkshopModStates(SteaMuxCatalogAndStore.APP_STS2);
            if (!incRejected
                    || !baseDll.isFile() || !"text-test-1".equals(new String(java.nio.file.Files.readAllBytes(baseDll.toPath()), StandardCharsets.UTF_8))
                    || !rootDll.isFile() || !"text-test-1".equals(new String(java.nio.file.Files.readAllBytes(rootDll.toPath()), StandardCharsets.UTF_8))
                    || !rootCfgFile.isFile() || !"player".equals(new String(java.nio.file.Files.readAllBytes(rootCfgFile.toPath()), StandardCharsets.UTF_8))
                    || !Integer.valueOf(1).equals(reopenedStates.get("1000"))
                    || !Integer.valueOf(1).equals(reopenedStates.get("2000"))) {
                throw new AssertionError("RC4 incomplete has_dll Workshop update did not retain v1/v1 for " + missingWhich);
            }
        }
        System.out.println("v102_auth_persistence_renewal_and_mod_ux=PASS");
    }

    static byte[] aesEncryptSteamForTest(byte[] plain, byte[] key32) throws Exception {
        byte[] iv = new byte[16];
        for (int i = 0; i < 16; i++) iv[i] = (byte) (i + 1);
        javax.crypto.spec.SecretKeySpec ks = new javax.crypto.spec.SecretKeySpec(key32, "AES");
        javax.crypto.Cipher ecb = javax.crypto.Cipher.getInstance("AES/ECB/NoPadding");
        ecb.init(javax.crypto.Cipher.ENCRYPT_MODE, ks);
        byte[] encIv = ecb.doFinal(iv);
        javax.crypto.Cipher cbc = javax.crypto.Cipher.getInstance("AES/CBC/PKCS5Padding");
        cbc.init(javax.crypto.Cipher.ENCRYPT_MODE, ks, new javax.crypto.spec.IvParameterSpec(iv));
        byte[] encBody = cbc.doFinal(plain);
        byte[] out = new byte[encIv.length + encBody.length];
        System.arraycopy(encIv, 0, out, 0, encIv.length);
        System.arraycopy(encBody, 0, out, encIv.length, encBody.length);
        return out;
    }

    static void writeVarintTest(ByteArrayOutputStream out, long v) {
        long u = v;
        while ((u & ~0x7FL) != 0L) {
            out.write((int) ((u & 0x7FL) | 0x80L));
            u >>>= 7;
        }
        out.write((int) u);
    }

    static void writeBytesProtoTest(ByteArrayOutputStream out, int field, byte[] b) {
        writeVarintTest(out, (field << 3) | 2);
        writeVarintTest(out, b.length);
        out.write(b, 0, b.length);
    }

    static byte[] buildTestDepotManifestZip(
            String encFilenameB64,
            int fileSize,
            byte[] fileSha1,
            byte[] chunkSha1,
            int adlerCrc,
            int compLen
    ) throws Exception {
        ByteArrayOutputStream chunkProto = new ByteArrayOutputStream();
        writeBytesProtoTest(chunkProto, 1, chunkSha1);
        writeVarintTest(chunkProto, (2 << 3) | 5); // fixed32 crc
        byte[] crcLe = ByteBuffer.allocate(4).order(ByteOrder.LITTLE_ENDIAN).putInt(adlerCrc).array();
        chunkProto.write(crcLe, 0, 4);
        writeVarintTest(chunkProto, (3 << 3) | 0);
        writeVarintTest(chunkProto, 0L);
        writeVarintTest(chunkProto, (4 << 3) | 0);
        writeVarintTest(chunkProto, fileSize);
        writeVarintTest(chunkProto, (5 << 3) | 0);
        writeVarintTest(chunkProto, compLen);

        ByteArrayOutputStream fileProto = new ByteArrayOutputStream();
        writeBytesProtoTest(fileProto, 1, encFilenameB64.getBytes(StandardCharsets.UTF_8));
        writeVarintTest(fileProto, (2 << 3) | 0);
        writeVarintTest(fileProto, fileSize);
        writeVarintTest(fileProto, (3 << 3) | 0);
        writeVarintTest(fileProto, 0);
        writeBytesProtoTest(fileProto, 5, fileSha1);
        writeBytesProtoTest(fileProto, 6, chunkProto.toByteArray());

        ByteArrayOutputStream payloadProto = new ByteArrayOutputStream();
        writeBytesProtoTest(payloadProto, 1, fileProto.toByteArray());
        byte[] payloadSec = payloadProto.toByteArray();

        ByteArrayOutputStream metaProto = new ByteArrayOutputStream();
        writeVarintTest(metaProto, (4 << 3) | 0); // filenames_encrypted = true
        writeVarintTest(metaProto, 1);
        byte[] metaSec = metaProto.toByteArray();

        ByteBuffer stream = ByteBuffer.allocate(8 + payloadSec.length + 8 + metaSec.length + 8).order(ByteOrder.LITTLE_ENDIAN);
        stream.putInt(0x71F617D0).putInt(payloadSec.length).put(payloadSec);
        stream.putInt(0x1F4812BE).putInt(metaSec.length).put(metaSec);
        stream.putInt(0x16349781).putInt(0);

        ByteArrayOutputStream zipBos = new ByteArrayOutputStream();
        try (ZipOutputStream zos = new ZipOutputStream(zipBos)) {
            zos.putNextEntry(new ZipEntry("z"));
            zos.write(stream.array());
            zos.closeEntry();
        }
        return zipBos.toByteArray();
    }

    static void testSmapiDepsWrapperFlattenAndFailureRollback(File base) throws Exception {
        Context ctx = new Context(new File(base, "smapi_env"));
        SteaMuxCatalogAndStore store = new SteaMuxCatalogAndStore(ctx);
        int app = SteaMuxCatalogAndStore.APP_STARDEW;

        Map<String, byte[]> modEntries = new LinkedHashMap<>();
        String manifestWithComments =
                "// SMAPI manifest with comment & trailing comma\\n"
                + "{\\n"
                + "  \\"Name\\": \\"NPC Map Locations\\",\\n"
                + "  \\"Version\\": \\"3.3.1\\",\\n"
                + "  \\"UniqueID\\": \\"Bouhm.NPCMapLocations\\",\\n"
                + "  \\"EntryDll\\": \\"NPCMapLocations.dll\\",\\n"
                + "  \\"Dependencies\\": [\\n"
                + "    { \\"UniqueID\\": \\"Pathoschild.ContentPatcher\\" },\\n"
                + "    { \\"UniqueID\\": \\"Optional.Helper\\", \\"IsRequired\\": false },\\n"
                + "  ],\\n"
                + "}\\n";
        modEntries.put("NPCMapLocations/manifest.json", manifestWithComments.getBytes(StandardCharsets.UTF_8));
        modEntries.put("NPCMapLocations/NPCMapLocations.dll", new byte[]{0x4D, 0x5A, 0x01, 0x02});
        File modZip = makeZip(new File(ctx.getFilesDir(), "npc.zip"), modEntries);

        String installedName = store.importModZipFile(app, modZip, "Nexus Mods", 239);
        if (!"NPC Map Locations".equals(installedName)) {
            throw new AssertionError("Unexpected installedName: " + installedName);
        }
        File flatManifest = new File(new File(store.gameRoot(app), "mods/Bouhm.NPCMapLocations"), "manifest.json");
        if (!flatManifest.isFile()) {
            throw new AssertionError("Outer wrapper directory was NOT flattened to mods/<UniqueID>/manifest.json!");
        }
        List<SteaMuxCatalogAndStore.ModItem> mods1 = store.listInstalledMods(app);
        if (mods1.size() != 1 || !"缺少前置依赖：Pathoschild.ContentPatcher".equals(mods1.get(0).issueWarning)
                || mods1.get(0).enabled
                || store.getInstalledNexusModIds(app).contains(239)
                || store.getNexusModState(app, 239) != 2) {
            throw new AssertionError("Expected missing dependency warning & disabled shop badge, got: " + (mods1.isEmpty() ? "empty" : mods1.get(0).issueWarning));
        }

        // Corrupt / non-SMAPI ZIP must fail closed AND preserve existing installed mod untouched!
        Map<String, byte[]> badEntries = new LinkedHashMap<>();
        badEntries.put("readme.txt", "not a smapi mod".getBytes(StandardCharsets.UTF_8));
        File badZip = makeZip(new File(ctx.getFilesDir(), "bad_mod.zip"), badEntries);
        boolean badRejected = false;
        try {
            store.importModZipFile(app, badZip, "Nexus Mods", 999);
        } catch (IOException expected) {
            badRejected = true;
        }
        if (!badRejected || !flatManifest.isFile() || store.listInstalledMods(app).size() != 1) {
            throw new AssertionError("Invalid Stardew mod ZIP was not rejected cleanly!");
        }

        // Install required dependency -> warning must clear and mod becomes active!
        Map<String, byte[]> cpEntries = new LinkedHashMap<>();
        cpEntries.put("ContentPatcher/manifest.json",
                "{\\"Name\\":\\"Content Patcher\\",\\"Version\\":\\"2.4.0\\",\\"UniqueID\\":\\"Pathoschild.ContentPatcher\\",\\"EntryDll\\":\\"ContentPatcher.dll\\"}".getBytes(StandardCharsets.UTF_8));
        cpEntries.put("ContentPatcher/ContentPatcher.dll", new byte[]{0x4D, 0x5A, 0x03, 0x04});
        File cpZip = makeZip(new File(ctx.getFilesDir(), "cp.zip"), cpEntries);
        store.importModZipFile(app, cpZip, "Nexus Mods", 1915);
        for (SteaMuxCatalogAndStore.ModItem item : store.listInstalledMods(app)) {
            if (item.issueWarning != null || !item.enabled) {
                throw new AssertionError("Dependency warning did not clear after installing ContentPatcher: " + item.issueWarning);
            }
        }
        if (!store.getInstalledNexusModIds(app).contains(239) || !store.getInstalledNexusModIds(app).contains(1915)) {
            throw new AssertionError("Active Nexus IDs should now contain both 239 and 1915!");
        }

        // RC9 Z8 Android: config.json & disabled-toggle preservation on upgrade, missing EntryDll rejection,
        // multi-manifest registration, .staging/.rollback suffix survival, MinimumVersion & partial-copy rollback!
        File orchardDir = new File(store.gameRoot(app), "mods/SteaMuxQA.Orchard");
        File orchardCfg = new File(orchardDir, "config.json");
        Map<String, byte[]> orc1 = new LinkedHashMap<>();
        orc1.put("QAOrchard/manifest.json", "{\\"Name\\":\\"QA Orchard\\",\\"Version\\":\\"1.0.1\\",\\"UniqueID\\":\\"SteaMuxQA.Orchard\\",\\"ContentPackFor\\":{\\"UniqueID\\":\\"Pathoschild.ContentPatcher\\"}}".getBytes(StandardCharsets.UTF_8));
        orc1.put("QAOrchard/content.json", "{\\"Format\\":\\"2.0.0\\"}".getBytes(StandardCharsets.UTF_8));
        orc1.put("QAOrchard/config.json", "{\\"Mode\\":\\"Winter\\"}".getBytes(StandardCharsets.UTF_8));
        store.importModZipFile(app, makeZip(new File(ctx.getFilesDir(), "orc1.zip"), orc1), null, 0);
        File userJson = new File(orchardDir, "data/user.json");
        File nestedUserJson = new File(orchardDir, "nested/data/only-mine.json");
        userJson.getParentFile().mkdirs();
        nestedUserJson.getParentFile().mkdirs();
        java.nio.file.Files.write(userJson.toPath(), "{\\"theme\\":\\"orchard\\"}".getBytes(StandardCharsets.UTF_8));
        java.nio.file.Files.write(nestedUserJson.toPath(), "player".getBytes(StandardCharsets.UTF_8));
        store.setSingleModEnabled(app, "SteaMuxQA.Orchard", false);
        store.setModsMasterEnabled(app, false);

        // RC10: Upgrade archive carrying same-path default data/user.json MUST preserve player's data/user.json & nested/data/only-mine.json!
        Map<String, byte[]> orc2 = new LinkedHashMap<>();
        orc2.put("QAOrchard/manifest.json", "{\\"Name\\":\\"QA Orchard\\",\\"Version\\":\\"1.0.2\\",\\"UniqueID\\":\\"SteaMuxQA.Orchard\\",\\"ContentPackFor\\":{\\"UniqueID\\":\\"Pathoschild.ContentPatcher\\"}}".getBytes(StandardCharsets.UTF_8));
        orc2.put("QAOrchard/content.json", "{\\"Format\\":\\"2.0.0\\"}".getBytes(StandardCharsets.UTF_8));
        orc2.put("QAOrchard/data/user.json", "{\\"theme\\":\\"factory\\"}".getBytes(StandardCharsets.UTF_8));
        store.importModZipFile(app, makeZip(new File(ctx.getFilesDir(), "orc2.zip"), orc2), null, 0);
        if (!orchardCfg.isFile() || !"{\\"Mode\\":\\"Winter\\"}".equals(new String(java.nio.file.Files.readAllBytes(orchardCfg.toPath()), StandardCharsets.UTF_8))) {
            throw new AssertionError("RC10 Android upgrade lost user config.json!");
        }
        if (!userJson.isFile() || !"{\\"theme\\":\\"orchard\\"}".equals(new String(java.nio.file.Files.readAllBytes(userJson.toPath()), StandardCharsets.UTF_8))
                || !nestedUserJson.isFile() || !"player".equals(new String(java.nio.file.Files.readAllBytes(nestedUserJson.toPath()), StandardCharsets.UTF_8))) {
            throw new AssertionError("RC10 Android upgrade overwrote player data/user.json or lost nested/data/only-mine.json!");
        }
        if (store.isModsMasterEnabled(app) || store.isSingleModSelected(app, "SteaMuxQA.Orchard")) {
            throw new AssertionError("RC10 Android upgrade overwrote user disabled toggle or Master switch!");
        }
        for (SteaMuxCatalogAndStore.ModItem m : store.listInstalledMods(app)) {
            if ("Bouhm.NPCMapLocations".equals(m.id) && (m.enabled || m.issueWarning != null)) {
                throw new AssertionError("Master OFF falsely reported warning on ready mod: " + m.issueWarning);
            }
        }
        store.setModsMasterEnabled(app, true);

        // RC10: Shell archive with ONLY manifest.json + README.txt (neither EntryDll nor ContentPackFor) MUST be rejected!
        Map<String, byte[]> shellMap = new LinkedHashMap<>();
        shellMap.put("QAOrchard/manifest.json", "{\\"Name\\":\\"QA Orchard\\",\\"Version\\":\\"9.9.9\\",\\"UniqueID\\":\\"SteaMuxQA.Orchard\\"}".getBytes(StandardCharsets.UTF_8));
        shellMap.put("QAOrchard/README.txt", "readme only".getBytes(StandardCharsets.UTF_8));
        boolean shellRejected = false;
        try {
            store.importModZipFile(app, makeZip(new File(ctx.getFilesDir(), "shell.zip"), shellMap), null, 0);
        } catch (IOException expected) {
            shellRejected = true;
        }
        if (!shellRejected || !new File(orchardDir, "content.json").isFile()) {
            throw new AssertionError("RC10 shell archive (manifest + README without EntryDll/ContentPackFor) was NOT rejected!");
        }

        if (SteaMuxCatalogAndStore.compareModSemVer("2.0.0-beta.1", "2.0.0") >= 0) {
            throw new AssertionError("SemVer pre-release 2.0.0-beta.1 should be < 2.0.0!");
        }

        // Missing EntryDll must be rejected without touching existing mod!
        Map<String, byte[]> incMap = new LinkedHashMap<>();
        incMap.put("NPCMapLocations/manifest.json", "{\\"Name\\":\\"NPC Map Locations\\",\\"Version\\":\\"9.9.9\\",\\"UniqueID\\":\\"Bouhm.NPCMapLocations\\",\\"EntryDll\\":\\"Missing.dll\\"}".getBytes(StandardCharsets.UTF_8));
        boolean incRejected = false;
        try {
            store.importModZipFile(app, makeZip(new File(ctx.getFilesDir(), "inc.zip"), incMap), "Nexus Mods", 239);
        } catch (IOException expected) {
            incRejected = true;
        }
        if (!incRejected || !new File(new File(store.gameRoot(app), "mods/Bouhm.NPCMapLocations"), "NPCMapLocations.dll").isFile()) {
            throw new AssertionError("Missing EntryDll archive was not rejected cleanly!");
        }

        // Multi-manifest pack + .staging suffix mod ID
        Map<String, byte[]> multiMap = new LinkedHashMap<>();
        multiMap.put("A/manifest.json", "{\\"Name\\":\\"One\\",\\"Version\\":\\"1.0.0\\",\\"UniqueID\\":\\"Proof.One\\",\\"EntryDll\\":\\"one.dll\\"}".getBytes(StandardCharsets.UTF_8));
        multiMap.put("A/one.dll", new byte[]{1, 2});
        multiMap.put("B/manifest.json", "{\\"Name\\":\\"Two\\",\\"Version\\":\\"1.0.0\\",\\"UniqueID\\":\\"Proof.Staging.staging\\",\\"EntryDll\\":\\"two.dll\\"}".getBytes(StandardCharsets.UTF_8));
        multiMap.put("B/two.dll", new byte[]{3, 4});
        store.importModZipFile(app, makeZip(new File(ctx.getFilesDir(), "multi.zip"), multiMap), "Nexus Mods", 777);
        List<SteaMuxCatalogAndStore.ModItem> afterMulti = store.listInstalledMods(app);
        boolean foundOne = false, foundStaging = false;
        for (SteaMuxCatalogAndStore.ModItem mi : afterMulti) {
            if ("Proof.One".equals(mi.id) && mi.nexusModId == 777) foundOne = true;
            if ("Proof.Staging.staging".equals(mi.id) && mi.nexusModId == 777) foundStaging = true;
        }
        if (!foundOne || !foundStaging) {
            throw new AssertionError("Multi-manifest or .staging suffix mod failed: one=" + foundOne + " staging=" + foundStaging);
        }

        // RC10: Game + Mods directory export includes both depot files AND Mods/<ModId>/...
        File depotDir = store.gameDepotDir(app);
        depotDir.mkdirs();
        java.nio.file.Files.write(new File(depotDir, "depot-marker.txt").toPath(), "marker".getBytes(StandardCharsets.UTF_8));
        File exportedBundle = store.exportGameAndModsToZip(app);
        if (exportedBundle == null || !exportedBundle.isFile()) {
            throw new AssertionError("exportGameAndModsToZip returned null!");
        }
        Set<String> bundleEntries = new HashSet<>();
        try (ZipFile zf = new ZipFile(exportedBundle)) {
            Enumeration<? extends ZipEntry> en = zf.entries();
            while (en.hasMoreElements()) bundleEntries.add(en.nextElement().getName());
        }
        if (!bundleEntries.contains("depot-marker.txt")
                || !bundleEntries.contains("Mods/SteaMuxQA.Orchard/manifest.json")
                || !bundleEntries.contains("Mods/SteaMuxQA.Orchard/config.json")
                || !bundleEntries.contains("Mods/SteaMuxQA.Orchard/data/user.json")) {
            throw new AssertionError("Exported bundle missing depot or Mods entries: " + bundleEntries);
        }

        // RC11: 64, 65, 70 batches + unreadable/corrupt ledger MUST NEVER delete Mod A installed in batch 1!
        Context ctx70 = new Context(new File(base, "batch70_env"));
        SteaMuxCatalogAndStore store70 = new SteaMuxCatalogAndStore(ctx70);
        Map<String, byte[]> modAMap = new LinkedHashMap<>();
        modAMap.put("ModA/manifest.json", "{\\"Name\\":\\"Mod A\\",\\"Version\\":\\"1.0.0\\",\\"UniqueID\\":\\"Keep.ModA\\",\\"EntryDll\\":\\"a.dll\\"}".getBytes(StandardCharsets.UTF_8));
        modAMap.put("ModA/a.dll", new byte[]{1, 2, 3});
        modAMap.put("ModA/config.json", "{\\"keep\\":true}".getBytes(StandardCharsets.UTF_8));
        File modAZip = makeZip(new File(ctx70.getFilesDir(), "moda.zip"), modAMap);
        store70.importModZipFile(app, modAZip, null, 0);

        Map<String, byte[]> modBMap = new LinkedHashMap<>();
        modBMap.put("ModB/manifest.json", "{\\"Name\\":\\"Mod B\\",\\"Version\\":\\"1.0.0\\",\\"UniqueID\\":\\"Loop.ModB\\",\\"EntryDll\\":\\"b.dll\\"}".getBytes(StandardCharsets.UTF_8));
        modBMap.put("ModB/b.dll", new byte[]{4, 5, 6});
        File modBZip = makeZip(new File(ctx70.getFilesDir(), "modb.zip"), modBMap);

        File modADir = new File(store70.gameRoot(app), "mods/Keep.ModA");
        File modACfg = new File(modADir, "config.json");
        for (int batchNo = 2; batchNo <= 70; batchNo++) {
            store70.importModZipFile(app, modBZip, null, 0);
            if (batchNo == 64 || batchNo == 65 || batchNo == 70) {
                List<SteaMuxCatalogAndStore.ModItem> listed = store70.listInstalledMods(app);
                if (listed.size() != 2 || !modACfg.isFile()) {
                    throw new AssertionError("RC11 Android lost Keep.ModA at batch " + batchNo + " (size=" + listed.size() + ")!");
                }
                File exp70 = store70.exportGameAndModsToZip(app);
                if (exp70 == null || !exp70.isFile()) {
                    throw new AssertionError("RC11 Android exportGameAndModsToZip null at batch " + batchNo);
                }
                if (store70.listInstalledMods(app).size() != 2 || !modACfg.isFile()) {
                    throw new AssertionError("RC11 Android export deleted Keep.ModA at batch " + batchNo + "!");
                }
            }
        }
        // Corrupt / unreadable pending ledger directory must ALSO never delete installed mods!
        File unreadablePending = new File(store70.gameRoot(app), "mods/.steamux-pending-tx.txt");
        unreadablePending.mkdirs();
        if (store70.listInstalledMods(app).size() != 2 || !modACfg.isFile()) {
            throw new AssertionError("RC11 Android unreadable pending ledger deleted installed mod!");
        }
        unreadablePending.delete();

        // Explicit pending transaction (STATE=PENDING) MUST roll back ONLY the matching in-flight batch (including half-copied CREATED folder)!
        File orphanNew = new File(store70.gameRoot(app), "mods/Orphan.Pending");
        orphanNew.mkdirs();
        java.nio.file.Files.write(new File(orphanNew, "manifest.json").toPath(), "{\\"Name\\":\\"Orphan\\",\\"Version\\":\\"1.0.0\\",\\"UniqueID\\":\\"Orphan.Pending\\",\\"EntryDll\\":\\"o.dll\\"}".getBytes(StandardCharsets.UTF_8));
        java.nio.file.Files.write(new File(orphanNew, "o.dll").toPath(), new byte[]{9});
        java.nio.file.Files.write(new File(orphanNew, "steamux-mod.json").toPath(), "{\\"id\\":\\"Orphan.Pending\\",\\"batchId\\":\\"tx999\\"}".getBytes(StandardCharsets.UTF_8));
        File halfCopy = new File(store70.gameRoot(app), "mods/Orphan.HalfCopy");
        halfCopy.mkdirs();
        java.nio.file.Files.write(new File(halfCopy, "o.dll").toPath(), new byte[]{7});
        java.nio.file.Files.write(unreadablePending.toPath(), "STATE=PENDING\\nBATCH=tx999\\nCREATED=Orphan.Pending,Orphan.HalfCopy,Keep.ModA\\nUPGRADED=\\n".getBytes(StandardCharsets.UTF_8));
        if (store70.listInstalledMods(app).size() != 2 || orphanNew.exists() || halfCopy.exists() || !modACfg.isFile()) {
            throw new AssertionError("RC11 Android explicit pending tx did not isolate rollback to matching/incomplete CREATED!");
        }

        // RC11: Legitimate mod ID ending in .partial MUST NOT be deleted as a temp file!
        Map<String, byte[]> partialIdMap = new LinkedHashMap<>();
        partialIdMap.put("ModP/manifest.json", "{\\"Name\\":\\"Valid Partial\\",\\"Version\\":\\"1.0.0\\",\\"UniqueID\\":\\"Proof.Valid.partial\\",\\"EntryDll\\":\\"p.dll\\"}".getBytes(StandardCharsets.UTF_8));
        partialIdMap.put("ModP/p.dll", new byte[]{5, 5});
        store70.importModZipFile(app, makeZip(new File(ctx70.getFilesDir(), "partial_id.zip"), partialIdMap), null, 0);
        if (store70.listInstalledMods(app).size() != 3 || !new File(store70.gameRoot(app), "mods/Proof.Valid.partial").isDirectory()) {
            throw new AssertionError("RC11 Android deleted valid mod folder ending in .partial!");
        }

        // RC11: Zero-byte content.json ContentPackFor MUST be rejected without overwriting existing 123-byte content.json!
        String validCpContent = "{\\"Format\\":\\"2.0.0\\",\\"Changes\\":[{\\"Action\\":\\"EditData\\",\\"Target\\":\\"Data/Objects\\",\\"Entries\\":{\\"QA\\":\\"KeepExisting123BytesPayload!\\"}}]}";
        Map<String, byte[]> validCpMap = new LinkedHashMap<>();
        validCpMap.put("Pack/manifest.json", "{\\"Name\\":\\"CP Pack\\",\\"Version\\":\\"1.0.1\\",\\"UniqueID\\":\\"QA.ZeroGuard\\",\\"ContentPackFor\\":{\\"UniqueID\\":\\"Pathoschild.ContentPatcher\\"}}".getBytes(StandardCharsets.UTF_8));
        validCpMap.put("Pack/content.json", validCpContent.getBytes(StandardCharsets.UTF_8));
        store70.importModZipFile(app, makeZip(new File(ctx70.getFilesDir(), "cp_good.zip"), validCpMap), null, 0);
        File cpContentFile = new File(store70.gameRoot(app), "mods/QA.ZeroGuard/content.json");
        long cpOrigLen = cpContentFile.length();
        Map<String, byte[]> zeroCpMap = new LinkedHashMap<>();
        zeroCpMap.put("Pack/manifest.json", "{\\"Name\\":\\"CP Pack\\",\\"Version\\":\\"1.0.2\\",\\"UniqueID\\":\\"QA.ZeroGuard\\",\\"ContentPackFor\\":{\\"UniqueID\\":\\"Pathoschild.ContentPatcher\\"}}".getBytes(StandardCharsets.UTF_8));
        zeroCpMap.put("Pack/content.json", new byte[0]);
        boolean zeroRejected = false;
        try {
            store70.importModZipFile(app, makeZip(new File(ctx70.getFilesDir(), "cp_zero.zip"), zeroCpMap), null, 0);
        } catch (IOException expected) {
            zeroRejected = true;
        }
        if (!zeroRejected || cpContentFile.length() != cpOrigLen) {
            throw new AssertionError("RC11 Android accepted zero-byte content.json pack!");
        }

        // RC11: Mutual required dependency cycle (Cycle1 <-> Cycle2) MUST be disabled with cycle warning!
        Map<String, byte[]> cyc1Map = new LinkedHashMap<>();
        cyc1Map.put("C1/manifest.json", "{\\"Name\\":\\"C1\\",\\"Version\\":\\"1.0.0\\",\\"UniqueID\\":\\"Proof.Cycle1\\",\\"EntryDll\\":\\"c1.dll\\",\\"Dependencies\\":[{\\"UniqueID\\":\\"Proof.Cycle2\\"}]}".getBytes(StandardCharsets.UTF_8));
        cyc1Map.put("C1/c1.dll", new byte[]{1});
        Map<String, byte[]> cyc2Map = new LinkedHashMap<>();
        cyc2Map.put("C2/manifest.json", "{\\"Name\\":\\"C2\\",\\"Version\\":\\"1.0.0\\",\\"UniqueID\\":\\"Proof.Cycle2\\",\\"EntryDll\\":\\"c2.dll\\",\\"Dependencies\\":[{\\"UniqueID\\":\\"Proof.Cycle1\\"}]}".getBytes(StandardCharsets.UTF_8));
        cyc2Map.put("C2/c2.dll", new byte[]{2});
        store70.importModZipFile(app, makeZip(new File(ctx70.getFilesDir(), "cyc1.zip"), cyc1Map), null, 0);
        store70.importModZipFile(app, makeZip(new File(ctx70.getFilesDir(), "cyc2.zip"), cyc2Map), null, 0);
        for (SteaMuxCatalogAndStore.ModItem mi : store70.listInstalledMods(app)) {
            if ("Proof.Cycle1".equals(mi.id) || "Proof.Cycle2".equals(mi.id)) {
                if (mi.enabled || mi.issueWarning == null || !mi.issueWarning.contains("循环")) {
                    throw new AssertionError("RC11 Android failed to exclude dependency cycle for " + mi.id + ": enabled=" + mi.enabled + " warn=" + mi.issueWarning);
                }
            }
        }

        // RC12: 4-group x 60-iteration two-thread concurrency stress test (solo, listInstalledMods, describeExportableGameAndMods, exportGameAndModsToZip)
        // Zero lost config.json, zero lost mods, zero torn exports!
        Map<String, byte[]> concV1 = new LinkedHashMap<>();
        concV1.put("Mod/manifest.json", "{\\"Name\\":\\"Conc\\",\\"Version\\":\\"1.0.0\\",\\"UniqueID\\":\\"Conc.Mod\\",\\"EntryDll\\":\\"c.dll\\"}".getBytes(StandardCharsets.UTF_8));
        concV1.put("Mod/c.dll", "v1".getBytes(StandardCharsets.UTF_8));
        File concV1Zip = makeZip(new File(base, "conc_v1.zip"), concV1);
        Map<String, byte[]> concV2 = new LinkedHashMap<>();
        concV2.put("Mod/manifest.json", "{\\"Name\\":\\"Conc\\",\\"Version\\":\\"2.0.0\\",\\"UniqueID\\":\\"Conc.Mod\\",\\"EntryDll\\":\\"c.dll\\"}".getBytes(StandardCharsets.UTF_8));
        concV2.put("Mod/c.dll", new byte[65536]); // realistic size to overlap swap window
        File concV2Zip = makeZip(new File(base, "conc_v2.zip"), concV2);

        for (String group : new String[]{"solo", "list", "describe", "export"}) {
            for (int iter = 0; iter < 60; iter++) {
                Context cctx = new Context(new File(base, "conc_" + group + "_" + iter));
                final SteaMuxCatalogAndStore cstore = new SteaMuxCatalogAndStore(cctx);
                cstore.importModZipFile(app, concV1Zip, null, 0);
                File ccfg = new File(cstore.gameRoot(app), "mods/Conc.Mod/config.json");
                java.nio.file.Files.write(ccfg.toPath(), "{\\"player\\":42}".getBytes(StandardCharsets.UTF_8));

                final java.util.concurrent.CountDownLatch startGate = new java.util.concurrent.CountDownLatch(1);
                final Throwable[] readerErr = new Throwable[]{null};
                Thread reader = null;
                if (!"solo".equals(group)) {
                    reader = new Thread(() -> {
                        try {
                            startGate.await();
                            if ("list".equals(group)) {
                                cstore.listInstalledMods(app);
                            } else if ("describe".equals(group)) {
                                cstore.describeExportableGameAndMods(app);
                            } else {
                                File z = cstore.exportGameAndModsToZip(app);
                                if (z == null || !z.isFile()) {
                                    throw new AssertionError("Concurrent export returned null!");
                                }
                            }
                        } catch (Throwable t) {
                            readerErr[0] = t;
                        }
                    });
                    reader.start();
                }
                startGate.countDown();
                cstore.importModZipFile(app, concV2Zip, null, 0);
                if (reader != null) reader.join(5000L);
                if (readerErr[0] != null) {
                    throw new AssertionError("RC12 Android concurrent reader failed in " + group + "#" + iter, readerErr[0]);
                }
                if (cstore.listInstalledMods(app).size() != 1 || !ccfg.isFile()
                        || !"{\\"player\\":42}".equals(new String(java.nio.file.Files.readAllBytes(ccfg.toPath()), StandardCharsets.UTF_8))) {
                    throw new AssertionError("RC12 Android lost config/mod in concurrent " + group + "#" + iter);
                }
            }
        }

        // RC13: Crash after moving old mod to .rollback + unreadable pending tx marker ->
        // retrying valid OR invalid (shell) import MUST fail closed WITHOUT deleting .rollback or old config.json,
        // and once readable again, retry MUST restore old config.json and upgrade cleanly!
        Context deferCtx = new Context(new File(base, "defer_recovery_env"));
        SteaMuxCatalogAndStore deferStore = new SteaMuxCatalogAndStore(deferCtx);
        deferStore.importModZipFile(app, concV1Zip, null, 0);
        File deferMods = new File(deferStore.gameRoot(app), "mods");
        File deferLive = new File(deferMods, "Conc.Mod");
        File deferRb = new File(deferMods, ".steamux-rb-Conc.Mod.rollback");
        java.nio.file.Files.write(new File(deferLive, "config.json").toPath(), "{\\"player\\":99}".getBytes(StandardCharsets.UTF_8));
        if (!deferLive.renameTo(deferRb)) throw new AssertionError("Failed to stage rollback simulation");
        File deferPending = new File(deferMods, ".steamux-pending-tx.txt");
        java.nio.file.Files.write(deferPending.toPath(), "STATE=PENDING\\nBATCH=tx_defer\\nCREATED=\\nUPGRADED=Conc.Mod\\n".getBytes(StandardCharsets.UTF_8));
        Map<String, byte[]> deferShellMap = new LinkedHashMap<>();
        deferShellMap.put("Mod/manifest.json", "{\\"Name\\":\\"Conc\\",\\"Version\\":\\"9.9.9\\",\\"UniqueID\\":\\"Conc.Mod\\"}".getBytes(StandardCharsets.UTF_8));
        deferShellMap.put("Mod/README.txt", "shell".getBytes(StandardCharsets.UTF_8));
        File shellRetryZip = makeZip(new File(base, "defer_shell.zip"), deferShellMap);

        if (deferPending.setReadable(false, false) && !deferPending.canRead()) {
            try {
                // 1) List preserves .rollback & marker
                deferStore.listInstalledMods(app);
                if (!deferRb.isDirectory() || !new File(deferRb, "config.json").isFile() || !deferPending.isFile()) {
                    throw new AssertionError("RC13 Android list deleted .rollback while marker unreadable!");
                }
                // 2) Retrying valid upgrade fails closed with exact waiting-recovery message and preserves .rollback + config.json + marker
                boolean validBlocked = false;
                try { deferStore.importModZipFile(app, concV2Zip, null, 0); } catch (IOException expected) {
                    validBlocked = SteaMuxCatalogAndStore.MOD_RECOVERY_PENDING_MESSAGE.equals(expected.getMessage());
                }
                if (!validBlocked || !deferRb.isDirectory() || !new File(deferRb, "config.json").isFile() || !deferPending.isFile()) {
                    throw new AssertionError("RC13 Android valid retry overwrote/deleted .rollback while marker unreadable!");
                }
                // 3) Retrying shell pack ALSO fails closed BEFORE touching .rollback!
                boolean shellBlocked = false;
                try { deferStore.importModZipFile(app, shellRetryZip, null, 0); } catch (IOException expected) {
                    shellBlocked = SteaMuxCatalogAndStore.MOD_RECOVERY_PENDING_MESSAGE.equals(expected.getMessage());
                }
                if (!shellBlocked || !deferRb.isDirectory() || !new File(deferRb, "config.json").isFile() || !deferPending.isFile()) {
                    throw new AssertionError("RC13 Android shell retry deleted .rollback while marker unreadable!");
                }
            } finally {
                deferPending.setReadable(true, true);
            }
            // 4) Once readable again, retry upgrades cleanly AND preserves player config.json!
            deferStore.importModZipFile(app, concV2Zip, null, 0);
            File restoredCfg = new File(deferLive, "config.json");
            if (deferRb.exists() || deferPending.exists() || !restoredCfg.isFile()
                    || !"{\\"player\\":99}".equals(new String(java.nio.file.Files.readAllBytes(restoredCfg.toPath()), StandardCharsets.UTF_8))) {
                throw new AssertionError("RC13 Android post-unlock retry lost player config.json!");
            }
        }
        System.out.println("smapi_deps_flatten_and_rollback=PASS");

        // v1.0.3: Per-game uninstall (keep saves & mods), one-click clear all mods (keep depot & saves), and active-account-only save deletion
        Context cleanCtx = new Context(new File(base, "v103_cleanup_env"));
        SteaMuxCatalogAndStore cleanStore = new SteaMuxCatalogAndStore(cleanCtx);
        int cleanApp = SteaMuxCatalogAndStore.APP_STARDEW;
        File cleanRoot = cleanStore.gameRoot(cleanApp);
        File cleanDepot = new File(cleanRoot, "depot");
        cleanDepot.mkdirs();
        java.nio.file.Files.write(new File(cleanDepot, "Stardew Valley.dll").toPath(), new byte[4096]);
        java.nio.file.Files.write(new File(cleanRoot, "steamux-merged-dlcs.json").toPath(), "{\\"dlcs\\":[1]}".getBytes(StandardCharsets.UTF_8));
        cleanStore.importModZipFile(cleanApp, concV1Zip, null, 0);
        cleanStore.setModsMasterEnabled(cleanApp, true);
        try {
            // Seed Guest ("local"), Alice, and Bob saves + Modded saves + Backups
            SteaMuxKeystoreVault.activeSid = null;
            SteaMuxKeystoreVault.simulateLocked = false;
            File guestSave = new File(cleanStore.savesDir(cleanApp, false), "Guest_000");
            guestSave.getParentFile().mkdirs();
            java.nio.file.Files.write(guestSave.toPath(), "GUEST_SAVE".getBytes(StandardCharsets.UTF_8));
            cleanStore.createBackup(cleanApp, true);

            SteaMuxKeystoreVault.activeSid = "76561198000000011";
            SteaMuxCatalogAndStore.SaveDeleteTarget pinnedAlice = cleanStore.resolveVerifiedSaveDeleteTarget();
            if (!pinnedAlice.verified || !"76561198000000011".equals(pinnedAlice.accountKey)) {
                throw new AssertionError("v1.0.3 failed to pin verified Alice target!");
            }
            File aliceSave = new File(cleanStore.savesDir(cleanApp, false), "Alice_111");
            File aliceModSave = new File(cleanStore.savesDir(cleanApp, true), "Alice_Mod_111");
            aliceSave.getParentFile().mkdirs();
            aliceModSave.getParentFile().mkdirs();
            java.nio.file.Files.write(aliceSave.toPath(), "ALICE_SAVE".getBytes(StandardCharsets.UTF_8));
            java.nio.file.Files.write(aliceModSave.toPath(), "ALICE_MOD_SAVE".getBytes(StandardCharsets.UTF_8));
            cleanStore.createBackup(cleanApp, true);

            SteaMuxKeystoreVault.activeSid = "76561198000000022";
            File bobSave = new File(cleanStore.savesDir(cleanApp, false), "Bob_222");
            File bobModSave = new File(cleanStore.savesDir(cleanApp, true), "Bob_Mod_222");
            bobSave.getParentFile().mkdirs();
            bobModSave.getParentFile().mkdirs();
            java.nio.file.Files.write(bobSave.toPath(), "BOB_SAVE".getBytes(StandardCharsets.UTF_8));
            java.nio.file.Files.write(bobModSave.toPath(), "BOB_MOD_SAVE".getBytes(StandardCharsets.UTF_8));
            cleanStore.createBackup(cleanApp, true);

            // Guard 1 (Xinna RC1 synthetic repro): Alice confirmed delete-saves, then account switched to Bob before background execution ->
            // MUST abort fail-closed and keep Alice, Bob (std+mod+backups), AND Guest 100% intact!
            boolean switchBlocked = false;
            try {
                cleanStore.clearAccountSavesVerified(cleanApp, pinnedAlice.accountKey);
            } catch (IOException expected) {
                switchBlocked = true;
            }
            if (!switchBlocked || !aliceSave.isFile() || !aliceModSave.isFile()
                    || !bobSave.isFile() || !bobModSave.isFile() || cleanStore.listBackups(cleanApp).size() != 1
                    || !guestSave.isFile()) {
                throw new AssertionError("v1.0.3 A->B switch race was NOT blocked fail-closed!");
            }

            // Guard 2 (Xinna RC1 locked-vault repro): Keystore temporarily locked -> MUST NOT fall back to Guest ("local") or delete anything!
            SteaMuxKeystoreVault.simulateLocked = true;
            SteaMuxCatalogAndStore.SaveDeleteTarget lockedTarget = cleanStore.resolveVerifiedSaveDeleteTarget();
            if (lockedTarget.verified || lockedTarget.accountKey != null) {
                throw new AssertionError("v1.0.3 locked vault returned verified target!");
            }
            for (String attemptKey : new String[]{"local", pinnedAlice.accountKey, "76561198000000022"}) {
                boolean lockBlocked = false;
                try {
                    cleanStore.clearAccountSavesVerified(cleanApp, attemptKey);
                } catch (IOException expected) {
                    lockBlocked = true;
                }
                if (!lockBlocked) {
                    throw new AssertionError("v1.0.3 locked vault allowed save deletion for " + attemptKey);
                }
            }
            SteaMuxKeystoreVault.simulateLocked = false;
            if (!guestSave.isFile() || !aliceSave.isFile() || !bobSave.isFile()) {
                throw new AssertionError("v1.0.3 locked vault damaged Guest/Alice/Bob saves!");
            }

            if (cleanStore.measureGameFilesBytes(cleanApp) < 4096 || cleanStore.measureModsBytes(cleanApp) <= 0
                    || cleanStore.measureSavesBytesForAccount(cleanApp, "76561198000000022") <= 0) {
                throw new AssertionError("v1.0.3 storage measurement failed before cleanup");
            }
            long freedGame = cleanStore.uninstallGameFilesKeepSaves(cleanApp);
            if (freedGame < 4096 || cleanDepot.exists() || new File(cleanRoot, "steamux-merged-dlcs.json").exists()
                    || !aliceSave.isFile() || !bobSave.isFile() || !guestSave.isFile()
                    || cleanStore.listInstalledMods(cleanApp).size() != 1) {
                throw new AssertionError("v1.0.3 uninstallGameFilesKeepSaves broke saves or mods!");
            }
            // Recreate depot, then clearAllMods -> depot & saves stay, mods & master toggle reset
            cleanDepot.mkdirs();
            java.nio.file.Files.write(new File(cleanDepot, "Stardew Valley.dll").toPath(), new byte[2048]);
            long freedMods = cleanStore.clearAllMods(cleanApp);
            if (freedMods <= 0 || !cleanStore.listInstalledMods(cleanApp).isEmpty() || cleanStore.isModsMasterEnabled(cleanApp)
                    || !new File(cleanDepot, "Stardew Valley.dll").isFile() || !aliceSave.isFile() || !bobSave.isFile()) {
                throw new AssertionError("v1.0.3 clearAllMods broke depot, saves, or master toggle!");
            }
            // Verified Bob deletion while Bob IS active -> Bob std+mod+backups gone, Alice & Guest & depot stay intact!
            long freedBob = cleanStore.clearAccountSavesVerified(cleanApp, "76561198000000022");
            if (freedBob <= 0 || bobSave.exists() || bobModSave.exists() || !cleanStore.listBackups(cleanApp).isEmpty()
                    || !aliceSave.isFile() || !aliceModSave.isFile() || !guestSave.isFile()
                    || !new File(cleanDepot, "Stardew Valley.dll").isFile()) {
                throw new AssertionError("v1.0.3 clearAccountSavesVerified touched another account, left backups, or broke depot!");
            }
        } finally {
            SteaMuxKeystoreVault.simulateLocked = false;
            SteaMuxKeystoreVault.activeSid = null;
        }
        System.out.println("v103_android_uninstall_and_cleanup_guards=PASS");
    }
}
""",
        }

        with tempfile.TemporaryDirectory(prefix="steamux-android-jdk-test-") as td:
            td_path = pathlib.Path(td)
            src_dir = td_path / "src"
            out_dir = td_path / "classes"
            out_dir.mkdir(parents=True, exist_ok=True)

            java_files: list[str] = []
            for rel, code in stubs_and_harness.items():
                target = src_dir / rel
                target.parent.mkdir(parents=True, exist_ok=True)
                target.write_text(code.strip() + "\n", encoding="utf-8")
                java_files.append(str(target))

            auth_src = REPO_ROOT / "android" / "app" / "src" / "main" / "java" / "com" / "xinna" / "steamux" / "SteaMuxAndroidSteamAuth.java"
            nexus_android_src = REPO_ROOT / "android" / "app" / "src" / "main" / "java" / "com" / "xinna" / "steamux" / "SteaMuxNexusClient.java"
            workshop_dl_src = REPO_ROOT / "android" / "app" / "src" / "main" / "java" / "com" / "xinna" / "steamux" / "SteaMuxAndroidWorkshopDownloader.java"
            for extra_src in (store_src, auth_src, nexus_android_src, workshop_dl_src):
                copied = src_dir / "com" / "xinna" / "steamux" / extra_src.name
                copied.write_text(extra_src.read_text(encoding="utf-8"), encoding="utf-8")
                java_files.append(str(copied))

            cproc = subprocess.run(
                [javac_bin, "-encoding", "UTF-8", "-d", str(out_dir), *java_files],
                capture_output=True,
                text=True,
            )
            self.assertEqual(cproc.returncode, 0, msg=f"JAVAC STDOUT:\n{cproc.stdout}\nJAVAC STDERR:\n{cproc.stderr}")

            run_data = td_path / "run_data"
            run_data.mkdir(parents=True, exist_ok=True)
            proc = subprocess.run(
                [java_bin, "-cp", str(out_dir), "com.xinna.steamux.AndroidFullRegressionRunner", str(run_data)],
                capture_output=True,
                text=True,
            )
            self.assertEqual(proc.returncode, 0, msg=f"STDOUT:\n{proc.stdout}\nSTDERR:\n{proc.stderr}")
            self.assertIn("sts2_game_zip_protection=PASS", proc.stdout)
            self.assertIn("N=10 pick=oldest currentBackedUp=true sourcePresent=true", proc.stdout)
            self.assertIn("incomplete_and_tampered_backup_guard=PASS", proc.stdout)
            self.assertIn("account_switch_race_and_guest_claim=PASS", proc.stdout)
            self.assertIn("brotato_base_and_2dlc_merge=PASS", proc.stdout)
            self.assertIn("brotato_damaged_and_dlc_order=PASS", proc.stdout)
            self.assertIn("rc5_brotato_pck_and_mixed_dlc=PASS", proc.stdout)
            self.assertIn("guest_claim_collision_and_legacy_backup=PASS", proc.stdout)
            self.assertIn("concurrent_provider_and_130m_roundtrip=PASS", proc.stdout)
            self.assertIn("smapi_deps_flatten_and_rollback=PASS", proc.stdout)
            self.assertIn("v102_auth_persistence_renewal_and_mod_ux=PASS", proc.stdout)
            self.assertIn("v103_android_uninstall_and_cleanup_guards=PASS", proc.stdout)

    def test_08_ios_scoped_cloud_apply_and_10slot_oldest_restore(self) -> None:
        dotnet = shutil.which("dotnet") or "/home/zhangjiaen.cpfo/miniconda3/envs/mini_tk/bin/dotnet"
        if not pathlib.Path(dotnet).exists() and shutil.which("dotnet") is None:
            self.skipTest("dotnet SDK not installed on this runner")

        base = REPO_ROOT / "ios" / "sts2-host" / "src"
        mgr_src = (base / "STS2Mobile.FullGame" / "SteaMuxMultiGameManager.cs").read_text(encoding="utf-8")
        cred_src = (base / "STS2Mobile.Steam" / "Auth" / "SteamCredentialStore.cs").read_text(encoding="utf-8")

        def extract_cs_member(needle: str) -> str:
            idx = mgr_src.find(needle)
            self.assertGreaterEqual(idx, 0, f"Missing C# signature: {needle}")
            b_open = mgr_src.find("{", idx)
            semi = mgr_src.find(";", idx)
            if 0 <= semi and (b_open < 0 or semi < b_open):
                return mgr_src[idx : semi + 1]
            depth = 0
            for pos in range(b_open, len(mgr_src)):
                if mgr_src[pos] == "{":
                    depth += 1
                elif mgr_src[pos] == "}":
                    depth -= 1
                    if depth == 0:
                        end_pos = pos + 2 if (pos + 1 < len(mgr_src) and mgr_src[pos + 1] == ";") else pos + 1
                        return mgr_src[idx:end_pos]
            self.fail(f"Unbalanced braces for {needle}")

        with tempfile.TemporaryDirectory(prefix="steamux-ios-save-proof-") as td:
            d = pathlib.Path(td)
            for name in ("SaveArchive", "SaveBackupStore", "SaveImportStore", "StagedSave", "CloudSaveComparison", "PendingSaveImport"):
                raw_cs = (base / "STS2Mobile.Platform" / f"{name}.cs").read_text(encoding="utf-8")
                raw_cs = raw_cs.replace("Convert.ToHexStringLower(", "HexCompat.Lower(")
                (d / f"{name}.cs").write_text(raw_cs, encoding="utf-8")
            for name in ("ISecureStorage", "ITokenVault", "ILogger"):
                (d / f"{name}.cs").write_text((base / "STS2Mobile.Steam" / "Abstractions" / f"{name}.cs").read_text(encoding="utf-8"), encoding="utf-8")
            (d / "SteamTokenUnavailableException.cs").write_text(
                (base / "STS2Mobile.Steam" / "Auth" / "SteamTokenUnavailableException.cs").read_text(encoding="utf-8"),
                encoding="utf-8",
            )
            json_ctx_src = (base / "STS2Mobile.Steam" / "SteamStorageJsonContext.cs").read_text(encoding="utf-8")
            # Keep only the SteamProfile/SteamCredentialStore serializer attributes if other types exist in SteamStorageJsonContext
            (d / "SteamStorageJsonContext.cs").write_text(
                "using System.Text.Json.Serialization;\nusing STS2Mobile.Steam.Auth;\n"
                "namespace STS2Mobile.Steam;\n"
                "[JsonSerializable(typeof(SteamCredentialStore.SteamProfile))]\n"
                "[JsonSerializable(typeof(SteamCredentialStore.LegacyPayload))]\n"
                "internal partial class SteamStorageJsonContext : JsonSerializerContext { }\n"
                if "LegacyPayload" in cred_src
                else json_ctx_src,
                encoding="utf-8",
            )
            (d / "SteamCredentialStore.cs").write_text(cred_src, encoding="utf-8")
            (d / "AuthFakes.cs").write_text(
                "using System;\nusing STS2Mobile.Steam.Abstractions;\n"
                "public sealed class FakeSec : ISecureStorage {\n"
                "    public string? Encrypt(string p) => \"enc:\" + p;\n"
                "    public string? Decrypt(string c) => c.StartsWith(\"enc:\") ? c[4..] : null;\n"
                "    public void DeleteKey() {}\n"
                "}\n"
                "public sealed class FakeVault : ITokenVault {\n"
                "    public bool Seal(string p, bool l, bool r, string? e, Action<string> commit, out bool locked) { locked = l; commit(\"v:\" + p); return true; }\n"
                "    public string? Open(string c) => c.StartsWith(\"v:\") ? c[2..] : null;\n"
                "    public void DeleteKey() {}\n"
                "}\n"
                "public sealed class QuietLog : ILogger {\n"
                "    public void Info(string t, string m, Exception? e = null) {}\n"
                "    public void Warn(string t, string m, Exception? e = null) {}\n"
                "    public void Error(string t, string m, Exception? e = null) {}\n"
                "}\n",
                encoding="utf-8",
            )
            (d / "HexCompat.cs").write_text(
                "namespace STS2Mobile.Platform;\ninternal static class HexCompat { public static string Lower(byte[] b) => System.Convert.ToHexString(b).ToLowerInvariant(); }\n",
                encoding="utf-8",
            )

            mgr_methods = [
                extract_cs_member("public string CurrentAccountKey"),
                extract_cs_member("public static string SanitizeAccountKey"),
                extract_cs_member("public void MigrateFallbackAccountAliasIfNeeded"),
                extract_cs_member("public string GetGameRoot(uint appId)"),
                extract_cs_member("public string GetAccountRoot(uint appId)"),
                extract_cs_member("private string GetSavesRoot(uint appId)"),
                extract_cs_member("public string GetDepotFolder(uint appId)"),
                extract_cs_member("public string GetSavesFolder(uint appId, bool modded)"),
                extract_cs_member("public string GetBackupsFolder(uint appId)"),
                extract_cs_member("public string GetModsFolder(uint appId)"),
                extract_cs_member("public void EnsureIsolatedFolders(uint appId)"),
                extract_cs_member("public void ApplyBackupPolicyForGame(uint appId)"),
                extract_cs_member("public (long GameBytes, long ModBytes, long SaveBytes) MeasureAppStorageBytes(uint appId, string? targetAccountKey = null)"),
                extract_cs_member("public static void EnsureDirectoryWritablePreflight(string dirPath, string label)"),
                extract_cs_member("public static void EnsureTreeDeletablePreflight(string path, string label)"),
                extract_cs_member("public void PreflightUninstall(uint appId, bool alsoClearMods, bool alsoDeleteSaves = false, string? expectedAccountKey = null)"),
                extract_cs_member("public long UninstallGameFilesKeepSaves(uint appId)"),
                extract_cs_member("public (int RemovedMods, long FreedBytes) ClearAllMods(uint appId)"),
                extract_cs_member("public long DeleteLocalSavesForAccountVerified(uint appId, string expectedAccountKey)"),
                extract_cs_member("private static long SumDirectoryBytes(string path)"),
                extract_cs_member("public SteaMuxSaveZipInspection InspectSaveZip(uint appId, string archivePath)"),
                extract_cs_member("public int ImportSaveZip(uint appId, string archivePath, CancellationToken ct = default)"),
                extract_cs_member("private static readonly HashSet<string> AllowedMultiSaveExtensions"),
                extract_cs_member("private static readonly HashSet<string> RejectedNonSaveExtensions"),
                extract_cs_member("private static ValidatedMultiSaveArchive ParseAndValidateMultiGameSaveZip(uint appId, ZipArchive zip, CancellationToken ct)"),
                extract_cs_member("private static bool IsMultiSaveConfigSidecar(string innerRel)"),
                extract_cs_member("private static void ValidateAndDryRunMultiSaveEntry(uint appId, ZipArchiveEntry entry, string innerRel, long maxScopeBytes, ref long scopeBytes)"),
                extract_cs_member("public string DescribeExportableGameOrMods(uint appId)"),
                extract_cs_member("public string ExportMergedDepotArchive(SteaMuxGameEntry entry, CancellationToken ct)"),
                extract_cs_member("public string? ExportSavesZip(SteaMuxGameEntry entry)"),
                extract_cs_member("public IReadOnlyList<SteaMuxBackupSlot> ListBackups(uint appId)"),
                extract_cs_member("public SteaMuxBackupSlot? CreateBackup(uint appId, bool manual)"),
                extract_cs_member("internal SteaMuxBackupSlot? CreateBackupInternal(uint appId, bool manual, bool pruneOld, string? lockedAccountKey = null)"),
                extract_cs_member("public int RestoreBackup(uint appId, string backupId, CancellationToken ct = default)"),
                extract_cs_member("public void PruneBackups(uint appId, int maxKeep = MaxBackupSlots, string? protectedBackupId = null)"),
                extract_cs_member("private void PruneBackupsForAccount(uint appId, string accountKey, int maxKeep = MaxBackupSlots, string? protectedBackupId = null)"),
                extract_cs_member("private void MigrateLegacyLocalDataIfNeeded(uint appId, string localAcctRoot)"),
                extract_cs_member("private void RecoverInterruptedDepotSwap(uint appId)"),
                extract_cs_member("private void RecoverInterruptedSavesSwap(uint appId)"),
                extract_cs_member("private static List<(SteaMuxBackupSlot Slot, string ZipPath)> ReadAllBackupSlots(string folder)"),
                extract_cs_member("private static void CopySubtreeIfPresent(string fromDir, string toDir)"),
                extract_cs_member("private static void CopyConfigSidecarsIfPresent(string fromDir, string toDir)"),
                extract_cs_member("private static void ExtractEntryVerified(ZipArchiveEntry entry, string destPath, long maxTotalBytes, ref long runningTotal)"),
                extract_cs_member("private static void WriteJsonAtomically(string path, JsonObject obj)"),
                extract_cs_member("private const string ModStagingPrefix"),
                extract_cs_member("private const string ModStagingSuffix"),
                extract_cs_member("private const string ModRollbackPrefix"),
                extract_cs_member("private const string ModRollbackSuffix"),
                extract_cs_member("private const string SupportedSmapiApiVersion"),
                extract_cs_member("private readonly object _modsTxGate"),
                extract_cs_member("private int _activeModImportDepth"),
                extract_cs_member("public bool IsModsMasterEnabled(uint appId)"),
                extract_cs_member("public void SetModsMasterEnabled(uint appId, bool enabled)"),
                extract_cs_member("public bool IsSingleModUserSelected(uint appId, string modId)"),
                extract_cs_member("public void ToggleSingleMod(uint appId, string modId)"),
                extract_cs_member("public (int EnabledCount, int TotalCount, IReadOnlyList<SteaMuxUnifiedModItem> Items, HashSet<ulong> WorkshopIds) ReadMods(uint appId)"),
                extract_cs_member("public HashSet<int> ReadInstalledNexusIds(uint appId)"),
                extract_cs_member("public Dictionary<int, (bool Active, bool HasWarning)> ReadNexusModStates(uint appId)"),
                extract_cs_member("public const string ModRecoveryPendingMessage"),
                extract_cs_member("private enum ModSwapRecoveryStatus"),
                extract_cs_member("public bool IsModRecoveryPending(uint appId)"),
                extract_cs_member("public (bool Ok, string DisplayName) ImportModZip(uint appId, string archivePath)"),
                extract_cs_member("public (bool Ok, string DisplayName) ImportModZip(uint appId, string archivePath, string? sourceOverride, int? nexusModId = null)"),
                extract_cs_member("private const string PendingModTxFile"),
                extract_cs_member("private sealed record MultiGameWorkshopRecord"),
                extract_cs_member("private sealed class MultiGameModsState"),
                extract_cs_member("private MultiGameModsState LoadModsSettings(uint appId)"),
                extract_cs_member("private void SaveModsSettings(uint appId, MultiGameModsState state)"),
                extract_cs_member("private static void WritePendingModTxAtomically("),
                extract_cs_member("private static (string? BatchId, List<string> Created, List<string> Upgraded) TryReadExplicitPendingModTx(string pendingTxPath)"),
                extract_cs_member("private ModSwapRecoveryStatus RecoverInterruptedModsSwap(uint appId, string modsFolder)"),
                extract_cs_member("private static bool AllPeersCompleteWithBatch(string modsFolder, string batchId, IReadOnlyList<string> peers)"),
                extract_cs_member("private static (string? BatchId, IReadOnlyList<string> Peers) ReadModBatchInfo(string modDir)"),
                extract_cs_member("private static bool IsCompleteModDirectory(string modDir)"),
                extract_cs_member("private static bool IsManifestOrDocFilename(string fileName)"),
                extract_cs_member("private static void RestoreRollbackFolder(string rollbackDir, string livePath)"),
                extract_cs_member("private static string? ReadManifestUniqueIdOrNull(string modDir)"),
                extract_cs_member("private static string? FindCaseInsensitiveRelativeFile(string rootDir, string relSlashPath)"),
                extract_cs_member("private static void PreserveExistingModUserData(string existingModDir, string stagingDir)"),
                extract_cs_member("private static void RestoreRawFileIfChanged(string path, byte[]? previousBytes)"),
                extract_cs_member("private static string? ComputeModIssueWarning("),
                extract_cs_member("private static int CompareModSemVer(string? actualRaw, string? requiredRaw)"),
                extract_cs_member("private static void ExtractSmapiRequiredDependencies(JsonElement root, List<string> outRequired, ref string? minApiVersion)"),
                extract_cs_member("private static (string Name, string Version, string Source, ulong? WorkshopId, int? NexusModId, string UniqueId, string? MinApiVersion, IReadOnlyList<string> RequiredDeps) ReadSingleModMeta("),
                extract_cs_member("private static string SanitizeModId(string raw)"),
            ]

            prefs_src = (base / "STS2Mobile.FullGame" / "SteaMuxCatalogAndPrefs.cs").read_text(encoding="utf-8")
            nexus_src = (base / "STS2Mobile.FullGame" / "SteaMuxNexusClient.cs").read_text(encoding="utf-8")
            (d / "SteaMuxNexusClient.cs").write_text(nexus_src, encoding="utf-8")
            (d / "NexusTestStubs.cs").write_text(
                "using System;\nusing System.Collections.Generic;\n"
                "namespace Godot { public readonly struct Callable { private readonly Action _a; public Callable(Action a) => _a = a; public static Callable From(Action a) => new(a); public void CallDeferred() => _a?.Invoke(); } }\n"
                "namespace STS2Mobile.Platform {\n"
                "    public enum KeychainReadStatus { Found = 0, NotFound = 1, TemporarilyLocked = 2 }\n"
                "    public sealed class KeychainLockedException(string msg) : InvalidOperationException(msg);\n"
                "    public sealed class AppleKeychain(string s) {\n"
                "        private readonly string _s = s;\n"
                "        public static readonly Dictionary<string, byte[]> Store = new();\n"
                "        public static bool SimulateLocked;\n"
                "        public static bool SimulateWriteNoOp;\n"
                "        public (KeychainReadStatus Status, byte[]? Data) TryReadStatus(string k) {\n"
                "            if (SimulateLocked) return (KeychainReadStatus.TemporarilyLocked, null);\n"
                "            return Store.TryGetValue(_s + \":\" + k, out var b) ? (KeychainReadStatus.Found, b) : (KeychainReadStatus.NotFound, null);\n"
                "        }\n"
                "        public byte[]? Read(string k) { var r = TryReadStatus(k); if (r.Status == KeychainReadStatus.TemporarilyLocked) throw new KeychainLockedException(\"locked\"); return r.Data; }\n"
                "        public void Write(string k, byte[] v) { if (SimulateLocked) throw new KeychainLockedException(\"locked\"); if (!SimulateWriteNoOp) Store[_s + \":\" + k] = v; }\n"
                "        public void Delete(string k) { Store.Remove(_s + \":\" + k); }\n"
                "    }\n"
                "    public static class AppAbout { public static bool OpenNexusWebFlow(string u, string t) => false; public static string PollNexusWebFlowJson(bool consumeTerminal = false) => \"{\\\"state\\\":\\\"idle\\\"}\"; public static void CloseNexusWebFlow() {} }\n"
                "}\n",
                encoding="utf-8",
            )
            zi_start = prefs_src.index("public static class SteaMuxGameZipImporter")
            zi_end = prefs_src.index("public static class SteaMuxExternalLinks", zi_start)
            (d / "SteaMuxGameZipImporterSubset.cs").write_text(
                "using System;\nusing System.Collections.Generic;\nusing System.IO;\n"
                "using System.IO.Compression;\nusing System.Linq;\nusing System.Threading;\n"
                "using STS2Mobile.Platform;\n"
                "namespace STS2Mobile.FullGame;\n"
                "internal static class GameLayout {\n"
                "    public sealed record Item(string DepotPath, string GamePath, bool Optional);\n"
                "    public static Item[] Files => [new(\"sts2.dll\", \"original/sts2.dll\", false), new(\"Slay the Spire 2.pck\", \"original/Slay the Spire 2.pck\", false)];\n"
                "}\n"
                + prefs_src[zi_start:zi_end],
                encoding="utf-8",
            )

            multi_cs = (
                "using System;\nusing System.Collections.Generic;\nusing System.Globalization;\n"
                "using System.IO;\nusing System.IO.Compression;\nusing System.Linq;\n"
                "using System.Threading;\nusing System.Text.Json;\nusing System.Text.Json.Nodes;\n"
                "using STS2Mobile.Platform;\n"
                "namespace STS2Mobile.FullGame;\n"
                "public static class DepotDownload { public const string PartialSuffix = \".partial\"; }\n"
                "public static class SteaMuxCatalog { public const uint AppSlayTheSpire2 = 2868840; }\n"
                "public sealed record SteaMuxGameEntry(uint AppId, string TitleEn);\n"
                "public sealed class FakePrefs {\n"
                "    public bool ModsOn = true;\n"
                "    public bool IsModsMasterEnabled(uint appId) => ModsOn;\n"
                "}\n"
                "public sealed record SteaMuxBackupSlot(string Id, bool IsManual, DateTimeOffset CreatedUtc, int Files, long TotalBytes, SaveBackupEntry? NativeEntry = null);\n"
                "public sealed record HallModStatus(string Text, bool Warning);\n"
                "public sealed record SteaMuxUnifiedModItem(string Id, string Name, string SourceLabel, string VersionLabel, bool On, string? IssueWarning, ulong? WorkshopItemId, int? NexusModId = null, HallModStatus? LoadStatus = null);\n"
                "public sealed record SteaMuxSaveZipInspection(uint AppId, string ArchivePath, int Files, int Profiles, long UncompressedBytes, bool HasModded, bool HasStandard = true, bool HasModSidecarsOnly = false);\n"
                "public sealed class SteaMuxMultiGameManager {\n"
                "    private sealed record ValidatedMultiSaveEntry(ZipArchiveEntry Entry, string InnerRelative, bool IsModded, bool IsConfigSidecar);\n"
                "    private sealed record ValidatedMultiSaveArchive(List<ValidatedMultiSaveEntry> Entries, HashSet<string> TopFolders, long TotalBytes, bool HasStandard, bool HasModded, bool HasModSidecarsOnly);\n"
                "    private const string InstalledBuildFile = \"installed-build.json\";\n"
                "    private const string InstalledMarkerCompatFile = \".steamux_installed.json\";\n"
                "    private const string MergedDlcsFile = \"steamux-merged-dlcs.json\";\n"
                "    private const string ModsSettingsFile = \"mods-settings.json\";\n"
                "    private const int MaxBackupSlots = 10;\n"
                "    private const long MaxSaveArchiveBytes = 128L * 1024 * 1024;\n"
                "    private const long MaxBackupArchiveBytes = 256L * 1024 * 1024;\n"
                "    private readonly string _userRoot;\n"
                "    private readonly string _gamesRoot;\n"
                "    public readonly FakePrefs _prefs = new();\n"
                "    private string _currentAccountKey = \"local\";\n"
                "    public SteaMuxMultiGameManager(string userRootOnDisk) { _userRoot = userRootOnDisk; _gamesRoot = Path.Combine(userRootOnDisk, \"games\"); }\n"
                "    private string ResolveSpire2SavesRoot() => Path.Combine(_userRoot, \"steam\", _currentAccountKey);\n"
                + "\n\n".join(mgr_methods)
                + "\n}\n"
            )
            (d / "MultiSaveSubset.cs").write_text(multi_cs, encoding="utf-8")
            (d / "DeviceStorageStub.cs").write_text(
                "using System.Collections.Generic;\nnamespace STS2Mobile.Platform;\n"
                "public static class DeviceStorage {\n"
                "    public static readonly HashSet<string> Excluded = new();\n"
                "    public static bool ExcludeFromBackup(string path) { Excluded.Add(path); return true; }\n"
                "    public static bool IncludeInBackup(string path) { Excluded.Remove(path); return true; }\n"
                "    public static bool IsExcludedFromBackup(string path) => Excluded.Contains(path);\n"
                "}\n",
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
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using STS2Mobile.FullGame;
using STS2Mobile.Platform;
using STS2Mobile.Steam.Auth;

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

    // S1-A & S1-B: Cloud SaveImportStore Standard/Modded isolation + sidecar preservation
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

    File.WriteAllText(stdPath, "STD_KEEP");
    File.WriteAllText(modPath, "MOD_OLD");
    byte[] cloudMod = Encoding.UTF8.GetBytes("CLOUD_MOD");
    store.Stage(acct, [new StagedSave(relName, cloudMod, Convert.ToHexString(SHA1.HashData(cloudMod)).ToLowerInvariant(), DateTimeOffset.UtcNow.ToUnixTimeSeconds())], "Steam Cloud download", DateTime.UtcNow.AddSeconds(2), targetSet: SaveSetKind.Modded);
    string bk2 = store.Apply(store.FindPending(acct)!, DateTime.UtcNow.AddSeconds(2));
    bool s1b = File.ReadAllText(stdPath) == "STD_KEEP" && File.ReadAllText(modPath) == "CLOUD_MOD" && File.ReadAllText(modSidecar) == "SIDECAR" && Directory.Exists(bk2);
    Console.WriteLine($"S1-B Modded-only apply: std={File.ReadAllText(stdPath)} mod={File.ReadAllText(modPath)} {(s1b ? "PASS" : "FAIL")}");
    failed |= !s1b;

    // Z1: STS2 SaveArchive.Import single-scope Standard-only and Modded-only ZIPs preserve unselected scope & mod_cfg.json
    string z1UserRoot = Path.Combine(tmp.FullName, "z1_sts2");
    string z1AcctDir = Path.Combine(z1UserRoot, "steam", acct);
    string z1Std = Path.Combine(z1AcctDir, relName);
    string z1Mod = Path.Combine(z1AcctDir, "modded", relName);
    string z1Side = Path.Combine(z1AcctDir, "modded", "mod_cfg.json");
    Directory.CreateDirectory(Path.GetDirectoryName(z1Std)!);
    Directory.CreateDirectory(Path.GetDirectoryName(z1Mod)!);
    File.WriteAllText(z1Std, "STD_ORIG");
    File.WriteAllText(z1Mod, "MOD_ORIG");
    File.WriteAllText(z1Side, "SIDE_ORIG");

    string stdZip = Path.Combine(tmp.FullName, "std_only.zip");
    using (var z = ZipFile.Open(stdZip, ZipArchiveMode.Create))
    {
        using var w = new StreamWriter(z.CreateEntry(relName).Open());
        w.Write("STD_NEW");
    }
    var stdInsp = SaveArchive.Inspect(stdZip);
    SaveArchive.Import(z1UserRoot, acct, stdZip, DateTime.UtcNow);
    bool z1StdOk = stdInsp.HasStandard && !stdInsp.HasModded
        && File.ReadAllText(z1Std) == "STD_NEW"
        && File.ReadAllText(z1Mod) == "MOD_ORIG"
        && File.ReadAllText(z1Side) == "SIDE_ORIG";

    string modZip = Path.Combine(tmp.FullName, "mod_only.zip");
    using (var z = ZipFile.Open(modZip, ZipArchiveMode.Create))
    {
        using var w = new StreamWriter(z.CreateEntry("modded/" + relName).Open());
        w.Write("MOD_NEW");
    }
    var modInsp = SaveArchive.Inspect(modZip);
    SaveArchive.Import(z1UserRoot, acct, modZip, DateTime.UtcNow.AddSeconds(2));
    bool z1ModOk = !modInsp.HasStandard && modInsp.HasModded
        && File.ReadAllText(z1Std) == "STD_NEW"
        && File.ReadAllText(z1Mod) == "MOD_NEW"
        && File.ReadAllText(z1Side) == "SIDE_ORIG";
    Console.WriteLine($"Z1 STS2 scoped import: stdOnly={z1StdOk} modOnly={z1ModOk} {((z1StdOk && z1ModOk) ? "PASS" : "FAIL")}");
    failed |= !(z1StdOk && z1ModOk);

    // Z2: Brotato flat unprefixed save ZIP with Mods ON previews Standard & writes Standard, and README.txt is rejected!
    string z2Root = Path.Combine(tmp.FullName, "z2_brotato");
    var z2Mgr = new SteaMuxMultiGameManager(z2Root) { CurrentAccountKey = acct };
    z2Mgr._prefs.ModsOn = true;
    z2Mgr.EnsureIsolatedFolders(1942280u);
    string bStd = Path.Combine(z2Mgr.GetSavesFolder(1942280u, false), "orig.save");
    string bMod = Path.Combine(z2Mgr.GetSavesFolder(1942280u, true), "mod_keep.save");
    File.WriteAllText(bStd, "B_STD_ORIG");
    File.WriteAllText(bMod, "B_MOD_KEEP");

    // Verify iCloud backup policy excludes ONLY depot & mods, NOT gameRoot or saves!
    bool backupPolicyOk = !DeviceStorage.IsExcludedFromBackup(z2Mgr.GetSavesFolder(1942280u, false))
        && !DeviceStorage.IsExcludedFromBackup(z2Mgr.GetGameRoot(1942280u))
        && DeviceStorage.IsExcludedFromBackup(z2Mgr.GetDepotFolder(1942280u))
        && DeviceStorage.IsExcludedFromBackup(z2Mgr.GetModsFolder(1942280u));
    failed |= !backupPolicyOk;

    string readmeZip = Path.Combine(tmp.FullName, "readme_only.zip");
    using (var z = ZipFile.Open(readmeZip, ZipArchiveMode.Create))
    {
        using var w = new StreamWriter(z.CreateEntry("README.txt").Open());
        w.Write("not a save");
    }
    bool readmeRejected = false;
    try { z2Mgr.ImportSaveZip(1942280u, readmeZip); } catch (InvalidDataException) { readmeRejected = true; }
    bool z2ReadmeOk = readmeRejected && z2Mgr.ListBackups(1942280u).Count == 0 && File.ReadAllText(bMod) == "B_MOD_KEEP";

    string flatZip = Path.Combine(tmp.FullName, "flat_save.zip");
    using (var z = ZipFile.Open(flatZip, ZipArchiveMode.Create))
    {
        using var w = new StreamWriter(z.CreateEntry("test.save").Open());
        w.Write("FLAT_STD");
    }
    var flatInsp = z2Mgr.InspectSaveZip(1942280u, flatZip);
    z2Mgr.ImportSaveZip(1942280u, flatZip);
    bool z2FlatOk = flatInsp.HasStandard && !flatInsp.HasModded
        && File.ReadAllText(Path.Combine(z2Mgr.GetSavesFolder(1942280u, false), "test.save")) == "FLAT_STD"
        && File.ReadAllText(bMod) == "B_MOD_KEEP";
    Console.WriteLine($"Z2 Brotato flat+README guard: readmeOk={z2ReadmeOk} flatOk={z2FlatOk} backupPolicyOk={backupPolicyOk} {((z2ReadmeOk && z2FlatOk && backupPolicyOk) ? "PASS" : "FAIL")}");
    failed |= !(z2ReadmeOk && z2FlatOk && backupPolicyOk);

    // Z3: 65 MiB standard + 65 MiB modded (130 MiB combined) backup, restore, ExportSavesZip, InspectSaveZip & ImportSaveZip roundtrip!
    string z3Root = Path.Combine(tmp.FullName, "z3_130mb");
    var z3Mgr = new SteaMuxMultiGameManager(z3Root) { CurrentAccountKey = acct };
    z3Mgr.EnsureIsolatedFolders(413150u);
    string s65 = Path.Combine(z3Mgr.GetSavesFolder(413150u, false), "std65.sav");
    string m65 = Path.Combine(z3Mgr.GetSavesFolder(413150u, true), "mod65.sav");
    byte[] buf65 = new byte[65 * 1024 * 1024];
    buf65[0] = 0x5A; buf65[^1] = 0x33;
    File.WriteAllBytes(s65, buf65);
    File.WriteAllBytes(m65, buf65);
    var slot130 = z3Mgr.CreateBackup(413150u, true)!;
    File.WriteAllText(s65, "CHANGED");
    int restoredFiles = z3Mgr.RestoreBackup(413150u, slot130.Id);
    string exported130Zip = z3Mgr.ExportSavesZip(new SteaMuxGameEntry(413150u, "Stardew Valley"))!;
    var inspect130 = z3Mgr.InspectSaveZip(413150u, exported130Zip);
    File.WriteAllText(s65, "LIVE");
    File.WriteAllText(m65, "LIVE");
    int reimported130 = z3Mgr.ImportSaveZip(413150u, exported130Zip);
    File.Delete(exported130Zip);
    bool z3Ok = restoredFiles == 2 && reimported130 == 2 && inspect130.Files == 2
        && new FileInfo(s65).Length == buf65.Length && new FileInfo(m65).Length == buf65.Length;
    Console.WriteLine($"Z3 130MiB dual-scope backup+export+reimport: files={reimported130} {(z3Ok ? "PASS" : "FAIL")}");
    failed |= !z3Ok;

    // Z4: S1 native export with sidecar mod_cfg.json + S4 empty/config/plain/standard + iOS game ZIP 0-byte guards!
    foreach (bool withCfg in new[] { false, true })
    {
        string pDir = Path.Combine(tmp.FullName, "s1_" + withCfg);
        string srcD = Path.Combine(pDir, "src"), dstD = Path.Combine(pDir, "dst");
        string dstAcct = Path.Combine(dstD, "steam", acct);
        Directory.CreateDirectory(Path.Combine(dstAcct, "profile1/saves"));
        Directory.CreateDirectory(Path.Combine(dstAcct, "modded/profile1/saves"));
        File.WriteAllText(Path.Combine(dstAcct, relName), "STD");
        File.WriteAllText(Path.Combine(dstAcct, "modded", relName), "MOD");
        File.WriteAllText(Path.Combine(dstAcct, "modded/mod_cfg.json"), "{\\"setting\\":2}");
        Directory.CreateDirectory(Path.Combine(srcD, "steam", acct, "profile1/saves"));
        File.WriteAllText(Path.Combine(srcD, "steam", acct, relName), "NEW_STD");
        if (withCfg)
        {
            Directory.CreateDirectory(Path.Combine(srcD, "steam", acct, "modded"));
            File.WriteAllText(Path.Combine(srcD, "steam", acct, "modded/mod_cfg.json"), "{\\"setting\\":1}");
        }
        var exp = SaveArchive.Export(srcD, acct, Path.Combine(pDir, "tx"), DateTime.UtcNow)!;
        var vw = SaveArchive.Inspect(exp.ArchivePath);
        SaveArchive.Import(dstD, acct, exp.ArchivePath, DateTime.UtcNow);
        bool s1Ok = vw.HasStandard && !vw.HasModded
            && File.ReadAllText(Path.Combine(dstAcct, relName)) == "NEW_STD"
            && File.ReadAllText(Path.Combine(dstAcct, "modded", relName)) == "MOD"
            && File.ReadAllText(Path.Combine(dstAcct, "modded/mod_cfg.json")) == "{\\"setting\\":2}";
        failed |= !s1Ok;
    }

    foreach (var (tag, entryName, payload, expectAcceptStd) in new[]
    {
        ("empty", "test.save", "", false),
        ("config", "modded/mod_cfg.json", "{\\"setting\\":1}", false),
        ("json_bad", "dump.json", "{", false),
        ("standard", "standard/test.save", "valid", true),
    })
    {
        string cDir = Path.Combine(tmp.FullName, "s4_" + tag);
        var cm = new SteaMuxMultiGameManager(cDir) { CurrentAccountKey = acct };
        cm.EnsureIsolatedFolders(1942280u);
        string cStd = Path.Combine(cm.GetSavesFolder(1942280u, false), "test.save");
        string cMod = Path.Combine(cm.GetSavesFolder(1942280u, true), "test.save");
        File.WriteAllText(cStd, "STD");
        File.WriteAllText(cMod, "MOD");
        string zp = Path.Combine(cDir, "in.zip");
        using (var z = ZipFile.Open(zp, ZipArchiveMode.Create))
        {
            using var w = new StreamWriter(z.CreateEntry(entryName).Open());
            w.Write(payload);
        }
        try { cm.InspectSaveZip(1942280u, zp); cm.ImportSaveZip(1942280u, zp); } catch (InvalidDataException) { }
        bool cOk = expectAcceptStd
            ? (File.ReadAllText(cStd) == "valid" && File.ReadAllText(cMod) == "MOD")
            : (File.ReadAllText(cStd) == "STD" && File.ReadAllText(cMod) == "MOD");
        failed |= !cOk;
    }

    foreach (var (gName, gApp, mainName, filesDict) in new (string, uint, string, Dictionary<string, byte[]>)[]
    {
        ("brotato_missing", 1942280u, "Brotato.pck", new() { ["notes.txt"] = [1] }),
        ("brotato_empty", 1942280u, "Brotato.pck", new() { ["Brotato.pck"] = [] }),
        ("stardew_no_content", 413150u, "Stardew Valley.dll", new() { ["Stardew Valley.dll"] = [77, 90] }),
        ("stardew_empty_dll", 413150u, "Stardew Valley.dll", new() { ["Stardew Valley.dll"] = [], ["Content/item.txt"] = [1] }),
    })
    {
        string gRoot = Directory.CreateDirectory(Path.Combine(tmp.FullName, "gzip_" + gName)).FullName;
        string liveDepot = Directory.CreateDirectory(Path.Combine(gRoot, "depot")).FullName;
        File.WriteAllText(Path.Combine(liveDepot, "old-marker.txt"), "preserve");
        File.WriteAllText(Path.Combine(liveDepot, mainName), "existing nonempty file");
        string gZip = Path.Combine(gRoot, "input.zip");
        using (var z = ZipFile.Open(gZip, ZipArchiveMode.Create))
        {
            foreach (var kv in filesDict)
            {
                using var s = z.CreateEntry(kv.Key).Open();
                s.Write(kv.Value);
            }
        }
        var gRes = SteaMuxGameZipImporter.ImportArchive(gApp, gZip, liveDepot, CancellationToken.None);
        bool gOk = !gRes.Ok
            && File.ReadAllText(Path.Combine(liveDepot, "old-marker.txt")) == "preserve"
            && File.ReadAllText(Path.Combine(liveDepot, mainName)) == "existing nonempty file";
        failed |= !gOk;
    }
    Console.WriteLine($"Z4 S1+S4+GameZipImporter guards: {(!failed ? "PASS" : "FAIL")}");

    // Account cold-restart continuity for non-STS2 owner + fallback alias migration INCLUDING backup restore & cross-account rejection!
    string credDir = Path.Combine(tmp.FullName, "cred_dir");
    Directory.CreateDirectory(credDir);
    var sec = new FakeSec();
    var vlt = new FakeVault();
    var log = new QuietLog();
    var c1 = new SteamCredentialStore(credDir, sec, vlt, log);
    c1.Load();
    c1.Save("test_reviewer", "refresh-tok");
    c1.RecordAccountIdentity(76561198012345678UL);
    c1.ForgetOwnership();
    var cCold = new SteamCredentialStore(credDir, sec, vlt, log);
    cCold.Load();
    bool acctColdOk = cCold.HasCredentials && !cCold.OwnershipConfirmed && cCold.SteamId == null && cCold.AccountSteamId == 76561198012345678UL;

    bool migOk = true;
    foreach (uint gameId in new[] { 413150u, 1942280u })
    {
        string migRoot = Path.Combine(tmp.FullName, "mig_" + gameId);
        var migMgr = new SteaMuxMultiGameManager(migRoot) { CurrentAccountKey = "test_reviewer" };
        migMgr.EnsureIsolatedFolders(gameId);
        string preSave = Path.Combine(migMgr.GetSavesFolder(gameId, false), "farm.save");
        File.WriteAllText(preSave, "PRE_RC3_SAVE");
        var preBak = migMgr.CreateBackup(gameId, true)!;
        migMgr.MigrateFallbackAccountAliasIfNeeded("76561198012345678", "test_reviewer");
        migMgr.CurrentAccountKey = "76561198012345678";
        string postSave = Path.Combine(migMgr.GetSavesFolder(gameId, false), "farm.save");
        File.WriteAllText(postSave, "MUTATED_AFTER_MIGRATION");
        int restoredMig = migMgr.RestoreBackup(gameId, preBak.Id);
        migOk &= restoredMig == 1 && File.ReadAllText(postSave) == "PRE_RC3_SAVE";

        // Genuine foreign account metadata inside backups folder MUST still be rejected!
        var foreignBak = migMgr.CreateBackup(gameId, true)!;
        string foreignMeta = Path.Combine(migMgr.GetBackupsFolder(gameId), foreignBak.Id + ".zip.json");
        File.WriteAllText(foreignMeta, "{\\"id\\":\\"" + foreignBak.Id + "\\",\\"account\\":\\"other_foreign_user\\",\\"manual\\":true,\\"files\\":1,\\"totalBytes\\":12}");
        bool crossRejected = false;
        try { migMgr.RestoreBackup(gameId, foreignBak.Id); } catch (InvalidDataException) { crossRejected = true; }
        migOk &= crossRejected;
    }
    Console.WriteLine($"Account cold-restart & alias migration: coldOk={acctColdOk} migOk={migOk} {((acctColdOk && migOk) ? "PASS" : "FAIL")}");
    failed |= !(acctColdOk && migOk);

    // S2: 9-slot oldest, 10-slot newest, AND 10-slot oldest restore + Account B isolation!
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
        bool sourcePresent = afterSlots.Any(s => s.Id == chosen.Id);
        bool ok = File.ReadAllText(saveFile) == expected && afterSlots.Count <= 10 && sourcePresent;
        Console.WriteLine($"S2 N={n} pick={(pickNewest ? "newest" : "oldest")} active={File.ReadAllText(saveFile)} expected={expected} slotsAfter={afterSlots.Count} {(ok ? "PASS" : "FAIL")}");
        failed |= !ok;

        mgr.CurrentAccountKey = "acct_beta";
        bool isolated = mgr.ListBackups(appId).Count == 0 && !File.Exists(Path.Combine(mgr.GetSavesFolder(appId, false), "demo.txt"));
        failed |= !isolated;
    }

    // Z5 (RC5): S5 Mod progress import for 1942280 & 413150 preserves destination mod_cfg.json whether ZIP omits or includes mod_cfg.json,
    // while config-only archive still updates mod_cfg.json without touching progress!
    bool s5AllOk = true;
    foreach (var (s5App, s5Rel, oldPayload, newPayload) in new[]
    {
        (1942280u, "progress.save", "{\\"gold\\":1}", "{\\"gold\\":99}"),
        (413150u, "Farm_123/Farm_123", "<SaveGame>old</SaveGame>", "<SaveGame>new</SaveGame>"),
    })
    {
        foreach (bool cfgInZip in new[] { false, true })
        {
            string s5Dir = Path.Combine(tmp.FullName, $"s5_{s5App}_{cfgInZip}");
            var dstMgr = new SteaMuxMultiGameManager(Path.Combine(s5Dir, "dst")) { CurrentAccountKey = acct };
            dstMgr.EnsureIsolatedFolders(s5App);
            string dstStd = Path.Combine(dstMgr.GetSavesFolder(s5App, false), s5Rel);
            string dstMod = Path.Combine(dstMgr.GetSavesFolder(s5App, true), s5Rel);
            string dstCfg = Path.Combine(dstMgr.GetSavesFolder(s5App, true), "mod_cfg.json");
            Directory.CreateDirectory(Path.GetDirectoryName(dstStd)!);
            Directory.CreateDirectory(Path.GetDirectoryName(dstMod)!);
            File.WriteAllText(dstStd, "KEEP_STD");
            File.WriteAllText(dstMod, oldPayload);
            File.WriteAllText(dstCfg, "{\\"setting\\":2}");

            var srcMgr = new SteaMuxMultiGameManager(Path.Combine(s5Dir, "src")) { CurrentAccountKey = acct };
            srcMgr.EnsureIsolatedFolders(s5App);
            string srcMod = Path.Combine(srcMgr.GetSavesFolder(s5App, true), s5Rel);
            Directory.CreateDirectory(Path.GetDirectoryName(srcMod)!);
            File.WriteAllText(srcMod, newPayload);
            if (cfgInZip)
                File.WriteAllText(Path.Combine(srcMgr.GetSavesFolder(s5App, true), "mod_cfg.json"), "{\\"setting\\":1}");

            string exported = srcMgr.ExportSavesZip(new SteaMuxGameEntry(s5App, "Game" + s5App))!;
            var insp = dstMgr.InspectSaveZip(s5App, exported);
            dstMgr.ImportSaveZip(s5App, exported);
            bool caseOk = !insp.HasStandard && insp.HasModded
                && File.ReadAllText(dstStd) == "KEEP_STD"
                && File.ReadAllText(dstMod) == newPayload
                && File.ReadAllText(dstCfg) == "{\\"setting\\":2}";
            s5AllOk &= caseOk;
        }
    }
    // Config-only archive updates mod_cfg.json while keeping both Standard and Modded progress
    {
        string cOnlyDir = Path.Combine(tmp.FullName, "s5_cfg_only");
        var cm = new SteaMuxMultiGameManager(cOnlyDir) { CurrentAccountKey = acct };
        cm.EnsureIsolatedFolders(1942280u);
        string cs = Path.Combine(cm.GetSavesFolder(1942280u, false), "progress.save");
        string cmd = Path.Combine(cm.GetSavesFolder(1942280u, true), "progress.save");
        string ccfg = Path.Combine(cm.GetSavesFolder(1942280u, true), "mod_cfg.json");
        File.WriteAllText(cs, "KEEP_STD");
        File.WriteAllText(cmd, "KEEP_MOD");
        File.WriteAllText(ccfg, "{\\"setting\\":2}");
        string czip = Path.Combine(cOnlyDir, "cfg_only.zip");
        using (var z = ZipFile.Open(czip, ZipArchiveMode.Create))
        {
            using var w = new StreamWriter(z.CreateEntry("modded/mod_cfg.json").Open());
            w.Write("{\\"setting\\":9}");
        }
        var cinsp = cm.InspectSaveZip(1942280u, czip);
        cm.ImportSaveZip(1942280u, czip);
        s5AllOk &= !cinsp.HasStandard && !cinsp.HasModded && cinsp.HasModSidecarsOnly
            && File.ReadAllText(cs) == "KEEP_STD"
            && File.ReadAllText(cmd) == "KEEP_MOD"
            && File.ReadAllText(ccfg) == "{\\"setting\\":9}";
    }
    Console.WriteLine($"Z5 S5 Mod progress + sidecar preservation: {(s5AllOk ? "PASS" : "FAIL")}");
    failed |= !s5AllOk;

    // Z6 (RC5): iOS SteaMuxGameZipImporter truncated PCK directory rejection + nested DLC/Brotato_Abyssal_Terrors.pck retention!
    static byte[] MakeGdpcV1(int totalLen, int entryCount)
    {
        byte[] b = new byte[totalLen];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(0, 4), 0x43504447u);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(4, 4), 1);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(8, 4), 3);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(12, 4), 5);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(16, 4), 3);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(84, 4), entryCount);
        return b;
    }
    bool z6Ok = true;
    foreach (var (tag, entriesMap) in new (string, Dictionary<string, byte[]>)[]
    {
        ("main_missing_dir", new() { ["Brotato.pck"] = MakeGdpcV1(88, 1) }),
        ("dlc_missing_dir", new() { ["Brotato.pck"] = MakeGdpcV1(112, 0), ["Brotato_New_Dawn.pck"] = MakeGdpcV1(88, 1) }),
    })
    {
        string dir6 = Directory.CreateDirectory(Path.Combine(tmp.FullName, "z6_" + tag)).FullName;
        string dep6 = Directory.CreateDirectory(Path.Combine(dir6, "depot")).FullName;
        byte[] origBase = MakeGdpcV1(120, 0);
        byte[] origDlc = MakeGdpcV1(124, 0);
        File.WriteAllBytes(Path.Combine(dep6, "Brotato.pck"), origBase);
        File.WriteAllBytes(Path.Combine(dep6, "Brotato_Abyssal_Terrors.pck"), origDlc);
        string zip6 = Path.Combine(dir6, "bad.zip");
        using (var z = ZipFile.Open(zip6, ZipArchiveMode.Create))
        {
            foreach (var kv in entriesMap)
            {
                using var s = z.CreateEntry(kv.Key).Open();
                s.Write(kv.Value);
            }
        }
        var r6 = SteaMuxGameZipImporter.ImportArchive(1942280u, zip6, dep6, CancellationToken.None);
        z6Ok &= !r6.Ok
            && File.ReadAllBytes(Path.Combine(dep6, "Brotato.pck")).SequenceEqual(origBase)
            && File.ReadAllBytes(Path.Combine(dep6, "Brotato_Abyssal_Terrors.pck")).SequenceEqual(origDlc)
            && !File.Exists(Path.Combine(dep6, "Brotato_New_Dawn.pck"));
    }
    {
        string dirNested = Directory.CreateDirectory(Path.Combine(tmp.FullName, "z6_nested")).FullName;
        string depNested = Path.Combine(dirNested, "depot");
        string zFirst = Path.Combine(dirNested, "first.zip");
        using (var z = ZipFile.Open(zFirst, ZipArchiveMode.Create))
        {
            using (var s1 = z.CreateEntry("Brotato/Brotato.pck").Open()) s1.Write(MakeGdpcV1(112, 0));
            using (var s2 = z.CreateEntry("Brotato/DLC/Brotato_Abyssal_Terrors.pck").Open()) s2.Write(MakeGdpcV1(116, 0));
        }
        var res1 = SteaMuxGameZipImporter.ImportArchive(1942280u, zFirst, depNested, CancellationToken.None);
        string zSecond = Path.Combine(dirNested, "second.zip");
        using (var z = ZipFile.Open(zSecond, ZipArchiveMode.Create))
        {
            using var s1 = z.CreateEntry("Brotato/Brotato.pck").Open();
            s1.Write(MakeGdpcV1(140, 0));
        }
        var res2 = SteaMuxGameZipImporter.ImportArchive(1942280u, zSecond, depNested, CancellationToken.None);
        z6Ok &= res1.Ok && res2.Ok
            && File.Exists(Path.Combine(depNested, "DLC", "Brotato_Abyssal_Terrors.pck"))
            && res2.MergedDlcPacks.Count == 1;
    }
    Console.WriteLine($"Z6 iOS Brotato PCK bounds & nested DLC retention: {(z6Ok ? "PASS" : "FAIL")}");
    failed |= !z6Ok;

    // Z7 (RC8): iOS SMAPI manifest.json comments/trailing-comma, wrapper flattening, Dependencies check & failure rollback!
    bool z7Ok = true;
    {
        string z7Dir = Path.Combine(tmp.FullName, "z7_smapi");
        var z7Mgr = new SteaMuxMultiGameManager(z7Dir) { CurrentAccountKey = acct };
        string npcZip = Path.Combine(z7Dir, "npc.zip");
        Directory.CreateDirectory(z7Dir);
        using (var z = ZipFile.Open(npcZip, ZipArchiveMode.Create))
        {
            using (var w = new StreamWriter(z.CreateEntry("NPCMapLocations/manifest.json").Open()))
            {
                w.Write("// SMAPI comment\\n{\\n  \\"Name\\": \\"NPC Map Locations\\",\\n  \\"Version\\": \\"3.3.1\\",\\n  \\"UniqueID\\": \\"Bouhm.NPCMapLocations\\",\\n  \\"EntryDll\\": \\"NPCMapLocations.dll\\",\\n  \\"Dependencies\\": [{ \\"UniqueID\\": \\"Pathoschild.ContentPatcher\\" }, { \\"UniqueID\\": \\"Optional.Mod\\", \\"IsRequired\\": false }],\\n}\\n");
            }
            using (var s = z.CreateEntry("NPCMapLocations/NPCMapLocations.dll").Open()) s.Write([0x4D, 0x5A, 1, 2]);
        }
        var impNpc = z7Mgr.ImportModZip(413150u, npcZip, "Nexus Mods", 239);
        var (en1, tot1, list1, _) = z7Mgr.ReadMods(413150u);
        z7Ok &= impNpc.Ok && en1 == 0 && tot1 == 1 && !list1[0].On
            && File.Exists(Path.Combine(z7Mgr.GetModsFolder(413150u), "Bouhm.NPCMapLocations", "manifest.json"))
            && list1[0].IssueWarning == "缺少前置依赖：Pathoschild.ContentPatcher"
            && !z7Mgr.ReadInstalledNexusIds(413150u).Contains(239);

        string badModZip = Path.Combine(z7Dir, "bad_mod.zip");
        using (var z = ZipFile.Open(badModZip, ZipArchiveMode.Create))
        {
            using var w = new StreamWriter(z.CreateEntry("readme.txt").Open());
            w.Write("not a mod");
        }
        bool badModRejected = false;
        try { z7Mgr.ImportModZip(413150u, badModZip, "Nexus Mods", 999); } catch (InvalidDataException) { badModRejected = true; }
        z7Ok &= badModRejected && z7Mgr.ReadMods(413150u).TotalCount == 1;

        string cpZip = Path.Combine(z7Dir, "cp.zip");
        using (var z = ZipFile.Open(cpZip, ZipArchiveMode.Create))
        {
            using (var w = new StreamWriter(z.CreateEntry("ContentPatcher/manifest.json").Open()))
                w.Write("{\\"Name\\":\\"Content Patcher\\",\\"Version\\":\\"2.4.0\\",\\"UniqueID\\":\\"Pathoschild.ContentPatcher\\",\\"EntryDll\\":\\"ContentPatcher.dll\\"}");
            using (var s = z.CreateEntry("ContentPatcher/ContentPatcher.dll").Open())
                s.Write([0x4D, 0x5A, 3, 4]);
        }
        z7Mgr.ImportModZip(413150u, cpZip, "Nexus Mods", 1915);
        var (en2, tot2, list2, _) = z7Mgr.ReadMods(413150u);
        z7Ok &= en2 == 2 && tot2 == 2 && list2.All(i => i.IssueWarning == null && i.On)
            && z7Mgr.ReadInstalledNexusIds(413150u).Contains(239)
            && z7Mgr.ReadInstalledNexusIds(413150u).Contains(1915);

        // RC9 Z8-A: Upgrade config.json preservation + mods-settings.json.partial write failure rollback + .staging/.rollback IDs!
        string npcCfg = Path.Combine(z7Mgr.GetModsFolder(413150u), "Bouhm.NPCMapLocations", "config.json");
        string npcUserData = Path.Combine(z7Mgr.GetModsFolder(413150u), "Bouhm.NPCMapLocations", "data", "user.json");
        string npcNestedData = Path.Combine(z7Mgr.GetModsFolder(413150u), "Bouhm.NPCMapLocations", "nested", "data", "only-mine.json");
        string npcDll = Path.Combine(z7Mgr.GetModsFolder(413150u), "Bouhm.NPCMapLocations", "NPCMapLocations.dll");
        File.WriteAllText(npcCfg, "{\\"ShowMinimap\\":true}");
        Directory.CreateDirectory(Path.GetDirectoryName(npcUserData)!);
        Directory.CreateDirectory(Path.GetDirectoryName(npcNestedData)!);
        File.WriteAllText(npcUserData, "{\\"theme\\":\\"orchard\\"}");
        File.WriteAllText(npcNestedData, "player");
        z7Mgr.ToggleSingleMod(413150u, "Bouhm.NPCMapLocations");
        z7Ok &= !z7Mgr.ReadInstalledNexusIds(413150u).Contains(239);

        // Simulate mods-settings.json.partial write failure during upgrade: MUST restore old DLL + old config.json and leave zero .rollback!
        string partialBlocker = Path.Combine(z7Mgr.GetGameRoot(413150u), "mods-settings.json.partial");
        Directory.CreateDirectory(partialBlocker);
        string npcV2Zip = Path.Combine(z7Dir, "npc_v2.zip");
        using (var z = ZipFile.Open(npcV2Zip, ZipArchiveMode.Create))
        {
            using (var w = new StreamWriter(z.CreateEntry("NPCMapLocations/manifest.json").Open()))
                w.Write("{\\"Name\\":\\"NPC Map Locations\\",\\"Version\\":\\"3.4.0\\",\\"UniqueID\\":\\"Bouhm.NPCMapLocations\\",\\"EntryDll\\":\\"NPCMapLocations.dll\\"}");
            using (var s = z.CreateEntry("NPCMapLocations/NPCMapLocations.dll").Open())
                s.Write([0x4D, 0x5A, 9, 9, 9]);
            using (var w2 = new StreamWriter(z.CreateEntry("NPCMapLocations/data/user.json").Open()))
                w2.Write("{\\"theme\\":\\"factory\\"}");
        }
        bool partialFailCaught = false;
        try { z7Mgr.ImportModZip(413150u, npcV2Zip, "Nexus Mods", 239); } catch { partialFailCaught = true; }
        Directory.Delete(partialBlocker, recursive: true);
        z7Ok &= partialFailCaught
            && File.ReadAllBytes(npcDll).SequenceEqual(new byte[] { 0x4D, 0x5A, 1, 2 })
            && File.Exists(npcCfg) && File.ReadAllText(npcCfg) == "{\\"ShowMinimap\\":true}"
            && File.Exists(npcUserData) && File.ReadAllText(npcUserData) == "{\\"theme\\":\\"orchard\\"}"
            && !Directory.EnumerateDirectories(z7Mgr.GetModsFolder(413150u), "*rollback*").Any();

        // Normal upgrade after clearing blocker: MUST upgrade DLL to v2 while preserving config.json, data/user.json, nested/data/only-mine.json AND disabled toggle!
        z7Mgr.ImportModZip(413150u, npcV2Zip, "Nexus Mods", 239);
        z7Ok &= File.ReadAllBytes(npcDll).SequenceEqual(new byte[] { 0x4D, 0x5A, 9, 9, 9 })
            && File.Exists(npcCfg) && File.ReadAllText(npcCfg) == "{\\"ShowMinimap\\":true}"
            && File.Exists(npcUserData) && File.ReadAllText(npcUserData) == "{\\"theme\\":\\"orchard\\"}"
            && File.Exists(npcNestedData) && File.ReadAllText(npcNestedData) == "player"
            && !z7Mgr.ReadMods(413150u).Items.Single(x => x.Id == "Bouhm.NPCMapLocations").On;

        // RC10: Shell archive with ONLY manifest.json + README.txt (no EntryDll, no ContentPackFor) MUST be rejected without overwriting!
        string shellZip = Path.Combine(z7Dir, "shell.zip");
        using (var z = ZipFile.Open(shellZip, ZipArchiveMode.Create))
        {
            using (var w = new StreamWriter(z.CreateEntry("NPCMapLocations/manifest.json").Open()))
                w.Write("{\\"Name\\":\\"NPC Map Locations\\",\\"Version\\":\\"9.9.9\\",\\"UniqueID\\":\\"Bouhm.NPCMapLocations\\"}");
            using (var w2 = new StreamWriter(z.CreateEntry("NPCMapLocations/README.txt").Open()))
                w2.Write("shell");
        }
        bool shellRejected = false;
        try { z7Mgr.ImportModZip(413150u, shellZip, "Nexus Mods", 239); } catch (InvalidDataException) { shellRejected = true; }
        z7Ok &= shellRejected && File.ReadAllBytes(npcDll).SequenceEqual(new byte[] { 0x4D, 0x5A, 9, 9, 9 });

        // RC10: ExportMergedDepotArchive includes BOTH depot files AND Mods/<ModId>/...
        string depotDir = z7Mgr.GetDepotFolder(413150u);
        Directory.CreateDirectory(depotDir);
        File.WriteAllText(Path.Combine(depotDir, "depot-marker.txt"), "marker");
        string exportedZip = z7Mgr.ExportMergedDepotArchive(new SteaMuxGameEntry(413150u, "Stardew Valley"), CancellationToken.None);
        using (var ez = ZipFile.OpenRead(exportedZip))
        {
            var entryNames = ez.Entries.Select(e => e.FullName).ToHashSet(StringComparer.OrdinalIgnoreCase);
            z7Ok &= entryNames.Contains("depot-marker.txt")
                && entryNames.Contains("Mods/Bouhm.NPCMapLocations/manifest.json")
                && entryNames.Contains("Mods/Bouhm.NPCMapLocations/config.json")
                && entryNames.Contains("Mods/Bouhm.NPCMapLocations/data/user.json");
        }

        // RC11: 64, 65, 70 batches + missing/corrupt/unreadable ledger & settings MUST NEVER delete Mod A installed in batch 1!
        string b70Dir = Path.Combine(tmp.FullName, "z7_batch70");
        Directory.CreateDirectory(b70Dir);
        var b70Mgr = new SteaMuxMultiGameManager(b70Dir) { CurrentAccountKey = acct };
        string modAZip = Path.Combine(b70Dir, "moda.zip");
        using (var z = ZipFile.Open(modAZip, ZipArchiveMode.Create))
        {
            using (var w = new StreamWriter(z.CreateEntry("ModA/manifest.json").Open()))
                w.Write("{\\"Name\\":\\"Mod A\\",\\"Version\\":\\"1.0.0\\",\\"UniqueID\\":\\"Keep.ModA\\",\\"EntryDll\\":\\"a.dll\\"}");
            using (var s = z.CreateEntry("ModA/a.dll").Open()) s.Write([1, 2, 3]);
            using (var w2 = new StreamWriter(z.CreateEntry("ModA/config.json").Open())) w2.Write("{\\"keep\\":true}");
        }
        string modBZip = Path.Combine(b70Dir, "modb.zip");
        using (var z = ZipFile.Open(modBZip, ZipArchiveMode.Create))
        {
            using (var w = new StreamWriter(z.CreateEntry("ModB/manifest.json").Open()))
                w.Write("{\\"Name\\":\\"Mod B\\",\\"Version\\":\\"1.0.0\\",\\"UniqueID\\":\\"Loop.ModB\\",\\"EntryDll\\":\\"b.dll\\"}");
            using (var s = z.CreateEntry("ModB/b.dll").Open()) s.Write([4, 5, 6]);
        }
        b70Mgr.ImportModZip(413150u, modAZip);
        string modACfg = Path.Combine(b70Mgr.GetModsFolder(413150u), "Keep.ModA", "config.json");
        for (int batchNo = 2; batchNo <= 70; batchNo++)
        {
            b70Mgr.ImportModZip(413150u, modBZip);
            if (batchNo is 64 or 65 or 70)
            {
                z7Ok &= b70Mgr.ReadMods(413150u).TotalCount == 2 && File.Exists(modACfg);
                string exp70 = b70Mgr.ExportMergedDepotArchive(new SteaMuxGameEntry(413150u, "Stardew Valley"), CancellationToken.None);
                using var ez70 = ZipFile.OpenRead(exp70);
                z7Ok &= ez70.Entries.Any(e => e.FullName.Equals("Mods/Keep.ModA/config.json", StringComparison.OrdinalIgnoreCase))
                    && b70Mgr.ReadMods(413150u).TotalCount == 2 && File.Exists(modACfg);
            }
        }
        // Corrupt / unreadable mods-settings.json AND unreadable pending-tx directory MUST NOT delete Mod A or Mod B!
        string b70Settings = Path.Combine(b70Mgr.GetGameRoot(413150u), "mods-settings.json");
        File.WriteAllText(b70Settings, "{{{corrupt");
        string pendingPath = Path.Combine(b70Mgr.GetModsFolder(413150u), ".steamux-pending-tx.txt");
        Directory.CreateDirectory(pendingPath);
        z7Ok &= b70Mgr.ReadMods(413150u).TotalCount == 2 && File.Exists(modACfg);
        Directory.Delete(pendingPath, recursive: true);

        // Explicit pending transaction (STATE=PENDING) MUST roll back ONLY the matching in-flight batchId (including half-copied CREATED folder)!
        string orphanDir = Path.Combine(b70Mgr.GetModsFolder(413150u), "Orphan.Pending");
        Directory.CreateDirectory(orphanDir);
        File.WriteAllText(Path.Combine(orphanDir, "manifest.json"), "{\\"Name\\":\\"Orphan\\",\\"Version\\":\\"1.0.0\\",\\"UniqueID\\":\\"Orphan.Pending\\",\\"EntryDll\\":\\"o.dll\\"}");
        File.WriteAllBytes(Path.Combine(orphanDir, "o.dll"), [9]);
        File.WriteAllText(Path.Combine(orphanDir, ".steamux-mod.json"), "{\\"name\\":\\"Orphan\\",\\"batchId\\":\\"tx999\\"}");
        string halfCopyDir = Path.Combine(b70Mgr.GetModsFolder(413150u), "Orphan.HalfCopy");
        Directory.CreateDirectory(halfCopyDir);
        File.WriteAllBytes(Path.Combine(halfCopyDir, "o.dll"), [7]);
        File.WriteAllText(pendingPath, "STATE=PENDING\\nBATCH=tx999\\nCREATED=Orphan.Pending,Orphan.HalfCopy,Keep.ModA\\nUPGRADED=\\n");
        z7Ok &= b70Mgr.ReadMods(413150u).TotalCount == 2 && !Directory.Exists(orphanDir) && !Directory.Exists(halfCopyDir) && File.Exists(modACfg);

        // RC11: Legitimate mod ID ending in .partial MUST NOT be deleted as a temp file!
        string partialIdZip = Path.Combine(b70Dir, "partial_id.zip");
        using (var z = ZipFile.Open(partialIdZip, ZipArchiveMode.Create))
        {
            using (var w = new StreamWriter(z.CreateEntry("ModP/manifest.json").Open()))
                w.Write("{\\"Name\\":\\"Valid Partial\\",\\"Version\\":\\"1.0.0\\",\\"UniqueID\\":\\"Proof.Valid.partial\\",\\"EntryDll\\":\\"p.dll\\"}");
            using (var s = z.CreateEntry("ModP/p.dll").Open()) s.Write([5, 5]);
        }
        b70Mgr.ImportModZip(413150u, partialIdZip);
        z7Ok &= b70Mgr.ReadMods(413150u).TotalCount == 3 && Directory.Exists(Path.Combine(b70Mgr.GetModsFolder(413150u), "Proof.Valid.partial"));

        // RC11: Zero-byte content.json ContentPackFor MUST be rejected without overwriting existing content.json!
        string cpGoodZip = Path.Combine(b70Dir, "cp_good.zip");
        string cpValidBody = "{\\"Format\\":\\"2.0.0\\",\\"Changes\\":[{\\"Action\\":\\"EditData\\",\\"Target\\":\\"Data/Objects\\",\\"Entries\\":{\\"QA\\":\\"KeepExisting123BytesPayload!\\"}}]}";
        using (var z = ZipFile.Open(cpGoodZip, ZipArchiveMode.Create))
        {
            using (var w = new StreamWriter(z.CreateEntry("Pack/manifest.json").Open()))
                w.Write("{\\"Name\\":\\"CP Pack\\",\\"Version\\":\\"1.0.1\\",\\"UniqueID\\":\\"QA.ZeroGuard\\",\\"ContentPackFor\\":{\\"UniqueID\\":\\"Pathoschild.ContentPatcher\\"}}");
            using (var w2 = new StreamWriter(z.CreateEntry("Pack/content.json").Open()))
                w2.Write(cpValidBody);
        }
        b70Mgr.ImportModZip(413150u, cpGoodZip);
        string cpInstalledFile = Path.Combine(b70Mgr.GetModsFolder(413150u), "QA.ZeroGuard", "content.json");
        long cpInstalledLen = new FileInfo(cpInstalledFile).Length;
        string cpZeroZip = Path.Combine(b70Dir, "cp_zero.zip");
        using (var z = ZipFile.Open(cpZeroZip, ZipArchiveMode.Create))
        {
            using (var w = new StreamWriter(z.CreateEntry("Pack/manifest.json").Open()))
                w.Write("{\\"Name\\":\\"CP Pack\\",\\"Version\\":\\"1.0.2\\",\\"UniqueID\\":\\"QA.ZeroGuard\\",\\"ContentPackFor\\":{\\"UniqueID\\":\\"Pathoschild.ContentPatcher\\"}}");
            z.CreateEntry("Pack/content.json");
        }
        bool cpZeroRejected = false;
        try { b70Mgr.ImportModZip(413150u, cpZeroZip); } catch (InvalidDataException) { cpZeroRejected = true; }
        z7Ok &= cpZeroRejected && new FileInfo(cpInstalledFile).Length == cpInstalledLen;

        // RC11: Mutual required dependency cycle (Cycle1 <-> Cycle2) MUST be disabled with cycle warning!
        string cyc1Zip = Path.Combine(b70Dir, "cyc1.zip");
        using (var z = ZipFile.Open(cyc1Zip, ZipArchiveMode.Create))
        {
            using (var w = new StreamWriter(z.CreateEntry("C1/manifest.json").Open()))
                w.Write("{\\"Name\\":\\"C1\\",\\"Version\\":\\"1.0.0\\",\\"UniqueID\\":\\"Proof.Cycle1\\",\\"EntryDll\\":\\"c1.dll\\",\\"Dependencies\\":[{\\"UniqueID\\":\\"Proof.Cycle2\\"}]}");
            using (var s = z.CreateEntry("C1/c1.dll").Open()) s.Write([1]);
        }
        string cyc2Zip = Path.Combine(b70Dir, "cyc2.zip");
        using (var z = ZipFile.Open(cyc2Zip, ZipArchiveMode.Create))
        {
            using (var w = new StreamWriter(z.CreateEntry("C2/manifest.json").Open()))
                w.Write("{\\"Name\\":\\"C2\\",\\"Version\\":\\"1.0.0\\",\\"UniqueID\\":\\"Proof.Cycle2\\",\\"EntryDll\\":\\"c2.dll\\",\\"Dependencies\\":[{\\"UniqueID\\":\\"Proof.Cycle1\\"}]}");
            using (var s = z.CreateEntry("C2/c2.dll").Open()) s.Write([2]);
        }
        b70Mgr.ImportModZip(413150u, cyc1Zip);
        b70Mgr.ImportModZip(413150u, cyc2Zip);
        var cycRead = b70Mgr.ReadMods(413150u).Items;
        var cyc1Item = cycRead.Single(x => x.Id == "Proof.Cycle1");
        var cyc2Item = cycRead.Single(x => x.Id == "Proof.Cycle2");
        z7Ok &= !cyc1Item.On && cyc1Item.IssueWarning != null && cyc1Item.IssueWarning.Contains("循环")
            && !cyc2Item.On && cyc2Item.IssueWarning != null && cyc2Item.IssueWarning.Contains("循环");

        // RC12: 4-group x 60-iteration two-thread concurrency stress test on iOS (solo, ReadMods, DescribeExportableGameOrMods, ExportMergedDepotArchive)
        string concBase = Path.Combine(tmp.FullName, "z7_conc");
        Directory.CreateDirectory(concBase);
        string concV1 = Path.Combine(concBase, "v1.zip");
        using (var z = ZipFile.Open(concV1, ZipArchiveMode.Create))
        {
            using (var w = new StreamWriter(z.CreateEntry("Mod/manifest.json").Open()))
                w.Write("{\\"Name\\":\\"Conc\\",\\"Version\\":\\"1.0.0\\",\\"UniqueID\\":\\"Conc.Mod\\",\\"EntryDll\\":\\"c.dll\\"}");
            using (var s = z.CreateEntry("Mod/c.dll").Open()) s.Write([1, 2]);
        }
        string concV2 = Path.Combine(concBase, "v2.zip");
        using (var z = ZipFile.Open(concV2, ZipArchiveMode.Create))
        {
            using (var w = new StreamWriter(z.CreateEntry("Mod/manifest.json").Open()))
                w.Write("{\\"Name\\":\\"Conc\\",\\"Version\\":\\"2.0.0\\",\\"UniqueID\\":\\"Conc.Mod\\",\\"EntryDll\\":\\"c.dll\\"}");
            using (var s = z.CreateEntry("Mod/c.dll").Open()) s.Write(new byte[65536]);
        }
        foreach (string grp in new[] { "solo", "list", "describe", "export" })
        {
            for (int iter = 0; iter < 60; iter++)
            {
                string envDir = Path.Combine(concBase, $"{grp}_{iter}");
                var cmgr = new SteaMuxMultiGameManager(envDir) { CurrentAccountKey = acct };
                cmgr.ImportModZip(413150u, concV1);
                string ccfg = Path.Combine(cmgr.GetModsFolder(413150u), "Conc.Mod", "config.json");
                File.WriteAllText(ccfg, "{\\"player\\":42}");

                using var gate = new ManualResetEventSlim(false);
                Task? readerTask = grp == "solo" ? null : Task.Run(() =>
                {
                    gate.Wait();
                    if (grp == "list") _ = cmgr.ReadMods(413150u);
                    else if (grp == "describe") _ = cmgr.DescribeExportableGameOrMods(413150u);
                    else _ = cmgr.ExportMergedDepotArchive(new SteaMuxGameEntry(413150u, "Stardew Valley"), CancellationToken.None);
                });
                gate.Set();
                cmgr.ImportModZip(413150u, concV2);
                readerTask?.GetAwaiter().GetResult();
                z7Ok &= cmgr.ReadMods(413150u).TotalCount == 1
                    && File.Exists(ccfg)
                    && File.ReadAllText(ccfg) == "{\\"player\\":42}";
            }
        }

        // RC13: Exclusive FileShare.None lock on .steamux-pending-tx.txt while old mod sits in .steamux-rb-<id>.rollback ->
        // retrying valid OR shell import MUST fail closed WITHOUT deleting .rollback or old config.json,
        // and once unlocked, retry MUST restore old config.json and upgrade cleanly!
        string deferEnv = Path.Combine(tmp.FullName, "z7_defer_lock");
        var dmgr = new SteaMuxMultiGameManager(deferEnv) { CurrentAccountKey = acct };
        dmgr.ImportModZip(413150u, concV1);
        string dMods = dmgr.GetModsFolder(413150u);
        string dLive = Path.Combine(dMods, "Conc.Mod");
        string dRb = Path.Combine(dMods, ".steamux-rb-Conc.Mod.rollback");
        File.WriteAllText(Path.Combine(dLive, "config.json"), "{\\"player\\":99}");
        Directory.Move(dLive, dRb);
        string dPending = Path.Combine(dMods, ".steamux-pending-tx.txt");
        File.WriteAllText(dPending, "STATE=PENDING\\nBATCH=tx_defer\\nCREATED=\\nUPGRADED=Conc.Mod\\n");
        string dShellZip = Path.Combine(deferEnv, "defer_shell.zip");
        using (var z = ZipFile.Open(dShellZip, ZipArchiveMode.Create))
        {
            using (var w = new StreamWriter(z.CreateEntry("Mod/manifest.json").Open()))
                w.Write("{\\"Name\\":\\"Conc\\",\\"Version\\":\\"9.9.9\\",\\"UniqueID\\":\\"Conc.Mod\\"}");
            using (var w2 = new StreamWriter(z.CreateEntry("Mod/README.txt").Open()))
                w2.Write("shell");
        }
        using (var exLock = new FileStream(dPending, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            z7Ok &= dmgr.IsModRecoveryPending(413150u);
            _ = dmgr.ReadMods(413150u);
            z7Ok &= Directory.Exists(dRb) && File.Exists(Path.Combine(dRb, "config.json")) && File.Exists(dPending);

            bool validBlocked = false;
            try { dmgr.ImportModZip(413150u, concV2); } catch (IOException ex) { validBlocked = ex.Message == SteaMuxMultiGameManager.ModRecoveryPendingMessage; }
            z7Ok &= validBlocked && Directory.Exists(dRb) && File.Exists(Path.Combine(dRb, "config.json")) && File.Exists(dPending);

            bool shellBlocked = false;
            try { dmgr.ImportModZip(413150u, dShellZip); } catch (IOException ex) { shellBlocked = ex.Message == SteaMuxMultiGameManager.ModRecoveryPendingMessage; }
            z7Ok &= shellBlocked && Directory.Exists(dRb) && File.Exists(Path.Combine(dRb, "config.json")) && File.Exists(dPending);
        }
        dmgr.ImportModZip(413150u, concV2);
        z7Ok &= !Directory.Exists(dRb)
            && !File.Exists(dPending)
            && File.Exists(Path.Combine(dLive, "config.json"))
            && File.ReadAllText(Path.Combine(dLive, "config.json")) == "{\\"player\\":99}";

        // RC9 Z8-B: SteaMuxNexusClient SSO rejects 'vortex' & survives > 900ms (1150ms) idle wait without ClientWebSocket Aborted!
        bool vortexRejected = false;
        try { SteaMuxNexusClient.BuildSsoAuthorizeUrl("11111111-2222-3333-4444-555555555555", "vortex"); }
        catch (InvalidOperationException) { vortexRejected = true; }
        string ownUrl = SteaMuxNexusClient.BuildSsoAuthorizeUrl("11111111-2222-3333-4444-555555555555");
        z7Ok &= vortexRejected && ownUrl.Contains("application=steamux", StringComparison.Ordinal) && !ownUrl.Contains("vortex", StringComparison.OrdinalIgnoreCase);

        using var tcpRes = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        tcpRes.Start();
        int wsPort = ((System.Net.IPEndPoint)tcpRes.LocalEndpoint).Port;
        tcpRes.Stop();
        using var wsHttp = new System.Net.HttpListener();
        wsHttp.Prefixes.Add($"http://127.0.0.1:{wsPort}/");
        wsHttp.Start();
        string? observedAuthUrl = null;
        using var ssoCts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var serverTask = Task.Run(async () =>
        {
            var ctx = await wsHttp.GetContextAsync().WaitAsync(ssoCts.Token);
            using var serverWs = (await ctx.AcceptWebSocketAsync(null)).WebSocket;
            var rbuf = new byte[2048];
            var hs = await serverWs.ReceiveAsync(rbuf, ssoCts.Token);
            string hsJson = System.Text.Encoding.UTF8.GetString(rbuf, 0, hs.Count);
            byte[] tokFrame = System.Text.Encoding.UTF8.GetBytes("{\\"success\\":true,\\"data\\":{\\"connection_token\\":\\"tok-rc9\\"},\\"error\\":null}");
            await serverWs.SendAsync(tokFrame, System.Net.WebSockets.WebSocketMessageType.Text, true, ssoCts.Token);
            // Wait 1150ms (> 900ms!) to prove ClientWebSocket stays Open and never enters Aborted!
            await Task.Delay(1150, ssoCts.Token);
            byte[] keyFrame = System.Text.Encoding.UTF8.GetBytes("{\\"success\\":true,\\"data\\":{\\"api_key\\":\\"steaMuxTestKey_1234567890\\"},\\"error\\":null}");
            await serverWs.SendAsync(keyFrame, System.Net.WebSockets.WebSocketMessageType.Text, true, ssoCts.Token);
            return hsJson.Contains("\\"protocol\\":2");
        });
        var nxClient = new SteaMuxNexusClient();
        var (ssoUser, ssoPrem) = nxClient.AuthorizeViaInAppSsoAsync(
            onStatus: null,
            ct: ssoCts.Token,
            ssoEndpointOverride: new Uri($"ws://127.0.0.1:{wsPort}/"),
            applicationSlugOverride: "steamux",
            openWebFlowOverride: u => { observedAuthUrl = u; return true; },
            pollWebFlowJsonOverride: () => "{\\"state\\":\\"open\\"}",
            closeWebFlowOverride: () => { },
            validateApiKeyOverride: (k, _) => Task.FromResult((k == "steaMuxTestKey_1234567890" ? "VerifiedSteaMuxUser" : "Bad", true))
        ).GetAwaiter().GetResult();
        bool serverOk = serverTask.GetAwaiter().GetResult();
        wsHttp.Stop();
        z7Ok &= serverOk && ssoUser == "VerifiedSteaMuxUser" && ssoPrem
            && observedAuthUrl != null && observedAuthUrl.Contains("application=steamux", StringComparison.Ordinal);

        // v1.0.2 Z9: iOS SteaMuxNexusClient KeepSignedIn states (SavedPersistent vs SessionOnly vs Write-NoOp Fallback vs TemporarilyLocked same-instance recovery)
        AppleKeychain.Store.Clear();
        AppleKeychain.SimulateLocked = false;
        AppleKeychain.SimulateWriteNoOp = false;
        var nxSess = new SteaMuxNexusClient();
        z7Ok &= nxSess.SaveCredentials("nxKey_session_12345", "SessionUser", false, keepSignedIn: false) == SteaMuxNexusAuthState.SessionOnly
            && nxSess.IsSignedIn && nxSess.IsSessionOnly && !nxSess.DidPersistenceFallbackToSessionOnly
            && new SteaMuxNexusClient().AuthState == SteaMuxNexusAuthState.SignedOut;

        AppleKeychain.SimulateWriteNoOp = true;
        var nxNoOp = new SteaMuxNexusClient();
        z7Ok &= nxNoOp.SaveCredentials("nxKey_noop_12345", "NoOpUser", false, keepSignedIn: true) == SteaMuxNexusAuthState.SessionOnly
            && nxNoOp.DidPersistenceFallbackToSessionOnly;
        AppleKeychain.SimulateWriteNoOp = false;

        var nxPersist = new SteaMuxNexusClient();
        z7Ok &= nxPersist.SaveCredentials("nxKey_persist_12345", "PersistUser", true, keepSignedIn: true) == SteaMuxNexusAuthState.SavedPersistent
            && !nxPersist.DidPersistenceFallbackToSessionOnly;

        AppleKeychain.SimulateLocked = true;
        var nxLocked = new SteaMuxNexusClient();
        z7Ok &= nxLocked.AuthState == SteaMuxNexusAuthState.TemporarilyLocked && !nxLocked.IsSignedIn;
        AppleKeychain.SimulateLocked = false;
        // Same instance MUST recover SavedPersistent automatically after Keychain unlocks!
        z7Ok &= nxLocked.AuthState == SteaMuxNexusAuthState.SavedPersistent && nxLocked.IsSignedIn && nxLocked.UserName == "PersistUser" && nxLocked.IsPremium;

        // v1.0.2 RC3 Z10: 10-mode atomic INexusCredentialVault account switch & delete verification (0 split identities, honest SignOut/OldAuth failure)!
        foreach (string vmode in new[] { "ok", "throw", "drop", "failRemove", "normalRemove", "temp", "sessionOnly", "readOnlySwitch", "onlyOnceDeleteFails", "lockedSwitchOnce" })
        {
            var customVault = new FaultInjectingNexusVault();
            string keyA = "nxKeyA_" + Guid.NewGuid().ToString("N");
            string keyB = "nxKeyB_" + Guid.NewGuid().ToString("N");
            var seedClient = new SteaMuxNexusClient(customVault);
            seedClient.SaveCredentials(keyA, "Sample A", true);
            var activeClient = new SteaMuxNexusClient(customVault);
            customVault.Mode = vmode;
            if (vmode == "temp")
            {
                z7Ok &= activeClient.IsTemporarilyLocked;
            }
            else if (vmode.EndsWith("Remove", StringComparison.Ordinal))
            {
                bool removed = activeClient.SignOut();
                if (vmode == "failRemove") z7Ok &= !removed && activeClient.LastSignOutFailed;
                else z7Ok &= removed && !activeClient.LastSignOutFailed;
            }
            else
            {
                bool keepFlag = vmode is not ("sessionOnly" or "onlyOnceDeleteFails" or "lockedSwitchOnce");
                activeClient.SaveCredentials(keyB, "Sample B", false, keepSignedIn: keepFlag);
                if (vmode is "readOnlySwitch" or "onlyOnceDeleteFails" or "lockedSwitchOnce")
                {
                    z7Ok &= activeClient.LastSignOutFailed && !activeClient.IsSessionOnly;
                }
            }
            customVault.Mode = "ok";
            var reported = activeClient.AuthState;
            var freshClient = new SteaMuxNexusClient(customVault);
            bool hasPersistedB = customVault.ContainsPlainSubstring(keyB);
            bool consistent = freshClient.AuthState == SteaMuxNexusAuthState.SignedOut
                ? reported is SteaMuxNexusAuthState.SignedOut or SteaMuxNexusAuthState.SessionOnly
                : reported == SteaMuxNexusAuthState.SavedPersistent
                    && activeClient.UserName == freshClient.UserName
                    && ((hasPersistedB && freshClient.UserName == "Sample B" && !freshClient.IsPremium)
                        || (!hasPersistedB && freshClient.UserName == "Sample A" && freshClient.IsPremium));
            z7Ok &= consistent;
        }
    }
    Console.WriteLine($"Z7 iOS SMAPI deps, wrapper flatten & failure rollback: {(z7Ok ? "PASS" : "FAIL")}");
    failed |= !z7Ok;

    // v1.0.3 Z8: iOS SteaMuxMultiGameManager UninstallGameFilesKeepSaves, ClearAllMods & DeleteLocalSavesForCurrentAccount
    bool z8Ok = true;
    {
        var cleanRoot = Directory.CreateDirectory(Path.Combine(tmp.FullName, "z8_v103_clean")).FullName;
        var cleanMgr = new SteaMuxMultiGameManager(cleanRoot);
        const uint cleanApp = 413150;
        Directory.CreateDirectory(cleanMgr.GetDepotFolder(cleanApp));
        File.WriteAllBytes(Path.Combine(cleanMgr.GetDepotFolder(cleanApp), "Stardew Valley.dll"), new byte[4096]);
        File.WriteAllText(Path.Combine(cleanMgr.GetGameRoot(cleanApp), "installed-build.json"), "{\\"build\\":1}");
        File.WriteAllText(Path.Combine(cleanMgr.GetGameRoot(cleanApp), "steamux-merged-dlcs.json"), "{\\"dlcs\\":[1]}");

        string modZipZ8 = Path.Combine(cleanRoot, "z8_mod.zip");
        using (var z = ZipFile.Open(modZipZ8, ZipArchiveMode.Create))
        {
            using var w = new StreamWriter(z.CreateEntry("Z8Mod/manifest.json").Open());
            w.Write("{\\"Name\\":\\"Z8Mod\\",\\"Version\\":\\"1.0.0\\",\\"UniqueID\\":\\"Proof.Z8Mod\\",\\"EntryDll\\":\\"z8.dll\\"}");
        }
        using (var z = ZipFile.Open(modZipZ8, ZipArchiveMode.Update))
        {
            using var w = new StreamWriter(z.CreateEntry("Z8Mod/z8.dll").Open());
            w.Write("dll_bytes");
        }
        cleanMgr.ImportModZip(cleanApp, modZipZ8);
        cleanMgr.SetModsMasterEnabled(cleanApp, true);

        cleanMgr.CurrentAccountKey = "76561198000000011";
        string aliceSave = Path.Combine(cleanMgr.GetSavesFolder(cleanApp, false), "Alice_111");
        Directory.CreateDirectory(Path.GetDirectoryName(aliceSave)!);
        File.WriteAllText(aliceSave, "ALICE_SAVE");
        cleanMgr.CreateBackup(cleanApp, manual: true);

        cleanMgr.CurrentAccountKey = "76561198000000022";
        string bobSave = Path.Combine(cleanMgr.GetSavesFolder(cleanApp, false), "Bob_222");
        Directory.CreateDirectory(Path.GetDirectoryName(bobSave)!);
        File.WriteAllText(bobSave, "BOB_SAVE");
        cleanMgr.CreateBackup(cleanApp, manual: true);

        // Guard 1: Alice pinned, active switched to Bob -> MUST fail closed and keep both Alice & Bob saves + backups!
        bool mismatchBlocked = false;
        try { cleanMgr.DeleteLocalSavesForAccountVerified(cleanApp, "76561198000000011"); }
        catch (IOException) { mismatchBlocked = true; }
        z8Ok &= mismatchBlocked && File.Exists(aliceSave) && File.Exists(bobSave) && cleanMgr.ListBackups(cleanApp).Count == 1;

        var (gBytes, mBytes, sBytes) = cleanMgr.MeasureAppStorageBytes(cleanApp, "76561198000000022");
        z8Ok &= gBytes >= 4096 && mBytes > 0 && sBytes > 0;

        long freedGame = cleanMgr.UninstallGameFilesKeepSaves(cleanApp);
        z8Ok &= freedGame >= 4096
            && !Directory.Exists(cleanMgr.GetDepotFolder(cleanApp))
            && !File.Exists(Path.Combine(cleanMgr.GetGameRoot(cleanApp), "installed-build.json"))
            && !File.Exists(Path.Combine(cleanMgr.GetGameRoot(cleanApp), "steamux-merged-dlcs.json"))
            && File.Exists(aliceSave)
            && File.Exists(bobSave)
            && cleanMgr.ReadMods(cleanApp).TotalCount == 1;

        Directory.CreateDirectory(cleanMgr.GetDepotFolder(cleanApp));
        File.WriteAllBytes(Path.Combine(cleanMgr.GetDepotFolder(cleanApp), "Stardew Valley.dll"), new byte[2048]);
        var (removedMods, freedMods) = cleanMgr.ClearAllMods(cleanApp);
        z8Ok &= removedMods == 1 && freedMods > 0
            && cleanMgr.ReadMods(cleanApp).TotalCount == 0
            && !cleanMgr.IsModsMasterEnabled(cleanApp)
            && File.Exists(Path.Combine(cleanMgr.GetDepotFolder(cleanApp), "Stardew Valley.dll"))
            && File.Exists(aliceSave)
            && File.Exists(bobSave);

        long freedBob = cleanMgr.DeleteLocalSavesForAccountVerified(cleanApp, "76561198000000022");
        z8Ok &= freedBob > 0
            && !File.Exists(bobSave)
            && cleanMgr.ListBackups(cleanApp).Count == 0
            && File.Exists(aliceSave)
            && File.Exists(Path.Combine(cleanMgr.GetDepotFolder(cleanApp), "Stardew Valley.dll"));

        // Guard 2: Spire 2 SaveBackupStore.DeleteAllForAccount deletes ALL snapshot types for Alice so deleted saves
        // CANNOT resurrect from snapshots, while preserving Bob's snapshots untouched!
        string spireUserRoot = Path.Combine(cleanRoot, "spire2_user");
        Directory.CreateDirectory(Path.Combine(spireUserRoot, "steam", "76561198000000011", "profile1", "saves"));
        File.WriteAllText(Path.Combine(spireUserRoot, "steam", "76561198000000011", "profile1", "saves", "progress.save"), "ALICE_SPIRE");
        Directory.CreateDirectory(Path.Combine(spireUserRoot, "steam", "76561198000000022", "profile1", "saves"));
        File.WriteAllText(Path.Combine(spireUserRoot, "steam", "76561198000000022", "profile1", "saves", "progress.save"), "BOB_SPIRE");
        var spireBackups = new SaveBackupStore(spireUserRoot);
        spireBackups.CreateManualBackup("76561198000000011", DateTime.UtcNow);
        spireBackups.CreateManualBackup("76561198000000022", DateTime.UtcNow.AddSeconds(2));
        z8Ok &= spireBackups.List("76561198000000011").Count == 1 && spireBackups.List("76561198000000022").Count == 1;
        Directory.Delete(Path.Combine(spireUserRoot, "steam", "76561198000000011"), recursive: true);
        long freedSpireSnaps = spireBackups.DeleteAllForAccount("76561198000000011");
        z8Ok &= freedSpireSnaps > 0
            && spireBackups.List("76561198000000011").Count == 0
            && spireBackups.List("76561198000000022").Count == 1;
    }
    Console.WriteLine($"Z8 iOS v1.0.3 uninstall, clear-mods & per-account save cleanup: {(z8Ok ? "PASS" : "FAIL")}");
    failed |= !z8Ok;

    return failed ? 1 : 0;
}
finally
{
    tmp.Delete(true);
}

sealed class FaultInjectingNexusVault : INexusCredentialVault
{
    private readonly Dictionary<string, byte[]> _data = new();
    public string Mode = "ok";
    public bool ContainsPlainSubstring(string needle) =>
        _data.Values.Any(b => Encoding.UTF8.GetString(b).Contains(needle, StringComparison.Ordinal));
    public (KeychainReadStatus Status, byte[]? Data) Read(string account)
    {
        if (Mode is "temp" or "lockedSwitchOnce") return (KeychainReadStatus.TemporarilyLocked, null);
        return _data.TryGetValue(account, out var v) ? (KeychainReadStatus.Found, v.ToArray()) : (KeychainReadStatus.NotFound, null);
    }
    public void Write(string account, byte[] data)
    {
        if (Mode is "readOnlySwitch" or "lockedSwitchOnce") throw new InvalidOperationException("read-only");
        if ((account == "user_meta" || account == "nexus_auth_v2") && Mode == "throw" && account == "user_meta")
            throw new InvalidOperationException("meta unavailable");
        if (Mode == "throw" && _data.Count > 0) throw new InvalidOperationException("write unavailable");
        if (Mode == "drop" && _data.Count > 0) return;
        _data[account] = data.ToArray();
    }
    public void Delete(string account)
    {
        if (Mode is "failRemove" or "readOnlySwitch" or "onlyOnceDeleteFails" or "lockedSwitchOnce") throw new InvalidOperationException("delete unavailable");
        _data.Remove(account);
    }
}
""",
                encoding="utf-8",
            )

            proc = subprocess.run([dotnet, "run", "--project", str(d / "IosSaveProof.csproj"), "-c", "Release"], capture_output=True, text=True)
            self.assertEqual(proc.returncode, 0, msg=f"STDOUT:\n{proc.stdout}\nSTDERR:\n{proc.stderr}")
            self.assertIn("S1-A unscoped/Standard apply: std=CLOUD_STD mod=MOD PASS", proc.stdout)
            self.assertIn("S1-B Modded-only apply: std=STD_KEEP mod=CLOUD_MOD PASS", proc.stdout)
            self.assertIn("Z1 STS2 scoped import: stdOnly=True modOnly=True PASS", proc.stdout)
            self.assertIn("Z2 Brotato flat+README guard: readmeOk=True flatOk=True backupPolicyOk=True PASS", proc.stdout)
            self.assertIn("Z3 130MiB dual-scope backup+export+reimport: files=2 PASS", proc.stdout)
            self.assertIn("Z4 S1+S4+GameZipImporter guards: PASS", proc.stdout)
            self.assertIn("Account cold-restart & alias migration: coldOk=True migOk=True PASS", proc.stdout)
            self.assertIn("S2 N=10 pick=oldest active=SAVE-1 expected=SAVE-1 slotsAfter=10 PASS", proc.stdout)
            self.assertIn("Z5 S5 Mod progress + sidecar preservation: PASS", proc.stdout)
            self.assertIn("Z6 iOS Brotato PCK bounds & nested DLC retention: PASS", proc.stdout)
            self.assertIn("Z8 iOS v1.0.3 uninstall, clear-mods & per-account save cleanup: PASS", proc.stdout)

    def test_09_ios_spire2_update_rollback_low_space_and_prepare_cancel(self) -> None:
        dotnet = shutil.which("dotnet") or "/home/zhangjiaen.cpfo/miniconda3/envs/mini_tk/bin/dotnet"
        if not pathlib.Path(dotnet).exists() and shutil.which("dotnet") is None:
            self.skipTest("dotnet SDK not installed on this runner")

        base = REPO_ROOT / "ios" / "sts2-host" / "src"
        installer_lines = (base / "STS2Mobile.Launcher" / "GameInstaller.cs").read_text(encoding="utf-8").splitlines()
        installer_cs = "\n".join(installer_lines[0:3] + installer_lines[9:])
        install_progress_cs = (base / "STS2Mobile.Platform" / "InstallProgress.cs").read_text(encoding="utf-8").replace(
            "namespace STS2Mobile.Platform;", ""
        )
        transfer_rate_cs = (base / "STS2Mobile.Steam" / "Depot" / "DepotTransferRate.cs").read_text(encoding="utf-8").replace(
            "namespace STS2Mobile.Steam.Depot;", ""
        )

        stea_src = (base / "STS2Mobile.FullGame" / "Launcher.SteaMux.cs").read_text(encoding="utf-8")
        launcher_base_src = (base / "STS2Mobile.FullGame" / "Launcher.cs").read_text(encoding="utf-8")

        def slice_between(src: str, start_marker: str, end_marker: str) -> str:
            s = src.index(start_marker)
            e = src.index(end_marker, s)
            return src[s:e]

        extracted_launcher = "\n\n".join([
            slice_between(stea_src, "private void RefreshHall(", "internal bool HallIsAppDownloading("),
            slice_between(stea_src, "internal void HallCancelActiveOperation()", "internal void HallCancelAuthIfPending()"),
            slice_between(stea_src, "internal const string CancelledUpdateSentinel", "/// <summary>Runs Stardew Valley (413150)"),
            slice_between(stea_src, "internal async Task HallApplySelectedUpdatesAsync(", "private void CreatePreUpdateBackupFailClosed("),
            slice_between(launcher_base_src, "private async Task<bool> FinishSetupAsync(", "/// <summary>The screen the player closes the app from.</summary>"),
        ])
        exc_line = "public sealed class SteaMuxInsufficientSpaceException(string message) : System.IO.IOException(message);"

        harness_cs = r'''
using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

bool allPassed = true;
foreach (string mode in new[] {
    "normal", "cancel_download", "download_error", "prepare_refused", "mount_failed",
    "cancel_prepare", "low_cancel", "low_confirm", "low_confirm_error", "low_confirm_cancel", "no_space"
}) {
    State.Mode = mode;
    State.Played = false;
    State.ObservedRetry = null;
    var dir = Path.Combine(Directory.GetCurrentDirectory(), mode);
    string root = Path.Combine(dir, "game");
    Directory.CreateDirectory(root);
    string oldMarker = Path.Combine(root, "old-build-marker");
    File.WriteAllBytes(oldMarker, new byte[800]);
    string save = Path.Combine(dir, "saves.marker");
    File.WriteAllText(save, "unchanged");
    State.Target = "none";
    State.OldMarker = oldMarker;
    State.SheetOpenedCleanly = true;
    DeviceStorage.Available = mode == "no_space" ? 100 : mode.StartsWith("low") ? 300 : 2000;

    var l = new Launcher(root);
    State.Cancel = l.HallCancelActiveOperation;
    var update = new SteaMuxUpdatePlan(2868840, true, new("public", 100, 42), []);
    var ui = l._hall!;
    await l.HallApplySelectedUpdatesAsync(update, true, []);
    if (!State.SheetOpenedCleanly) allPassed = false;

    bool old = File.Exists(oldMarker);
    bool rollback = File.Exists(Path.Combine(root + ".rollback", "old-build-marker"));
    bool livePending = File.Exists(root + ".download.json");
    bool stagedPending = File.Exists(root + ".staging.download.json");
    bool installed = l.HallIsAppInstalled(2868840);
    var step = l._view.Step;

    bool modeOk = mode switch {
        "normal" => !old && !rollback && step == SetupStep.Reopen && installed && l._checkLabels.TryGetValue(2868840, out var cl0) && cl0.Label == "已是最新版",
        "cancel_download" => old && !rollback && stagedPending && step == SetupStep.None && installed && !ui.ToastIsError,
        "download_error" => old && !rollback && stagedPending && step == SetupStep.None && installed && ui.RetryOpened && !ui.RetryIncompleteFlag && ui.Toast.Contains("injected connection drop"),
        "prepare_refused" => old && !rollback && step == SetupStep.None && installed && ui.Toast.Contains("injected preparation failure"),
        "mount_failed" => old && !rollback && step == SetupStep.None && installed && ui.Toast.Contains("挂载校验未通过"),
        "cancel_prepare" => old && !rollback && step == SetupStep.None && installed && !ui.ToastIsError,
        "low_cancel" => old && !rollback && !livePending && step == SetupStep.None && installed && !ui.ToastIsError && !ui.Toast.Contains("待确认覆盖更新"),
        "low_confirm" => !old && !rollback && !livePending && step == SetupStep.Reopen && installed && !ui.Toast.Contains("待确认覆盖更新") && l._checkLabels.TryGetValue(2868840, out var cl1) && cl1.Label == "已是最新版",
        "low_confirm_error" => livePending && !installed && step == SetupStep.None && ui.RetryOpened && ui.RetryIncompleteFlag && ui.Toast.Contains("injected connection drop") && !ui.Toast.Contains("待确认覆盖更新"),
        "low_confirm_cancel" => livePending && !installed && step == SetupStep.None && !ui.ToastIsError && ui.Toast.Contains("游戏本体尚未下载完成") && !ui.Toast.Contains("未改动现有可玩版本"),
        "no_space" => old && !rollback && step == SetupStep.None && installed && ui.SpaceSheetOpened,
        _ => false,
    };

    if (mode is "download_error" or "low_confirm_error") {
        if (mode == "low_confirm_error") DeviceStorage.Available = 1000; // reflects freed old build bytes on disk
        // RC7: Simulate switching from Wi-Fi to Cellular before tapping retry/continue!
        // 1) Tapping retry MUST prompt OpenCellularConfirmSheet first WITHOUT starting download;
        // 2) Declining cellular leaves pending state intact;
        // 3) Confirming cellular resumes the exact original branch to completion!
        State.Mode = "retry_resume_ok";
        State.Target = "none";
        State.ObservedRetry = null;
        State.AskCellular = true;
        ui.CellularPrompts = 0;
        ui.CellularConfirmAction = null;
        ui.RetryAction!();
        if (ui.CellularPrompts != 1 || State.Target != "none" || State.ObservedRetry != null)
            modeOk = false;
        // Decline check: pending state must still exist!
        bool pendingStillIntact = mode == "download_error"
            ? File.Exists(root + ".staging.download.json")
            : File.Exists(root + ".download.json");
        if (!pendingStillIntact) modeOk = false;
        // Confirm cellular -> resumes download to completion!
        ui.CellularConfirmAction!();
        State.AskCellular = false;
        if (State.ObservedRetry == null) modeOk = false;
        else await State.ObservedRetry;
        if (State.Played || File.Exists(root + ".staging.download.json") || File.Exists(root + ".download.json") || l._view.Step != SetupStep.Reopen)
            modeOk = false;
    }

    if (File.ReadAllText(save) != "unchanged") modeOk = false;
    Console.WriteLine($"{mode}: old={old} rollback={rollback} step={step} installed={installed} retry={ui.RetryOpened} toast={ui.Toast} {(modeOk ? "PASS" : "FAIL")}");
    allPassed &= modeOk;
}
return allPassed ? 0 : 1;

static class State {
    public static string Mode = "", Target = "", OldMarker = "";
    public static bool SheetOpenedCleanly = true, Played = false, AskCellular = false;
    public static Action Cancel = null!;
    public static Task<string?>? ObservedRetry;
    public static void FireAndForget(this Task<string?> task, string tag) => ObservedRetry = task;
    public static void FireAndForget(this Task task, string tag) => _ = task;
}
class Launcher {
    public Launcher(string live) { ActiveGameFolder = live; _installer = new(live, GameProfile.Known, () => DeviceStorage.Available); }
    readonly GameInstaller _installer;
    readonly string ActiveGameFolder;
    readonly CancellationTokenSource _stop = new();
    CancellationTokenSource? _attempt = null, _hallOp, _hallBrowseCts = null, _hallModDetailCts = null;
    readonly HashSet<uint> _failedDownloadApps = [];
    public readonly Dictionary<uint, (string Account, int Epoch, string Label)> _checkLabels = new();
    int _hallCacheEpoch = 1;
    DepotTransferRate? _hallTransferRate;
    const double DownloadStart = 0.06, DownloadEnd = 0.75, TexturesEnd = 0.90, EffectsStart = 0.91;
    uint? _hallDownloadingAppId;
    double _hallDownloadFraction;
    bool _hallDownloadCanPause = true, _hallSpireRollbackAvailable;
    string _hallDownloadTitle = "", _hallDownloadDetail = "", LauncherFolder = "launcher", NoGame = "no game", Damaged = "mount failed", Reopen = "reopen", HallAccountKey = "test";
    string ActiveLauncherFolder => LauncherFolder;
    bool HallHasActiveTransferOrOp => _hallOp != null || _hallDownloadingAppId != null;
    bool HallIsSignedIn => true;
    bool HallIsAuthInFlight => false;
    string? HallRememberedAccountName => HallAccountName;
    string? _noGameReason, _tourSandboxUserRoot = null, HallAccountName = "test_acct", ActiveAccountId = "76561198000000001";
    bool _modsPrepared, _gameStarted = false;
    public Ui? _hall = new(); public Ui _view = new(), _warmup = new(), MultiGames = new();
    Ui _install = new(), _login = new();
    InstalledBuild? Installed => null;
    void HallCancelAuthIfPending() {}
    void SyncHallAccountContext(bool clearTransientCaches) {}
    void SetLegacyViewSuspended(bool mode) {}
    void UpdateInlineProgress(double fraction, string text, string detail) {}
    void InvalidateHallDiskCaches() {}
    void ShowEntry() => RefreshHall();
    void ShowReopen(string s, bool openGameNext = false, bool skipWarmup = false, bool setupComplete = false) { _view.Step = SetupStep.Reopen; }
    void AddChild(Ui c) {} void MoveChild(Ui c, int i) {}
    Task WarmShadersAsync(CancellationToken t, bool continueDownload = false) => Task.CompletedTask;
    bool ShouldAskBeforeCellular() => State.AskCellular;
    void Play() => State.Played = true;
    void HallPrimaryPlayOrDownload(uint id, bool cellularConfirmed) { if (HallIsAppInstalled(id)) Play(); }
    void CreatePreUpdateBackupFailClosed(uint id, string? targetBranch = null, ulong targetManifest = 0) {}
    void EnsurePendingPreUpdateBackupVerified(PendingGameDownload pending) {}
    void BindPreUpdateBackupManifest(string branch, ulong manifestId) {}
    Task<(bool, string, bool)> HallInstallWorkshopItemCoreAsync(uint a, ulong b, CancellationToken t) => throw new NotSupportedException();
    Task<string?> HallRunDownloadMultiGameAsync(uint id, string? forceBranch, bool showReadySheetAfter, bool quietSuccess) => throw new NotSupportedException();
''' + extracted_launcher + r'''
}
class Ui {
    public SetupStep Step; public bool Visible, IsAuthSheetOpen;
    public string? LastKnownAccountName = "test_acct";
    public string CurrentAccountKey = "", Toast = "-";
    public bool ToastIsError, RetryOpened, RetryIncompleteFlag, SpaceSheetOpened;
    public int CellularPrompts;
    public Action? RetryAction, CellularConfirmAction;
    public object Connection => this;
    public Task ConnectAndVerifyAsync(CancellationToken t) => Task.CompletedTask;
    public Task<Builds> ReadBuildsAsync(CancellationToken t) => Task.FromResult(new Builds());
    public void OpenLowSpaceOverwriteConfirmSheet(Action onConfirm, Action? onCancel = null) {
        State.SheetOpenedCleanly = File.Exists(State.OldMarker) && State.Target == "none" && Toast == "-";
        Task.Run(() => {
            if (State.Mode == "low_cancel") onCancel!();
            else onConfirm();
        });
    }
    public void ShowBannerToast(string t, bool isErr) { Toast = t; ToastIsError = isErr; }
    public void OpenCellularConfirmSheet(string a, string b, Action f) { CellularPrompts++; CellularConfirmAction = f; }
    public void SetBusyOverlay(string? s, bool cancellable = true, string? heading = null, double fraction = -1) {}
    public void CloseSheet() {}
    public void OpenNotOwnedSheet(uint id) {}
    public void OpenSteamLoginPromptSheet(uint? forAppId = null, string? prefillAccount = null) {}
    public void OpenInsufficientSpaceSheet(uint id, string t) { SpaceSheetOpened = true; }
    public void OpenQueryFailureRetrySheet(uint id, string t, Action retry, bool incompleteDownloadPending = false) {
        RetryOpened = true;
        RetryIncompleteFlag = incompleteDownloadPending;
        RetryAction = retry;
    }
    public void Rebuild() {} public void Hide() {} public Ui? GetParent() => null;
    public void SetPreparingEffects(bool p) {}
    public bool IsInstalled(uint id) => false;
}
enum SetupStep { None, Effects, Reopen }
record SteaMuxCatalog(string TitleZh, string SizeEstimate) { public static SteaMuxCatalog Find(uint id) => new("杀戮尖塔 2", "1000 bytes"); }
static class GameLoader { public static bool GameIsPresent => true; }
static class ShaderWarmup { public static bool IsNeeded => false; }
static class GameMount { public static bool MountPrepared() => State.Mode != "mount_failed"; }
static class GamePreparation {
    public static Task<CodeCheck> CheckCodeAsync(string f) => throw new NotSupportedException();
    public static Task<PreparationResult> RunAsync(Action<int, int> progress) {
        if (State.Mode == "cancel_prepare") State.Cancel();
        progress(1, 1);
        return Task.FromResult(State.Mode == "prepare_refused"
            ? new PreparationResult(PreparationStatus.Refused, "injected preparation failure")
            : new PreparationResult(PreparationStatus.Prepared, null));
    }
}
enum PreparationStatus { Prepared, Cached, Refused }
record PreparationResult(PreparationStatus Status, string? Message);
static class GD { public static void PushError(string s) {} }
static class GodotObject { public static bool IsInstanceValid(object? o) => o != null; }
record Callable(Action Action) { public static Callable From(Action a) => new(a); public void CallDeferred() => Action(); }
static class DeviceStorage { public static long Available; public static long FreeBytes(string path) => Available; public static void ExcludeFromBackup(string p) {} }
static class AppStorage { public static string FormatBytes(long n) => n + " bytes"; }
static class SteamBuildsSeen { public static void Write(string p, Builds builds) {} }
static class SteamApp { public const uint Id = 2868840; }
sealed class SteamTokenUnavailableException(Exception? inner = null) : Exception("unavailable", inner);
sealed class SteamLoginFailedException(object res, string msg) : Exception(msg) { public object Result => res; }
static class SteamLoginSession { public static bool IsSessionExpiredOrRevoked(object _) => false; }
class Builds { public BranchBuild? For(string s) => new(s, 100, 42); public BranchBuild? Normal => null; public BranchBuild? Beta => null; }
public record BranchBuild(string Branch, uint BuildId, ulong ManifestId);
record SteaMuxUpdatePlan(uint AppId, bool GameHasUpdate, BranchBuild? TargetGameBuild, List<Mod> ModUpdates, long EstimatedGameBytes = 96, bool IsEstimatedSize = true, bool BaseComparable = true);
record Mod(Entry Item); record Entry(ulong Id, string Title, long Bytes);
public record ModLeftOut;
public record CodeCheck(string? Reason, IReadOnlyList<string> Skipped, IReadOnlyList<ModLeftOut>? LeftOut);
public record GameProfile(string Version = "fake") {
    public static IReadOnlyList<GameProfile> Known = [new()];
    public ProfileMetadata? Steam => new(42, 1000);
    public string? Pin(string path) => null;
}
public record ProfileMetadata(ulong Manifest, long PeakDiskBytes);
record InstalledBuild(string Branch, ulong ManifestId, uint BuildId, string Version, bool Tested) {
    public const string NormalBranch = "public", BetaBranch = "beta";
    public static InstalledBuild? Read(string p) => null;
    public static string? ReadVersion(string f) => null;
    public void Write(string p) => File.WriteAllText(Path.Combine(p, "new-build-marker"), Version);
}
static class GameFolder { public const string Original = "orig", GamePack = "pack.pck"; }
static class GameLayout { public const uint Depot = 1; public const string ReleaseInfo = "release"; public static LayoutFile[] Files = [new("new.dat", "new.dat", false)]; }
record LayoutFile(string GamePath, string DepotPath, bool Optional);
public record Chunk(int CompressedLength);
public record SourceFile(string FileName, long TotalSize, List<Chunk> Chunks);
public record DepotManifest() { public List<SourceFile> Files => [new("new.dat", 1000, [new(1000)])]; }
public record DepotFile(SourceFile Source, string Path, string? Pin);
public interface IDepotChunkSource {}
class SteamDepot : IDepotChunkSource, IDisposable {
    public static Task<SteamDepot> OpenAsync(object conn, uint app, uint depot, ulong manifest, string branch, CancellationToken t) => Task.FromResult(new SteamDepot());
    public DepotManifest Manifest => new(); public void Dispose() {}
}
public record DepotDownloadResult;
public class DepotDownload(IDepotChunkSource source, IReadOnlyList<DepotFile> files, Action<long, long>? progress = null, DepotTransferRate? transferRate = null) {
    public Task<DepotDownloadResult> RunAsync(CancellationToken cancellationToken) {
        _ = source; transferRate?.Begin(); string path = files.Single().Path; State.Target = Path.GetFileName(Path.GetDirectoryName(path))!;
        File.WriteAllBytes(path, new byte[100]); transferRate?.Record(100); progress?.Invoke(100, 1000);
        if (State.Mode is "cancel_download" or "low_confirm_cancel") { State.Cancel(); cancellationToken.ThrowIfCancellationRequested(); }
        if (State.Mode.EndsWith("error")) throw new IOException("injected connection drop");
        File.WriteAllBytes(path, new byte[1000]); transferRate?.Record(900); progress?.Invoke(1000, 1000); return Task.FromResult(new DepotDownloadResult());
    }
}
''' + exc_line

        with tempfile.TemporaryDirectory(prefix="steamux-spire-update-proof-") as td:
            d = pathlib.Path(td)
            (d / "Program.cs").write_text(harness_cs, encoding="utf-8")
            (d / "GameInstaller.cs").write_text(installer_cs, encoding="utf-8")
            (d / "InstallProgress.cs").write_text(install_progress_cs, encoding="utf-8")
            (d / "DepotTransferRate.cs").write_text(transfer_rate_cs, encoding="utf-8")
            (d / "SpireUpdateProof.csproj").write_text(
                '<Project Sdk="Microsoft.NET.Sdk">\n'
                "  <PropertyGroup>\n"
                "    <OutputType>Exe</OutputType>\n"
                "    <TargetFramework>net8.0</TargetFramework>\n"
                "    <ImplicitUsings>enable</ImplicitUsings>\n"
                "    <Nullable>enable</Nullable>\n"
                "    <LangVersion>preview</LangVersion>\n"
                "    <NoWarn>CS0414;CS8602</NoWarn>\n"
                "  </PropertyGroup>\n"
                "</Project>\n",
                encoding="utf-8",
            )
            proc = subprocess.run([dotnet, "run", "--project", str(d / "SpireUpdateProof.csproj"), "-c", "Release"], cwd=str(d), capture_output=True, text=True)
            self.assertEqual(proc.returncode, 0, msg=f"STDOUT:\n{proc.stdout}\nSTDERR:\n{proc.stderr}")
            for m in ("normal", "cancel_download", "download_error", "prepare_refused", "mount_failed", "cancel_prepare", "low_cancel", "low_confirm", "low_confirm_error", "no_space"):
                self.assertIn(f"{m}:", proc.stdout)
                self.assertNotIn("FAIL", proc.stdout)


if __name__ == "__main__":
    unittest.main(verbosity=2)
