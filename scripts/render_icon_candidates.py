#!/home/zhangjiaen.cpfo/miniconda3/envs/mini_tk/bin/python3
"""High-precision SDF + Optical Liquid-Glass Brand Icon Renderer for SteaMux.

Generates 3 distinct 1024x1024 iOS/SideStore candidate icons alongside the ARMux
reference icon and a Retina side-by-side comparison board:
  1. option-1-armux-twin-s.png     — Exact ARMux 1:1 sibling twin (3D Titanium S + #2ECC8F->#38BDF8 glass wing)
  2. option-2-emerald-ribbon-s.png — Interlocking 3D Dual-Ribbon S (Titanium upper + Emerald-Cyan glass lower)
  3. option-3-deck-monogram-s.png  — Precision Deck Monogram S with central negative-space ▶ play silhouette
  4. comparison-board.png          — iOS squircle comparison board on #05080E dark wallpaper
"""

from __future__ import annotations

import argparse
import pathlib
import time
import numpy as np
from scipy.ndimage import gaussian_filter, map_coordinates
from PIL import Image, ImageDraw, ImageFilter, ImageFont


# ---------------------------------------------------------------------------
# Smooth Math & Vectorized Bezier / Polygon Signed Distance Field Primitives
# ---------------------------------------------------------------------------

def smoothstep(edge0: float | np.ndarray, edge1: float | np.ndarray, x: np.ndarray) -> np.ndarray:
    t = np.clip((x - edge0) / (edge1 - edge0 + 1e-12), 0.0, 1.0)
    return t * t * (3.0 - 2.0 * t)


def smin(a: np.ndarray, b: np.ndarray, k: float) -> np.ndarray:
    h = np.clip(0.5 + 0.5 * (b - a) / max(k, 1e-6), 0.0, 1.0)
    return b * (1.0 - h) + a * h - k * h * (1.0 - h)


def smax(a: np.ndarray, b: np.ndarray, k: float) -> np.ndarray:
    return -smin(-a, -b, k)


def eval_cubic(
    p0: tuple[float, float],
    p1: tuple[float, float],
    p2: tuple[float, float],
    p3: tuple[float, float],
    n: int,
) -> np.ndarray:
    t = np.linspace(0.0, 1.0, n, dtype=np.float32)[:, None]
    u = 1.0 - t
    return (
        (u ** 3) * np.array(p0, dtype=np.float32)
        + 3.0 * (u ** 2) * t * np.array(p1, dtype=np.float32)
        + 3.0 * u * (t ** 2) * np.array(p2, dtype=np.float32)
        + (t ** 3) * np.array(p3, dtype=np.float32)
    )


def eval_quad(p0: tuple[float, float], p1: tuple[float, float], p2: tuple[float, float], n: int) -> np.ndarray:
    t = np.linspace(0.0, 1.0, n, dtype=np.float32)[:, None]
    u = 1.0 - t
    return (
        (u ** 2) * np.array(p0, dtype=np.float32)
        + 2.0 * u * t * np.array(p1, dtype=np.float32)
        + (t ** 2) * np.array(p2, dtype=np.float32)
    )


def sample_cubic_chain(
    segs: list[tuple[tuple[float, float], tuple[float, float], tuple[float, float], tuple[float, float]]],
    steps_per_seg: int = 32,
) -> np.ndarray:
    chunks = []
    for idx, (p0, p1, p2, p3) in enumerate(segs):
        pts = eval_cubic(p0, p1, p2, p3, steps_per_seg)
        chunks.append(pts if idx == 0 else pts[1:])
    return np.vstack(chunks)


def make_grid(size: int) -> tuple[np.ndarray, np.ndarray]:
    coords = (np.arange(size, dtype=np.float32) + 0.5) / float(size)
    return np.meshgrid(coords, coords, indexing="xy")


def sdf_variable_capsule_polyline(
    gx: np.ndarray,
    gy: np.ndarray,
    pts: np.ndarray,
    radii: np.ndarray | float,
    pad: float = 0.14,
) -> tuple[np.ndarray, np.ndarray]:
    """Chunk-vectorized exact C1-smooth SDF + arclength parameter u in [0,1]."""
    h, w = gx.shape
    if isinstance(radii, (int, float)):
        r_arr = np.full(len(pts), float(radii), dtype=np.float32)
    else:
        r_arr = np.asarray(radii, dtype=np.float32)

    max_r = float(np.max(r_arr))
    xmin = max(0, int((float(np.min(pts[:, 0])) - max_r - pad) * w))
    xmax = min(w, int(np.ceil((float(np.max(pts[:, 0])) + max_r + pad) * w)))
    ymin = max(0, int((float(np.min(pts[:, 1])) - max_r - pad) * h))
    ymax = min(h, int(np.ceil((float(np.max(pts[:, 1])) + max_r + pad) * h)))

    sdf = np.full((h, w), 1.0, dtype=np.float32)
    u_map = np.zeros((h, w), dtype=np.float32)

    px = gx[ymin:ymax, xmin:xmax][None, :, :]
    py = gy[ymin:ymax, xmin:xmax][None, :, :]
    sub_sdf = np.full(px.shape[1:], 1.0, dtype=np.float32)
    sub_u = np.zeros(px.shape[1:], dtype=np.float32)

    ax_all = pts[:-1, 0].astype(np.float32)
    ay_all = pts[:-1, 1].astype(np.float32)
    bx_all = pts[1:, 0].astype(np.float32)
    by_all = pts[1:, 1].astype(np.float32)
    ra_all = r_arr[:-1]
    rb_all = r_arr[1:]

    seg_lens = np.hypot(bx_all - ax_all, by_all - ay_all)
    cum_len = np.concatenate([[0.0], np.cumsum(seg_lens)]).astype(np.float32)
    total_len = float(max(cum_len[-1], 1e-6))

    n_seg = len(ax_all)
    chunk = 16
    for s0 in range(0, n_seg, chunk):
        s1 = min(n_seg, s0 + chunk)
        ax = ax_all[s0:s1, None, None]
        ay = ay_all[s0:s1, None, None]
        vx = (bx_all[s0:s1] - ax_all[s0:s1])[:, None, None]
        vy = (by_all[s0:s1] - ay_all[s0:s1])[:, None, None]
        ra = ra_all[s0:s1, None, None]
        dr = (rb_all[s0:s1] - ra_all[s0:s1])[:, None, None]
        c0 = cum_len[s0:s1, None, None]
        sl = seg_lens[s0:s1, None, None]

        denom = np.maximum(vx * vx + vy * vy, 1e-12)
        t = np.clip(((px - ax) * vx + (py - ay) * vy) / denom, 0.0, 1.0)
        d = np.hypot(px - (ax + t * vx), py - (ay + t * vy)) - (ra + t * dr)
        u_seg = (c0 + t * sl) / total_len

        best_idx = np.argmin(d, axis=0)
        d_min = np.take_along_axis(d, best_idx[None, :, :], axis=0)[0]
        u_min = np.take_along_axis(u_seg, best_idx[None, :, :], axis=0)[0]

        better = d_min < sub_sdf
        sub_sdf = np.where(better, d_min, sub_sdf)
        sub_u = np.where(better, u_min, sub_u)

    sdf[ymin:ymax, xmin:xmax] = sub_sdf
    u_map[ymin:ymax, xmin:xmax] = sub_u
    return sdf, u_map


def sdf_closed_polygon(
    gx: np.ndarray,
    gy: np.ndarray,
    pts: np.ndarray,
    pad: float = 0.14,
) -> np.ndarray:
    """Chunk-vectorized exact float32 Euclidean Signed Distance Field (negative inside)."""
    h, w = gx.shape
    xmin = max(0, int((float(np.min(pts[:, 0])) - pad) * w))
    xmax = min(w, int(np.ceil((float(np.max(pts[:, 0])) + pad) * w)))
    ymin = max(0, int((float(np.min(pts[:, 1])) - pad) * h))
    ymax = min(h, int(np.ceil((float(np.max(pts[:, 1])) + pad) * h)))

    sdf = np.full((h, w), 1.0, dtype=np.float32)
    px = gx[ymin:ymax, xmin:xmax][None, :, :]
    py = gy[ymin:ymax, xmin:xmax][None, :, :]
    min_d2 = np.full(px.shape[1:], 10.0, dtype=np.float32)
    inside = np.zeros(px.shape[1:], dtype=bool)

    pts_f = np.asarray(pts, dtype=np.float32)
    ax_all = pts_f[:, 0]
    ay_all = pts_f[:, 1]
    bx_all = np.roll(pts_f[:, 0], -1)
    by_all = np.roll(pts_f[:, 1], -1)

    n_pts = len(pts_f)
    chunk = 16
    for s0 in range(0, n_pts, chunk):
        s1 = min(n_pts, s0 + chunk)
        ax = ax_all[s0:s1, None, None]
        ay = ay_all[s0:s1, None, None]
        bx = bx_all[s0:s1, None, None]
        by = by_all[s0:s1, None, None]
        vx = bx - ax
        vy = by - ay

        denom = np.maximum(vx * vx + vy * vy, 1e-12)
        t = np.clip(((px - ax) * vx + (py - ay) * vy) / denom, 0.0, 1.0)
        dx = px - (ax + t * vx)
        dy = py - (ay + t * vy)
        d2 = np.min(dx * dx + dy * dy, axis=0)
        min_d2 = np.minimum(min_d2, d2)

        cond = ((ay > py) != (by > py)) & (px < vx * (py - ay) / np.where(np.abs(vy) < 1e-12, 1e-12, vy) + ax)
        flips = (np.sum(cond, axis=0) & 1).astype(bool)
        inside ^= flips

    sub_sdf = np.sqrt(min_d2) * np.where(inside, -1.0, 1.0).astype(np.float32)
    sdf[ymin:ymax, xmin:xmax] = sub_sdf
    return sdf


