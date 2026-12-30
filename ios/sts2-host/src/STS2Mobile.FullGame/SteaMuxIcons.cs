using System;
using System.Collections.Generic;
using Godot;

namespace STS2Mobile.FullGame;

public enum SteaMuxIconKind
{
    BrandS,
    LayoutPoster,
    LayoutBannerGrid,
    ShelfTab,
    UserTab,
    UserCircle,
    Back,
    ChevronRight,
    ChevronDown,
    Play,
    Pause,
    Download,
    ModPuzzle,
    ImportBox,
    UpdateSync,
    Cloud,
    CloudUpload,
    CloudDownload,
    ClockHistory,
    ExportShare,
    ZipArchive,
    Folder,
    StorageDrive,
    Search,
    ExternalLink,
    WorkshopCube,
    Compass,
    Layers,
    ChartBar,
    Check,
    Plus,
    Close,
    Shield,
    ShieldCheck,
    Cellular,
    Info,
    StoreBag,
    SwitchUser,
    Phone,
    Trash,
}

/// <summary>
/// Cached anti-aliased SDF vector icons &amp; smooth UI gradients rendered once into ImageTexture and reused
/// across every Rebuild() with zero per-frame _Draw() overhead and pure managed arrays.
/// </summary>
public static class SteaMuxIcons
{
    private static readonly Dictionary<(SteaMuxIconKind Kind, int Px, uint Rgba), Texture2D> Cache = new();
    private static Texture2D? _heroFade;
    private static Texture2D? _subpageFade;
    private static Texture2D? _emeraldButtonGradient;
    private static readonly Dictionary<uint, Texture2D> PosterPlaceholders = new();

    public static Texture2D Get(SteaMuxIconKind kind, Color tint, int px)
    {
        px = Math.Clamp(px, 16, 128);
        uint rgba = tint.ToRgba32();
        var key = (kind, px, rgba);
        if (Cache.TryGetValue(key, out var tex)) return tex;

        var img = RasterizeIcon(kind, tint, px);
        tex = ImageTexture.CreateFromImage(img);
        Cache[key] = tex;
        return tex;
    }

    /// <summary>Smooth vertical gradient for Game Detail hero banner (transparent top -> #05080E bottom).</summary>
    public static Texture2D GetHeroFadeTexture()
    {
        if (_heroFade != null) return _heroFade;
        const int h = 256;
        var img = Image.CreateEmpty(4, h, false, Image.Format.Rgba8);
        Color bottom = new("05080e");
        for (int y = 0; y < h; y++)
        {
            float t = y / (float)(h - 1);
            float alpha;
            if (t < 0.22f)
            {
                // Subtle top scrim so floating < 游戏库 pill and status bar are always legible
                alpha = Lerp(0.28f, 0.08f, t / 0.22f);
            }
            else
            {
                float u = (t - 0.22f) / 0.78f;
                alpha = Lerp(0.08f, 1.0f, u * u * (3f - 2f * u));
            }
            Color row = new(bottom.R, bottom.G, bottom.B, Math.Clamp(alpha, 0f, 1f));
            for (int x = 0; x < 4; x++) img.SetPixel(x, y, row);
        }
        _heroFade = ImageTexture.CreateFromImage(img);
        return _heroFade;
    }

    /// <summary>Smooth vertical gradient for Subpage faded hero header strip (06 / 09 / 10).</summary>
    public static Texture2D GetSubpageFadeTexture()
    {
        if (_subpageFade != null) return _subpageFade;
        const int h = 192;
        var img = Image.CreateEmpty(4, h, false, Image.Format.Rgba8);
        Color bottom = new("05080e");
        for (int y = 0; y < h; y++)
        {
            float t = y / (float)(h - 1);
            float alpha = Lerp(0.42f, 1.0f, MathF.Pow(t, 1.15f));
            Color row = new(bottom.R, bottom.G, bottom.B, Math.Clamp(alpha, 0f, 1f));
            for (int x = 0; x < 4; x++) img.SetPixel(x, y, row);
        }
        _subpageFade = ImageTexture.CreateFromImage(img);
        return _subpageFade;
    }

