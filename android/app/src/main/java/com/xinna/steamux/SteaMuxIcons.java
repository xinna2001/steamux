package com.xinna.steamux;

import android.content.Context;
import android.graphics.Canvas;
import android.graphics.Paint;
import android.graphics.Path;
import android.graphics.RectF;
import android.view.View;
import android.widget.LinearLayout;

/**
 * Crisp 1.75dp Lucide-style monoline vector icons drawn procedurally on hardware Canvas.
 * Matches approved SteaMux v1 design mockups 01..06 with zero emoji clutter and zero haptics.
 */
public final class SteaMuxIcons extends View {

    public enum Kind {
        BRAND_S,
        LAYOUT_POSTER,
        LAYOUT_GRID_4,
        LAYOUT_BANNER_GRID,
        TAB_DIAMOND_GRID,
        TAB_SHELF,
        TAB_USER,
        BACK,
        CHEVRON_RIGHT,
        PLAY,
        PAUSE,
        DOWNLOAD,
        PUZZLE,
        MOD_SLIDERS,
        FOLDER_IMPORT,
        IMPORT_BOX,
        TRAY_IMPORT,
        DOC_DOWN,
        UPDATE_SYNC,
        WORKSHOP_CUBES,
        COMPASS,
        LAYERS,
        CLOUD_UPLOAD,
        CLOUD_DOWNLOAD,
        CLOCK_HISTORY,
        EXPORT_SHARE,
        ZIP_ARCHIVE,
        FOLDER,
        STORAGE_DRIVE,
        SEARCH,
        EXTERNAL_LINK,
        CHECK,
        PLUS,
        CLOSE,
        SHIELD,
        SHIELD_CHECK,
        WIFI_ARC,
        CELLULAR,
        INFO,
        TRASH,
        PHONE
    }

    private final Kind kind;
    private final Paint strokePaint = new Paint(Paint.ANTI_ALIAS_FLAG);
    private final Paint fillPaint = new Paint(Paint.ANTI_ALIAS_FLAG);
    private final RectF tmpRect = new RectF();
    private final Path tmpPath = new Path();

    public SteaMuxIcons(Context context, Kind kind, int tintColor, float strokeDp) {
        super(context);
        setHapticFeedbackEnabled(false);
        this.kind = kind;
        float density = context.getResources().getDisplayMetrics().density;
        strokePaint.setStyle(Paint.Style.STROKE);
        strokePaint.setColor(tintColor);
        strokePaint.setStrokeWidth(strokeDp * density);
        strokePaint.setStrokeCap(Paint.Cap.ROUND);
        strokePaint.setStrokeJoin(Paint.Join.ROUND);

        fillPaint.setStyle(Paint.Style.FILL);
        fillPaint.setColor(tintColor);
    }

    public static SteaMuxIcons create(Context ctx, Kind kind, int tintColor, int sizeDp) {
        SteaMuxIcons v = new SteaMuxIcons(ctx, kind, tintColor, 1.75f);
        int px = (int) (sizeDp * ctx.getResources().getDisplayMetrics().density + 0.5f);
        v.setLayoutParams(new LinearLayout.LayoutParams(px, px));
        return v;
    }