def sdf_superellipse(
    gx: np.ndarray,
    gy: np.ndarray,
    cx: float = 0.5,
    cy: float = 0.5,
    half_size: float = 0.5,
    exp_n: float = 4.6,
) -> np.ndarray:
    dx = np.abs(gx - cx) / half_size
    dy = np.abs(gy - cy) / half_size
    r = (np.maximum(dx, 1e-6) ** exp_n + np.maximum(dy, 1e-6) ** exp_n) ** (1.0 / exp_n)
    return (r - 1.0) * half_size


# ---------------------------------------------------------------------------
# Color, Background & Apple-Grade Anodized Titanium / Liquid-Glass Shaders
# ---------------------------------------------------------------------------

def hex_rgb(h: str) -> np.ndarray:
    h = h.lstrip("#")
    return np.array([int(h[0:2], 16), int(h[2:4], 16), int(h[4:6], 16)], dtype=np.float32) / 255.0


def multi_stop_gradient(t: np.ndarray, stops: list[tuple[float, str]]) -> np.ndarray:
    t_c = np.clip(t, 0.0, 1.0)
    out = np.zeros(t_c.shape + (3,), dtype=np.float32)
    cols = [(pos, hex_rgb(c)) for pos, c in stops]
    out[:] = cols[0][1]
    for i in range(len(cols) - 1):
        p0, c0 = cols[i]
        p1, c1 = cols[i + 1]
        mask = (t_c >= p0) & (t_c <= p1 if i == len(cols) - 2 else t_c < p1)
        k = np.clip((t_c - p0) / max(p1 - p0, 1e-6), 0.0, 1.0)[..., None]
        blended = c0 * (1.0 - k) + c1 * k
        out = np.where(mask[..., None], blended, out)
    return out


def render_spatial_obsidian_bg(
    gx: np.ndarray,
    gy: np.ndarray,
    top_hex: str = "#162033",
    mid_hex: str = "#0B101C",
    bot_hex: str = "#05070D",
    glows: list[tuple[float, float, float, str, float]] | None = None,
) -> np.ndarray:
    vx, vy = 0.56, 1.0
    denom = vx * vx + vy * vy
    gt = ((gx - 0.22) * vx + (gy - 0.0) * vy) / denom
    canvas = multi_stop_gradient(gt, [(0.0, top_hex), (0.48, mid_hex), (1.0, bot_hex)])

    if glows:
        for cx, cy, rad, col_hex, strength in glows:
            d = np.hypot(gx - cx, gy - cy) / max(rad, 1e-4)
            falloff = np.clip(1.0 - d, 0.0, 1.0)
            w = (falloff ** 2.2) * strength
            col = hex_rgb(col_hex)
            canvas = canvas * (1.0 - w[..., None] * 0.50) + col * (w[..., None] * 0.82)

    r_edge = np.hypot(gx - 0.5, gy - 0.5) / 0.74
    vignette = 1.0 - 0.15 * np.clip(r_edge ** 2.2, 0.0, 1.0)
    return np.clip(canvas * vignette[..., None], 0.0, 1.0)


def composite_drop_shadow(
    canvas: np.ndarray,
    sdf: np.ndarray,
    offset_xy: tuple[float, float] = (0.0, 0.018),
    blur_norm: float = 0.028,
    color_hex: str = "#000000",
    opacity: float = 0.68,
) -> np.ndarray:
    n = canvas.shape[0]
    px = 1.0 / n
    mask = smoothstep(-0.8 * px, 0.8 * px, -sdf)
    blurred = gaussian_filter(mask, sigma=max(0.8, blur_norm * n))

    dx_px = offset_xy[0] * n
    dy_px = offset_xy[1] * n
    yy, xx = np.meshgrid(np.arange(n, dtype=np.float32), np.arange(n, dtype=np.float32), indexing="ij")
    shifted = map_coordinates(blurred, [yy - dy_px, xx - dx_px], order=1, mode="nearest")

    a = np.clip(shifted * opacity, 0.0, 1.0)[..., None]
    scol = hex_rgb(color_hex)
    return canvas * (1.0 - a) + scol * a


def composite_sculpted_titanium(
    canvas: np.ndarray,
    sdf: np.ndarray,
    gx: np.ndarray,
    gy: np.ndarray,
    bevel_width: float = 0.044,
    rim_tint_hex: str = "#38BDF8",
    rim_tint_strength: float = 0.14,
    shadow_opacity: float = 0.72,
    custom_base_rgb: np.ndarray | None = None,
) -> tuple[np.ndarray, np.ndarray]:
    """Render sleek Apple-grade 3D machined Titanium (creamy curvature, crisp chamfer rim, zero plastic ring)."""
    n = canvas.shape[0]
    px = 1.0 / n

    if shadow_opacity > 0:
        canvas = composite_drop_shadow(
            canvas, sdf, offset_xy=(0.0, 0.018), blur_norm=0.030, color_hex="#010308", opacity=shadow_opacity
        )

    cov = smoothstep(-0.75 * px, 0.75 * px, -sdf)

    # Broad, silky-smooth anodized dome profile (heavily smoothed so there is ZERO inner step or medial crease!)
    t_bev = np.clip(-sdf / max(bevel_width, 1e-4), 0.0, 1.0)
    dome = np.sin(0.5 * np.pi * t_bev)
    dome = gaussian_filter(dome, sigma=max(1.5, 0.0065 * n))

    dz_dy, dz_dx = np.gradient(dome, px)
    scale_n = 0.024
    nx = -dz_dx * scale_n
    ny = -dz_dy * scale_n
    nz = np.ones_like(nx)
    inv_len = 1.0 / np.sqrt(nx * nx + ny * ny + nz * nz + 1e-12)
    nx, ny, nz = nx * inv_len, ny * inv_len, nz * inv_len

    gt = ((gx - 0.28) * 0.44 + (gy - 0.18) * 0.62) / (0.44 * 0.44 + 0.62 * 0.62)
    if custom_base_rgb is not None:
        base_rgb = custom_base_rgb
    else:
        base_rgb = multi_stop_gradient(
            gt,
            [
                (0.00, "#FFFFFF"),
                (0.38, "#E8EFF7"),
                (0.76, "#9FB1C7"),
                (1.00, "#66778E"),
            ],
        )

    l1 = np.array([-0.58, -0.72, 0.38], dtype=np.float32)
    l1 /= np.linalg.norm(l1)
    ndotl1 = np.clip(nx * l1[0] + ny * l1[1] + nz * l1[2], 0.0, 1.0)

    h1 = l1 + np.array([0.0, 0.0, 1.0], dtype=np.float32)
    h1 /= np.linalg.norm(h1)
    spec1 = np.clip(nx * h1[0] + ny * h1[1] + nz * h1[2], 0.0, 1.0) ** 16.0

    l2 = np.array([0.55, 0.68, 0.48], dtype=np.float32)
    l2 /= np.linalg.norm(l2)
    ndotl2 = np.clip(nx * l2[0] + ny * l2[1] + nz * l2[2], 0.0, 1.0)

    # Razor-crisp top-left diamond-cut titanium edge highlight (1.8px inset)
    rim_band = np.exp(-(((-sdf) - 1.9 * px) / (1.5 * px)) ** 2) * smoothstep(0.02, 0.25, -(nx * 0.60 + ny * 0.80))
    rim_fade = np.clip(1.0 - 0.50 * gt, 0.30, 1.0)

    rim_col = hex_rgb(rim_tint_hex)
    lit = (
        base_rgb * (0.90 + 0.14 * ndotl1[..., None])
        + np.array([1.0, 1.0, 1.0], dtype=np.float32) * (0.20 * spec1[..., None] + 0.58 * (rim_band * rim_fade)[..., None])
        + rim_col * (rim_tint_strength * (ndotl2 ** 2.2)[..., None] * (1.0 - 0.7 * dome)[..., None] * 1.4)
    )
    lit = np.clip(lit, 0.0, 1.0)

    out = canvas * (1.0 - cov[..., None]) + lit * cov[..., None]
    return out, cov


