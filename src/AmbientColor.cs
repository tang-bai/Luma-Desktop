using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using Avalonia.Platform;

namespace Luma;

static class AmbientColor
{
    const int MaxCacheEntries = 200;
    const int HueBuckets = 24;
    static readonly ConcurrentDictionary<string, Color?> Cache = new();

    public static void ClearCache() => Cache.Clear();

    public static Task<Color?> ExtractAsync(string cacheKey, byte[] imageBytes)
    {
        if (string.IsNullOrEmpty(cacheKey) || imageBytes.Length == 0)
            return Task.FromResult<Color?>(null);

        if (Cache.TryGetValue(cacheKey, out var cached))
            return Task.FromResult(cached);

        return Task.Run(() =>
        {
            Color? extracted = null;
            try
            {
                extracted = DecodeDominantColor(imageBytes);
            }
            catch
            {
                extracted = null;
            }

            if (Cache.Count >= MaxCacheEntries)
                Cache.Clear();

            Cache[cacheKey] = extracted;
            return extracted;
        });
    }

    static Color? DecodeDominantColor(byte[] imageBytes)
    {
        using var ms = new MemoryStream(imageBytes, writable: false);
        using var bmp = WriteableBitmap.DecodeToWidth(ms, 32);
        using var fb = bmp.Lock();

        int width = fb.Size.Width;
        int height = fb.Size.Height;
        int stride = fb.RowBytes;
        if (width <= 0 || height <= 0 || stride <= 0)
            return null;

        bool isBgra = fb.Format == PixelFormats.Bgra8888;
        bool isRgba = fb.Format == PixelFormats.Rgba8888;
        if (!isBgra && !isRgba)
            return null;

        int totalBytes = stride * height;
        byte[] buffer = new byte[totalBytes];
        Marshal.Copy(fb.Address, buffer, 0, totalBytes);

        double[] bucketWeight = new double[HueBuckets];
        double[] sumR = new double[HueBuckets];
        double[] sumG = new double[HueBuckets];
        double[] sumB = new double[HueBuckets];

        for (int y = 0; y < height; y++)
        {
            int row = y * stride;
            for (int x = 0; x < width; x++)
            {
                int i = row + x * 4;
                if (i + 3 >= totalBytes) break;

                byte a = buffer[i + 3];
                if (a < 128) continue;

                byte r = isBgra ? buffer[i + 2] : buffer[i];
                byte g = buffer[i + 1];
                byte b = isBgra ? buffer[i] : buffer[i + 2];

                RgbToHsl(r, g, b, out double h, out double s, out double l);
                if (l < 0.08 || l > 0.90 || s < 0.14) continue;

                int bin = (int)(h / (360.0 / HueBuckets)) % HueBuckets;
                if (bin < 0) bin += HueBuckets;

                // Favor richer, mid-luminance hues without letting neon specks dominate
                double midBias = 1.0 - Math.Abs(l - 0.5) * 0.9;
                double w = s * midBias;
                bucketWeight[bin] += w;
                sumR[bin] += r * w;
                sumG[bin] += g * w;
                sumB[bin] += b * w;
            }
        }

        int best = -1;
        double bestWeight = 0;
        for (int i = 0; i < HueBuckets; i++)
        {
            if (bucketWeight[i] > bestWeight)
            {
                bestWeight = bucketWeight[i];
                best = i;
            }
        }

        if (best < 0 || bestWeight <= 0)
            return null;

        byte avgR = (byte)Math.Clamp(Math.Round(sumR[best] / bestWeight), 0, 255);
        byte avgG = (byte)Math.Clamp(Math.Round(sumG[best] / bestWeight), 0, 255);
        byte avgB = (byte)Math.Clamp(Math.Round(sumB[best] / bestWeight), 0, 255);
        return Color.FromArgb(255, avgR, avgG, avgB);
    }

    public static Color NormalizeForMode(Color raw, bool light)
    {
        RgbToHsl(raw.R, raw.G, raw.B, out double h, out double s, out double l);
        if (light)
        {
            s = Math.Clamp(s, 0.22, 0.42);
            l = Math.Clamp(l, 0.76, 0.86);
        }
        else
        {
            s = Math.Clamp(s, 0.30, 0.55);
            l = Math.Clamp(l, 0.24, 0.36);
        }
        return HslToRgb(h, s, l);
    }

    public static RadialGradientBrush CreateAmbientGlow(Color mood, bool light)
    {
        var c = NormalizeForMode(mood, light);
        byte centerAlpha = light ? (byte)46 : (byte)61;   // ~0.18 light / ~0.24 dark
        byte midAlpha = (byte)(centerAlpha * 0.40);

        return new RadialGradientBrush
        {
            Center = new RelativePoint(0.22, 0.14, RelativeUnit.Relative),
            GradientOrigin = new RelativePoint(0.22, 0.14, RelativeUnit.Relative),
            RadiusX = new RelativeScalar(0.85, RelativeUnit.Relative),
            RadiusY = new RelativeScalar(0.85, RelativeUnit.Relative),
            GradientStops = new GradientStops
            {
                new GradientStop(Color.FromArgb(centerAlpha, c.R, c.G, c.B), 0.0),
                new GradientStop(Color.FromArgb(midAlpha, c.R, c.G, c.B), 0.48),
                new GradientStop(Color.FromArgb(0, c.R, c.G, c.B), 1.0),
            }
        };
    }

    static void RgbToHsl(byte rb, byte gb, byte bb, out double h, out double s, out double l)
    {
        double r = rb / 255.0;
        double g = gb / 255.0;
        double b = bb / 255.0;
        double max = Math.Max(r, Math.Max(g, b));
        double min = Math.Min(r, Math.Min(g, b));
        double d = max - min;
        l = (max + min) * 0.5;

        if (d < 1e-6)
        {
            h = 0;
            s = 0;
            return;
        }

        s = l > 0.5 ? d / (2.0 - max - min) : d / (max + min);
        if (max == r) h = (g - b) / d + (g < b ? 6.0 : 0.0);
        else if (max == g) h = (b - r) / d + 2.0;
        else h = (r - g) / d + 4.0;
        h *= 60.0;
    }

    static Color HslToRgb(double h, double s, double l)
    {
        h = ((h % 360.0) + 360.0) % 360.0;
        double c = (1.0 - Math.Abs(2.0 * l - 1.0)) * s;
        double x = c * (1.0 - Math.Abs((h / 60.0) % 2.0 - 1.0));
        double m = l - c * 0.5;

        double r, g, b;
        if (h < 60) { r = c; g = x; b = 0; }
        else if (h < 120) { r = x; g = c; b = 0; }
        else if (h < 180) { r = 0; g = c; b = x; }
        else if (h < 240) { r = 0; g = x; b = c; }
        else if (h < 300) { r = x; g = 0; b = c; }
        else { r = c; g = 0; b = x; }

        static byte ToByte(double v) => (byte)Math.Clamp(Math.Round(v * 255.0), 0, 255);
        return Color.FromArgb(255, ToByte(r + m), ToByte(g + m), ToByte(b + m));
    }
}
