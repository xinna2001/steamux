#!/usr/bin/env python3
"""Deterministic, stdlib-only CNB (https://cnb.cool) domestic mirror release gate & publisher for SteaMux.

Pushes the exact audited git commit & release tag to https://cnb.cool/xinna2001/steamux,
creates the permanent release (ttl=0) for all verified assets, and anonymously downloads
every uploaded asset back to verify exact byte length and 64-hex SHA-256 parity with GitHub.
"""

from __future__ import annotations

import argparse
import hashlib
import json
import os
import pathlib
import re
import stat
import subprocess
import sys
import tempfile
import urllib.error
import urllib.parse
import urllib.request

DEFAULT_CNB_REPO = "xinna2001/steamux"
DEFAULT_API_BASE = "https://api.cnb.cool"
DEFAULT_WEB_BASE = "https://cnb.cool"


def _build_direct_opener() -> urllib.request.OpenerDirector:
    if os.environ.get("STEAMUX_CNB_USE_ENV_PROXY", "0") == "1":
        return urllib.request.build_opener()
    return urllib.request.build_opener(urllib.request.ProxyHandler({}))


def _http_request(
    opener: urllib.request.OpenerDirector,
    method: str,
    url: str,
    *,
    headers: dict[str, str] | None = None,
    body: bytes | None = None,
    timeout: float = 30.0,
) -> tuple[int, dict[str, str], bytes]:
    hdrs = {"User-Agent": "SteaMux-Release-Gate/1.0.0"}
    if headers:
        hdrs.update(headers)
    req = urllib.request.Request(url, data=body, headers=hdrs, method=method)
    try:
        with opener.open(req, timeout=timeout) as resp:
            return resp.status, dict(resp.headers), resp.read()
    except urllib.error.HTTPError as exc:
        err_body = b""
        try:
            err_body = exc.read()
        except Exception:
            pass
        return exc.code, dict(exc.headers) if exc.headers else {}, err_body


def _verify_local_plan_assets(plan: dict) -> list[dict]:
    assets = plan.get("upload_assets")
    if not isinstance(assets, list) or len(assets) < 4:
        raise SystemExit(f"Invalid upload_assets in promotion plan: {assets!r}")
    verified: list[dict] = []
    for item in assets:
        p = pathlib.Path(item["path"])
        if not p.is_file():
            raise SystemExit(f"Missing staged promotion file: {p}")
        data = p.read_bytes()
        if not data:
            raise SystemExit(f"Empty staged promotion file: {p}")
        exp_size = int(item["size_bytes"])
        exp_sha = str(item["sha256"]).strip().lower()
        act_sha = hashlib.sha256(data).hexdigest().lower()
        if len(data) != exp_size:
            raise SystemExit(f"Size mismatch for {p.name}: {len(data)} != {exp_size}")
        if act_sha != exp_sha:
            raise SystemExit(f"SHA-256 mismatch for {p.name}: {act_sha} != {exp_sha}")
        verified.append(
            {
                "name": item["name"],
                "path": str(p),
                "size_bytes": exp_size,
                "sha256": exp_sha,
                "bytes": data,
            }
        )
    return verified