def composite_liquid_glass(
    canvas: np.ndarray,
    sdf: np.ndarray,
    gx: np.ndarray,
    gy: np.ndarray,
    color_param: np.ndarray,
    color_stops: list[tuple[float, str]],
    underlying_metal_cov: np.ndarray | None = None,
    shadow_color_hex: str = "#10B981",
    shadow_opacity: float = 0.40,
    refract_px_norm: float = 0.016,
    glass_opacity: float = 0.74,
    bevel_width: float = 0.046,
) -> np.ndarray:
    """Composite C-infinity smooth visionOS optical Liquid-Glass (silky frosted refraction, zero medial crease)."""
    n = canvas.shape[0]
    px = 1.0 / n

    if shadow_opacity > 0:
        canvas = composite_drop_shadow(
            canvas, sdf, offset_xy=(0.0, 0.014), blur_norm=0.024, color_hex="#02060D", opacity=shadow_opacity * 0.70
        )
        canvas = composite_drop_shadow(
            canvas, sdf, offset_xy=(0.0, 0.016), blur_norm=0.030, color_hex=shadow_color_hex, opacity=shadow_opacity
        )

    cov = smoothstep(-0.75 * px, 0.75 * px, -sdf)

    # Silky C-infinity lens profile (broad Gaussian eliminates any medial-axis crease inside narrow ribbons!)
    t_bev = np.clip(-sdf / max(bevel_width, 1e-4), 0.0, 1.0)
    lens = np.sin(0.5 * np.pi * t_bev)
    lens = gaussian_filter(lens, sigma=max(2.0, 0.0095 * n))
    dl_dy, dl_dx = np.gradient(lens, px)

    #Lush optical frost blur on background + underlying Titanium
    sigma_frost = max(1.8, 0.0125 * n)
    frosted = np.stack([gaussian_filter(canvas[..., c], sigma=sigma_frost) for c in range(3)], axis=-1)

    disp_scale = refract_px_norm * n * 0.045
    yy, xx = np.meshgrid(np.arange(n, dtype=np.float32), np.arange(n, dtype=np.float32), indexing="ij")
    sample_y = np.clip(yy - dl_dy * disp_scale, 0.0, n - 1.0)
    sample_x = np.clip(xx - dl_dx * disp_scale, 0.0, n - 1.0)
    refracted = np.stack(
        [map_coordinates(frosted[..., c], [sample_y, sample_x], order=1, mode="nearest") for c in range(3)],
        axis=-1,
    )

    metal_under = np.zeros((n, n), dtype=np.float32)
    if underlying_metal_cov is not None:
        metal_blur = gaussian_filter(underlying_metal_cov, sigma=max(1.8, 0.0115 * n))
        metal_under = map_coordinates(metal_blur, [sample_y, sample_x], order=1, mode="nearest")

    tint_rgb = multi_stop_gradient(color_param, color_stops)

    inv_g = 1.0 / np.sqrt(dl_dx * dl_dx + dl_dy * dl_dy + 36.0)
    gnx, gny = -dl_dx * inv_g, -dl_dy * inv_g
    top_sheen = np.clip(-(gnx * 0.32 + gny * 0.95), 0.0, 1.0)
    bot_depth = np.clip(gnx * 0.25 + gny * 0.96, 0.0, 1.0)

    glass_rgb = refracted * (1.0 - glass_opacity) + tint_rgb * glass_opacity
    if underlying_metal_cov is not None:
        refract_boost = (0.28 * metal_under)[..., None] * (
            0.68 * np.array([1.0, 1.0, 1.0], dtype=np.float32) + 0.32 * tint_rgb
        )
        glass_rgb = glass_rgb + refract_boost

    glass_rgb = (
        glass_rgb * (1.0 - 0.18 * bot_depth[..., None])
        + np.array([1.0, 1.0, 1.0], dtype=np.float32) * (0.22 * (top_sheen ** 1.35)[..., None])
    )

    # Crisp specular glass rim (top ice-white highlight + bottom emerald/cyan internal reflection)
    top_rim = np.exp(-(((-sdf) - 1.9 * px) / (1.5 * px)) ** 2) * smoothstep(0.03, 0.24, -(gnx * 0.30 + gny * 0.95))
    bot_rim = np.exp(-(((-sdf) - 2.1 * px) / (1.7 * px)) ** 2) * smoothstep(0.04, 0.26, gnx * 0.25 + gny * 0.96)

    seam_boost = 1.0 + 0.55 * metal_under
    glass_rgb = (
        glass_rgb
        + np.array([1.0, 1.0, 1.0], dtype=np.float32) * (0.64 * top_rim * seam_boost)[..., None]
        + (0.55 * tint_rgb + 0.45) * (0.30 * bot_rim)[..., None]
    )
    glass_rgb = np.clip(glass_rgb, 0.0, 1.0)

    return canvas * (1.0 - cov[..., None]) + glass_rgb * cov[..., None]


# ---------------------------------------------------------------------------
# Reference Icon: ARMux "A" (Exact 1:1 from gen_armux_icon.swift)
# ---------------------------------------------------------------------------

def render_reference_armux_a(size: int = 1024) -> np.ndarray:
    gx, gy = make_grid(size)
    bg = render_spatial_obsidian_bg(
        gx,
        gy,
        top_hex="#162033",
        mid_hex="#0B101C",
        bot_hex="#05070D",
        glows=[
            (0.44, 0.46, 0.43, "#2DD4BF", 0.38),
            (0.62, 0.56, 0.39, "#6366F1", 0.34),
        ],
    )

    arch_left = eval_quad((0.275, 0.76), (0.435, 0.18), (0.50, 0.18), 44)
    arch_right = eval_quad((0.50, 0.18), (0.565, 0.18), (0.725, 0.76), 44)
    arch_pts = np.vstack([arch_left, arch_right[1:]])
    sdf_arch, _ = sdf_variable_capsule_polyline(gx, gy, arch_pts, radii=0.0525)

    wing_pts = sample_cubic_chain(
        [
            ((0.16, 0.63), (0.30, 0.49), (0.58, 0.43), (0.85, 0.46)),
            ((0.85, 0.46), (0.90, 0.468), (0.895, 0.545), (0.83, 0.558)),
            ((0.83, 0.558), (0.58, 0.595), (0.34, 0.62), (0.20, 0.715)),
            ((0.20, 0.715), (0.145, 0.748), (0.125, 0.675), (0.16, 0.63)),
        ],
        steps_per_seg=36,
    )
    sdf_wing = sdf_closed_polygon(gx, gy, wing_pts)
    wing_u = ((gx - 0.14) * 0.74 + (gy - 0.68) * (-0.22)) / (0.74 * 0.74 + 0.22 * 0.22)
    wing_stops = [
        (0.00, "#14B8A6"),
        (0.46, "#38BDF8"),
        (0.82, "#6366F1"),
        (1.00, "#A5F3FC"),
    ]

    img_wing_under = composite_liquid_glass(
        bg, sdf_wing, gx, gy, wing_u, wing_stops, underlying_metal_cov=None, shadow_color_hex="#06B6D4", shadow_opacity=0.38
    )
    img_wing_under, _ = composite_sculpted_titanium(img_wing_under, sdf_arch, gx, gy, rim_tint_hex="#38BDF8")

    img_arch_first, arch_cov = composite_sculpted_titanium(bg, sdf_arch, gx, gy, rim_tint_hex="#38BDF8")
    img_wing_over = composite_liquid_glass(
        img_arch_first,
        sdf_wing,
        gx,
        gy,
        wing_u,
        wing_stops,
        underlying_metal_cov=arch_cov,
        shadow_color_hex="#06B6D4",
        shadow_opacity=0.40,
        glass_opacity=0.72,
    )

    blend_right = smoothstep(0.47, 0.53, gx)[..., None]
    return img_wing_under * (1.0 - blend_right) + img_wing_over * blend_right


# ---------------------------------------------------------------------------
# Candidate 1: option-1-armux-twin-s.png — "ARMux Twin S"
# ---------------------------------------------------------------------------

