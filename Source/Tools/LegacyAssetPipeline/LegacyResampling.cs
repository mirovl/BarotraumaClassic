using System;

using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;

namespace LegacyAssetPipeline;

internal static class LegacyResampling
{
    public static bool GenerateLegacyRadialLightTexture(string legacyContentDir, string legacyOutDir)
    {
        string srcPath = Path.Combine(legacyContentDir, "Lights", "light.png");
        if (!File.Exists(srcPath)) { return false; }

        string dstPath = Path.Combine(legacyOutDir, "Adapted", "Lights", "pointlight_legacy.png");
        Directory.CreateDirectory(Path.GetDirectoryName(dstPath)!);

        using var srcBmp = new Bitmap(srcPath);
        float[] srcRgba = ReadRgbaFloat(srcBmp, new Rectangle(0, 0, srcBmp.Width, srcBmp.Height));
        const int targetSize = 1024;
        float[] dstRgba = ResampleLanczos3(srcRgba, srcBmp.Width, srcBmp.Height, targetSize, targetSize);

        // Enforce perfectly smooth radial zero boundary at edges (prevents faint square border on additive quad)
        float half = targetSize * 0.5f;
        for (int y = 0; y < targetSize; y++)
        {
            float dy = (y + 0.5f - half) / half;
            for (int x = 0; x < targetSize; x++)
            {
                float dx = (x + 0.5f - half) / half;
                float r = MathF.Sqrt(dx * dx + dy * dy);
                int idx = (y * targetSize + x) * 4;
                if (r >= 0.99f)
                {
                    dstRgba[idx] = 0f;
                    dstRgba[idx + 1] = 0f;
                    dstRgba[idx + 2] = 0f;
                }
                else if (r > 0.88f)
                {
                    float fade = 1f - (r - 0.88f) / 0.11f;
                    fade = fade * fade * (3f - 2f * fade);
                    dstRgba[idx] *= fade;
                    dstRgba[idx + 1] *= fade;
                    dstRgba[idx + 2] *= fade;
                }
                dstRgba[idx + 3] = 255f;
            }
        }

        using var outBmp = WriteRgbaFloat(dstRgba, targetSize, targetSize);
        outBmp.Save(dstPath, ImageFormat.Png);
        return true;
    }

    internal static float Lanczos3(float x)
    {
        x = MathF.Abs(x);
        if (x < 1e-5f) { return 1f; }
        if (x >= 3f) { return 0f; }
        float px = MathF.PI * x;
        return (MathF.Sin(px) / px) * (MathF.Sin(px / 3f) / (px / 3f));
    }