    /// <summary>Vibrant emerald vertical/diagonal button gradient (#37DF9D top-left -> #22BA80 bottom-right).</summary>
    public static Texture2D GetEmeraldButtonGradientTexture()
    {
        if (_emeraldButtonGradient != null) return _emeraldButtonGradient;
        const int w = 64, h = 64;
        var img = Image.CreateEmpty(w, h, false, Image.Format.Rgba8);
        Color top = new("36de9c");
        Color mid = new("2ecc8f");
        Color bot = new("20b57b");
        for (int y = 0; y < h; y++)
        {
            float ty = y / (float)(h - 1);
            for (int x = 0; x < w; x++)
            {
                float tx = x / (float)(w - 1);
                float t = Math.Clamp(ty * 0.72f + tx * 0.28f, 0f, 1f);
                Color c = t < 0.5f ? top.Lerp(mid, t * 2f) : mid.Lerp(bot, (t - 0.5f) * 2f);
                img.SetPixel(x, y, c);
            }
        }
        _emeraldButtonGradient = ImageTexture.CreateFromImage(img);
        return _emeraldButtonGradient;
    }

    /// <summary>Sleek dark obsidian diagonal gradient placeholder while Steam artwork is fetching or offline.</summary>
    public static Texture2D GetPosterPlaceholderTexture(uint appId, Color accent)
    {
        if (PosterPlaceholders.TryGetValue(appId, out var existing)) return existing;
        const int w = 64, h = 96;
        var img = Image.CreateEmpty(w, h, false, Image.Format.Rgba8);
        Color top = new Color("0f1b2b").Lerp(accent, 0.18f);
        Color mid = new Color("0a1320");
        Color bot = new Color("070c14");
        for (int y = 0; y < h; y++)
        {
            float ty = y / (float)(h - 1);
            for (int x = 0; x < w; x++)
            {
                float tx = x / (float)(w - 1);
                float d = Math.Clamp(ty * 0.78f + tx * 0.22f, 0f, 1f);
                Color c = d < 0.5f ? top.Lerp(mid, d * 2f) : mid.Lerp(bot, (d - 0.5f) * 2f);
                img.SetPixel(x, y, c);
            }
        }
        var created = ImageTexture.CreateFromImage(img);
        PosterPlaceholders[appId] = created;
        return created;
    }

    private static float Lerp(float a, float b, float t) => a + (b - a) * Math.Clamp(t, 0f, 1f);

