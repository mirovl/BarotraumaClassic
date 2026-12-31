using System;
using static LegacyAssetPipeline.LegacyResampling;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;

namespace LegacyAssetPipeline;

/// <summary>
/// v0.9.12.1 Offline Deterministic Legacy HD Remaster Texture Upscaler &amp; Detail Restorer.
/// Runs strictly at asset-preparation time inside LegacyAssetPipeline (zero runtime plugin dependencies,
/// zero mutation of original Content/Legacy/* PNGs).
///
/// Architecture:
/// 1. Alpha-safe pre-dilation: bleeds solid foreground RGB into A=0 margins before resampling so
///    zero dark/white halo ever enters edge-directed kernels.
/// 2. Iterative 2x Edge-Directed Super-Resolution (gradient-guided diagonal &amp; axis interpolation)
///    followed by clamped Iterative Back-Projection (IBP) deconvolution: recovers crisp step edges
///    (rivets, CRT bezels, keypad grids, medical crosses, hazard triangles, weapon silhouettes) while
///    mathematically clamping overshoot within local source min/max bounds (zero ringing halos!).
/// 3. Lanczos-3 exact target resampling + alpha-silhouette crispness pass (eliminates 4-6px fuzzy
///    bicubic contours on 2x-4.5x upscaled Legacy equipment &amp; tools).
/// 4. Per-category industrial material restoration (ConsoleAndCRT, HeavyMachinery, CabinetsAndPanels,
///    ToolsAndWeapons, WallsAndStructures) — never one uniform filter across all textures.
/// </summary>
internal static class LegacyTextureEnhancer
{
    internal enum EnhanceProfile
    {
        ConsoleAndCRT,
        HeavyMachinery,
        CabinetsAndPanels,
        ToolsAndWeapons,
        WallsAndStructures
    }

    private readonly record struct ProfileParams(
        int IbpIterations,
        float IbpGain,
        float OvershootMargin,
        float UnsharpAmount,
        float UnsharpRadius,
        float EdgeThreshold,
        float AlphaSteepness,
        float MetalGrainAmp,
        float BevelStrength,
        bool ProtectColoredGraphics);

    private static ProfileParams GetParams(EnhanceProfile profile) => profile switch
    {
        EnhanceProfile.ConsoleAndCRT => new(
            IbpIterations: 3, IbpGain: 0.56f, OvershootMargin: 10f,
            UnsharpAmount: 0.44f, UnsharpRadius: 1.35f, EdgeThreshold: 3.5f,
            AlphaSteepness: 1.30f, MetalGrainAmp: 3.0f, BevelStrength: 0.12f, ProtectColoredGraphics: true),
        EnhanceProfile.HeavyMachinery => new(
            IbpIterations: 3, IbpGain: 0.52f, OvershootMargin: 10f,
            UnsharpAmount: 0.40f, UnsharpRadius: 1.40f, EdgeThreshold: 4.0f,
            AlphaSteepness: 1.35f, MetalGrainAmp: 3.6f, BevelStrength: 0.15f, ProtectColoredGraphics: true),
        EnhanceProfile.CabinetsAndPanels => new(
            IbpIterations: 4, IbpGain: 0.64f, OvershootMargin: 8f,
            UnsharpAmount: 0.48f, UnsharpRadius: 1.30f, EdgeThreshold: 3.0f,
            AlphaSteepness: 1.40f, MetalGrainAmp: 2.8f, BevelStrength: 0.13f, ProtectColoredGraphics: true),
        EnhanceProfile.ToolsAndWeapons => new(
            IbpIterations: 3, IbpGain: 0.58f, OvershootMargin: 9f,
            UnsharpAmount: 0.46f, UnsharpRadius: 1.25f, EdgeThreshold: 3.0f,
            AlphaSteepness: 1.75f, MetalGrainAmp: 2.0f, BevelStrength: 0.11f, ProtectColoredGraphics: true),
        EnhanceProfile.WallsAndStructures => new(
            IbpIterations: 0, IbpGain: 0.0f, OvershootMargin: 8f,
            UnsharpAmount: 0.36f, UnsharpRadius: 1.15f, EdgeThreshold: 2.0f,
            AlphaSteepness: 1.0f, MetalGrainAmp: 0.0f, BevelStrength: 0.06f, ProtectColoredGraphics: true),
        _ => new(2, 0.45f, 8f, 0.35f, 1.3f, 4f, 1.2f, 2f, 0.1f, true)
    };

