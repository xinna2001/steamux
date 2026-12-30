#!/usr/bin/env python3
"""Generate AltStore / SideStore source JSON directly from a packaged SteaMux IPA."""

from __future__ import annotations

import argparse
import datetime
import json
import plistlib
import re
import zipfile
from pathlib import Path

APP_NAME = "SteaMux"
SUBTITLE = "Minimalist Steam Indie Handheld Launcher & Mod Platform"
DESCRIPTION = (
    "SteaMux is an open-source minimalist Steam indie launcher and isolated per-game mod manager for iPhone and iPad. "
    "It bundles zero copyrighted game files: sign in with your own Steam account to verify ownership, download licensed "
    "game depots directly from Steam, sync Steam Cloud saves bidirectionally, and manage Steam Workshop / Nexus Mods "
    "with non-destructive updates."
)


def _find_app_folder(names: list[str]) -> str:
    folders = {m.group(1) for name in names if (m := re.match(r"^(Payload/[^/]+\.app)/", name))}
    if len(folders) != 1:
        raise ValueError(f"Expected exactly one Payload/*.app in IPA, got: {sorted(folders)}")
    return folders.pop()


def read_ipa_info(ipa_path: Path) -> dict:
    with zipfile.ZipFile(ipa_path, "r") as zf:
        folder = _find_app_folder(zf.namelist())
        return plistlib.loads(zf.read(f"{folder}/Info.plist"))


def build_altstore_source(
    info: dict,
    *,
    size_bytes: int,
    sha256_hex: str,
    download_url: str,
    icon_url: str,
    website_url: str,
    release_date: str,
    notes: str,
) -> dict:
    bundle_id = str(info["CFBundleIdentifier"]).strip()
    short_ver = str(info["CFBundleShortVersionString"]).strip()
    build_ver = str(info["CFBundleVersion"]).strip()
    if "$(" in bundle_id or "$(" in short_ver or "$(" in build_ver:
        raise ValueError("IPA Info.plist contains unexpanded Xcode variables.")

    privacy = {
        k: str(v)
        for k, v in info.items()
        if k.startswith("NS") and k.endswith("UsageDescription")
    }

    version_entry = {
        "version": short_ver,
        "buildVersion": build_ver,
        "date": release_date,
        "localizedDescription": notes,
        "downloadURL": download_url,
        "size": size_bytes,
        "sha256": sha256_hex.lower(),
        "minOSVersion": str(info.get("MinimumOSVersion", "16.0")),
    }

    return {
        "name": APP_NAME,
        "identifier": f"{bundle_id}.source",
        "subtitle": SUBTITLE,
        "website": website_url,
        "iconURL": icon_url,
        "apps": [
            {
                "name": APP_NAME,
                "bundleIdentifier": bundle_id,
                "developerName": "Jia'en Zhang (xinna2001)",
                "subtitle": SUBTITLE,
                "localizedDescription": DESCRIPTION,
                "iconURL": icon_url,
                "tintColor": "#38BDF8",
                "category": "games",
                "versions": [version_entry],
                "appPermissions": {
                    "entitlements": [],
                    "privacy": privacy,
                },
            }
        ],
        "news": [],
    }


def main() -> None:
    ap = argparse.ArgumentParser(description=__doc__)
    ap.add_argument("ipa", type=Path)
    ap.add_argument("--download-url", required=True)
    ap.add_argument("--icon-url", required=True)
    ap.add_argument("--website", required=True)
    ap.add_argument("--sha256", default="")
    ap.add_argument("--notes", default="")
    ap.add_argument("--date", default="")
    ap.add_argument("--output", type=Path, required=True)
    args = ap.parse_args()

    import hashlib

    raw_bytes = args.ipa.read_bytes()
    sha = args.sha256.strip().lower() or hashlib.sha256(raw_bytes).hexdigest().lower()
    info = read_ipa_info(args.ipa)
    rel_date = args.date.strip() or datetime.date.today().isoformat()
    doc = build_altstore_source(
        info,
        size_bytes=len(raw_bytes),
        sha256_hex=sha,
        download_url=args.download_url,
        icon_url=args.icon_url,
        website_url=args.website,
        release_date=rel_date,
        notes=args.notes or f"SteaMux {info['CFBundleShortVersionString']}",
    )
    args.output.parent.mkdir(parents=True, exist_ok=True)
    args.output.write_text(json.dumps(doc, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")
    print(f"Wrote {args.output} ({doc['apps'][0]['bundleIdentifier']} v{doc['apps'][0]['versions'][0]['version']})")


if __name__ == "__main__":
    main()