def render_option_1_armux_twin_s(size: int = 1024, refined: bool = True) -> np.ndarray:
    """Exact ARMux sibling twin: sculpted 3D Titanium S + #2ECC8F -> #38BDF8 liquid-glass wing.

    When refined=True (default production master per Xinna's optical review), the lower edge of the
    left half of the liquid-glass wing (x < 0.50) tapers smoothly upward by ~17px (~1pt at 60pt scale)
    with exact G1 tangent continuity at center (x = 0.500), keeping the upper edge and both wingtips
    unchanged so a crisp dark obsidian breathing channel opens above the S's lower-left terminal.
    """
    gx, gy = make_grid(size)
    bg = render_spatial_obsidian_bg(
        gx,
        gy,
        top_hex="#152033",
        mid_hex="#0A101D",
        bot_hex="#05070D",
        glows=[
            (0.42, 0.50, 0.44, "#2ECC8F", 0.35),
            (0.60, 0.48, 0.41, "#38BDF8", 0.35),
        ],
    )

    s_pts = sample_cubic_chain(
        [
            ((0.652, 0.268), (0.618, 0.205), (0.562, 0.186), (0.496, 0.186)),
            ((0.496, 0.186), (0.388, 0.186), (0.324, 0.244), (0.324, 0.332)),
            ((0.324, 0.332), (0.324, 0.446), (0.678, 0.548), (0.678, 0.666)),
            ((0.678, 0.666), (0.678, 0.756), (0.604, 0.814), (0.495, 0.814)),
            ((0.495, 0.814), (0.422, 0.814), (0.362, 0.790), (0.320, 0.728)),
        ],
        steps_per_seg=32,
    )
    u_lin = np.linspace(0.0, 1.0, len(s_pts), dtype=np.float32)
    s_radii = 0.0535 * (0.93 + 0.10 * (np.clip(np.sin(np.pi * u_lin), 0.0, 1.0) ** 0.75))
    sdf_s, _ = sdf_variable_capsule_polyline(gx, gy, s_pts, radii=s_radii)

    if refined:
        # Strictly-convex single-arch lower contour (d2y/dx2 > 0 everywhere, zero inflection!):
        # - Upper edge & both wingtip reaches: 0.0px change
        # - Lower edge lifts smoothly across the left half by ~16.5-18px (~1.0pt at 60pt scale),
        #   opening a crisp dark obsidian breathing channel above the S's lower-left terminal.
        wing_pts = sample_cubic_chain(
            [
                ((0.155, 0.598), (0.305, 0.465), (0.580, 0.408), (0.852, 0.434)),
                ((0.852, 0.434), (0.902, 0.442), (0.896, 0.518), (0.832, 0.530)),
                ((0.832, 0.530), (0.588, 0.556), (0.352, 0.571), (0.196, 0.6645)),
                ((0.196, 0.6645), (0.142, 0.6950), (0.122, 0.6420), (0.155, 0.598)),
            ],
            steps_per_seg=36,
        )
    else:
        wing_pts = sample_cubic_chain(
            [
                ((0.155, 0.598), (0.305, 0.465), (0.580, 0.408), (0.852, 0.434)),
                ((0.852, 0.434), (0.902, 0.442), (0.896, 0.518), (0.832, 0.530)),
                ((0.832, 0.530), (0.582, 0.566), (0.340, 0.588), (0.196, 0.682)),
                ((0.196, 0.682), (0.142, 0.712), (0.122, 0.642), (0.155, 0.598)),
            ],
            steps_per_seg=36,
        )
    sdf_wing = sdf_closed_polygon(gx, gy, wing_pts)

    wing_u = ((gx - 0.15) * 0.72 + (gy - 0.65) * (-0.22)) / (0.72 * 0.72 + 0.22 * 0.22)
    wing_stops = [
        (0.00, "#2ECC8F"),  # SteaMux Signature Emerald
        (0.42, "#18C8B8"),  # Luminous Seafoam-Cyan
        (0.76, "#38BDF8"),  # ARMux Sky-Ice Cyan
        (1.00, "#BAE6FD"),  # Crystal Frost Wingtip
    ]

    canvas_s, s_cov = composite_sculpted_titanium(bg, sdf_s, gx, gy, rim_tint_hex="#2ECC8F", rim_tint_strength=0.16)
    out = composite_liquid_glass(
        canvas_s,
        sdf_wing,
        gx,
        gy,
        wing_u,
        wing_stops,
        underlying_metal_cov=s_cov,
        shadow_color_hex="#2ECC8F",
        shadow_opacity=0.42,
        refract_px_norm=0.018,
        glass_opacity=0.70,
    )
    return out


# ---------------------------------------------------------------------------
# Candidate 2: option-2-emerald-ribbon-s.png — "Interlocking Dual-Ribbon S"
# ---------------------------------------------------------------------------

def render_option_2_emerald_ribbon_s(size: int = 1024) -> np.ndarray:
    """Spatial Obsidian #05080E + point-symmetric interlocking Dual-Ribbon S (zero seam, crisp glass glide)."""
    gx, gy = make_grid(size)
    bg = render_spatial_obsidian_bg(
        gx,
        gy,
        top_hex="#0E1726",
        mid_hex="#060A12",
        bot_hex="#030509",
        glows=[
            (0.50, 0.54, 0.44, "#2ECC8F", 0.36),
            (0.50, 0.42, 0.38, "#38BDF8", 0.26),
        ],
    )

    # Exact 180-deg Point-Symmetric Interlocking Twin Ribbons!
    # Upper Ribbon (Sculpted 3D Titanium Silver):
    # Sweeps from upper-right terminal -> top apex -> left belly -> across waist -> tucked sleek tip (0.626, 0.514)
    upper_segs = [
        ((0.658, 0.266), (0.620, 0.202), (0.562, 0.186), (0.494, 0.186)),
        ((0.494, 0.186), (0.382, 0.186), (0.308, 0.248), (0.308, 0.342)),
        ((0.308, 0.342), (0.308, 0.444), (0.488, 0.476), (0.626, 0.514)),
    ]
    upper_pts = sample_cubic_chain(upper_segs, steps_per_seg=36)
    u_up = np.linspace(0.0, 1.0, len(upper_pts), dtype=np.float32)
    r_up = 0.0535 * (0.94 + 0.08 * np.clip(np.sin(np.pi * u_up), 0.0, 1.0)) * (1.0 - 0.30 * smoothstep(0.64, 1.0, u_up))
    sdf_upper, _ = sdf_variable_capsule_polyline(gx, gy, upper_pts, radii=r_up)

    # Lower Ribbon (Glowing #2ECC8F SteaMux Emerald -> #38BDF8 Cyan Liquid-Glass):
    # Exact 180-deg rotational twin (1 - x, 1 - y) of Upper Ribbon!
    # Starts at sleek tapered inner tip (0.366, 0.508) -> glides across lower-waist track refracting over Titanium edge
    # -> right belly (0.692, 0.658) -> bottom nadir (0.506, 0.814) -> lower-left terminal (0.342, 0.734)!
    lower_pts = 1.0 - upper_pts[::-1]
    r_lo = r_up[::-1]
    sdf_lower, u_lower_map = sdf_variable_capsule_polyline(gx, gy, lower_pts, radii=r_lo)

    glass_stops = [
        (0.00, "#7DD3FC"),  # Luminous Ice-Cyan inner waist tip
        (0.28, "#38BDF8"),  # Sky Cyan across waist refraction zone
        (0.62, "#2ECC8F"),  # Signature SteaMux Emerald around right belly
        (1.00, "#34D399"),  # Crisp Emerald-Mint terminal
    ]

    canvas_ti, ti_cov = composite_sculpted_titanium(
        bg, sdf_upper, gx, gy, rim_tint_hex="#38BDF8", rim_tint_strength=0.18
    )
    out = composite_liquid_glass(
        canvas_ti,
        sdf_lower,
        gx,
        gy,
        u_lower_map,
        glass_stops,
        underlying_metal_cov=ti_cov,
        shadow_color_hex="#2ECC8F",
        shadow_opacity=0.44,
        refract_px_norm=0.018,
        glass_opacity=0.72,
    )
    return out


# ---------------------------------------------------------------------------
# Candidate 3: option-3-deck-monogram-s.png — "Deck Monogram S (Negative-Space ▶)"
# ---------------------------------------------------------------------------

