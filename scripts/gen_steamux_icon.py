#!/usr/bin/env python3
"""Zero-dependency deterministic PNG icon generator for SteaMux (Android mipmaps + SideStore icon.png).

Renders the SteaMux Spatial Obsidian (#162033 -> #0B101C -> #05070D) + Sculpted Titanium 'S' +
Cyan-Sapphire Liquid-Glass Wing icon using pure Python 3 stdlib (struct + zlib + math).
"""

from __future__ import annotations

import argparse
import math
import pathlib
import struct
import zlib


def _clamp_byte(v: float) -> int:
    if v <= 0.0:
        return 0
    if v >= 255.0:
        return 255
    return int(v + 0.5)


def _dist_to_segment(px: float, py: float, ax: float, ay: float, bx: float, by: float) -> tuple[float, float]:
    vx, vy = bx - ax, by - ay
    wx, wy = px - ax, py - ay
    denom = vx * vx + vy * vy
    t = 0.0 if denom <= 1e-9 else max(0.0, min(1.0, (wx * vx + wy * vy) / denom))
    cx, cy = ax + t * vx, ay + t * vy
    return math.hypot(px - cx, py - cy), t


def _cubic(p0: tuple[float, float], p1: tuple[float, float], p2: tuple[float, float], p3: tuple[float, float], t: float) -> tuple[float, float]:
    u = 1.0 - t
    x = u * u * u * p0[0] + 3 * u * u * t * p1[0] + 3 * u * t * t * p2[0] + t * t * t * p3[0]
    y = u * u * u * p0[1] + 3 * u * u * t * p1[1] + 3 * u * t * t * p2[1] + t * t * t * p3[1]
    return x, y


def _build_polyline() -> tuple[list[tuple[float, float]], list[tuple[float, float]]]:
    s_pts: list[tuple[float, float]] = []
    segs = [
        ((0.68, 0.25), (0.56, 0.15), (0.31, 0.20), (0.32, 0.36)),
        ((0.32, 0.36), (0.33, 0.52), (0.69, 0.48), (0.69, 0.64)),
        ((0.69, 0.64), (0.69, 0.80), (0.44, 0.85), (0.31, 0.75)),
    ]
    for i, (a, b, c, d) in enumerate(segs):
        steps = 22
        for k in range(0 if i == 0 else 1, steps + 1):
            s_pts.append(_cubic(a, b, c, d, k / steps))

    wing_pts: list[tuple[float, float]] = []
    for k in range(28):
        wing_pts.append(_cubic((0.17, 0.635), (0.34, 0.51), (0.60, 0.46), (0.845, 0.455), k / 27.0))
    return s_pts, wing_pts


S_POLY, WING_POLY = _build_polyline()