def _push_git_commit_and_tag_to_cnb(
    web_base: str,
    repo: str,
    target_sha: str,
    tag: str,
    token: str,
    repo_root: pathlib.Path,
) -> None:
    if not re.fullmatch(r"[0-9a-f]{40}", target_sha):
        raise SystemExit(f"Invalid target_git_sha for CNB push: {target_sha!r}")

    remote_url = f"{web_base.rstrip('/')}/{repo}.git"
    with tempfile.TemporaryDirectory() as td:
        td_path = pathlib.Path(td)
        tok_file = td_path / "tok"
        tok_file.write_text(token + "\n", encoding="utf-8")
        os.chmod(tok_file, stat.S_IRUSR | stat.S_IWUSR)

        askpass = td_path / "askpass.sh"
        askpass.write_text(
            "#!/bin/sh\n"
            'case "$1" in\n'
            '*Username*) echo "cnb" ;;\n'
            f'*) cat "{tok_file.as_posix()}" ;;\n'
            "esac\n",
            encoding="utf-8",
        )
        os.chmod(askpass, stat.S_IRWXU)

        env = os.environ.copy()
        env["GIT_ASKPASS"] = str(askpass)
        env["GIT_TERMINAL_PROMPT"] = "0"
        if os.environ.get("STEAMUX_CNB_USE_ENV_PROXY", "0") != "1":
            for k in ("HTTP_PROXY", "HTTPS_PROXY", "http_proxy", "https_proxy"):
                env.pop(k, None)

        subprocess.check_call(
            [
                "git",
                "-C",
                str(repo_root),
                "push",
                remote_url,
                f"{target_sha}:refs/heads/main",
                f"{target_sha}:refs/tags/{tag}",
            ],
            env=env,
        )


