using System;
using Godot;

namespace STS2Mobile.FullGame;

public enum SteaMuxIconKind
{
    BrandS,
    LayoutPoster,
    LayoutBannerGrid,
    ShelfTab,
    UserTab,
    Back,
    ChevronRight,
    Play,
    Pause,
    Download,
    ModPuzzle,
    ImportBox,
    UpdateSync,
    CloudUpload,
    CloudDownload,
    ClockHistory,
    ExportShare,
    ZipArchive,
    Folder,
    Search,
    ExternalLink,
    Check,
    Plus,
    Close,
    Shield,
    Cellular,
    Info,
    StoreBag,
    SwitchUser,
    Phone,
    Trash,
}

/// <summary>
/// Crisp 1.75px Lucide-style monoline vector icons drawn procedurally on GPU Canvas.
/// Zero emoji clutter and zero extra image files in FullGame.pck.
/// </summary>
public sealed partial class SteaMuxIconView : Control
{
    public SteaMuxIconKind Kind { get; set; }
    public Color Tint { get; set; } = Colors.White;
    public float IconSize { get; set; } = 44f;

    public static SteaMuxIconView Create(SteaMuxIconKind kind, Color tint, float size = 44f)
    {
        return new SteaMuxIconView
        {
            Kind = kind,
            Tint = tint,
            IconSize = size,
            CustomMinimumSize = new Vector2(size, size),
            MouseFilter = MouseFilterEnum.Ignore,
            SizeFlagsVertical = SizeFlags.ShrinkCenter,
            SizeFlagsHorizontal = SizeFlags.ShrinkCenter,
        };
    }