def render_option_3_deck_monogram_s(size: int = 1024) -> np.ndarray:
    """Minimalist Spatial Obsidian canvas + precision geometric S with flared handheld-deck waist & negative-space ▶."""
    gx, gy = make_grid(size)
    n = size
    px = 1.0 / n

    # Clean, full-bleed Spatial Obsidian #05080E canvas with focused #2ECC8F emerald core aura (zero boxy wire border!)
    bg = render_spatial_obsidian_bg(
        gx,
        gy,
        top_hex="#0D1524",
        mid_hex="#05080E",
        bot_hex="#020408",
        glows=[
            (0.50, 0.50, 0.42, "#2ECC8F", 0.40),
            (0.56, 0.36, 0.38, "#38BDF8", 0.20),
        ],
    )

    # Precision Geometric "S" whose central waist smoothly flares into an ergonomic handheld-deck hub at (0.50, 0.50),
    # framing a razor-crisp equilateral negative-space "▶" Play prism right at the heart!
    s_pts = sample_cubic_chain(
        [
            ((0.660, 0.258), (0.622, 0.198), (0.562, 0.182), (0.495, 0.182)),
            ((0.495, 0.182), (0.376, 0.182), (0.298, 0.246), (0.298, 0.336)),
            ((0.298, 0.336), (0.298, 0.444), (0.702, 0.556), (0.702, 0.664)),
            ((0.702, 0.664), (0.702, 0.754), (0.624, 0.818), (0.505, 0.818)),
            ((0.505, 0.818), (0.438, 0.818), (0.378, 0.802), (0.340, 0.742)),
        ],
        steps_per_seg=36,
    )
    u_s = np.linspace(0.0, 1.0, len(s_pts), dtype=np.float32)
    # Smooth ergonomic central flare at u=0.50 so the S spine forms a bold central Play/Deck medallion
    # while preserving wide-open upper & lower counters for instant 60px S legibility!
    center_flare = np.exp(-(((u_s - 0.50) / 0.155) ** 2))
    s_radii = 0.0545 + 0.0495 * center_flare
    sdf_s_outer, _ = sdf_variable_capsule_polyline(gx, gy, s_pts, radii=s_radii)

    # Exact Equilateral Rounded Negative-Space "▶" Play Cutout centered at (0.506, 0.500)!
    play_tri = np.array(
        [
            [0.462, 0.440],
            [0.566, 0.500],
            [0.462, 0.560],
        ],
        dtype=np.float32,
    )
    sdf_play = sdf_closed_polygon(gx, gy, play_tri) - 0.0110

    # Carve negative-space ▶ cleanly through the heart of the S!
    sdf_monogram = smax(sdf_s_outer, -sdf_play, k=0.005)

    # Luminous #2ECC8F Emerald aura glowing inside the negative-space ▶ cutout
    play_inside = smoothstep(-1.0 * px, 1.0 * px, -sdf_play)
    inner_glow = np.exp(-((np.maximum(-sdf_play, 0.0)) / 0.026) ** 2) * play_inside
    bg = np.clip(bg + hex_rgb("#2ECC8F") * (0.38 * inner_glow[..., None]), 0.0, 1.0)

    # Two-tone Anodized Titanium -> SteaMux Emerald finish across the sculpted S monogram:
    # Top half gleaming Titanium Silver-White, transitioning around the ▶ hub into rich #2ECC8F Emerald-Titanium!
    ti_grad = multi_stop_gradient(
        ((gx - 0.28) * 0.40 + (gy - 0.18) * 0.65) / 0.58,
        [
            (0.00, "#FFFFFF"),
            (0.42, "#E8EFF7"),
            (0.68, "#8CE2BE"),
            (1.00, "#2ECC8F"),
        ],
    )
    out, _ = composite_sculpted_titanium(
        bg,
        sdf_monogram,
        gx,
        gy,
        bevel_width=0.040,
        rim_tint_hex="#2ECC8F",
        rim_tint_strength=0.24,
        custom_base_rgb=ti_grad,
    )

    # Crisp glowing #2ECC8F -> #A7F3D0 precision inner chamfer highlight framing the negative-space ▶ Play prism!
    play_rim = np.exp(-((sdf_play - 1.6 * px) / (1.5 * px)) ** 2) * smoothstep(-2.0 * px, 0.5 * px, -sdf_monogram)
    out = np.clip(out + hex_rgb("#6EE7B7") * (0.62 * play_rim[..., None]), 0.0, 1.0)
    return out


# ---------------------------------------------------------------------------
# PNG Saving & iOS Squircle Comparison Board Builder
# ---------------------------------------------------------------------------

def float_to_pil_rgb(arr: np.ndarray) -> Image.Image:
    u8 = np.clip(arr * 255.0 + 0.5, 0.0, 255.0).astype(np.uint8)
    return Image.fromarray(u8, mode="RGB")


def make_ios_squircle_rgba(img_rgb: Image.Image, target_px: int) -> Image.Image:
    """4x-supersampled Apple continuous superellipse squircle mask + subtle specular bezel."""
    ss = max(target_px * 4, 256) if target_px < 256 else target_px
    resized = img_rgb.resize((ss, ss), Image.Resampling.LANCZOS)
    gx, gy = make_grid(ss)
    px = 1.0 / ss
    sdf_sq = sdf_superellipse(gx, gy, 0.5, 0.5, half_size=0.5, exp_n=4.6)

    alpha = smoothstep(-0.85 * px, 0.85 * px, -sdf_sq)
    rim = np.exp(-(((-sdf_sq) - 1.3 * px) / (1.2 * px)) ** 2) * (0.24 - 0.14 * (gx * 0.5 + gy * 0.5))

    arr = np.asarray(resized, dtype=np.float32) / 255.0
    rgb = np.clip(arr[..., :3] + np.maximum(rim, 0.0)[..., None], 0.0, 1.0)
    if ss != target_px:
        # Premultiplied-alpha LANCZOS downsample to eliminate edge dark fringes at small mipmap sizes
        premul = np.concatenate([rgb * alpha[..., None], alpha[..., None]], axis=-1)
        premul_pil = Image.fromarray(np.clip(premul * 255.0 + 0.5, 0, 255).astype(np.uint8), mode="RGBA")
        down = np.asarray(premul_pil.resize((target_px, target_px), Image.Resampling.LANCZOS), dtype=np.float32) / 255.0
        a_out = down[..., 3:4]
        rgb_out = np.where(a_out > 1e-4, np.clip(down[..., :3] / np.maximum(a_out, 1e-4), 0.0, 1.0), 0.0)
        rgba = np.concatenate([rgb_out, a_out], axis=-1)
    else:
        rgba = np.concatenate([rgb, alpha[..., None]], axis=-1)
    return Image.fromarray(np.clip(rgba * 255.0 + 0.5, 0, 255).astype(np.uint8), mode="RGBA")


def make_circle_rgba(img_rgb: Image.Image, target_px: int) -> Image.Image:
    """4x-supersampled circular mask + subtle specular bezel for Android ic_launcher_round.png."""
    ss = max(target_px * 4, 256) if target_px < 256 else target_px
    resized = img_rgb.resize((ss, ss), Image.Resampling.LANCZOS)
    gx, gy = make_grid(ss)
    px = 1.0 / ss
    sdf_circ = np.hypot(gx - 0.5, gy - 0.5) - 0.5

    alpha = smoothstep(-0.85 * px, 0.85 * px, -sdf_circ)
    rim = np.exp(-(((-sdf_circ) - 1.3 * px) / (1.2 * px)) ** 2) * (0.22 - 0.12 * (gx * 0.5 + gy * 0.5))

    arr = np.asarray(resized, dtype=np.float32) / 255.0
    rgb = np.clip(arr[..., :3] + np.maximum(rim, 0.0)[..., None], 0.0, 1.0)
    if ss != target_px:
        premul = np.concatenate([rgb * alpha[..., None], alpha[..., None]], axis=-1)
        premul_pil = Image.fromarray(np.clip(premul * 255.0 + 0.5, 0, 255).astype(np.uint8), mode="RGBA")
        down = np.asarray(premul_pil.resize((target_px, target_px), Image.Resampling.LANCZOS), dtype=np.float32) / 255.0
        a_out = down[..., 3:4]
        rgb_out = np.where(a_out > 1e-4, np.clip(down[..., :3] / np.maximum(a_out, 1e-4), 0.0, 1.0), 0.0)
        rgba = np.concatenate([rgb_out, a_out], axis=-1)
    else:
        rgba = np.concatenate([rgb, alpha[..., None]], axis=-1)
    return Image.fromarray(np.clip(rgba * 255.0 + 0.5, 0, 255).astype(np.uint8), mode="RGBA")


def paste_with_shadow(base: Image.Image, icon_rgba: Image.Image, x: int, y: int, blur: int = 24, dy: int = 14) -> None:
    alpha = icon_rgba.split()[3]
    pad = blur * 2 + 12
    sh_alpha = Image.new("L", (icon_rgba.width + pad * 2, icon_rgba.height + pad * 2), 0)
    sh_alpha.paste(alpha, (pad, pad))
    sh_alpha = sh_alpha.filter(ImageFilter.GaussianBlur(radius=blur))
    sh_arr = (np.asarray(sh_alpha, dtype=np.float32) * 0.72).astype(np.uint8)
    black = Image.new("RGBA", sh_alpha.size, (0, 2, 6, 255))
    black.putalpha(Image.fromarray(sh_arr, mode="L"))
    base.alpha_composite(black, (x - pad, y - pad + dy))
    base.alpha_composite(icon_rgba, (x, y))