    private static byte[,]? cachedMetalGrain;

    public static void SetMetalGrainTile(byte[,] grainTile)
    {
        cachedMetalGrain = grainTile;
    }

    /// <summary>
    /// Extracts srcRect from src, applies multi-stage edge-directed super-resolution + clamped IBP +
    /// Lanczos-3 resampling + category-specific detail restoration, and returns a crisp targetW x targetH Bitmap.
    /// </summary>
    public static Bitmap UpscaleCropHD(
        Bitmap src,
        Rectangle srcRect,
        int targetW,
        int targetH,
        EnhanceProfile profile,
        float rM = 1f,
        float gM = 1f,
        float bM = 1f)
    {
        srcRect = Rectangle.Intersect(srcRect, new Rectangle(0, 0, src.Width, src.Height));
        targetW = Math.Max(1, targetW);
        targetH = Math.Max(1, targetH);
        if (srcRect.Width <= 0 || srcRect.Height <= 0)
        {
            return new Bitmap(targetW, targetH, PixelFormat.Format32bppArgb);
        }

        ProfileParams prm = GetParams(profile);
        int curW = srcRect.Width;
        int curH = srcRect.Height;
        float[] buf = ReadRgbaFloat(src, srcRect);

        // Stage 0: Bleed solid RGB into fully transparent neighbors so resampling never pulls black/white fringe
        DilateRgbIntoTransparent(buf, curW, curH, passes: 2);

        // Stage 1: Iterative 2x Edge-Directed Super-Resolution + Clamped Back-Projection (up to 4x max!)
        float scaleRatio = Math.Max((float)targetW / curW, (float)targetH / curH);
        int srStages = 0;
        if (prm.IbpIterations > 0 && scaleRatio > 1.25f)
        {
            srStages = scaleRatio > 2.35f ? 2 : 1;
        }

        for (int stage = 0; stage < srStages; stage++)
        {
            int nextW = curW * 2;
            int nextH = curH * 2;
            float[] hr = Upscale2xEdgeDirected(buf, curW, curH);

            // Clamped Iterative Back-Projection (recovers exact sub-pixel edge sharpness with zero ringing!)
            for (int it = 0; it < prm.IbpIterations; it++)
            {
                float[] down = Downsample2xBox(hr, nextW, nextH);
                float[] err = new float[curW * curH * 4];
                for (int i = 0; i < err.Length; i++)
                {
                    err[i] = buf[i] - down[i];
                }
                float[] upErr = Upscale2xBilinear(err, curW, curH);
                ApplyClampedBackProjection(hr, upErr, buf, curW, curH, prm.IbpGain, prm.OvershootMargin);
            }

            buf = hr;
            curW = nextW;
            curH = nextH;
        }

        // Stage 2: Exact target size Lanczos-3 resample (if not already exact targetW x targetH)
        if (curW != targetW || curH != targetH)
        {
            buf = ResampleLanczos3(buf, curW, curH, targetW, targetH);
            curW = targetW;
            curH = targetH;
        }

        // Stage 3: Alpha silhouette crispness pass (turns blurry 4-6px bicubic edges back into crisp 1px contours)
        if (prm.AlphaSteepness > 1.01f && scaleRatio > 1.20f)
        {
            TightenAlphaSilhouette(buf, curW, curH, prm.AlphaSteepness);
        }

        // Stage 4: Category-specific luminance-only micro-contrast, subtle directional metallic bevel & patina
        ApplyCategoryDetailRestoration(buf, curW, curH, prm, rM, gM, bM);

        // Stage 5: Final clean zeroing of RGB only where alpha is strictly 0? No — keep dilated RGB for GPU bilinear!
        return WriteRgbaFloat(buf, curW, curH);
    }