    public override void _Draw()
    {
        float s = MathF.Min(Size.X > 0 ? Size.X : IconSize, Size.Y > 0 ? Size.Y : IconSize);
        Vector2 o = new((Size.X - s) * 0.5f, (Size.Y - s) * 0.5f);
        float w = MathF.Max(2.8f, s * 0.082f);
        Vector2 P(float nx, float ny) => o + new Vector2(nx * s, ny * s);

        switch (Kind)
        {
            case SteaMuxIconKind.BrandS:
            {
                DrawArc(P(0.50f, 0.36f), s * 0.16f, MathF.PI * 0.15f, MathF.PI * 1.45f, 20, Tint, w * 1.25f, true);
                DrawLine(P(0.39f, 0.45f), P(0.61f, 0.55f), Tint, w * 1.25f, true);
                DrawArc(P(0.50f, 0.64f), s * 0.16f, -MathF.PI * 0.85f, MathF.PI * 0.45f, 20, Tint, w * 1.25f, true);
                break;
            }
            case SteaMuxIconKind.LayoutPoster:
            {
                DrawRect(new Rect2(P(0.16f, 0.18f), new Vector2(s * 0.30f, s * 0.64f)), Tint, false, w, true);
                DrawRect(new Rect2(P(0.54f, 0.18f), new Vector2(s * 0.30f, s * 0.64f)), Tint, false, w, true);
                break;
            }
            case SteaMuxIconKind.LayoutBannerGrid:
            {
                DrawRect(new Rect2(P(0.16f, 0.16f), new Vector2(s * 0.68f, s * 0.26f)), Tint, false, w, true);
                DrawRect(new Rect2(P(0.16f, 0.52f), new Vector2(s * 0.19f, s * 0.30f)), Tint, false, w, true);
                DrawRect(new Rect2(P(0.405f, 0.52f), new Vector2(s * 0.19f, s * 0.30f)), Tint, false, w, true);
                DrawRect(new Rect2(P(0.65f, 0.52f), new Vector2(s * 0.19f, s * 0.30f)), Tint, false, w, true);
                break;
            }
            case SteaMuxIconKind.ShelfTab:
            {
                DrawRect(new Rect2(P(0.18f, 0.18f), new Vector2(s * 0.27f, s * 0.27f)), Tint, false, w, true);
                DrawRect(new Rect2(P(0.55f, 0.18f), new Vector2(s * 0.27f, s * 0.27f)), Tint, false, w, true);
                DrawRect(new Rect2(P(0.18f, 0.55f), new Vector2(s * 0.27f, s * 0.27f)), Tint, false, w, true);
                DrawRect(new Rect2(P(0.55f, 0.55f), new Vector2(s * 0.27f, s * 0.27f)), Tint, false, w, true);
                break;
            }
            case SteaMuxIconKind.UserTab:
            {
                DrawArc(P(0.50f, 0.34f), s * 0.16f, 0f, MathF.Tau, 24, Tint, w, true);
                DrawArc(P(0.50f, 0.84f), s * 0.28f, MathF.PI * 1.12f, MathF.PI * 1.88f, 24, Tint, w, true);
                break;
            }
            case SteaMuxIconKind.Back:
            {
                DrawPolyline([P(0.62f, 0.22f), P(0.34f, 0.50f), P(0.62f, 0.78f)], Tint, w * 1.1f, true);
                break;
            }
            case SteaMuxIconKind.ChevronRight:
            {
                DrawPolyline([P(0.38f, 0.24f), P(0.64f, 0.50f), P(0.38f, 0.76f)], Tint, w, true);
                break;
            }
            case SteaMuxIconKind.Play:
            {
                DrawColoredPolygon([P(0.28f, 0.20f), P(0.78f, 0.50f), P(0.28f, 0.80f)], Tint);
                break;
            }
            case SteaMuxIconKind.Pause:
            {
                DrawRect(new Rect2(P(0.28f, 0.22f), new Vector2(s * 0.14f, s * 0.56f)), Tint, true);
                DrawRect(new Rect2(P(0.58f, 0.22f), new Vector2(s * 0.14f, s * 0.56f)), Tint, true);
                break;
            }
            case SteaMuxIconKind.Download:
            {
                DrawLine(P(0.50f, 0.18f), P(0.50f, 0.66f), Tint, w, true);
                DrawPolyline([P(0.30f, 0.48f), P(0.50f, 0.68f), P(0.70f, 0.48f)], Tint, w, true);
                DrawLine(P(0.22f, 0.82f), P(0.78f, 0.82f), Tint, w, true);
                break;
            }
            case SteaMuxIconKind.ModPuzzle:
            {
                DrawLine(P(0.20f, 0.30f), P(0.80f, 0.30f), Tint, w, true);
                DrawCircle(P(0.38f, 0.30f), s * 0.08f, Tint);
                DrawLine(P(0.20f, 0.52f), P(0.80f, 0.52f), Tint, w, true);
                DrawCircle(P(0.64f, 0.52f), s * 0.08f, Tint);
                DrawLine(P(0.20f, 0.74f), P(0.80f, 0.74f), Tint, w, true);
                DrawCircle(P(0.44f, 0.74f), s * 0.08f, Tint);
                break;
            }
            case SteaMuxIconKind.ImportBox:
            {
                DrawPolyline([P(0.20f, 0.54f), P(0.20f, 0.80f), P(0.80f, 0.80f), P(0.80f, 0.54f)], Tint, w, true);
                DrawLine(P(0.50f, 0.18f), P(0.50f, 0.60f), Tint, w, true);
                DrawPolyline([P(0.34f, 0.44f), P(0.50f, 0.60f), P(0.66f, 0.44f)], Tint, w, true);
                break;
            }
            case SteaMuxIconKind.UpdateSync:
            {
                DrawArc(P(0.50f, 0.50f), s * 0.28f, -MathF.PI * 0.85f, MathF.PI * 0.05f, 20, Tint, w, true);
                DrawPolyline([P(0.64f, 0.20f), P(0.78f, 0.24f), P(0.74f, 0.38f)], Tint, w, true);
                DrawArc(P(0.50f, 0.50f), s * 0.28f, MathF.PI * 0.15f, MathF.PI * 1.05f, 20, Tint, w, true);
                DrawPolyline([P(0.36f, 0.80f), P(0.22f, 0.76f), P(0.26f, 0.62f)], Tint, w, true);
                break;
            }
            case SteaMuxIconKind.CloudUpload:
            {
                DrawArc(P(0.46f, 0.44f), s * 0.20f, MathF.PI * 0.9f, MathF.PI * 2.05f, 20, Tint, w, true);
                DrawArc(P(0.68f, 0.50f), s * 0.14f, -MathF.PI * 0.5f, MathF.PI * 0.5f, 16, Tint, w, true);
                DrawArc(P(0.28f, 0.52f), s * 0.12f, MathF.PI * 0.5f, MathF.PI * 1.5f, 16, Tint, w, true);
                DrawLine(P(0.50f, 0.82f), P(0.50f, 0.48f), Tint, w, true);
                DrawPolyline([P(0.36f, 0.62f), P(0.50f, 0.48f), P(0.64f, 0.62f)], Tint, w, true);
                break;
            }
            case SteaMuxIconKind.CloudDownload:
            {
                DrawArc(P(0.46f, 0.42f), s * 0.20f, MathF.PI * 0.9f, MathF.PI * 2.05f, 20, Tint, w, true);
                DrawArc(P(0.68f, 0.48f), s * 0.14f, -MathF.PI * 0.5f, MathF.PI * 0.5f, 16, Tint, w, true);
                DrawArc(P(0.28f, 0.50f), s * 0.12f, MathF.PI * 0.5f, MathF.PI * 1.5f, 16, Tint, w, true);
                DrawLine(P(0.50f, 0.46f), P(0.50f, 0.82f), Tint, w, true);
                DrawPolyline([P(0.36f, 0.68f), P(0.50f, 0.82f), P(0.64f, 0.68f)], Tint, w, true);
                break;
            }
            case SteaMuxIconKind.ClockHistory:
            {
                DrawArc(P(0.50f, 0.50f), s * 0.32f, 0f, MathF.Tau, 28, Tint, w, true);
                DrawPolyline([P(0.50f, 0.30f), P(0.50f, 0.52f), P(0.66f, 0.60f)], Tint, w, true);
                break;
            }
            case SteaMuxIconKind.ExportShare:
            {
                DrawPolyline([P(0.24f, 0.54f), P(0.24f, 0.82f), P(0.76f, 0.82f), P(0.76f, 0.54f)], Tint, w, true);
                DrawLine(P(0.50f, 0.60f), P(0.50f, 0.18f), Tint, w, true);
                DrawPolyline([P(0.34f, 0.34f), P(0.50f, 0.18f), P(0.66f, 0.34f)], Tint, w, true);
                break;
            }
            case SteaMuxIconKind.ZipArchive:
            {
                DrawRect(new Rect2(P(0.24f, 0.16f), new Vector2(s * 0.52f, s * 0.68f)), Tint, false, w, true);
                DrawLine(P(0.46f, 0.28f), P(0.54f, 0.28f), Tint, w, true);
                DrawLine(P(0.46f, 0.40f), P(0.54f, 0.40f), Tint, w, true);
                DrawLine(P(0.46f, 0.52f), P(0.54f, 0.52f), Tint, w, true);
                break;
            }
            case SteaMuxIconKind.Folder:
            {
                DrawPolyline([P(0.16f, 0.26f), P(0.40f, 0.26f), P(0.48f, 0.36f), P(0.84f, 0.36f), P(0.84f, 0.78f), P(0.16f, 0.78f), P(0.16f, 0.26f)], Tint, w, true);
                break;
            }
            case SteaMuxIconKind.Search:
            {
                DrawArc(P(0.45f, 0.45f), s * 0.23f, 0f, MathF.Tau, 24, Tint, w, true);
                DrawLine(P(0.62f, 0.62f), P(0.82f, 0.82f), Tint, w, true);
                break;
            }
            case SteaMuxIconKind.ExternalLink:
            {
                DrawPolyline([P(0.46f, 0.24f), P(0.76f, 0.24f), P(0.76f, 0.54f)], Tint, w, true);
                DrawLine(P(0.32f, 0.68f), P(0.76f, 0.24f), Tint, w, true);
                break;
            }
            case SteaMuxIconKind.Check:
            {
                DrawPolyline([P(0.22f, 0.52f), P(0.42f, 0.72f), P(0.78f, 0.30f)], Tint, w * 1.15f, true);
                break;
            }
            case SteaMuxIconKind.Plus:
            {
                DrawLine(P(0.50f, 0.22f), P(0.50f, 0.78f), Tint, w, true);
                DrawLine(P(0.22f, 0.50f), P(0.78f, 0.50f), Tint, w, true);
                break;
            }
            case SteaMuxIconKind.Close:
            {
                DrawLine(P(0.26f, 0.26f), P(0.74f, 0.74f), Tint, w, true);
                DrawLine(P(0.74f, 0.26f), P(0.26f, 0.74f), Tint, w, true);
                break;
            }
            case SteaMuxIconKind.Shield:
            {
                DrawPolyline([P(0.50f, 0.16f), P(0.78f, 0.28f), P(0.74f, 0.58f), P(0.50f, 0.84f), P(0.26f, 0.58f), P(0.22f, 0.28f), P(0.50f, 0.16f)], Tint, w, true);
                break;
            }
            case SteaMuxIconKind.Cellular:
            {
                DrawLine(P(0.24f, 0.76f), P(0.24f, 0.60f), Tint, w * 1.2f, true);
                DrawLine(P(0.42f, 0.76f), P(0.42f, 0.46f), Tint, w * 1.2f, true);
                DrawLine(P(0.60f, 0.76f), P(0.60f, 0.32f), Tint, w * 1.2f, true);
                DrawLine(P(0.78f, 0.76f), P(0.78f, 0.20f), Tint, w * 1.2f, true);
                break;
            }
            case SteaMuxIconKind.Info:
            {
                DrawArc(P(0.50f, 0.50f), s * 0.32f, 0f, MathF.Tau, 28, Tint, w, true);
                DrawLine(P(0.50f, 0.44f), P(0.50f, 0.70f), Tint, w, true);
                DrawCircle(P(0.50f, 0.31f), w * 0.65f, Tint);
                break;
            }
            case SteaMuxIconKind.StoreBag:
            {
                DrawRect(new Rect2(P(0.22f, 0.34f), new Vector2(s * 0.56f, s * 0.48f)), Tint, false, w, true);
                DrawArc(P(0.50f, 0.34f), s * 0.14f, MathF.PI, MathF.Tau, 16, Tint, w, true);
                break;
            }
            case SteaMuxIconKind.SwitchUser:
            {
                DrawLine(P(0.22f, 0.36f), P(0.76f, 0.36f), Tint, w, true);
                DrawPolyline([P(0.62f, 0.22f), P(0.76f, 0.36f), P(0.62f, 0.50f)], Tint, w, true);
                DrawLine(P(0.78f, 0.64f), P(0.24f, 0.64f), Tint, w, true);
                DrawPolyline([P(0.38f, 0.50f), P(0.24f, 0.64f), P(0.38f, 0.78f)], Tint, w, true);
                break;
            }
            case SteaMuxIconKind.Phone:
            {
                DrawRect(new Rect2(P(0.28f, 0.14f), new Vector2(s * 0.44f, s * 0.72f)), Tint, false, w, true);
                DrawLine(P(0.44f, 0.76f), P(0.56f, 0.76f), Tint, w, true);
                break;
            }
            case SteaMuxIconKind.Trash:
            {
                DrawLine(P(0.22f, 0.28f), P(0.78f, 0.28f), Tint, w, true);
                DrawRect(new Rect2(P(0.28f, 0.28f), new Vector2(s * 0.44f, s * 0.54f)), Tint, false, w, true);
                DrawLine(P(0.40f, 0.20f), P(0.60f, 0.20f), Tint, w, true);
                break;
            }
        }
    }
}