def load_cjk_font(bold: bool, size: int) -> ImageFont.FreeTypeFont:
    path = (
        "/usr/share/fonts/opentype/noto/NotoSansCJK-Bold.ttc"
        if bold
        else "/usr/share/fonts/opentype/noto/NotoSansCJK-Regular.ttc"
    )
    return ImageFont.truetype(path, size=size, index=2)


def draw_centered_text(
    draw: ImageDraw.ImageDraw,
    cx: float,
    y: float,
    text: str,
    font: ImageFont.FreeTypeFont,
    fill: tuple[int, ...],
) -> None:
    bbox = draw.textbbox((0, 0), text, font=font)
    w = bbox[2] - bbox[0]
    draw.text((cx - w / 2.0, y), text, font=font, fill=fill)


def build_comparison_board(
    armux_img: Image.Image,
    opt1_img: Image.Image,
    opt2_img: Image.Image,
    opt3_img: Image.Image,
    out_path: pathlib.Path,
) -> None:
    W, H = 2440, 1180
    coords_x = np.linspace(0.0, 1.0, W, dtype=np.float32)
    coords_y = np.linspace(0.0, 1.0, H, dtype=np.float32)
    gx, gy = np.meshgrid(coords_x, coords_y, indexing="xy")
    r2 = ((gx - 0.5) / 0.75) ** 2 + ((gy - 0.25) / 0.85) ** 2
    bg_rgb = hex_rgb("#0B1322") * np.exp(-1.4 * r2)[..., None] + hex_rgb("#05080E") * (1.0 - np.exp(-1.4 * r2)[..., None])
    board = Image.fromarray(np.clip(bg_rgb * 255.0 + 0.5, 0, 255).astype(np.uint8), mode="RGB").convert("RGBA")

    overlay = Image.new("RGBA", (W, H), (0, 0, 0, 0))
    odraw = ImageDraw.Draw(overlay)

    f_h1 = load_cjk_font(True, 38)
    f_sub = load_cjk_font(False, 22)
    f_badge = load_cjk_font(True, 18)
    f_title = load_cjk_font(True, 27)
    f_desc = load_cjk_font(False, 20)
    f_desc2 = load_cjk_font(False, 18)
    f_dock = load_cjk_font(False, 15)

    draw_centered_text(
        odraw, W / 2, 42, "SteaMux  ·  iOS App Icon 候选方案对比（与 ARMux 桌面同框预览）", f_h1, (244, 248, 254, 255)
    )
    draw_centered_text(
        odraw,
        W / 2,
        96,
        "Spatial Obsidian 深空黑曜石底色  ·  3D 阳极钛银雕塑字母  ·  #2ECC8F 翡翠绿 / #38BDF8 冰青液态玻璃折射",
        f_sub,
        (148, 168, 194, 255),
    )

    card_w, card_h = 536, 940
    gap = 36
    left_margin = (W - (4 * card_w + 3 * gap)) // 2
    card_y = 166

    items = [
        {
            "badge": "REFERENCE  ·  现有家族基准",
            "badge_bg": (30, 44, 68, 210),
            "badge_fg": (148, 197, 255, 255),
            "card_border": (56, 189, 248, 48),
            "img": armux_img,
            "is_ref": True,
            "title": "ARMux (Reference A)",
            "line1": "现有旗舰基准 · 3D 钛银雕塑 A",
            "line2": "冰青-蓝宝石液态玻璃翼前后穿插折射",
        },
        {
            "badge": "OPTION 1  ·  家族 1:1 孪生款",
            "badge_bg": (16, 62, 56, 230),
            "badge_fg": (94, 234, 182, 255),
            "card_border": (46, 204, 143, 88),
            "img": opt1_img,
            "is_ref": False,
            "title": "Option 1 · ARMux Twin S",
            "line1": "与 ARMux 1:1 配对 · 3D 雕塑钛银 S",
            "line2": "翡翠冰青液态玻璃翼横贯腰线光学折射",
        },
        {
            "badge": "OPTION 2  ·  双丝带交织款",
            "badge_bg": (16, 56, 68, 230),
            "badge_fg": (103, 232, 249, 255),
            "card_border": (56, 189, 248, 76),
            "img": opt2_img,
            "is_ref": False,
            "title": "Option 2 · Emerald Ribbon S",
            "line1": "钛银上弧 + #2ECC8F 翡翠冰青玻璃下弧",
            "line2": "中心对称双丝带光学折射交叠极简雕塑",
        },
        {
            "badge": "OPTION 3  ·  掌机负空间款",
            "badge_bg": (22, 48, 62, 230),
            "badge_fg": (167, 243, 208, 255),
            "card_border": (148, 163, 184, 72),
            "img": opt3_img,
            "is_ref": False,
            "title": "Option 3 · Deck Monogram S",
            "line1": "极简黑曜石底座 + 钛银渐变翡翠几何 S",
            "line2": "腰心负空间镂空 ▶ 播放棱镜 · 硬核掌机印记",
        },
    ]

    sep_x = left_margin + card_w + gap // 2
    odraw.line([(sep_x, card_y + 24), (sep_x, card_y + card_h - 24)], fill=(148, 163, 184, 42), width=2)

    armux_mini = make_ios_squircle_rgba(armux_img, 76)

    for idx, item in enumerate(items):
        cx0 = left_margin + idx * (card_w + gap)
        cx_mid = cx0 + card_w / 2.0
        card_fill = (10, 16, 27, 155) if item["is_ref"] else (12, 19, 32, 190)
        odraw.rounded_rectangle(
            [cx0, card_y, cx0 + card_w, card_y + card_h],
            radius=34,
            fill=card_fill,
            outline=item["card_border"],
            width=2,
        )
        bb = odraw.textbbox((0, 0), item["badge"], font=f_badge)
        bw = (bb[2] - bb[0]) + 36
        bh = 36
        bx = int(cx_mid - bw / 2)
        by = card_y + 28
        odraw.rounded_rectangle([bx, by, bx + bw, by + bh], radius=18, fill=item["badge_bg"])
        draw_centered_text(odraw, cx_mid, by + 6, item["badge"], f_badge, item["badge_fg"])

    board = Image.alpha_composite(board, overlay)

    hero_sz = 416
    mini_sz = 76
    dock_layer = Image.new("RGBA", (W, H), (0, 0, 0, 0))
    ddraw = ImageDraw.Draw(dock_layer)

    for idx, item in enumerate(items):
        cx0 = left_margin + idx * (card_w + gap)
        cx_mid = cx0 + card_w / 2.0
        hero_sq = make_ios_squircle_rgba(item["img"], hero_sz)
        hx = int(cx_mid - hero_sz / 2)
        hy = card_y + 94
        paste_with_shadow(board, hero_sq, hx, hy, blur=26, dy=16)

        dock_w, dock_h = 264, 126
        dx0 = int(cx_mid - dock_w / 2)
        dy0 = card_y + 548
        ddraw.rounded_rectangle(
            [dx0, dy0, dx0 + dock_w, dy0 + dock_h],
            radius=28,
            fill=(19, 28, 44, 180),
            outline=(255, 255, 255, 28),
            width=1,
        )

    board = Image.alpha_composite(board, dock_layer)

    text_layer = Image.new("RGBA", (W, H), (0, 0, 0, 0))
    tdraw = ImageDraw.Draw(text_layer)

    for idx, item in enumerate(items):
        cx0 = left_margin + idx * (card_w + gap)
        cx_mid = cx0 + card_w / 2.0
        dy0 = card_y + 548

        if item["is_ref"]:
            paste_with_shadow(board, armux_mini, int(cx_mid - mini_sz / 2), dy0 + 14, blur=8, dy=4)
            draw_centered_text(tdraw, cx_mid, dy0 + 96, "ARMux  (60pt 桌面实寸)", f_dock, (176, 192, 214, 235))
        else:
            cand_mini = make_ios_squircle_rgba(item["img"], mini_sz)
            left_ix = int(cx_mid - mini_sz - 16)
            right_ix = int(cx_mid + 16)
            paste_with_shadow(board, armux_mini, left_ix, dy0 + 14, blur=8, dy=4)
            paste_with_shadow(board, cand_mini, right_ix, dy0 + 14, blur=8, dy=4)
            draw_centered_text(tdraw, left_ix + mini_sz / 2, dy0 + 96, "ARMux", f_dock, (164, 180, 204, 225))
            draw_centered_text(tdraw, right_ix + mini_sz / 2, dy0 + 96, "SteaMux", f_dock, (236, 246, 255, 245))

        draw_centered_text(tdraw, cx_mid, card_y + 706, item["title"], f_title, (246, 250, 255, 255))
        draw_centered_text(tdraw, cx_mid, card_y + 754, item["line1"], f_desc, (203, 218, 236, 255))
        draw_centered_text(tdraw, cx_mid, card_y + 788, item["line2"], f_desc2, (138, 158, 186, 255))

        swatches = (
            [("#0B101C", "Obsidian"), ("#E2E8F0", "Titanium"), ("#38BDF8", "Sky Ice"), ("#6366F1", "Sapphire")]
            if item["is_ref"]
            else [("#05080E", "Obsidian"), ("#F1F5F9", "Titanium"), ("#2ECC8F", "Emerald"), ("#38BDF8", "Cyan Ice")]
        )
        chip_y = card_y + 852
        total_sw_w = 4 * 96 + 3 * 10
        sx_start = cx_mid - total_sw_w / 2
        for s_idx, (s_hex, s_lbl) in enumerate(swatches):
            sx = int(sx_start + s_idx * 106)
            tdraw.rounded_rectangle(
                [sx, chip_y, sx + 96, chip_y + 34], radius=10, fill=(8, 13, 22, 210), outline=(255, 255, 255, 26), width=1
            )
            rgb_u8 = tuple(int(v * 255) for v in hex_rgb(s_hex)) + (255,)
            tdraw.ellipse([sx + 9, chip_y + 9, sx + 25, chip_y + 25], fill=rgb_u8, outline=(255, 255, 255, 60), width=1)
            tdraw.text((sx + 31, chip_y + 7), s_lbl, font=f_dock, fill=(168, 184, 206, 235))

    board = Image.alpha_composite(board, text_layer)
    board.convert("RGB").save(out_path, format="PNG", optimize=True)


