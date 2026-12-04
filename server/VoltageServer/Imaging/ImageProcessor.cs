using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace VoltageServer.Imaging;

/// <summary>
/// Turns any image Windows can decode (JPEG, PNG, WebP, AVIF/HEIC, BMP, GIF…) into what the app
/// expects: an opaque JPEG on a white background, cropped to the product and at most 600 px.
/// </summary>
public static class ImageProcessor
{
    public sealed record Result(byte[] Jpeg, BitmapSource Preview, string AccentColor);

    private const int MaxSide = 600;
    private const int WorkSide = 1000;

    public static Result Process(byte[] input, bool cleanBackground)
    {
        var src = Decode(input);
        // 1. Flatten transparency onto white at a working size.
        var (px, w, h) = RenderOnWhite(src, WorkSide);
        // 2. Studio-grey or black (lost transparency) backgrounds -> white.
        if (cleanBackground) WhitenBackground(px, w, h);
        // 3. Crop the empty white margins, keeping a small border.
        (px, w, h) = Trim(px, w, h);
        // 4. Final size and JPEG encoding.
        var bmp = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, px, w * 4);
        var (finalPx, fw, fh) = RenderOnWhite(bmp, MaxSide);
        var final = BitmapSource.Create(fw, fh, 96, 96, PixelFormats.Bgra32, null, finalPx, fw * 4);
        final.Freeze();
        var enc = new JpegBitmapEncoder { QualityLevel = 90 };
        enc.Frames.Add(BitmapFrame.Create(final));
        using var ms = new MemoryStream();
        enc.Save(ms);
        return new Result(ms.ToArray(), final, DominantColor(finalPx, fw, fh));
    }

    public static BitmapSource Decode(byte[] input)
    {
        try
        {
            var dec = BitmapDecoder.Create(new MemoryStream(input), BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            return dec.Frames[0];
        }
        catch (Exception e)
        {
            throw new InvalidOperationException("That file isn't an image Windows can open (" + e.Message + ")", e);
        }
    }

    /// <summary>Draws the image scaled to fit <paramref name="maxSide"/> on an opaque white canvas.</summary>
    private static (byte[] Px, int W, int H) RenderOnWhite(BitmapSource src, int maxSide)
    {
        var scale = Math.Min(1.0, maxSide / (double)Math.Max(src.PixelWidth, src.PixelHeight));
        var w = Math.Max(1, (int)Math.Round(src.PixelWidth * scale));
        var h = Math.Max(1, (int)Math.Round(src.PixelHeight * scale));
        var dv = new DrawingVisual();
        RenderOptions.SetBitmapScalingMode(dv, BitmapScalingMode.HighQuality);
        using (var dc = dv.RenderOpen())
        {
            dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, w, h));
            dc.DrawImage(src, new Rect(0, 0, w, h));
        }
        var rt = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        rt.Render(dv);
        var px = new byte[w * h * 4];
        rt.CopyPixels(px, w * 4, 0);
        return (px, w, h);
    }

    /// <summary>
    /// If the border of the image is a uniform light-grey or black background, flood-fills it
    /// (only pixels connected to the edge) with white. The product itself is left alone.
    /// </summary>
    private static void WhitenBackground(byte[] px, int w, int h)
    {
        var border = new List<(int B, int G, int R)>();
        for (var x = 0; x < w; x++) { border.Add(At(px, w, x, 0)); border.Add(At(px, w, x, h - 1)); }
        for (var y = 0; y < h; y++) { border.Add(At(px, w, 0, y)); border.Add(At(px, w, w - 1, y)); }
        var light = border.Count(p => Min(p) >= 200 && Spread(p) <= 18);
        var dark = border.Count(p => Max(p) <= 45);
        var white = border.Count(p => Min(p) >= 248);
        Func<(int B, int G, int R), bool> isBackground;
        if (white > border.Count * 0.9) return;                       // already white
        if (light + white > border.Count * 0.8) isBackground = p => Min(p) >= 200 && Spread(p) <= 18;
        else if (dark > border.Count * 0.8) isBackground = p => Max(p) <= 45;
        else return;                                                   // busy photo: leave it

        var seen = new bool[w * h];
        var stack = new Stack<int>();
        for (var x = 0; x < w; x++) { stack.Push(x); stack.Push((h - 1) * w + x); }
        for (var y = 0; y < h; y++) { stack.Push(y * w); stack.Push(y * w + w - 1); }
        while (stack.Count > 0)
        {
            var p = stack.Pop();
            if (seen[p]) continue;
            seen[p] = true;
            int x = p % w, y = p / w;
            if (!isBackground(At(px, w, x, y))) continue;
            var i = p * 4;
            px[i] = px[i + 1] = px[i + 2] = 255;
            if (x > 0) stack.Push(p - 1);
            if (x < w - 1) stack.Push(p + 1);
            if (y > 0) stack.Push(p - w);
            if (y < h - 1) stack.Push(p + w);
        }
    }

    private static (byte[] Px, int W, int H) Trim(byte[] px, int w, int h)
    {
        int minX = w, minY = h, maxX = -1, maxY = -1;
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
            {
                if (Min(At(px, w, x, y)) >= 245) continue;
                if (x < minX) minX = x;
                if (x > maxX) maxX = x;
                if (y < minY) minY = y;
                if (y > maxY) maxY = y;
            }
        if (maxX < 0) return (px, w, h);
        int cw = maxX - minX + 1, ch = maxY - minY + 1;
        var pad = (int)(Math.Max(cw, ch) * 0.04);
        int ow = cw + 2 * pad, oh = ch + 2 * pad;
        var outPx = new byte[ow * oh * 4];
        Array.Fill(outPx, (byte)255);
        for (var y = 0; y < ch; y++)
            Buffer.BlockCopy(px, ((minY + y) * w + minX) * 4, outPx, ((pad + y) * ow + pad) * 4, cw * 4);
        return (outPx, ow, oh);
    }

    /// <summary>The most common strong colour in the image, used as the drink's accent colour.</summary>
    private static string DominantColor(byte[] px, int w, int h)
    {
        var bins = new (long R, long G, long B, int N)[12];
        for (var i = 0; i < w * h; i++)
        {
            int b = px[i * 4], g = px[i * 4 + 1], r = px[i * 4 + 2];
            int mx = Math.Max(r, Math.Max(g, b)), mn = Math.Min(r, Math.Min(g, b));
            if (mx < 60 || mx - mn < 0.35 * mx) continue; // too dark or too grey
            var hue = Hue(r, g, b, mx, mn);
            var k = (int)(hue / 30) % 12;
            bins[k] = (bins[k].R + r, bins[k].G + g, bins[k].B + b, bins[k].N + 1);
        }
        var best = bins.MaxBy(x => x.N);
        if (best.N < w * h * 0.01) return "#888888";
        return $"#{best.R / best.N:X2}{best.G / best.N:X2}{best.B / best.N:X2}";
    }

    private static double Hue(int r, int g, int b, int mx, int mn)
    {
        double d = mx - mn;
        double hue = mx == r ? (g - b) / d % 6 : mx == g ? (b - r) / d + 2 : (r - g) / d + 4;
        hue *= 60;
        return hue < 0 ? hue + 360 : hue;
    }

    private static (int B, int G, int R) At(byte[] px, int w, int x, int y)
    {
        var i = (y * w + x) * 4;
        return (px[i], px[i + 1], px[i + 2]);
    }

    private static int Min((int B, int G, int R) p) => Math.Min(p.B, Math.Min(p.G, p.R));
    private static int Max((int B, int G, int R) p) => Math.Max(p.B, Math.Max(p.G, p.R));
    private static int Spread((int B, int G, int R) p) => Max(p) - Min(p);
}