    private static Image RasterizeIcon(SteaMuxIconKind kind, Color tint, int px)
    {
        float[,] alpha = new float[px, px];
        float s = px;
        float stroke = MathF.Max(2.2f, s * 0.078f);
        float halfW = stroke * 0.5f;

        void Blend(int x, int y, float cov)
        {
            if ((uint)x >= (uint)px || (uint)y >= (uint)px || cov <= 0f) return;
            if (cov > alpha[x, y]) alpha[x, y] = MathF.Min(1f, cov);
        }

        void Seg(float nx0, float ny0, float nx1, float ny1, float widthScale = 1f)
        {
            float x0 = nx0 * s, y0 = ny0 * s, x1 = nx1 * s, y1 = ny1 * s;
            float r = halfW * widthScale;
            int minX = Math.Max(0, (int)MathF.Floor(MathF.Min(x0, x1) - r - 1.5f));
            int maxX = Math.Min(px - 1, (int)MathF.Ceiling(MathF.Max(x0, x1) + r + 1.5f));
            int minY = Math.Max(0, (int)MathF.Floor(MathF.Min(y0, y1) - r - 1.5f));
            int maxY = Math.Min(px - 1, (int)MathF.Ceiling(MathF.Max(y0, y1) + r + 1.5f));
            float dx = x1 - x0, dy = y1 - y0;
            float lenSq = dx * dx + dy * dy;
            for (int y = minY; y <= maxY; y++)
            {
                float py = y + 0.5f;
                for (int x = minX; x <= maxX; x++)
                {
                    float pxC = x + 0.5f;
                    float t = lenSq > 1e-5f ? Math.Clamp(((pxC - x0) * dx + (py - y0) * dy) / lenSq, 0f, 1f) : 0f;
                    float projX = x0 + t * dx, projY = y0 + t * dy;
                    float dist = MathF.Sqrt((pxC - projX) * (pxC - projX) + (py - projY) * (py - projY));
                    float cov = Math.Clamp(r + 0.65f - dist, 0f, 1f);
                    Blend(x, y, cov);
                }
            }
        }

        void Poly((float X, float Y)[] pts, float widthScale = 1f)
        {
            for (int i = 0; i + 1 < pts.Length; i++)
                Seg(pts[i].X, pts[i].Y, pts[i + 1].X, pts[i + 1].Y, widthScale);
        }

        void Arc(float cxN, float cyN, float radN, float startDeg, float endDeg, int steps = 24, float widthScale = 1f)
        {
            float start = startDeg * MathF.PI / 180f;
            float end = endDeg * MathF.PI / 180f;
            for (int i = 0; i < steps; i++)
            {
                float a0 = start + (end - start) * (i / (float)steps);
                float a1 = start + (end - start) * ((i + 1) / (float)steps);
                Seg(cxN + MathF.Cos(a0) * radN, cyN + MathF.Sin(a0) * radN,
                    cxN + MathF.Cos(a1) * radN, cyN + MathF.Sin(a1) * radN, widthScale);
            }
        }

        void CircleOutline(float cxN, float cyN, float radN, float widthScale = 1f)
        {
            float cx = cxN * s, cy = cyN * s, rad = radN * s, r = halfW * widthScale;
            int minX = Math.Max(0, (int)MathF.Floor(cx - rad - r - 1.5f));
            int maxX = Math.Min(px - 1, (int)MathF.Ceiling(cx + rad + r + 1.5f));
            int minY = Math.Max(0, (int)MathF.Floor(cy - rad - r - 1.5f));
            int maxY = Math.Min(px - 1, (int)MathF.Ceiling(cy + rad + r + 1.5f));
            for (int y = minY; y <= maxY; y++)
            {
                float py = y + 0.5f;
                for (int x = minX; x <= maxX; x++)
                {
                    float pxC = x + 0.5f;
                    float dist = MathF.Abs(MathF.Sqrt((pxC - cx) * (pxC - cx) + (py - cy) * (py - cy)) - rad);
                    Blend(x, y, Math.Clamp(r + 0.65f - dist, 0f, 1f));
                }
            }
        }

        void FilledDisc(float cxN, float cyN, float radN)
        {
            float cx = cxN * s, cy = cyN * s, rad = radN * s;
            int minX = Math.Max(0, (int)MathF.Floor(cx - rad - 1.5f));
            int maxX = Math.Min(px - 1, (int)MathF.Ceiling(cx + rad + 1.5f));
            int minY = Math.Max(0, (int)MathF.Floor(cy - rad - 1.5f));
            int maxY = Math.Min(px - 1, (int)MathF.Ceiling(cy + rad + 1.5f));
            for (int y = minY; y <= maxY; y++)
            {
                float py = y + 0.5f;
                for (int x = minX; x <= maxX; x++)
                {
                    float pxC = x + 0.5f;
                    float dist = MathF.Sqrt((pxC - cx) * (pxC - cx) + (py - cy) * (py - cy));
                    Blend(x, y, Math.Clamp(rad + 0.65f - dist, 0f, 1f));
                }
            }
        }

        void RoundedRectOutline(float xN, float yN, float wN, float hN, float radN, float widthScale = 1f)
        {
            float cx = (xN + wN * 0.5f) * s, cy = (yN + hN * 0.5f) * s;
            float bx = wN * 0.5f * s, by = hN * 0.5f * s;
            float cr = MathF.Min(radN * s, MathF.Min(bx, by));
            float r = halfW * widthScale;
            for (int y = 0; y < px; y++)
            {
                float qy = MathF.Abs(y + 0.5f - cy) - (by - cr);
                for (int x = 0; x < px; x++)
                {
                    float qx = MathF.Abs(x + 0.5f - cx) - (bx - cr);
                    float outLen = MathF.Sqrt(MathF.Max(qx, 0f) * MathF.Max(qx, 0f) + MathF.Max(qy, 0f) * MathF.Max(qy, 0f));
                    float inLen = MathF.Min(MathF.Max(qx, qy), 0f);
                    float sdf = outLen + inLen - cr;
                    Blend(x, y, Math.Clamp(r + 0.65f - MathF.Abs(sdf), 0f, 1f));
                }
            }
        }

        void FilledRoundedRect(float xN, float yN, float wN, float hN, float radN)
        {
            float cx = (xN + wN * 0.5f) * s, cy = (yN + hN * 0.5f) * s;
            float bx = wN * 0.5f * s, by = hN * 0.5f * s;
            float cr = MathF.Min(radN * s, MathF.Min(bx, by));
            for (int y = 0; y < px; y++)
            {
                float qy = MathF.Abs(y + 0.5f - cy) - (by - cr);
                for (int x = 0; x < px; x++)
                {
                    float qx = MathF.Abs(x + 0.5f - cx) - (bx - cr);
                    float outLen = MathF.Sqrt(MathF.Max(qx, 0f) * MathF.Max(qx, 0f) + MathF.Max(qy, 0f) * MathF.Max(qy, 0f));
                    float inLen = MathF.Min(MathF.Max(qx, qy), 0f);
                    float sdf = outLen + inLen - cr;
                    Blend(x, y, Math.Clamp(0.65f - sdf, 0f, 1f));
                }
            }
        }

        void FilledDiamond(float cxN, float cyN, float rxN, float ryN)
        {
            float cx = cxN * s, cy = cyN * s, rx = rxN * s, ry = ryN * s;
            for (int y = 0; y < px; y++)
            {
                float dy = MathF.Abs(y + 0.5f - cy) / MathF.Max(ry, 0.5f);
                if (dy > 1.25f) continue;
                for (int x = 0; x < px; x++)
                {
                    float dx = MathF.Abs(x + 0.5f - cx) / MathF.Max(rx, 0.5f);
                    float sdf = (dx + dy - 1f) * MathF.Min(rx, ry) * 0.7071f;
                    Blend(x, y, Math.Clamp(0.65f - sdf, 0f, 1f));
                }
            }
        }

        void FilledTriangle(float x0N, float y0N, float x1N, float y1N, float x2N, float y2N)
        {
            Vector2 a = new(x0N * s, y0N * s), b = new(x1N * s, y1N * s), c = new(x2N * s, y2N * s);
            for (int y = 0; y < px; y++)
            {
                for (int x = 0; x < px; x++)
                {
                    Vector2 p = new(x + 0.5f, y + 0.5f);
                    float d = SdfTriangle(p, a, b, c);
                    Blend(x, y, Math.Clamp(0.75f - d, 0f, 1f));
                }
            }
        }

        switch (kind)
        {
            case SteaMuxIconKind.BrandS:
                Arc(0.50f, 0.35f, 0.17f, 195f, 355f, 20, 1.3f);
                Arc(0.50f, 0.35f, 0.17f, 140f, 200f, 10, 1.3f);
                Seg(0.36f, 0.43f, 0.64f, 0.57f, 1.3f);
                Arc(0.50f, 0.65f, 0.17f, -40f, 175f, 22, 1.3f);
                break;

            case SteaMuxIconKind.LayoutPoster:
                // Split two-column frame [ | ] matching 01 top-right & 06 排版模式
                RoundedRectOutline(0.16f, 0.18f, 0.68f, 0.64f, 0.10f);
                Seg(0.50f, 0.19f, 0.50f, 0.81f);
                break;

            case SteaMuxIconKind.LayoutBannerGrid:
                // 2x2 rounded-square grid matching 01 top-right
                RoundedRectOutline(0.17f, 0.17f, 0.27f, 0.27f, 0.06f);
                RoundedRectOutline(0.56f, 0.17f, 0.27f, 0.27f, 0.06f);
                RoundedRectOutline(0.17f, 0.56f, 0.27f, 0.27f, 0.06f);
                RoundedRectOutline(0.56f, 0.56f, 0.27f, 0.27f, 0.06f);
                break;

            case SteaMuxIconKind.ShelfTab:
                // 4-diamond rotated cluster matching 01 & 06 游戏库 tab icon 1:1
                FilledDiamond(0.50f, 0.24f, 0.145f, 0.145f);
                FilledDiamond(0.24f, 0.50f, 0.145f, 0.145f);
                FilledDiamond(0.76f, 0.50f, 0.145f, 0.145f);
                FilledDiamond(0.50f, 0.76f, 0.145f, 0.145f);
                break;

            case SteaMuxIconKind.UserTab:
                CircleOutline(0.50f, 0.33f, 0.16f);
                Arc(0.50f, 0.85f, 0.28f, 200f, 340f, 22);
                break;

            case SteaMuxIconKind.UserCircle:
                CircleOutline(0.50f, 0.50f, 0.37f);
                CircleOutline(0.50f, 0.39f, 0.12f);
                Arc(0.50f, 0.78f, 0.22f, 206f, 334f, 20);
                break;

            case SteaMuxIconKind.Back:
                Poly([(0.62f, 0.22f), (0.34f, 0.50f), (0.62f, 0.78f)], 1.12f);
                break;

            case SteaMuxIconKind.ChevronRight:
                Poly([(0.38f, 0.24f), (0.64f, 0.50f), (0.38f, 0.76f)], 0.95f);
                break;

            case SteaMuxIconKind.ChevronDown:
                Poly([(0.24f, 0.38f), (0.50f, 0.64f), (0.76f, 0.38f)], 0.95f);
                break;

            case SteaMuxIconKind.Play:
                FilledTriangle(0.27f, 0.20f, 0.78f, 0.50f, 0.27f, 0.80f);
                break;

            case SteaMuxIconKind.Pause:
                FilledRoundedRect(0.26f, 0.21f, 0.15f, 0.58f, 0.04f);
                FilledRoundedRect(0.59f, 0.21f, 0.15f, 0.58f, 0.04f);
                break;

            case SteaMuxIconKind.Download:
                Seg(0.50f, 0.18f, 0.50f, 0.65f);
                Poly([(0.31f, 0.47f), (0.50f, 0.66f), (0.69f, 0.47f)]);
                Seg(0.22f, 0.81f, 0.78f, 0.81f);
                break;

            case SteaMuxIconKind.ModPuzzle:
                // Classic 4-side jigsaw puzzle piece outline matching 02-img left & 03-img left
                Seg(0.20f, 0.31f, 0.37f, 0.31f);
                Arc(0.47f, 0.25f, 0.105f, 150f, 390f, 18);
                Seg(0.57f, 0.31f, 0.72f, 0.31f);
                Seg(0.72f, 0.31f, 0.72f, 0.44f);
                Arc(0.78f, 0.54f, 0.105f, -120f, 120f, 18);
                Seg(0.72f, 0.64f, 0.72f, 0.80f);
                Seg(0.72f, 0.80f, 0.20f, 0.80f);
                Seg(0.20f, 0.80f, 0.20f, 0.64f);
                Arc(0.25f, 0.55f, 0.090f, -110f, 110f, 16);
                Seg(0.20f, 0.46f, 0.20f, 0.31f);
                break;

            case SteaMuxIconKind.ImportBox:
                // Folder outline with right-pointing arrow entering from left (matching 02 left & right)
                Poly([(0.24f, 0.35f), (0.24f, 0.24f), (0.44f, 0.24f), (0.52f, 0.33f), (0.84f, 0.33f), (0.84f, 0.78f), (0.24f, 0.78f), (0.24f, 0.65f)]);
                Seg(0.14f, 0.54f, 0.56f, 0.54f);
                Poly([(0.44f, 0.42f), (0.57f, 0.54f), (0.44f, 0.66f)]);
                break;

            case SteaMuxIconKind.UpdateSync:
                Arc(0.50f, 0.50f, 0.29f, -150f, 10f, 20);
                Poly([(0.65f, 0.19f), (0.79f, 0.24f), (0.74f, 0.38f)]);
                Arc(0.50f, 0.50f, 0.29f, 30f, 190f, 20);
                Poly([(0.35f, 0.81f), (0.21f, 0.76f), (0.26f, 0.62f)]);
                break;

            case SteaMuxIconKind.Cloud:
                DrawCloudShape(Arc, Seg, yOffset: 0.04f);
                break;

            case SteaMuxIconKind.CloudUpload:
                DrawCloudShape(Arc, Seg, yOffset: -0.05f, openBottom: true);
                Seg(0.50f, 0.84f, 0.50f, 0.49f);
                Poly([(0.36f, 0.62f), (0.50f, 0.48f), (0.64f, 0.62f)]);
                break;

            case SteaMuxIconKind.CloudDownload:
                DrawCloudShape(Arc, Seg, yOffset: -0.05f, openBottom: true);
                Seg(0.50f, 0.48f, 0.50f, 0.83f);
                Poly([(0.36f, 0.70f), (0.50f, 0.84f), (0.64f, 0.70f)]);
                break;

            case SteaMuxIconKind.ClockHistory:
                Arc(0.52f, 0.50f, 0.31f, -145f, 170f, 28);
                Poly([(0.18f, 0.26f), (0.24f, 0.42f), (0.39f, 0.36f)]);
                Poly([(0.52f, 0.32f), (0.52f, 0.52f), (0.66f, 0.60f)]);
                break;

            case SteaMuxIconKind.ExportShare:
                // Document page with downward arrow inside (matching 02 right 导出存档)
                Poly([(0.24f, 0.16f), (0.60f, 0.16f), (0.76f, 0.32f), (0.76f, 0.84f), (0.24f, 0.84f), (0.24f, 0.16f)]);
                Poly([(0.59f, 0.17f), (0.59f, 0.33f), (0.75f, 0.33f)]);
                Seg(0.50f, 0.42f, 0.50f, 0.70f);
                Poly([(0.39f, 0.59f), (0.50f, 0.70f), (0.61f, 0.59f)]);
                break;

            case SteaMuxIconKind.ZipArchive:
                // Archive tray/box with downward arrow above (matching 02 right 导入存档文件)
                Seg(0.50f, 0.16f, 0.50f, 0.50f);
                Poly([(0.36f, 0.37f), (0.50f, 0.51f), (0.64f, 0.37f)]);
                RoundedRectOutline(0.18f, 0.58f, 0.64f, 0.24f, 0.06f);
                FilledDisc(0.32f, 0.70f, 0.032f);
                FilledDisc(0.44f, 0.70f, 0.032f);
                break;

            case SteaMuxIconKind.Folder:
                Poly([(0.16f, 0.26f), (0.40f, 0.26f), (0.48f, 0.36f), (0.84f, 0.36f), (0.84f, 0.78f), (0.16f, 0.78f), (0.16f, 0.26f)]);
                break;

            case SteaMuxIconKind.StorageDrive:
                // Storage drive tray matching 06 right 存储空间
                Poly([(0.24f, 0.24f), (0.76f, 0.24f), (0.84f, 0.54f), (0.84f, 0.76f), (0.16f, 0.76f), (0.16f, 0.54f), (0.24f, 0.24f)]);
                Seg(0.17f, 0.54f, 0.83f, 0.54f);
                FilledDisc(0.30f, 0.65f, 0.034f);
                FilledDisc(0.43f, 0.65f, 0.034f);
                break;

            case SteaMuxIconKind.Search:
                CircleOutline(0.44f, 0.44f, 0.23f);
                Seg(0.61f, 0.61f, 0.81f, 0.81f);
                break;

            case SteaMuxIconKind.ExternalLink:
                Poly([(0.44f, 0.24f), (0.76f, 0.24f), (0.76f, 0.56f)]);
                Seg(0.28f, 0.72f, 0.75f, 0.25f);
                break;

            case SteaMuxIconKind.WorkshopCube:
                // Isometric stacked cubes matching 04 left 创意工坊
                Poly([(0.50f, 0.16f), (0.78f, 0.32f), (0.78f, 0.66f), (0.50f, 0.82f), (0.22f, 0.66f), (0.22f, 0.32f), (0.50f, 0.16f)]);
                Poly([(0.22f, 0.32f), (0.50f, 0.48f), (0.78f, 0.32f)]);
                Seg(0.50f, 0.48f, 0.50f, 0.82f);
                break;

            case SteaMuxIconKind.Compass:
                // Compass circle + angled diamond needle matching 04 left Nexus Mods
                CircleOutline(0.50f, 0.50f, 0.34f);
                Poly([(0.63f, 0.37f), (0.55f, 0.55f), (0.37f, 0.63f), (0.45f, 0.45f), (0.63f, 0.37f)]);
                break;

            case SteaMuxIconKind.Layers:
                Poly([(0.50f, 0.18f), (0.82f, 0.35f), (0.50f, 0.52f), (0.18f, 0.35f), (0.50f, 0.18f)]);
                Poly([(0.18f, 0.52f), (0.50f, 0.68f), (0.82f, 0.52f)]);
                Poly([(0.18f, 0.67f), (0.50f, 0.83f), (0.82f, 0.67f)]);
                break;

            case SteaMuxIconKind.ChartBar:
                Poly([(0.22f, 0.48f), (0.42f, 0.34f), (0.58f, 0.42f), (0.78f, 0.24f)]);
                Seg(0.26f, 0.78f, 0.26f, 0.62f);
                Seg(0.42f, 0.78f, 0.42f, 0.54f);
                Seg(0.58f, 0.78f, 0.58f, 0.58f);
                Seg(0.74f, 0.78f, 0.74f, 0.44f);
                break;

            case SteaMuxIconKind.Check:
                Poly([(0.22f, 0.52f), (0.42f, 0.72f), (0.78f, 0.30f)], 1.22f);
                break;

            case SteaMuxIconKind.Plus:
                Seg(0.50f, 0.22f, 0.50f, 0.78f);
                Seg(0.22f, 0.50f, 0.78f, 0.50f);
                break;

            case SteaMuxIconKind.Close:
                Seg(0.27f, 0.27f, 0.73f, 0.73f);
                Seg(0.73f, 0.27f, 0.27f, 0.73f);
                break;

            case SteaMuxIconKind.Shield:
                Poly([(0.50f, 0.16f), (0.78f, 0.27f), (0.75f, 0.57f), (0.50f, 0.84f), (0.25f, 0.57f), (0.22f, 0.27f), (0.50f, 0.16f)]);
                break;

            case SteaMuxIconKind.ShieldCheck:
                Poly([(0.50f, 0.15f), (0.79f, 0.26f), (0.76f, 0.57f), (0.50f, 0.85f), (0.24f, 0.57f), (0.21f, 0.26f), (0.50f, 0.15f)]);
                Poly([(0.37f, 0.50f), (0.47f, 0.60f), (0.65f, 0.40f)]);
                break;

            case SteaMuxIconKind.Cellular:
                // Wi-Fi arcs matching 06 right 使用移动数据前询问
                Arc(0.50f, 0.74f, 0.44f, 222f, 318f, 20);
                Arc(0.50f, 0.74f, 0.28f, 224f, 316f, 16);
                FilledDisc(0.50f, 0.73f, 0.055f);
                break;

            case SteaMuxIconKind.Info:
                CircleOutline(0.50f, 0.50f, 0.34f);
                Seg(0.50f, 0.45f, 0.50f, 0.70f);
                FilledDisc(0.50f, 0.32f, 0.045f);
                break;

            case SteaMuxIconKind.StoreBag:
                RoundedRectOutline(0.22f, 0.34f, 0.56f, 0.48f, 0.08f);
                Arc(0.50f, 0.34f, 0.14f, 180f, 360f, 16);
                break;

            case SteaMuxIconKind.SwitchUser:
                Seg(0.22f, 0.36f, 0.76f, 0.36f);
                Poly([(0.62f, 0.22f), (0.76f, 0.36f), (0.62f, 0.50f)]);
                Seg(0.78f, 0.64f, 0.24f, 0.64f);
                Poly([(0.38f, 0.50f), (0.24f, 0.64f), (0.38f, 0.78f)]);
                break;

            case SteaMuxIconKind.Phone:
                RoundedRectOutline(0.28f, 0.14f, 0.44f, 0.72f, 0.09f);
                Seg(0.43f, 0.76f, 0.57f, 0.76f);
                break;

            case SteaMuxIconKind.Trash:
                Seg(0.22f, 0.28f, 0.78f, 0.28f);
                RoundedRectOutline(0.29f, 0.28f, 0.42f, 0.54f, 0.06f);
                Seg(0.40f, 0.20f, 0.60f, 0.20f);
                break;
        }

        var img = Image.CreateEmpty(px, px, false, Image.Format.Rgba8);
        for (int y = 0; y < px; y++)
        {
            for (int x = 0; x < px; x++)
            {
                float a = alpha[x, y];
                if (a > 0.004f)
                    img.SetPixel(x, y, new Color(tint.R, tint.G, tint.B, tint.A * a));
            }
        }
        return img;
    }