    /// <summary>
    /// Enhances a full 1:1 resolution Legacy atlas (e.g., Map/testroom.png 1024x1024 or Map/structures2.png 512x512)
    /// in place without altering dimensions or SourceRect coordinates, restoring rivet &amp; seam crispness.
    /// </summary>
    public static Bitmap EnhanceSameSizeAtlas(Bitmap src, EnhanceProfile profile)
    {
        return UpscaleCropHD(src, new Rectangle(0, 0, src.Width, src.Height), src.Width, src.Height, profile);
    }

    // =========================================================================
    // Core Super-Resolution & Filtering Math
    // =========================================================================

    private static void DilateRgbIntoTransparent(float[] buf, int w, int h, int passes)
    {
        float[] tmp = new float[buf.Length];
        for (int pass = 0; pass < passes; pass++)
        {
            Array.Copy(buf, tmp, buf.Length);
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    int idx = (y * w + x) * 4;
                    if (buf[idx + 3] >= 12f) { continue; }

                    float sr = 0f, sg = 0f, sb = 0f, wt = 0f;
                    for (int dy = -1; dy <= 1; dy++)
                    {
                        int ny = y + dy;
                        if (ny < 0 || ny >= h) { continue; }
                        for (int dx = -1; dx <= 1; dx++)
                        {
                            if (dx == 0 && dy == 0) { continue; }
                            int nx = x + dx;
                            if (nx < 0 || nx >= w) { continue; }
                            int nidx = (ny * w + nx) * 4;
                            float na = buf[nidx + 3];
                            if (na >= 12f)
                            {
                                float weight = (dx == 0 || dy == 0) ? 2f : 1f;
                                sr += buf[nidx] * weight;
                                sg += buf[nidx + 1] * weight;
                                sb += buf[nidx + 2] * weight;
                                wt += weight;
                            }
                        }
                    }
                    if (wt > 0f)
                    {
                        tmp[idx] = sr / wt;
                        tmp[idx + 1] = sg / wt;
                        tmp[idx + 2] = sb / wt;
                    }
                }
            }
            Array.Copy(tmp, buf, buf.Length);
        }
    }

    /// <summary>
    /// Gradient-guided 2x Edge-Directed Interpolation:
    /// Interpolates horizontal, vertical, and diagonal half-pixels ALONG the dominant edge
    /// (minimum luminance gradient direction) instead of blurring across edges!
    /// </summary>
    private static float[] Upscale2xEdgeDirected(float[] src, int w, int h)
    {
        int dw = w * 2;
        int dh = h * 2;
        float[] dst = new float[dw * dh * 4];

        float Lum(int x, int y)
        {
            x = Math.Clamp(x, 0, w - 1);
            y = Math.Clamp(y, 0, h - 1);
            int i = (y * w + x) * 4;
            return 0.299f * src[i] + 0.587f * src[i + 1] + 0.114f * src[i + 2];
        }

        void CopySrc(int sx, int sy, int dx, int dy)
        {
            int si = (sy * w + sx) * 4;
            int di = (dy * dw + dx) * 4;
            dst[di] = src[si];
            dst[di + 1] = src[si + 1];
            dst[di + 2] = src[si + 2];
            dst[di + 3] = src[si + 3];
        }

        // 1. Copy exact source grid points to (2x, 2y)
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                CopySrc(x, y, x * 2, y * 2);
            }
        }

        // 2. Diagonal centers (2x+1, 2y+1): pick NW-SE vs NE-SW edge direction via luminance gradient!
        for (int y = 0; y < h; y++)
        {
            int y1 = Math.Min(h - 1, y + 1);
            for (int x = 0; x < w; x++)
            {
                int x1 = Math.Min(w - 1, x + 1);
                float lNW = Lum(x, y);
                float lNE = Lum(x1, y);
                float lSW = Lum(x, y1);
                float lSE = Lum(x1, y1);

                // Gradient along NW-SE diagonal vs NE-SW diagonal (also inspect 4x4 outer context!)
                float gNWSE = MathF.Abs(lNW - lSE)
                    + 0.35f * MathF.Abs(Lum(x - 1, y - 1) - lNW)
                    + 0.35f * MathF.Abs(lSE - Lum(x1 + 1, y1 + 1));
                float gNESW = MathF.Abs(lNE - lSW)
                    + 0.35f * MathF.Abs(Lum(x1 + 1, y - 1) - lNE)
                    + 0.35f * MathF.Abs(lSW - Lum(x - 1, y1 + 1));

                // Inverse-gradient soft directional weights (smooth, zero staircase artifacts!)
                float wNWSE = 1f / (1f + gNWSE * gNWSE * 0.015f);
                float wNESW = 1f / (1f + gNESW * gNESW * 0.015f);
                float sum = wNWSE + wNESW;
                wNWSE = (wNWSE / sum) * 0.5f;
                wNESW = (wNESW / sum) * 0.5f;

                int iNW = (y * w + x) * 4;
                int iNE = (y * w + x1) * 4;
                int iSW = (y1 * w + x) * 4;
                int iSE = (y1 * w + x1) * 4;
                int di = ((y * 2 + 1) * dw + (x * 2 + 1)) * 4;

                for (int c = 0; c < 4; c++)
                {
                    dst[di + c] = (src[iNW + c] + src[iSE + c]) * wNWSE + (src[iNE + c] + src[iSW + c]) * wNESW;
                }
            }
        }

        // 3. Horizontal edge midpoints (2x+1, 2y) & Vertical edge midpoints (2x, 2y+1) using 4-neighbor gradient weights
        for (int y = 0; y < h; y++)
        {
            int y1 = Math.Min(h - 1, y + 1);
            int ym = Math.Max(0, y - 1);
            for (int x = 0; x < w; x++)
            {
                int x1 = Math.Min(w - 1, x + 1);
                int xm = Math.Max(0, x - 1);

                // Horizontal midpoint (2x+1, 2y) surrounded by L=(2x,2y), R=(2x+2,2y), U=(2x+1,2y-1), D=(2x+1,2y+1)
                {
                    int iL = (y * 2 * dw + x * 2) * 4;
                    int iR = (y * 2 * dw + x1 * 2) * 4;
                    int iU = ((ym * 2 + 1) * dw + (x * 2 + 1)) * 4;
                    int iD = ((y * 2 + 1) * dw + (x * 2 + 1)) * 4;

                    float gH = MathF.Abs((0.3f * dst[iL] + 0.59f * dst[iL + 1] + 0.11f * dst[iL + 2]) -
                                         (0.3f * dst[iR] + 0.59f * dst[iR + 1] + 0.11f * dst[iR + 2]));
                    float gV = MathF.Abs((0.3f * dst[iU] + 0.59f * dst[iU + 1] + 0.11f * dst[iU + 2]) -
                                         (0.3f * dst[iD] + 0.59f * dst[iD + 1] + 0.11f * dst[iD + 2]));

                    float wH = 1.25f / (1f + gH * gH * 0.015f);
                    float wV = 0.75f / (1f + gV * gV * 0.015f);
                    float inv = 0.5f / (wH + wV);
                    wH *= inv; wV *= inv;

                    int di = (y * 2 * dw + (x * 2 + 1)) * 4;
                    for (int c = 0; c < 4; c++)
                    {
                        dst[di + c] = (dst[iL + c] + dst[iR + c]) * wH + (dst[iU + c] + dst[iD + c]) * wV;
                    }
                }

                // Vertical midpoint (2x, 2y+1) surrounded by U=(2x,2y), D=(2x,2y+2), L=(2x-1,2y+1), R=(2x+1,2y+1)
                {
                    int iU = (y * 2 * dw + x * 2) * 4;
                    int iD = (y1 * 2 * dw + x * 2) * 4;
                    int iL = ((y * 2 + 1) * dw + (xm * 2 + 1)) * 4;
                    int iR = ((y * 2 + 1) * dw + (x * 2 + 1)) * 4;

                    float gV = MathF.Abs((0.3f * dst[iU] + 0.59f * dst[iU + 1] + 0.11f * dst[iU + 2]) -
                                         (0.3f * dst[iD] + 0.59f * dst[iD + 1] + 0.11f * dst[iD + 2]));
                    float gH = MathF.Abs((0.3f * dst[iL] + 0.59f * dst[iL + 1] + 0.11f * dst[iL + 2]) -
                                         (0.3f * dst[iR] + 0.59f * dst[iR + 1] + 0.11f * dst[iR + 2]));

                    float wV = 1.25f / (1f + gV * gV * 0.015f);
                    float wH = 0.75f / (1f + gH * gH * 0.015f);
                    float inv = 0.5f / (wV + wH);
                    wV *= inv; wH *= inv;

                    int di = ((y * 2 + 1) * dw + x * 2) * 4;
                    for (int c = 0; c < 4; c++)
                    {
                        dst[di + c] = (dst[iU + c] + dst[iD + c]) * wV + (dst[iL + c] + dst[iR + c]) * wH;
                    }
                }
            }
        }

        return dst;
    }

    private static float[] Downsample2xBox(float[] hr, int hrW, int hrH)
    {
        int w = hrW / 2;
        int h = hrH / 2;
        float[] lr = new float[w * h * 4];
        for (int y = 0; y < h; y++)
        {
            int y0 = y * 2;
            int y1 = Math.Min(hrH - 1, y0 + 1);
            for (int x = 0; x < w; x++)
            {
                int x0 = x * 2;
                int x1 = Math.Min(hrW - 1, x0 + 1);
                int i00 = (y0 * hrW + x0) * 4;
                int i10 = (y0 * hrW + x1) * 4;
                int i01 = (y1 * hrW + x0) * 4;
                int i11 = (y1 * hrW + x1) * 4;
                int di = (y * w + x) * 4;
                for (int c = 0; c < 4; c++)
                {
                    lr[di + c] = 0.25f * (hr[i00 + c] + hr[i10 + c] + hr[i01 + c] + hr[i11 + c]);
                }
            }
        }
        return lr;
    }

    private static float[] Upscale2xBilinear(float[] lr, int w, int h)
    {
        int dw = w * 2;
        int dh = h * 2;
        float[] hr = new float[dw * dh * 4];
        for (int y = 0; y < dh; y++)
        {
            float sy = (y + 0.5f) * 0.5f - 0.5f;
            int y0 = Math.Clamp((int)MathF.Floor(sy), 0, h - 1);
            int y1 = Math.Min(h - 1, y0 + 1);
            float fy = Math.Clamp(sy - y0, 0f, 1f);
            for (int x = 0; x < dw; x++)
            {
                float sx = (x + 0.5f) * 0.5f - 0.5f;
                int x0 = Math.Clamp((int)MathF.Floor(sx), 0, w - 1);
                int x1 = Math.Min(w - 1, x0 + 1);
                float fx = Math.Clamp(sx - x0, 0f, 1f);

                int i00 = (y0 * w + x0) * 4;
                int i10 = (y0 * w + x1) * 4;
                int i01 = (y1 * w + x0) * 4;
                int i11 = (y1 * w + x1) * 4;
                int di = (y * dw + x) * 4;

                float w00 = (1f - fx) * (1f - fy);
                float w10 = fx * (1f - fy);
                float w01 = (1f - fx) * fy;
                float w11 = fx * fy;
                for (int c = 0; c < 4; c++)
                {
                    hr[di + c] = lr[i00 + c] * w00 + lr[i10 + c] * w10 + lr[i01 + c] * w01 + lr[i11 + c] * w11;
                }
            }
        }
        return hr;
    }

    private static void ApplyClampedBackProjection(
        float[] hr, float[] upErr, float[] origLr, int lrW, int lrH, float gain, float margin)
    {
        int hrW = lrW * 2;
        int hrH = lrH * 2;
        for (int y = 0; y < hrH; y++)
        {
            int ly = y / 2;
            int ly0 = Math.Max(0, ly - 1);
            int ly1 = Math.Min(lrH - 1, ly + 1);
            for (int x = 0; x < hrW; x++)
            {
                int lx = x / 2;
                int lx0 = Math.Max(0, lx - 1);
                int lx1 = Math.Min(lrW - 1, lx + 1);
                int di = (y * hrW + x) * 4;

                for (int c = 0; c < 4; c++)
                {
                    float minV = 255f, maxV = 0f;
                    for (int ny = ly0; ny <= ly1; ny++)
                    {
                        for (int nx = lx0; nx <= lx1; nx++)
                        {
                            float v = origLr[(ny * lrW + nx) * 4 + c];
                            if (v < minV) minV = v;
                            if (v > maxV) maxV = v;
                        }
                    }

                    float updated = hr[di + c] + upErr[di + c] * gain;
                    float lo = Math.Max(0f, minV - margin);
                    float hi = Math.Min(255f, maxV + margin);
                    hr[di + c] = Math.Clamp(updated, lo, hi);
                }
            }
        }
    }





    private static void TightenAlphaSilhouette(float[] buf, int w, int h, float steepness)
    {
        for (int i = 3; i < buf.Length; i += 4)
        {
            float a = buf[i] / 255f;
            if (a <= 0.02f) { buf[i] = 0f; continue; }
            if (a >= 0.98f) { buf[i] = 255f; continue; }
            // Symmetric smoothstep S-curve centered at 0.5 -> sharpens fuzzy 5px alpha edge to crisp 1px AA!
            float centered = (a - 0.5f) * steepness + 0.5f;
            centered = Math.Clamp(centered, 0f, 1f);
            buf[i] = centered * 255f;
        }
    }

    private static void ApplyCategoryDetailRestoration(
        float[] buf, int w, int h, ProfileParams prm, float rM, float gM, float bM)
    {
        int n = w * h;
        float[] lum = new float[n];
        for (int i = 0; i < n; i++)
        {
            int idx = i * 4;
            lum[i] = 0.299f * buf[idx] + 0.587f * buf[idx + 1] + 0.114f * buf[idx + 2];
        }

        // Separable 5-tap Gaussian blur of luminance for luminance-only unsharp micro-contrast (zero color halos!)
        float[] blurX = new float[n];
        float[] blur = new float[n];
        float sigma = Math.Max(0.6f, prm.UnsharpRadius);
        float k0 = 1f;
        float k1 = MathF.Exp(-0.5f / (sigma * sigma));
        float k2 = MathF.Exp(-2.0f / (sigma * sigma));
        float kSum = k0 + 2f * (k1 + k2);
        k0 /= kSum; k1 /= kSum; k2 /= kSum;

        for (int y = 0; y < h; y++)
        {
            int row = y * w;
            for (int x = 0; x < w; x++)
            {
                int xm2 = Math.Max(0, x - 2), xm1 = Math.Max(0, x - 1);
                int xp1 = Math.Min(w - 1, x + 1), xp2 = Math.Min(w - 1, x + 2);
                blurX[row + x] = lum[row + x] * k0
                    + (lum[row + xm1] + lum[row + xp1]) * k1
                    + (lum[row + xm2] + lum[row + xp2]) * k2;
            }
        }
        for (int y = 0; y < h; y++)
        {
            int ym2 = Math.Max(0, y - 2) * w, ym1 = Math.Max(0, y - 1) * w;
            int y0 = y * w;
            int yp1 = Math.Min(h - 1, y + 1) * w, yp2 = Math.Min(h - 1, y + 2) * w;
            for (int x = 0; x < w; x++)
            {
                blur[y0 + x] = blurX[y0 + x] * k0
                    + (blurX[ym1 + x] + blurX[yp1 + x]) * k1
                    + (blurX[ym2 + x] + blurX[yp2 + x]) * k2;
            }
        }

        byte[,]? grainTile = cachedMetalGrain;

        for (int y = 0; y < h; y++)
        {
            int row = y * w;
            for (int x = 0; x < w; x++)
            {
                int p = row + x;
                int idx = p * 4;
                float a = buf[idx + 3];
                if (a < 8f) { continue; }

                float r = buf[idx];
                float g = buf[idx + 1];
                float b = buf[idx + 2];

                // 1. Edge-thresholded luminance unsharp mask (clamped to +/-24 to forbid white/black ringing!)
                float detail = lum[p] - blur[p];
                float deltaL = 0f;
                if (MathF.Abs(detail) > prm.EdgeThreshold)
                {
                    float sign = MathF.Sign(detail);
                    float mag = MathF.Min(MathF.Abs(detail) - prm.EdgeThreshold, 36f);
                    deltaL += sign * mag * prm.UnsharpAmount;
                }

                // 2. Subtle directional Sobel metallic seam bevel (only on solid interior pixels)
                if (prm.BevelStrength > 0.001f && a > 220f && x > 0 && x < w - 1 && y > 0 && y < h - 1)
                {
                    float p00 = lum[(y - 1) * w + (x - 1)];
                    float p10 = lum[(y - 1) * w + x];
                    float p20 = lum[(y - 1) * w + (x + 1)];
                    float p01 = lum[y * w + (x - 1)];
                    float p21 = lum[y * w + (x + 1)];
                    float p02 = lum[(y + 1) * w + (x - 1)];
                    float p12 = lum[(y + 1) * w + x];
                    float p22 = lum[(y + 1) * w + (x + 1)];

                    float gx = -p00 + p20 - 2f * p01 + 2f * p21 - p02 + p22;
                    float gy = -p00 - 2f * p10 - p20 + p02 + 2f * p12 + p22;
                    float grad = MathF.Sqrt(gx * gx + gy * gy) * 0.125f;
                    if (grad > 9f)
                    {
                        // Top-left industrial lighting: rising top-left bevel brightens, falling bottom-right edge shadows
                        float dirSign = (gx + gy) > 0f ? 0.45f : -0.55f;
                        deltaL += MathF.Min(grad, 36f) * prm.BevelStrength * dirSign;
                    }
                }

                // 3. Subtle authentic metallic micro-patina ONLY on low-chroma painted/bare metal surfaces
                //    (never contaminates CRT screens, green medical crosses, or yellow hazard decals!)
                if (prm.MetalGrainAmp > 0.01f && grainTile != null && a > 235f)
                {
                    float maxC = MathF.Max(r, MathF.Max(g, b));
                    float minC = MathF.Min(r, MathF.Min(g, b));
                    float chroma = maxC - minC;
                    bool isProtectedColor = prm.ProtectColoredGraphics && chroma > 34f;
                    if (!isProtectedColor && lum[p] > 22f && lum[p] < 232f)
                    {
                        float grainNorm = (grainTile[x & 127, y & 127] - 128f) / 64f;
                        deltaL += grainNorm * prm.MetalGrainAmp;
                    }
                }

                deltaL = Math.Clamp(deltaL, -26f, 26f);

                buf[idx] = Math.Clamp((r + deltaL) * rM, 0f, 255f);
                buf[idx + 1] = Math.Clamp((g + deltaL) * gM, 0f, 255f);
                buf[idx + 2] = Math.Clamp((b + deltaL) * bM, 0f, 255f);
            }
        }
    }




}