def export_android_mipmaps(master_rgb: Image.Image, res_dir: pathlib.Path) -> list[pathlib.Path]:
    mipmaps = {
        "mipmap-mdpi": 48,
        "mipmap-hdpi": 72,
        "mipmap-xhdpi": 96,
        "mipmap-xxhdpi": 144,
        "mipmap-xxxhdpi": 192,
    }
    written: list[pathlib.Path] = []
    for folder, px in mipmaps.items():
        d = res_dir / folder
        d.mkdir(parents=True, exist_ok=True)
        sq = make_ios_squircle_rgba(master_rgb, px)
        rd = make_circle_rgba(master_rgb, px)
        p_sq = d / "ic_launcher.png"
        p_rd = d / "ic_launcher_round.png"
        sq.save(p_sq, format="PNG")
        rd.save(p_rd, format="PNG")
        written.extend([p_sq, p_rd])
    return written


def build_option_1_refinement_board(
    armux_img: Image.Image,
    before_img: Image.Image,
    after_img: Image.Image,
    out_path: pathlib.Path,
) -> None:
    """Render Before vs After + Lower-Left Gap Zoom Loupe + 60pt iOS Dock & Android Mipmap Proof Board."""
    W, H = 2160, 1140
    coords_x = np.linspace(0.0, 1.0, W, dtype=np.float32)
    coords_y = np.linspace(0.0, 1.0, H, dtype=np.float32)
    gx, gy = np.meshgrid(coords_x, coords_y, indexing="xy")
    r2 = ((gx - 0.5) / 0.78) ** 2 + ((gy - 0.28) / 0.85) ** 2
    bg_rgb = hex_rgb("#0B1322") * np.exp(-1.4 * r2)[..., None] + hex_rgb("#05080E") * (1.0 - np.exp(-1.4 * r2)[..., None])
    board = Image.fromarray(np.clip(bg_rgb * 255.0 + 0.5, 0, 255).astype(np.uint8), mode="RGB").convert("RGBA")

    overlay = Image.new("RGBA", (W, H), (0, 0, 0, 0))
    odraw = ImageDraw.Draw(overlay)

    f_h1 = load_cjk_font(True, 36)
    f_sub = load_cjk_font(False, 21)
    f_badge = load_cjk_font(True, 18)
    f_title = load_cjk_font(True, 26)
    f_desc = load_cjk_font(False, 19)
    f_dock = load_cjk_font(False, 15)

    draw_centered_text(
        odraw,
        W / 2,
        38,
        "SteaMux  ·  Option 1 (ARMux Twin S) 左下缘微调定稿验收板",
        f_h1,
        (244, 248, 254, 255),
    )
    draw_centered_text(
        odraw,
        W / 2,
        90,
        "玻璃翼左半段下缘上收 ~1pt（1024px 画布实测上提 16~17.7px，x=0.50 中心 G1 平滑归零） · 上缘与左右翼尖 0px 不变",
        f_sub,
        (148, 168, 194, 255),
    )

    # 3 Columns: Col 0 = Before (V1), Col 1 = Final Refined (Production), Col 2 = 3x Zoom Loupe + 60pt & Android Proof
    card_w, card_h = 640, 920
    gap = 44
    left_margin = (W - (3 * card_w + 2 * gap)) // 2
    card_y = 156

    col_specs = [
        ("BEFORE  ·  微调前（左下间距 ~3pt）", (34, 46, 68, 215), (176, 196, 222, 255), (148, 163, 184, 52)),
        ("FINAL REFINED  ·  定稿实装（左下暗缝 +1pt）", (16, 66, 56, 235), (94, 234, 182, 255), (46, 204, 143, 110)),
        ("OPTICAL PROOF  ·  左下局部放大 & 60pt 实寸", (18, 52, 68, 225), (125, 211, 252, 255), (56, 189, 248, 76)),
    ]
    for idx, (b_txt, b_bg, b_fg, border_col) in enumerate(col_specs):
        cx0 = left_margin + idx * (card_w + gap)
        cx_mid = cx0 + card_w / 2.0
        odraw.rounded_rectangle(
            [cx0, card_y, cx0 + card_w, card_y + card_h],
            radius=34,
            fill=(12, 19, 32, 192),
            outline=border_col,
            width=2,
        )
        bb = odraw.textbbox((0, 0), b_txt, font=f_badge)
        bw = (bb[2] - bb[0]) + 36
        bx = int(cx_mid - bw / 2)
        by = card_y + 26
        odraw.rounded_rectangle([bx, by, bx + bw, by + 36], radius=18, fill=b_bg)
        draw_centered_text(odraw, cx_mid, by + 6, b_txt, f_badge, b_fg)

    board = Image.alpha_composite(board, overlay)

    hero_sz = 448
    mini_sz = 76
    armux_mini = make_ios_squircle_rgba(armux_img, mini_sz)

    # Paste Before & After Hero Squircles in Col 0 and Col 1
    for idx, (img_src, title, l1, l2) in enumerate(
        [
            (
                before_img,
                "Before · V1 初版",
                "左翼肚偏厚，离 S 左下端头约 48px (~2.8pt)",
                "缩至 60pt 桌面尺寸时左下暗缝略紧",
            ),
            (
                after_img,
                "Final · 微调定稿版 (已写入双端)",
                "左半下缘平滑上收 ~17px，暗缝扩至 ~65px (~3.8pt)",
                "上缘与翼尖不动，60pt 下 S 下弧呼吸感清晰",
            ),
        ]
    ):
        cx0 = left_margin + idx * (card_w + gap)
        cx_mid = cx0 + card_w / 2.0
        sq = make_ios_squircle_rgba(img_src, hero_sz)
        paste_with_shadow(board, sq, int(cx_mid - hero_sz / 2), card_y + 88, blur=26, dy=16)

        # Mini 60pt Dock Pair below each
        dock_layer = Image.new("RGBA", (W, H), (0, 0, 0, 0))
        ddraw = ImageDraw.Draw(dock_layer)
        dock_w, dock_h = 280, 128
        dx0 = int(cx_mid - dock_w / 2)
        dy0 = card_y + 568
        ddraw.rounded_rectangle(
            [dx0, dy0, dx0 + dock_w, dy0 + dock_h],
            radius=28,
            fill=(19, 28, 44, 185),
            outline=(255, 255, 255, 30),
            width=1,
        )
        board = Image.alpha_composite(board, dock_layer)

        cand_mini = make_ios_squircle_rgba(img_src, mini_sz)
        left_ix = int(cx_mid - mini_sz - 18)
        right_ix = int(cx_mid + 18)
        paste_with_shadow(board, armux_mini, left_ix, dy0 + 14, blur=8, dy=4)
        paste_with_shadow(board, cand_mini, right_ix, dy0 + 14, blur=8, dy=4)

        tl = Image.new("RGBA", (W, H), (0, 0, 0, 0))
        td = ImageDraw.Draw(tl)
        draw_centered_text(td, left_ix + mini_sz / 2, dy0 + 96, "ARMux", f_dock, (164, 180, 204, 225))
        draw_centered_text(td, right_ix + mini_sz / 2, dy0 + 96, "SteaMux", f_dock, (236, 246, 255, 245))
        draw_centered_text(td, cx_mid, card_y + 730, title, f_title, (246, 250, 255, 255))
        draw_centered_text(td, cx_mid, card_y + 778, l1, f_desc, (203, 218, 236, 255))
        draw_centered_text(td, cx_mid, card_y + 812, l2, f_desc, (138, 158, 186, 255))
        board = Image.alpha_composite(board, tl)

    # Col 2: Zoomed Lower-Left Crop Comparison (Before vs After) + Android Round/Squircle Mipmap Strip
    c2_x0 = left_margin + 2 * (card_w + gap)
    c2_mid = c2_x0 + card_w / 2.0
    crop_box = (110, 480, 540, 830)  # Lower-left wing + S lower-left terminal region on 1024x1024
    loupe_w, loupe_h = 268, 218

    loupe_layer = Image.new("RGBA", (W, H), (0, 0, 0, 0))
    ldraw = ImageDraw.Draw(loupe_layer)

    for l_idx, (src_im, lbl, border_c) in enumerate(
        [
            (before_img, "微调前局部 (约 3pt)", (148, 163, 184, 110)),
            (after_img, "定稿后局部 (+1pt 暗缝)", (46, 204, 143, 190)),
        ]
    ):
        lx = int(c2_mid - loupe_w - 14) if l_idx == 0 else int(c2_mid + 14)
        ly = card_y + 102
        cropped = src_im.crop(crop_box).resize((loupe_w, loupe_h), Image.Resampling.LANCZOS).convert("RGBA")
        # Rounded mask for loupe
        mask = Image.new("L", (loupe_w, loupe_h), 0)
        ImageDraw.Draw(mask).rounded_rectangle([0, 0, loupe_w - 1, loupe_h - 1], radius=22, fill=255)
        board.paste(cropped, (lx, ly), mask)
        ldraw.rounded_rectangle([lx, ly, lx + loupe_w, ly + loupe_h], radius=22, outline=border_c, width=2)
        draw_centered_text(ldraw, lx + loupe_w / 2, ly + loupe_h + 12, lbl, f_dock, (214, 228, 246, 245))

    # Real-size multi-platform icon strip in Col 2 lower half (iOS 60pt + Android xxxhdpi/xhdpi/hdpi/mdpi)
    strip_y = card_y + 404
    ldraw.rounded_rectangle(
        [c2_x0 + 36, strip_y, c2_x0 + card_w - 36, strip_y + 292],
        radius=26,
        fill=(16, 24, 38, 195),
        outline=(255, 255, 255, 28),
        width=1,
    )
    draw_centered_text(ldraw, c2_mid, strip_y + 18, "双端多尺寸实寸直出核验 (iOS Squircle + Android Round)", f_dock, (182, 202, 228, 240))
    board = Image.alpha_composite(board, loupe_layer)

    # Row of Android Circle + Squircle previews
    preview_specs = [
        ("96px xhdpi", 96, True),
        ("96px Round", 96, False),
        ("72px hdpi", 72, False),
        ("48px mdpi", 48, False),
    ]
    px_cursor = c2_x0 + 68
    lbl_layer = Image.new("RGBA", (W, H), (0, 0, 0, 0))
    lbldraw = ImageDraw.Draw(lbl_layer)
    for p_lbl, p_sz, is_sq in preview_specs:
        ic = make_ios_squircle_rgba(after_img, p_sz) if is_sq else make_circle_rgba(after_img, p_sz)
        iy = strip_y + 68 + (96 - p_sz) // 2
        paste_with_shadow(board, ic, px_cursor, iy, blur=8, dy=4)
        draw_centered_text(lbldraw, px_cursor + p_sz / 2, strip_y + 184, p_lbl, f_dock, (168, 186, 210, 230))
        px_cursor += p_sz + 44

    draw_centered_text(
        lbldraw,
        c2_mid,
        strip_y + 238,
        "1024px RGB (color_type=2) + 5 档 Android Mipmap 已全量同步",
        f_dock,
        (94, 234, 182, 240),
    )
    draw_centered_text(lbldraw, c2_mid, card_y + 730, "Multi-Platform Sync Ready", f_title, (246, 250, 255, 255))
    draw_centered_text(lbldraw, c2_mid, card_y + 778, "assets/icon.png & icon-1024-rgb.png (无透明通道 RGB)", f_desc, (203, 218, 236, 255))
    draw_centered_text(lbldraw, c2_mid, card_y + 812, "android/app/src/main/res/mipmap-* (Squircle + Round RGBA)", f_desc, (138, 158, 186, 255))

    board = Image.alpha_composite(board, lbl_layer)
    board.convert("RGB").save(out_path, format="PNG", optimize=True)