    private static void DrawCloudShape(
        Action<float, float, float, float, float, int, float> arc,
        Action<float, float, float, float, float> seg,
        float yOffset,
        bool openBottom = false)
    {
        arc(0.47f, 0.43f + yOffset, 0.19f, 175f, 365f, 20, 1f);
        arc(0.70f, 0.51f + yOffset, 0.13f, -85f, 90f, 16, 1f);
        arc(0.27f, 0.52f + yOffset, 0.12f, 90f, 265f, 16, 1f);
        if (openBottom)
        {
            seg(0.27f, 0.64f + yOffset, 0.36f, 0.64f + yOffset, 1f);
            seg(0.64f, 0.64f + yOffset, 0.70f, 0.64f + yOffset, 1f);
        }
        else
        {
            seg(0.27f, 0.64f + yOffset, 0.70f, 0.64f + yOffset, 1f);
        }
    }

    private static float SdfTriangle(Vector2 p, Vector2 p0, Vector2 p1, Vector2 p2)
    {
        Vector2 e0 = p1 - p0, e1 = p2 - p1, e2 = p0 - p2;
        Vector2 v0 = p - p0, v1 = p - p1, v2 = p - p2;
        Vector2 pq0 = v0 - e0 * Math.Clamp(v0.Dot(e0) / MathF.Max(e0.LengthSquared(), 1e-5f), 0f, 1f);
        Vector2 pq1 = v1 - e1 * Math.Clamp(v1.Dot(e1) / MathF.Max(e1.LengthSquared(), 1e-5f), 0f, 1f);
        Vector2 pq2 = v2 - e2 * Math.Clamp(v2.Dot(e2) / MathF.Max(e2.LengthSquared(), 1e-5f), 0f, 1f);
        float s = MathF.Sign(e0.X * e2.Y - e0.Y * e2.X);
        if (s == 0f) s = 1f;
        float dMinSq = MathF.Min(pq0.LengthSquared(), MathF.Min(pq1.LengthSquared(), pq2.LengthSquared()));
        float c0 = s * (v0.X * e0.Y - v0.Y * e0.X);
        float c1 = s * (v1.X * e1.Y - v1.Y * e1.X);
        float c2 = s * (v2.X * e2.Y - v2.Y * e2.X);
        float sign = -MathF.Sign(MathF.Min(c0, MathF.Min(c1, c2)));
        return MathF.Sqrt(dMinSq) * sign;
    }
}

/// <summary>
/// Lightweight cached TextureRect factory replacing procedural CanvasItem._Draw() controls.
/// </summary>
public static class SteaMuxIconView
{
    public static TextureRect Create(SteaMuxIconKind kind, Color tint, float size = 44f)
    {
        int px = Math.Clamp((int)MathF.Round(size * 1.25f), 24, 128);
        return new TextureRect
        {
            Texture = SteaMuxIcons.Get(kind, tint, px),
            CustomMinimumSize = new Vector2(size, size),
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
            MouseFilter = Control.MouseFilterEnum.Ignore,
            SizeFlagsVertical = Control.SizeFlags.ShrinkCenter,
            SizeFlagsHorizontal = Control.SizeFlags.ShrinkCenter,
        };
    }
}