    @Override
    protected void onDraw(Canvas c) {
        super.onDraw(c);
        float s = Math.min(getWidth(), getHeight());
        if (s <= 0) return;
        float ox = (getWidth() - s) * 0.5f;
        float oy = (getHeight() - s) * 0.5f;

        switch (kind) {
            case BRAND_S: {
                tmpRect.set(ox + s * 0.30f, oy + s * 0.18f, ox + s * 0.70f, oy + s * 0.52f);
                c.drawArc(tmpRect, 160f, 200f, false, strokePaint);
                tmpRect.set(ox + s * 0.30f, oy + s * 0.48f, ox + s * 0.70f, oy + s * 0.82f);
                c.drawArc(tmpRect, -20f, 200f, false, strokePaint);
                break;
            }
            case LAYOUT_POSTER: {
                tmpRect.set(ox + s * 0.16f, oy + s * 0.18f, ox + s * 0.84f, oy + s * 0.82f);
                c.drawRoundRect(tmpRect, s * 0.10f, s * 0.10f, strokePaint);
                c.drawLine(ox + s * 0.50f, oy + s * 0.18f, ox + s * 0.50f, oy + s * 0.82f, strokePaint);
                break;
            }
            case LAYOUT_GRID_4:
            case TAB_SHELF: {
                float r = s * 0.06f;
                tmpRect.set(ox + s * 0.17f, oy + s * 0.17f, ox + s * 0.44f, oy + s * 0.44f);
                c.drawRoundRect(tmpRect, r, r, strokePaint);
                tmpRect.set(ox + s * 0.56f, oy + s * 0.17f, ox + s * 0.83f, oy + s * 0.44f);
                c.drawRoundRect(tmpRect, r, r, strokePaint);
                tmpRect.set(ox + s * 0.17f, oy + s * 0.56f, ox + s * 0.44f, oy + s * 0.83f);
                c.drawRoundRect(tmpRect, r, r, strokePaint);
                tmpRect.set(ox + s * 0.56f, oy + s * 0.56f, ox + s * 0.83f, oy + s * 0.83f);
                c.drawRoundRect(tmpRect, r, r, strokePaint);
                break;
            }
            case TAB_DIAMOND_GRID: {
                drawDiamond(c, ox + s * 0.50f, oy + s * 0.25f, s * 0.14f, fillPaint);
                drawDiamond(c, ox + s * 0.25f, oy + s * 0.50f, s * 0.14f, fillPaint);
                drawDiamond(c, ox + s * 0.75f, oy + s * 0.50f, s * 0.14f, fillPaint);
                drawDiamond(c, ox + s * 0.50f, oy + s * 0.75f, s * 0.14f, fillPaint);
                break;
            }
            case LAYOUT_BANNER_GRID: {
                tmpRect.set(ox + s * 0.15f, oy + s * 0.16f, ox + s * 0.85f, oy + s * 0.44f);
                c.drawRoundRect(tmpRect, s * 0.06f, s * 0.06f, strokePaint);
                for (int i = 0; i < 3; i++) {
                    float left = ox + s * (0.15f + i * 0.255f);
                    tmpRect.set(left, oy + s * 0.54f, left + s * 0.19f, oy + s * 0.82f);
                    c.drawRoundRect(tmpRect, s * 0.04f, s * 0.04f, strokePaint);
                }
                break;
            }
            case TAB_USER: {
                c.drawCircle(ox + s * 0.50f, oy + s * 0.34f, s * 0.16f, strokePaint);
                tmpRect.set(ox + s * 0.22f, oy + s * 0.58f, ox + s * 0.78f, oy + s * 1.04f);
                c.drawArc(tmpRect, 195f, 150f, false, strokePaint);
                break;
            }
            case BACK: {
                tmpPath.reset();
                tmpPath.moveTo(ox + s * 0.62f, oy + s * 0.22f);
                tmpPath.lineTo(ox + s * 0.34f, oy + s * 0.50f);
                tmpPath.lineTo(ox + s * 0.62f, oy + s * 0.78f);
                c.drawPath(tmpPath, strokePaint);
                break;
            }
            case CHEVRON_RIGHT: {
                tmpPath.reset();
                tmpPath.moveTo(ox + s * 0.38f, oy + s * 0.24f);
                tmpPath.lineTo(ox + s * 0.64f, oy + s * 0.50f);
                tmpPath.lineTo(ox + s * 0.38f, oy + s * 0.76f);
                c.drawPath(tmpPath, strokePaint);
                break;
            }
            case PLAY: {
                tmpPath.reset();
                tmpPath.moveTo(ox + s * 0.28f, oy + s * 0.20f);
                tmpPath.lineTo(ox + s * 0.78f, oy + s * 0.50f);
                tmpPath.lineTo(ox + s * 0.28f, oy + s * 0.80f);
                tmpPath.close();
                c.drawPath(tmpPath, fillPaint);
                break;
            }
            case PAUSE: {
                c.drawRoundRect(ox + s * 0.26f, oy + s * 0.22f, ox + s * 0.42f, oy + s * 0.78f, s * 0.04f, s * 0.04f, fillPaint);
                c.drawRoundRect(ox + s * 0.58f, oy + s * 0.22f, ox + s * 0.74f, oy + s * 0.78f, s * 0.04f, s * 0.04f, fillPaint);
                break;
            }
            case DOWNLOAD: {
                c.drawLine(ox + s * 0.50f, oy + s * 0.18f, ox + s * 0.50f, oy + s * 0.66f, strokePaint);
                tmpPath.reset();
                tmpPath.moveTo(ox + s * 0.30f, oy + s * 0.48f);
                tmpPath.lineTo(ox + s * 0.50f, oy + s * 0.68f);
                tmpPath.lineTo(ox + s * 0.70f, oy + s * 0.48f);
                c.drawPath(tmpPath, strokePaint);
                c.drawLine(ox + s * 0.24f, oy + s * 0.82f, ox + s * 0.76f, oy + s * 0.82f, strokePaint);
                break;
            }
            case PUZZLE: {
                tmpRect.set(ox + s * 0.22f, oy + s * 0.28f, ox + s * 0.74f, oy + s * 0.80f);
                c.drawRoundRect(tmpRect, s * 0.08f, s * 0.08f, strokePaint);
                c.drawCircle(ox + s * 0.48f, oy + s * 0.22f, s * 0.08f, strokePaint);
                c.drawCircle(ox + s * 0.80f, oy + s * 0.54f, s * 0.08f, strokePaint);
                break;
            }
            case MOD_SLIDERS: {
                c.drawLine(ox + s * 0.18f, oy + s * 0.30f, ox + s * 0.82f, oy + s * 0.30f, strokePaint);
                c.drawCircle(ox + s * 0.38f, oy + s * 0.30f, s * 0.08f, fillPaint);
                c.drawLine(ox + s * 0.18f, oy + s * 0.52f, ox + s * 0.82f, oy + s * 0.52f, strokePaint);
                c.drawCircle(ox + s * 0.64f, oy + s * 0.52f, s * 0.08f, fillPaint);
                c.drawLine(ox + s * 0.18f, oy + s * 0.74f, ox + s * 0.82f, oy + s * 0.74f, strokePaint);
                c.drawCircle(ox + s * 0.44f, oy + s * 0.74f, s * 0.08f, fillPaint);
                break;
            }
            case FOLDER_IMPORT: {
                tmpPath.reset();
                tmpPath.moveTo(ox + s * 0.18f, oy + s * 0.26f);
                tmpPath.lineTo(ox + s * 0.40f, oy + s * 0.26f);
                tmpPath.lineTo(ox + s * 0.48f, oy + s * 0.36f);
                tmpPath.lineTo(ox + s * 0.84f, oy + s * 0.36f);
                tmpPath.lineTo(ox + s * 0.84f, oy + s * 0.78f);
                tmpPath.lineTo(ox + s * 0.18f, oy + s * 0.78f);
                tmpPath.close();
                c.drawPath(tmpPath, strokePaint);
                c.drawLine(ox + s * 0.34f, oy + s * 0.57f, ox + s * 0.64f, oy + s * 0.57f, strokePaint);
                tmpPath.reset();
                tmpPath.moveTo(ox + s * 0.52f, oy + s * 0.46f);
                tmpPath.lineTo(ox + s * 0.64f, oy + s * 0.57f);
                tmpPath.lineTo(ox + s * 0.52f, oy + s * 0.68f);
                c.drawPath(tmpPath, strokePaint);
                break;
            }
            case IMPORT_BOX:
            case TRAY_IMPORT: {
                tmpPath.reset();
                tmpPath.moveTo(ox + s * 0.18f, oy + s * 0.58f);
                tmpPath.lineTo(ox + s * 0.18f, oy + s * 0.80f);
                tmpPath.lineTo(ox + s * 0.82f, oy + s * 0.80f);
                tmpPath.lineTo(ox + s * 0.82f, oy + s * 0.58f);
                c.drawPath(tmpPath, strokePaint);
                c.drawLine(ox + s * 0.50f, oy + s * 0.18f, ox + s * 0.50f, oy + s * 0.58f, strokePaint);
                tmpPath.reset();
                tmpPath.moveTo(ox + s * 0.34f, oy + s * 0.42f);
                tmpPath.lineTo(ox + s * 0.50f, oy + s * 0.58f);
                tmpPath.lineTo(ox + s * 0.66f, oy + s * 0.42f);
                c.drawPath(tmpPath, strokePaint);
                break;
            }
            case DOC_DOWN: {
                tmpRect.set(ox + s * 0.24f, oy + s * 0.16f, ox + s * 0.76f, oy + s * 0.84f);
                c.drawRoundRect(tmpRect, s * 0.08f, s * 0.08f, strokePaint);
                c.drawLine(ox + s * 0.50f, oy + s * 0.34f, ox + s * 0.50f, oy + s * 0.66f, strokePaint);
                tmpPath.reset();
                tmpPath.moveTo(ox + s * 0.38f, oy + s * 0.54f);
                tmpPath.lineTo(ox + s * 0.50f, oy + s * 0.66f);
                tmpPath.lineTo(ox + s * 0.62f, oy + s * 0.54f);
                c.drawPath(tmpPath, strokePaint);
                break;
            }
            case UPDATE_SYNC: {
                tmpRect.set(ox + s * 0.20f, oy + s * 0.20f, ox + s * 0.80f, oy + s * 0.80f);
                c.drawArc(tmpRect, -150f, 135f, false, strokePaint);
                c.drawArc(tmpRect, 30f, 135f, false, strokePaint);
                tmpPath.reset();
                tmpPath.moveTo(ox + s * 0.64f, oy + s * 0.18f);
                tmpPath.lineTo(ox + s * 0.78f, oy + s * 0.32f);
                tmpPath.lineTo(ox + s * 0.62f, oy + s * 0.34f);
                c.drawPath(tmpPath, strokePaint);
                tmpPath.reset();
                tmpPath.moveTo(ox + s * 0.36f, oy + s * 0.82f);
                tmpPath.lineTo(ox + s * 0.22f, oy + s * 0.68f);
                tmpPath.lineTo(ox + s * 0.38f, oy + s * 0.66f);
                c.drawPath(tmpPath, strokePaint);
                break;
            }
            case WORKSHOP_CUBES: {
                drawHexCube(c, ox + s * 0.50f, oy + s * 0.32f, s * 0.17f);
                drawHexCube(c, ox + s * 0.34f, oy + s * 0.62f, s * 0.17f);
                drawHexCube(c, ox + s * 0.66f, oy + s * 0.62f, s * 0.17f);
                break;
            }
            case COMPASS: {
                c.drawCircle(ox + s * 0.50f, oy + s * 0.50f, s * 0.33f, strokePaint);
                tmpPath.reset();
                tmpPath.moveTo(ox + s * 0.64f, oy + s * 0.36f);
                tmpPath.lineTo(ox + s * 0.55f, oy + s * 0.55f);
                tmpPath.lineTo(ox + s * 0.36f, oy + s * 0.64f);
                tmpPath.lineTo(ox + s * 0.45f, oy + s * 0.45f);
                tmpPath.close();
                c.drawPath(tmpPath, strokePaint);
                break;
            }
            case LAYERS: {
                tmpPath.reset();
                tmpPath.moveTo(ox + s * 0.50f, oy + s * 0.20f);
                tmpPath.lineTo(ox + s * 0.82f, oy + s * 0.36f);
                tmpPath.lineTo(ox + s * 0.50f, oy + s * 0.52f);
                tmpPath.lineTo(ox + s * 0.18f, oy + s * 0.36f);
                tmpPath.close();
                c.drawPath(tmpPath, strokePaint);

                tmpPath.reset();
                tmpPath.moveTo(ox + s * 0.18f, oy + s * 0.52f);
                tmpPath.lineTo(ox + s * 0.50f, oy + s * 0.68f);
                tmpPath.lineTo(ox + s * 0.82f, oy + s * 0.52f);
                c.drawPath(tmpPath, strokePaint);

                tmpPath.reset();
                tmpPath.moveTo(ox + s * 0.18f, oy + s * 0.67f);
                tmpPath.lineTo(ox + s * 0.50f, oy + s * 0.83f);
                tmpPath.lineTo(ox + s * 0.82f, oy + s * 0.67f);
                c.drawPath(tmpPath, strokePaint);
                break;
            }
            case CLOUD_UPLOAD: {
                tmpRect.set(ox + s * 0.18f, oy + s * 0.22f, ox + s * 0.82f, oy + s * 0.62f);
                c.drawRoundRect(tmpRect, s * 0.20f, s * 0.20f, strokePaint);
                c.drawLine(ox + s * 0.50f, oy + s * 0.84f, ox + s * 0.50f, oy + s * 0.44f, strokePaint);
                tmpPath.reset();
                tmpPath.moveTo(ox + s * 0.36f, oy + s * 0.58f);
                tmpPath.lineTo(ox + s * 0.50f, oy + s * 0.44f);
                tmpPath.lineTo(ox + s * 0.64f, oy + s * 0.58f);
                c.drawPath(tmpPath, strokePaint);
                break;
            }
            case CLOUD_DOWNLOAD: {
                tmpRect.set(ox + s * 0.18f, oy + s * 0.20f, ox + s * 0.82f, oy + s * 0.58f);
                c.drawRoundRect(tmpRect, s * 0.20f, s * 0.20f, strokePaint);
                c.drawLine(ox + s * 0.50f, oy + s * 0.44f, ox + s * 0.50f, oy + s * 0.84f, strokePaint);
                tmpPath.reset();
                tmpPath.moveTo(ox + s * 0.36f, oy + s * 0.70f);
                tmpPath.lineTo(ox + s * 0.50f, oy + s * 0.84f);
                tmpPath.lineTo(ox + s * 0.64f, oy + s * 0.70f);
                c.drawPath(tmpPath, strokePaint);
                break;
            }
            case CLOCK_HISTORY: {
                c.drawCircle(ox + s * 0.50f, oy + s * 0.50f, s * 0.32f, strokePaint);
                c.drawLine(ox + s * 0.50f, oy + s * 0.30f, ox + s * 0.50f, oy + s * 0.52f, strokePaint);
                c.drawLine(ox + s * 0.50f, oy + s * 0.52f, ox + s * 0.66f, oy + s * 0.60f, strokePaint);
                break;
            }
            case EXPORT_SHARE: {
                tmpPath.reset();
                tmpPath.moveTo(ox + s * 0.24f, oy + s * 0.54f);
                tmpPath.lineTo(ox + s * 0.24f, oy + s * 0.82f);
                tmpPath.lineTo(ox + s * 0.76f, oy + s * 0.82f);
                tmpPath.lineTo(ox + s * 0.76f, oy + s * 0.54f);
                c.drawPath(tmpPath, strokePaint);
                c.drawLine(ox + s * 0.50f, oy + s * 0.60f, ox + s * 0.50f, oy + s * 0.18f, strokePaint);
                tmpPath.reset();
                tmpPath.moveTo(ox + s * 0.34f, oy + s * 0.34f);
                tmpPath.lineTo(ox + s * 0.50f, oy + s * 0.18f);
                tmpPath.lineTo(ox + s * 0.66f, oy + s * 0.34f);
                c.drawPath(tmpPath, strokePaint);
                break;
            }
            case ZIP_ARCHIVE: {
                tmpRect.set(ox + s * 0.24f, oy + s * 0.16f, ox + s * 0.76f, oy + s * 0.84f);
                c.drawRoundRect(tmpRect, s * 0.06f, s * 0.06f, strokePaint);
                c.drawLine(ox + s * 0.45f, oy + s * 0.30f, ox + s * 0.55f, oy + s * 0.30f, strokePaint);
                c.drawLine(ox + s * 0.45f, oy + s * 0.44f, ox + s * 0.55f, oy + s * 0.44f, strokePaint);
                c.drawLine(ox + s * 0.45f, oy + s * 0.58f, ox + s * 0.55f, oy + s * 0.58f, strokePaint);
                break;
            }
            case FOLDER: {
                tmpPath.reset();
                tmpPath.moveTo(ox + s * 0.16f, oy + s * 0.26f);
                tmpPath.lineTo(ox + s * 0.40f, oy + s * 0.26f);
                tmpPath.lineTo(ox + s * 0.48f, oy + s * 0.36f);
                tmpPath.lineTo(ox + s * 0.84f, oy + s * 0.36f);
                tmpPath.lineTo(ox + s * 0.84f, oy + s * 0.78f);
                tmpPath.lineTo(ox + s * 0.16f, oy + s * 0.78f);
                tmpPath.close();
                c.drawPath(tmpPath, strokePaint);
                break;
            }
            case STORAGE_DRIVE: {
                tmpRect.set(ox + s * 0.16f, oy + s * 0.26f, ox + s * 0.84f, oy + s * 0.76f);
                c.drawRoundRect(tmpRect, s * 0.08f, s * 0.08f, strokePaint);
                c.drawLine(ox + s * 0.16f, oy + s * 0.54f, ox + s * 0.84f, oy + s * 0.54f, strokePaint);
                c.drawCircle(ox + s * 0.32f, oy + s * 0.65f, s * 0.035f, fillPaint);
                c.drawCircle(ox + s * 0.44f, oy + s * 0.65f, s * 0.035f, fillPaint);
                break;
            }
            case SEARCH: {
                c.drawCircle(ox + s * 0.45f, oy + s * 0.45f, s * 0.23f, strokePaint);
                c.drawLine(ox + s * 0.62f, oy + s * 0.62f, ox + s * 0.82f, oy + s * 0.82f, strokePaint);
                break;
            }
            case EXTERNAL_LINK: {
                tmpPath.reset();
                tmpPath.moveTo(ox + s * 0.46f, oy + s * 0.24f);
                tmpPath.lineTo(ox + s * 0.76f, oy + s * 0.24f);
                tmpPath.lineTo(ox + s * 0.76f, oy + s * 0.54f);
                c.drawPath(tmpPath, strokePaint);
                c.drawLine(ox + s * 0.32f, oy + s * 0.68f, ox + s * 0.76f, oy + s * 0.24f, strokePaint);
                break;
            }
            case CHECK: {
                tmpPath.reset();
                tmpPath.moveTo(ox + s * 0.22f, oy + s * 0.52f);
                tmpPath.lineTo(ox + s * 0.42f, oy + s * 0.72f);
                tmpPath.lineTo(ox + s * 0.78f, oy + s * 0.30f);
                c.drawPath(tmpPath, strokePaint);
                break;
            }
            case PLUS: {
                c.drawLine(ox + s * 0.50f, oy + s * 0.22f, ox + s * 0.50f, oy + s * 0.78f, strokePaint);
                c.drawLine(ox + s * 0.22f, oy + s * 0.50f, ox + s * 0.78f, oy + s * 0.50f, strokePaint);
                break;
            }
            case CLOSE: {
                c.drawLine(ox + s * 0.28f, oy + s * 0.28f, ox + s * 0.72f, oy + s * 0.72f, strokePaint);
                c.drawLine(ox + s * 0.72f, oy + s * 0.28f, ox + s * 0.28f, oy + s * 0.72f, strokePaint);
                break;
            }
            case SHIELD:
            case SHIELD_CHECK: {
                tmpPath.reset();
                tmpPath.moveTo(ox + s * 0.50f, oy + s * 0.16f);
                tmpPath.lineTo(ox + s * 0.78f, oy + s * 0.28f);
                tmpPath.lineTo(ox + s * 0.74f, oy + s * 0.58f);
                tmpPath.lineTo(ox + s * 0.50f, oy + s * 0.84f);
                tmpPath.lineTo(ox + s * 0.26f, oy + s * 0.58f);
                tmpPath.lineTo(ox + s * 0.22f, oy + s * 0.28f);
                tmpPath.close();
                c.drawPath(tmpPath, strokePaint);
                if (kind == Kind.SHIELD_CHECK) {
                    tmpPath.reset();
                    tmpPath.moveTo(ox + s * 0.36f, oy + s * 0.50f);
                    tmpPath.lineTo(ox + s * 0.46f, oy + s * 0.60f);
                    tmpPath.lineTo(ox + s * 0.64f, oy + s * 0.40f);
                    c.drawPath(tmpPath, strokePaint);
                }
                break;
            }
            case WIFI_ARC: {
                tmpRect.set(ox + s * 0.14f, oy + s * 0.26f, ox + s * 0.86f, oy + s * 0.98f);
                c.drawArc(tmpRect, -135f, 90f, false, strokePaint);
                tmpRect.set(ox + s * 0.28f, oy + s * 0.42f, ox + s * 0.72f, oy + s * 0.86f);
                c.drawArc(tmpRect, -135f, 90f, false, strokePaint);
                c.drawCircle(ox + s * 0.50f, oy + s * 0.72f, s * 0.045f, fillPaint);
                break;
            }
            case CELLULAR: {
                c.drawLine(ox + s * 0.24f, oy + s * 0.76f, ox + s * 0.24f, oy + s * 0.60f, strokePaint);
                c.drawLine(ox + s * 0.42f, oy + s * 0.76f, ox + s * 0.42f, oy + s * 0.46f, strokePaint);
                c.drawLine(ox + s * 0.60f, oy + s * 0.76f, ox + s * 0.60f, oy + s * 0.32f, strokePaint);
                c.drawLine(ox + s * 0.78f, oy + s * 0.76f, ox + s * 0.78f, oy + s * 0.20f, strokePaint);
                break;
            }
            case INFO: {
                c.drawCircle(ox + s * 0.50f, oy + s * 0.50f, s * 0.32f, strokePaint);
                c.drawLine(ox + s * 0.50f, oy + s * 0.44f, ox + s * 0.50f, oy + s * 0.70f, strokePaint);
                c.drawCircle(ox + s * 0.50f, oy + s * 0.31f, s * 0.045f, fillPaint);
                break;
            }
            case TRASH: {
                c.drawLine(ox + s * 0.22f, oy + s * 0.28f, ox + s * 0.78f, oy + s * 0.28f, strokePaint);
                tmpRect.set(ox + s * 0.28f, oy + s * 0.28f, ox + s * 0.72f, oy + s * 0.82f);
                c.drawRoundRect(tmpRect, s * 0.05f, s * 0.05f, strokePaint);
                c.drawLine(ox + s * 0.40f, oy + s * 0.20f, ox + s * 0.60f, oy + s * 0.20f, strokePaint);
                break;
            }
            case PHONE: {
                tmpRect.set(ox + s * 0.28f, oy + s * 0.14f, ox + s * 0.72f, oy + s * 0.86f);
                c.drawRoundRect(tmpRect, s * 0.07f, s * 0.07f, strokePaint);
                c.drawLine(ox + s * 0.44f, oy + s * 0.76f, ox + s * 0.56f, oy + s * 0.76f, strokePaint);
                break;
            }
        }
    }

    private void drawDiamond(Canvas c, float cx, float cy, float r, Paint p) {
        tmpPath.reset();
        tmpPath.moveTo(cx, cy - r);
        tmpPath.lineTo(cx + r, cy);
        tmpPath.lineTo(cx, cy + r);
        tmpPath.lineTo(cx - r, cy);
        tmpPath.close();
        c.drawPath(tmpPath, p);
    }

    private void drawHexCube(Canvas c, float cx, float cy, float r) {
        float dx = r * 0.866f;
        float dy = r * 0.5f;
        tmpPath.reset();
        tmpPath.moveTo(cx, cy - r);
        tmpPath.lineTo(cx + dx, cy - dy);
        tmpPath.lineTo(cx + dx, cy + dy);
        tmpPath.lineTo(cx, cy + r);
        tmpPath.lineTo(cx - dx, cy + dy);
        tmpPath.lineTo(cx - dx, cy - dy);
        tmpPath.close();
        c.drawPath(tmpPath, strokePaint);
    }
}