def main() -> None:
    ap = argparse.ArgumentParser(description=__doc__)
    ap.add_argument(
        "--out-dir",
        type=pathlib.Path,
        default=pathlib.Path("/home/zhangjiaen.cpfo/project/steamux/dist/icon-candidates"),
        help="Output directory for candidate PNGs and comparison board",
    )
    ap.add_argument("--size", type=int, default=1024, help="Output icon resolution (default 1024)")
    ap.add_argument(
        "--deploy",
        action="store_true",
        help="Write finalized Option 1 (Refined) to assets/icon.png, assets/icon-1024-rgb.png, Android mipmaps, and option-1-final-refined.png",
    )
    args = ap.parse_args()

    out_dir: pathlib.Path = args.out_dir
    out_dir.mkdir(parents=True, exist_ok=True)
    repo_root = pathlib.Path("/home/zhangjiaen.cpfo/project/steamux")

    t0 = time.perf_counter()

    if args.deploy:
        print(f"Rendering finalized Option 1 (Refined) + Before/After proof at {args.size}x{args.size}...")
        armux_pil = float_to_pil_rgb(render_reference_armux_a(args.size))
        before_pil = float_to_pil_rgb(render_option_1_armux_twin_s(args.size, refined=False))
        final_pil = float_to_pil_rgb(render_option_1_armux_twin_s(args.size, refined=True))

        # 1. Save 1024x1024 8-bit RGB (color_type=2, zero alpha) to assets/icon.png & byte-identical icon-1024-rgb.png
        icon_main = repo_root / "assets" / "icon.png"
        icon_rgb = repo_root / "assets" / "icon-1024-rgb.png"
        icon_main.parent.mkdir(parents=True, exist_ok=True)
        final_pil.convert("RGB").save(icon_main, format="PNG", optimize=True)
        icon_rgb.write_bytes(icon_main.read_bytes())

        # Also keep candidate 1 updated with finalized master
        p1_cand = out_dir / "option-1-armux-twin-s.png"
        p1_cand.write_bytes(icon_main.read_bytes())

        # 2. Export all 5 Android launcher mipmap densities (Squircle + Circle RGBA)
        android_res = repo_root / "android" / "app" / "src" / "main" / "res"
        mip_files = export_android_mipmaps(final_pil, android_res)

        # 3. Render Before vs After + 60pt Dock proof board
        proof_board = out_dir / "option-1-final-refined.png"
        build_option_1_refinement_board(armux_pil, before_pil, final_pil, proof_board)

        dt = time.perf_counter() - t0
        print(f"Deployed finalized Option 1 in {dt:.2f}s:")
        print(f"  - {icon_main} ({icon_main.stat().st_size:,} bytes)")
        print(f"  - {icon_rgb} ({icon_rgb.stat().st_size:,} bytes, byte-identical={icon_main.read_bytes() == icon_rgb.read_bytes()})")
        print(f"  - {proof_board} ({proof_board.stat().st_size:,} bytes)")
        print(f"  - {len(mip_files)} Android mipmap PNGs in {android_res}")
        return

    print(f"Rendering icons at {args.size}x{args.size}...")

    armux_arr = render_reference_armux_a(args.size)
    opt1_arr = render_option_1_armux_twin_s(args.size, refined=True)
    opt2_arr = render_option_2_emerald_ribbon_s(args.size)
    opt3_arr = render_option_3_deck_monogram_s(args.size)

    armux_pil = float_to_pil_rgb(armux_arr)
    opt1_pil = float_to_pil_rgb(opt1_arr)
    opt2_pil = float_to_pil_rgb(opt2_arr)
    opt3_pil = float_to_pil_rgb(opt3_arr)

    p1 = out_dir / "option-1-armux-twin-s.png"
    p2 = out_dir / "option-2-emerald-ribbon-s.png"
    p3 = out_dir / "option-3-deck-monogram-s.png"
    p_board = out_dir / "comparison-board.png"

    opt1_pil.save(p1, format="PNG")
    opt2_pil.save(p2, format="PNG")
    opt3_pil.save(p3, format="PNG")
    build_comparison_board(armux_pil, opt1_pil, opt2_pil, opt3_pil, p_board)

    dt = time.perf_counter() - t0
    print(f"Done in {dt:.2f}s:")
    for p in (p1, p2, p3, p_board):
        print(f"  - {p} ({p.stat().st_size:,} bytes)")


if __name__ == "__main__":
    main()
