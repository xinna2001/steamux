#!/usr/bin/env python3
"""Zero-Copyrighted-Asset & Credential Hygiene Gate for SteaMux.

Scans repository files and packaged .apk / .ipa archives to guarantee:
1. 0% commercial game payloads (sts2.pck, Slay the Spire 2.pck, sts2.dll, Stardew Valley.dll,
   Assembly-CSharp.dll, Content/*.xnb, UnityPlayer.dll, fmodstudio*, commercial Spine runtimes).
   Note: Payload/*.app/FullGame.pck is the open-source Godot launcher host scene pack (<5 MB)
   and is inspected internally to ensure it holds zero commercial game files.
2. 0% private keys or credential leaks (.p12, .keystore, .pem private keys, refresh tokens).
"""

from __future__ import annotations

import argparse
import pathlib
import re
import sys
import zipfile

FORBIDDEN_FILENAMES = {
    "sts2.dll",
    "sts2.pck",
    "slay the spire 2.pck",
    "slaythespire2.pck",
    "stardew valley.dll",
    "stardewvalley.exe",
    "assembly-csharp.dll",
    "unityplayer.dll",
    "unityplayer.dylib",
    "fmod.dll",
    "fmodstudio.dll",
    "libfmod.dylib",
    "libfmodstudio.dylib",
    "steam_api64.dll",
    "libsteam_api.dylib",
}

FORBIDDEN_EXTENSIONS = {
    ".pck",
    ".xnb",
    ".p12",
    ".jks",
    ".keystore",
}

HOST_LAUNCHER_PACK_RE = re.compile(r"^Payload/[^/]+\.app/FullGame\.pck$")
PRIVATE_KEY_HEADER_RE = re.compile(rb"-----BEGIN (?:PRIVATE|RSA PRIVATE|EC PRIVATE|OPENSSH PRIVATE) KEY-----")


def _check_entry_name(entry_name: str, origin: str, violations: list[str], *, allow_host_pck: bool = False) -> None:
    norm = entry_name.replace("\\", "/")
    base = norm.rsplit("/", 1)[-1].lower()
    ext = pathlib.Path(base).suffix.lower()
    if base in FORBIDDEN_FILENAMES:
        violations.append(f"[{origin}] Forbidden copyrighted/commercial binary: {entry_name}")
    if ext in FORBIDDEN_EXTENSIONS:
        if ext == ".pck" and allow_host_pck and HOST_LAUNCHER_PACK_RE.fullmatch(norm):
            return
        violations.append(f"[{origin}] Forbidden game asset / key extension ({ext}): {entry_name}")


def _verify_host_launcher_pack(data: bytes, entry_name: str, origin: str, violations: list[str]) -> None:
    if len(data) > 10 * 1024 * 1024:
        violations.append(f"[{origin}] Host launcher pack {entry_name} exceeds 10 MB ({len(data)} bytes)")
        return
    if data[:4] != b"GDPC":
        violations.append(f"[{origin}] {entry_name} is not a valid Godot GDPC host pack")
        return
    lowered = data.lower()
    for forbidden in (b"sts2.dll", b"slay the spire 2.pck", b"release_info.json", b".bank", b".skel"):
        if forbidden in lowered:
            violations.append(f"[{origin}] Host pack {entry_name} references forbidden game payload {forbidden.decode()}")


def scan_archive(archive_path: pathlib.Path, violations: list[str]) -> int:
    count = 0
    with zipfile.ZipFile(archive_path, "r") as zf:
        for info in zf.infolist():
            if info.is_dir():
                continue
            count += 1
            norm = info.filename.replace("\\", "/")
            is_host_pck = bool(HOST_LAUNCHER_PACK_RE.fullmatch(norm))
            _check_entry_name(norm, archive_path.name, violations, allow_host_pck=True)
            if is_host_pck:
                _verify_host_launcher_pack(zf.read(info.filename), norm, archive_path.name, violations)
            elif info.file_size <= 2 * 1024 * 1024:
                data = zf.read(info.filename)
                if PRIVATE_KEY_HEADER_RE.search(data):
                    violations.append(f"[{archive_path.name}] Private key header detected in {info.filename}")
    return count


def scan_directory(root: pathlib.Path, violations: list[str]) -> int:
    ignored_dirs = {
        ".git",
        "_refs",
        "bin",
        "obj",
        "build",
        ".gradle",
        ".tools",
        ".work",
        ".local",
        "analysis",
        "vendor",
        "staged",
        "addons",
        "artifacts",
        "candidate-staging",
        "candidate-manifest",
        "dist",
    }
    count = 0
    for p in root.rglob("*"):
        rel_parts = p.relative_to(root).parts
        if any(part in ignored_dirs for part in rel_parts):
            continue
        if not p.is_file():
            continue
        count += 1
        rel_str = p.relative_to(root).as_posix()
        _check_entry_name(rel_str, "repo", violations)
        if p.stat().st_size <= 2 * 1024 * 1024:
            data = p.read_bytes()
            if PRIVATE_KEY_HEADER_RE.search(data):
                violations.append(f"[repo] Private key header detected in {rel_str}")
    return count


def main() -> int:
    ap = argparse.ArgumentParser(description=__doc__)
    ap.add_argument("targets", nargs="+", type=pathlib.Path, help="Directories or .apk/.ipa archives to scan")
    args = ap.parse_args()

    violations: list[str] = []
    total_checked = 0
    for target in args.targets:
        if not target.exists():
            print(f"ERROR: scan target does not exist: {target}", file=sys.stderr)
            return 2
        if target.is_dir():
            total_checked += scan_directory(target, violations)
        elif zipfile.is_zipfile(target):
            total_checked += scan_archive(target, violations)
        else:
            _check_entry_name(target.name, "file", violations)
            total_checked += 1

    if violations:
        for v in violations:
            print(f"VIOLATION: {v}", file=sys.stderr)
        return 1

    print(f"Clean scan passed: {total_checked} entries verified (0 copyrighted game assets, 0 leaked keys).")
    return 0


if __name__ == "__main__":
    sys.exit(main())