    internal static float[] ResampleLanczos3(float[] src, int sw, int sh, int dw, int dh)
    {
        // Separable Horizontal -> Vertical Lanczos-3 (O(N * 6) — super fast & crisp!)
        float[] mid = new float[dw * sh * 4];
        float scaleX = (float)sw / dw;
        float supportX = scaleX > 1f ? 3f * scaleX : 3f;
        float invScaleX = scaleX > 1f ? 1f / scaleX : 1f;

        Span<float> stackWeights = stackalloc float[64];
        for (int x = 0; x < dw; x++)
        {
            float center = (x + 0.5f) * scaleX - 0.5f;
            int left = Math.Max(0, (int)MathF.Floor(center - supportX));
            int right = Math.Min(sw - 1, (int)MathF.Ceiling(center + supportX));
            int count = right - left + 1;
            Span<float> weights = count <= 64 ? stackWeights.Slice(0, count) : new float[count];
            float wSum = 0f;
            for (int k = 0; k < count; k++)
            {
                float w = Lanczos3((left + k - center) * invScaleX);
                weights[k] = w;
                wSum += w;
            }
            float invW = wSum > 1e-6f ? 1f / wSum : 1f;

            for (int y = 0; y < sh; y++)
            {
                float r = 0f, g = 0f, b = 0f, a = 0f;
                int rowOff = y * sw;
                for (int k = 0; k < count; k++)
                {
                    float w = weights[k] * invW;
                    int si = (rowOff + left + k) * 4;
                    r += src[si] * w;
                    g += src[si + 1] * w;
                    b += src[si + 2] * w;
                    a += src[si + 3] * w;
                }
                int mi = (y * dw + x) * 4;
                mid[mi] = Math.Clamp(r, 0f, 255f);
                mid[mi + 1] = Math.Clamp(g, 0f, 255f);
                mid[mi + 2] = Math.Clamp(b, 0f, 255f);
                mid[mi + 3] = Math.Clamp(a, 0f, 255f);
            }
        }

        float[] dst = new float[dw * dh * 4];
        float scaleY = (float)sh / dh;
        float supportY = scaleY > 1f ? 3f * scaleY : 3f;
        float invScaleY = scaleY > 1f ? 1f / scaleY : 1f;

        for (int y = 0; y < dh; y++)
        {
            float center = (y + 0.5f) * scaleY - 0.5f;
            int top = Math.Max(0, (int)MathF.Floor(center - supportY));
            int bot = Math.Min(sh - 1, (int)MathF.Ceiling(center + supportY));
            int count = bot - top + 1;
            Span<float> weights = count <= 64 ? stackWeights.Slice(0, count) : new float[count];
            float wSum = 0f;
            for (int k = 0; k < count; k++)
            {
                float w = Lanczos3((top + k - center) * invScaleY);
                weights[k] = w;
                wSum += w;
            }
            float invW = wSum > 1e-6f ? 1f / wSum : 1f;

            for (int x = 0; x < dw; x++)
            {
                float r = 0f, g = 0f, b = 0f, a = 0f;
                for (int k = 0; k < count; k++)
                {
                    float w = weights[k] * invW;
                    int mi = ((top + k) * dw + x) * 4;
                    r += mid[mi] * w;
                    g += mid[mi + 1] * w;
                    b += mid[mi + 2] * w;
                    a += mid[mi + 3] * w;
                }
                int di = (y * dw + x) * 4;
                dst[di] = Math.Clamp(r, 0f, 255f);
                dst[di + 1] = Math.Clamp(g, 0f, 255f);
                dst[di + 2] = Math.Clamp(b, 0f, 255f);
                dst[di + 3] = Math.Clamp(a, 0f, 255f);
            }
        }

        return dst;
    }

    internal static float[] ReadRgbaFloat(Bitmap bmp, Rectangle rect)
    {
        int w = rect.Width;
        int h = rect.Height;
        float[] rgba = new float[w * h * 4];

        BitmapData data = bmp.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            int rowBytes = w * 4;
            byte[] row = new byte[rowBytes];
            for (int y = 0; y < h; y++)
            {
                Marshal.Copy(IntPtr.Add(data.Scan0, y * data.Stride), row, 0, rowBytes);
                int dstRow = y * w * 4;
                for (int x = 0; x < w; x++)
                {
                    int si = x * 4;
                    int di = dstRow + x * 4;
                    rgba[di] = row[si + 2];     // R
                    rgba[di + 1] = row[si + 1]; // G
                    rgba[di + 2] = row[si];     // B
                    rgba[di + 3] = row[si + 3]; // A
                }
            }
        }
        finally
        {
            bmp.UnlockBits(data);
        }
        return rgba;
    }

    internal static Bitmap WriteRgbaFloat(float[] rgba, int w, int h)
    {
        var bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        BitmapData data = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
        try
        {
            int rowBytes = w * 4;
            byte[] row = new byte[rowBytes];
            for (int y = 0; y < h; y++)
            {
                int srcRow = y * w * 4;
                for (int x = 0; x < w; x++)
                {
                    int si = srcRow + x * 4;
                    int di = x * 4;
                    row[di] = (byte)Math.Clamp((int)MathF.Round(rgba[si + 2]), 0, 255);     // B
                    row[di + 1] = (byte)Math.Clamp((int)MathF.Round(rgba[si + 1]), 0, 255); // G
                    row[di + 2] = (byte)Math.Clamp((int)MathF.Round(rgba[si]), 0, 255);     // R
                    row[di + 3] = (byte)Math.Clamp((int)MathF.Round(rgba[si + 3]), 0, 255); // A
                }
                Marshal.Copy(row, 0, IntPtr.Add(data.Scan0, y * data.Stride), rowBytes);
            }
        }
        finally
        {
            bmp.UnlockBits(data);
        }
        return bmp;
    }
}