def main(argv: list[str] | None = None) -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--mode", choices=["check", "publish"], required=True)
    ap.add_argument("--plan", required=True, help="Path to promotion-upload-plan.json")
    ap.add_argument("--notes", default="", help="Path to release notes markdown file")
    ap.add_argument("--repo", default=os.environ.get("STEAMUX_CNB_REPO", DEFAULT_CNB_REPO))
    ap.add_argument("--api-base", default=os.environ.get("STEAMUX_CNB_API_BASE", DEFAULT_API_BASE))
    ap.add_argument("--web-base", default=os.environ.get("STEAMUX_CNB_WEB_BASE", DEFAULT_WEB_BASE))
    ap.add_argument("--repo-root", default=".")
    ap.add_argument("--skip-git-push", action="store_true")
    args = ap.parse_args(argv)

    plan_path = pathlib.Path(args.plan)
    plan = json.loads(plan_path.read_text(encoding="utf-8"))
    verified_assets = _verify_local_plan_assets(plan)

    tag = str(plan["release_tag"]).strip()
    title = str(plan["title"]).strip()
    target_sha = str(plan["target_git_sha"]).strip().lower()
    is_prerelease = bool(plan.get("is_prerelease", False))

    opener = _build_direct_opener()
    repo_url = f"{args.web_base.rstrip('/')}/{args.repo}"
    st_repo, _, _ = _http_request(opener, "GET", repo_url, timeout=12.0)
    if st_repo != 200:
        raise SystemExit(f"CNB public mirror repository unreachable ({repo_url} -> HTTP {st_repo})")

    if args.mode == "check":
        print(json.dumps({"status": "ok", "mode": "check", "cnb_repo": args.repo, "tag": tag}, ensure_ascii=False))
        return 0

    token = os.environ.get("CNB_TOKEN", "").strip()
    if not token:
        raise SystemExit("CNB_TOKEN is empty! Refusing publish without syncing CNB domestic mirror.")

    auth_headers = {
        "Authorization": f"Bearer {token}",
        "Accept": "application/json",
    }

    tag_api_url = f"{args.api_base.rstrip('/')}/{args.repo}/-/releases/tags/{urllib.parse.quote(tag, safe='')}"
    st_tag, _, body_tag = _http_request(opener, "GET", tag_api_url, headers=auth_headers, timeout=12.0)
    if st_tag == 200:
        raise SystemExit(f"CNB API reports release '{tag}' already exists! Refusing overwrite.")
    if st_tag != 404:
        raise SystemExit(f"Unexpected CNB API status checking tag '{tag}': HTTP {st_tag} ({body_tag[:200]!r})")

    if not args.skip_git_push:
        _push_git_commit_and_tag_to_cnb(
            args.web_base,
            args.repo,
            target_sha,
            tag,
            token,
            pathlib.Path(args.repo_root).resolve(),
        )

    notes_body = ""
    if args.notes and pathlib.Path(args.notes).is_file():
        notes_body = pathlib.Path(args.notes).read_text(encoding="utf-8")

    create_payload = {
        "tag_name": tag,
        "target_commitish": target_sha,
        "name": title,
        "body": notes_body,
        "draft": False,
        "prerelease": is_prerelease,
        "make_latest": "false" if is_prerelease else "true",
    }
    create_url = f"{args.api_base.rstrip('/')}/{args.repo}/-/releases"
    st_create, _, body_create = _http_request(
        opener,
        "POST",
        create_url,
        headers={**auth_headers, "Content-Type": "application/json"},
        body=json.dumps(create_payload, ensure_ascii=False).encode("utf-8"),
        timeout=20.0,
    )
    if st_create not in (200, 201):
        raise SystemExit(f"Failed to create CNB release '{tag}': HTTP {st_create} ({body_create.decode('utf-8', 'ignore')[:300]})")

    rel_obj = json.loads(body_create.decode("utf-8"))
    release_id = str(rel_obj.get("id", "")).strip()
    if not release_id:
        raise SystemExit(f"CNB release creation returned empty id: {rel_obj!r}")

    for asset in verified_assets:
        req_upload_url = f"{args.api_base.rstrip('/')}/{args.repo}/-/releases/{release_id}/asset-upload-url"
        upload_meta_payload = {
            "asset_name": asset["name"],
            "size": asset["size_bytes"],
            "overwrite": False,
            "ttl": 0,
        }
        st_up_meta, _, body_up_meta = _http_request(
            opener,
            "POST",
            req_upload_url,
            headers={**auth_headers, "Content-Type": "application/json"},
            body=json.dumps(upload_meta_payload).encode("utf-8"),
            timeout=20.0,
        )
        if st_up_meta not in (200, 201):
            raise SystemExit(f"CNB asset-upload-url failed for {asset['name']}: HTTP {st_up_meta}")

        up_info = json.loads(body_up_meta.decode("utf-8"))
        put_url = str(up_info.get("upload_url", "")).strip()
        verify_url = str(up_info.get("verify_url", "")).strip()

        st_put, _, _ = _http_request(
            opener,
            "PUT",
            put_url,
            headers={
                "Content-Type": "application/octet-stream",
                "Content-Length": str(asset["size_bytes"]),
            },
            body=asset["bytes"],
            timeout=120.0,
        )
        if st_put not in (200, 201, 204):
            raise SystemExit(f"CNB binary PUT failed for {asset['name']}: HTTP {st_put}")

        st_ver, _, _ = _http_request(opener, "POST", verify_url, headers=auth_headers, body=b"", timeout=20.0)
        if st_ver not in (200, 201, 204):
            raise SystemExit(f"CNB asset-upload-confirmation failed for {asset['name']}: HTTP {st_ver}")

        public_dl_url = (
            f"{args.web_base.rstrip('/')}/{args.repo}/-/releases/download/"
            f"{urllib.parse.quote(tag, safe='')}/{urllib.parse.quote(asset['name'], safe='')}"
        )
        st_rb, hdrs_rb, rb_bytes = _http_request(
            opener,
            "GET",
            public_dl_url,
            headers={"Accept": "application/octet-stream"},
            timeout=90.0,
        )
        ct_rb = (hdrs_rb.get("Content-Type") or hdrs_rb.get("content-type") or "").lower()
        if st_rb != 200 or "text/html" in ct_rb:
            raise SystemExit(f"CNB anonymous readback failed for {asset['name']}: HTTP {st_rb}")
        rb_sha = hashlib.sha256(rb_bytes).hexdigest().lower()
        if len(rb_bytes) != asset["size_bytes"] or rb_sha != asset["sha256"]:
            raise SystemExit(f"CNB anonymous readback SHA-256 mismatch for {asset['name']}")

    print(
        json.dumps(
            {
                "status": "ok",
                "mode": "publish",
                "cnb_repo": args.repo,
                "release_tag": tag,
                "release_id": release_id,
                "verified_assets": [a["name"] for a in verified_assets],
            },
            ensure_ascii=False,
        )
    )
    return 0


if __name__ == "__main__":
    sys.exit(main())