def render_icon_png(size: int, rounded: bool = False) -> bytes:
    aa = 1.6 / max(32, size)
    radius_norm = 0.225
    rows: list[bytes] = []

    for y in range(size):
        ny = (y + 0.5) / size
        row = bytearray(1 + size * 4)
        row[0] = 0  # PNG filter type 0 (None)
        offset = 1

        for x in range(size):
            nx = (x + 0.5) / size

            # Rounded corner alpha mask if requested
            mask_a = 1.0
            if rounded:
                qx = abs(nx - 0.5) - (0.5 - radius_norm)
                qy = abs(ny - 0.5) - (0.5 - radius_norm)
                outside = math.hypot(max(qx, 0.0), max(qy, 0.0)) + min(max(qx, qy), 0.0) - radius_norm
                if outside > aa:
                    offset += 4
                    continue
                if outside > -aa:
                    mask_a = 0.5 * (1.0 - outside / aa)

            # 1. Spatial Obsidian Background (#162033 -> #0B101C -> #05070D)
            gt = max(0.0, min(1.0, 0.35 * nx + 0.65 * ny))
            if gt < 0.5:
                k = gt / 0.5
                r = 22.0 + (11.0 - 22.0) * k
                g = 32.0 + (16.0 - 32.0) * k
                b = 51.0 + (28.0 - 51.0) * k
            else:
                k = (gt - 0.5) / 0.5
                r = 11.0 + (5.0 - 11.0) * k
                g = 16.0 + (7.0 - 16.0) * k
                b = 28.0 + (13.0 - 28.0) * k

            # 2. Subsurface Cyan & Indigo Radial Glows
            d1 = math.hypot(nx - 0.45, ny - 0.46) / 0.44
            if d1 < 1.0:
                w1 = (1.0 - d1) ** 2 * 0.38
                r = r * (1.0 - w1) + 36.0 * w1
                g = g * (1.0 - w1) + 198.0 * w1
                b = b * (1.0 - w1) + 220.0 * w1

            d2 = math.hypot(nx - 0.64, ny - 0.58) / 0.38
            if d2 < 1.0:
                w2 = (1.0 - d2) ** 2 * 0.32
                r = r * (1.0 - w2) + 99.0 * w2
                g = g * (1.0 - w2) + 102.0 * w2
                b = b * (1.0 - w2) + 241.0 * w2

            # 3. Sculpted Titanium 'S' Stroke
            if 0.16 <= nx <= 0.84 and 0.12 <= ny <= 0.88:
                min_ds = 9.0
                for idx in range(len(S_POLY) - 1):
                    d_seg, _ = _dist_to_segment(nx, ny, S_POLY[idx][0], S_POLY[idx][1], S_POLY[idx + 1][0], S_POLY[idx + 1][1])
                    if d_seg < min_ds:
                        min_ds = d_seg
                half_s = 0.056
                if min_ds < half_s + aa:
                    cov = 1.0 if min_ds <= half_s - aa else (half_s + aa - min_ds) / (2.0 * aa)
                    st = max(0.0, min(1.0, (ny - 0.20) / 0.60))
                    tr = 248.0 * (1.0 - st) + 132.0 * st
                    tg = 250.0 * (1.0 - st) + 148.0 * st
                    tb = 252.0 * (1.0 - st) + 172.0 * st
                    r = r * (1.0 - cov) + tr * cov
                    g = g * (1.0 - cov) + tg * cov
                    b = b * (1.0 - cov) + tb * cov

            # 4. Interlocking Cyan-Sapphire Liquid-Glass Wing
            if 0.10 <= nx <= 0.92 and 0.36 <= ny <= 0.72:
                min_dw = 9.0
                best_u = 0.0
                n_w = len(WING_POLY) - 1
                for idx in range(n_w):
                    d_seg, seg_t = _dist_to_segment(nx, ny, WING_POLY[idx][0], WING_POLY[idx][1], WING_POLY[idx + 1][0], WING_POLY[idx + 1][1])
                    if d_seg < min_dw:
                        min_dw = d_seg
                        best_u = (idx + seg_t) / n_w
                half_w = 0.043 * (1.0 - 0.25 * abs(best_u - 0.45))
                if min_dw < half_w + aa:
                    cov_w = 1.0 if min_dw <= half_w - aa else (half_w + aa - min_dw) / (2.0 * aa)
                    cov_w *= 0.93
                    if best_u < 0.5:
                        ku = best_u / 0.5
                        wr = 20.0 + (56.0 - 20.0) * ku
                        wg = 184.0 + (189.0 - 184.0) * ku
                        wb = 166.0 + (248.0 - 166.0) * ku
                    else:
                        ku = (best_u - 0.5) / 0.5
                        wr = 56.0 + (142.0 - 56.0) * ku
                        wg = 189.0 + (196.0 - 189.0) * ku
                        wb = 248.0 + (254.0 - 248.0) * ku
                    r = r * (1.0 - cov_w) + wr * cov_w
                    g = g * (1.0 - cov_w) + wg * cov_w
                    b = b * (1.0 - cov_w) + wb * cov_w

            row[offset] = _clamp_byte(r)
            row[offset + 1] = _clamp_byte(g)
            row[offset + 2] = _clamp_byte(b)
            row[offset + 3] = _clamp_byte(255.0 * mask_a)
            offset += 4

        rows.append(bytes(row))

    raw = b"".join(rows)

    def _chunk(tag: bytes, payload: bytes) -> bytes:
        return struct.pack(">I", len(payload)) + tag + payload + struct.pack(">I", zlib.crc32(tag + payload) & 0xFFFFFFFF)

    ihdr = struct.pack(">IIBBBBB", size, size, 8, 6, 0, 0, 0)
    idat = zlib.compress(raw, level=9)
    return b"\x89PNG\r\n\x1a\n" + _chunk(b"IHDR", ihdr) + _chunk(b"IDAT", idat) + _chunk(b"IEND", b"")


def main() -> None:
    ap = argparse.ArgumentParser(description=__doc__)
    ap.add_argument("--android-res", type=pathlib.Path, default=None, help="Android app/src/main/res directory")
    ap.add_argument("--store-icon", type=pathlib.Path, default=None, help="Output path for 512x512 icon.png")
    args = ap.parse_args()

    if args.android_res:
        mipmaps = {
            "mipmap-mdpi": 48,
            "mipmap-hdpi": 72,
            "mipmap-xhdpi": 96,
            "mipmap-xxhdpi": 144,
            "mipmap-xxxhdpi": 192,
        }
        for folder, px in mipmaps.items():
            d = args.android_res / folder
            d.mkdir(parents=True, exist_ok=True)
            png_round = render_icon_png(px, rounded=True)
            png_square = render_icon_png(px, rounded=False)
            (d / "ic_launcher.png").write_bytes(png_square)
            (d / "ic_launcher_round.png").write_bytes(png_round)
        print(f"Generated Android mipmap icons in {args.android_res}")

    if args.store_icon:
        args.store_icon.parent.mkdir(parents=True, exist_ok=True)
        args.store_icon.write_bytes(render_icon_png(512, rounded=False))
        print(f"Generated store icon PNG at {args.store_icon}")


if __name__ == "__main__":
    main()
