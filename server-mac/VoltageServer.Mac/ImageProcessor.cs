using System.Runtime.InteropServices;
using SkiaSharp;

namespace VoltageServer.Mac;

/// <summary>
/// The same photo clean-up as the Windows server, with SkiaSharp: any image becomes an opaque JPEG on a
/// white background, cropped to the product and at most 600 px. On macOS, formats Skia can't read (HEIC
/// from iPhones, AVIF, TIFF…) are converted with the built-in <c>sips</c> tool first.
/// </summary>
internal static class ImageProcessor
{
    public sealed record Result(byte[] Jpeg, int Width, int Height, int SourceWidth, int SourceHeight, string AccentColor);

    private const int MaxSide = 600;
    private const int WorkSide = 1000;

    public static Result Process(byte[] input, bool cleanBackground)
    {
        using var src = Decode(input);
        var (px, w, h) = RenderOnWhite(src, WorkSide);
        if (cleanBackground) WhitenBackground(px, w, h);
        (px, w, h) = Trim(px, w, h);
        using var trimmed = FromPixels(px, w, h);
        var (finalPx, fw, fh) = RenderOnWhite(trimmed, MaxSide);
        using var final = FromPixels(finalPx, fw, fh);
        using var image = SKImage.FromBitmap(final);
        using var data = image.Encode(SKEncodedImageFormat.Jpeg, 90);
        return new Result(data.ToArray(), fw, fh, src.Width, src.Height, DominantColor(finalPx, fw, fh));
    }

    public static SKBitmap Decode(byte[] input)
    {
        var bmp = DecodeOriented(input);
        if (bmp != null) return bmp;
        if (OperatingSystem.IsMacOS() && ConvertWithSips(input) is { } png && DecodeOriented(png) is { } converted) return converted;
        throw new InvalidOperationException("That file isn't an image Voltage Server can open. Try saving it as JPG or PNG.");
    }

    /// <summary>Decodes and applies the EXIF orientation, so phone photos aren't sideways.</summary>
    private static SKBitmap? DecodeOriented(byte[] input)
    {
        using var codec = SKCodec.Create(new MemoryStream(input));
        if (codec == null) return null;
        var info = new SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        var bmp = new SKBitmap(info);
        var result = codec.GetPixels(info, bmp.GetPixels());
        if (result is not (SKCodecResult.Success or SKCodecResult.IncompleteInput)) { bmp.Dispose(); return null; }
        var origin = codec.EncodedOrigin;
        if (origin == SKEncodedOrigin.TopLeft) return bmp;

        var swap = origin is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;
        var rotated = new SKBitmap(new SKImageInfo(swap ? bmp.Height : bmp.Width, swap ? bmp.Width : bmp.Height, SKColorType.Bgra8888, SKAlphaType.Premul));
        using (var canvas = new SKCanvas(rotated))
        {
            canvas.Clear(SKColors.Transparent);
            float w = bmp.Width, h = bmp.Height;
            // x' = a·x + b·y + c,  y' = d·x + e·y + f  (EXIF orientations 2–8)
            var m = origin switch
            {
                SKEncodedOrigin.TopRight => new SKMatrix(-1, 0, w, 0, 1, 0, 0, 0, 1),
                SKEncodedOrigin.BottomRight => new SKMatrix(-1, 0, w, 0, -1, h, 0, 0, 1),
                SKEncodedOrigin.BottomLeft => new SKMatrix(1, 0, 0, 0, -1, h, 0, 0, 1),
                SKEncodedOrigin.LeftTop => new SKMatrix(0, 1, 0, 1, 0, 0, 0, 0, 1),
                SKEncodedOrigin.RightTop => new SKMatrix(0, -1, h, 1, 0, 0, 0, 0, 1),
                SKEncodedOrigin.RightBottom => new SKMatrix(0, -1, h, -1, 0, w, 0, 0, 1),
                SKEncodedOrigin.LeftBottom => new SKMatrix(0, 1, 0, -1, 0, w, 0, 0, 1),
                _ => SKMatrix.Identity,
            };
            canvas.SetMatrix(m);
            canvas.DrawBitmap(bmp, 0, 0);
        }
        bmp.Dispose();
        return rotated;
    }

    /// <summary>macOS only: converts any image macOS can open to PNG with /usr/bin/sips.</summary>
    private static byte[]? ConvertWithSips(byte[] input)
    {
        var dir = Path.Combine(Path.GetTempPath(), "voltage-img-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var inPath = Path.Combine(dir, "in");
            var outPath = Path.Combine(dir, "out.png");
            File.WriteAllBytes(inPath, input);
            var psi = new System.Diagnostics.ProcessStartInfo("/usr/bin/sips") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var a in new[] { "-s", "format", "png", inPath, "--out", outPath }) psi.ArgumentList.Add(a);
            using var p = System.Diagnostics.Process.Start(psi)!;
            p.StandardOutput.ReadToEnd();
            p.StandardError.ReadToEnd();
            p.WaitForExit(30_000);
            return p.ExitCode == 0 && File.Exists(outPath) ? File.ReadAllBytes(outPath) : null;
        }
        catch { return null; }
        finally { try { Directory.Delete(dir, true); } catch { /* temp */ } }
    }

    private static SKBitmap FromPixels(byte[] px, int w, int h)
    {
        var bmp = new SKBitmap(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul));
        var dst = bmp.GetPixels();
        if (bmp.RowBytes == w * 4) Marshal.Copy(px, 0, dst, px.Length);
        else for (var y = 0; y < h; y++) Marshal.Copy(px, y * w * 4, dst + y * bmp.RowBytes, w * 4);
        return bmp;
    }

    /// <summary>Draws the image scaled to fit <paramref name="maxSide"/> on an opaque white canvas (BGRA bytes).</summary>
    private static (byte[] Px, int W, int H) RenderOnWhite(SKBitmap src, int maxSide)
    {
        var scale = Math.Min(1.0, maxSide / (double)Math.Max(src.Width, src.Height));
        var w = Math.Max(1, (int)Math.Round(src.Width * scale));
        var h = Math.Max(1, (int)Math.Round(src.Height * scale));
        using var target = new SKBitmap(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul));
        using (var canvas = new SKCanvas(target))
        using (var image = SKImage.FromBitmap(src))
        {
            canvas.Clear(SKColors.White);
            canvas.DrawImage(image, new SKRect(0, 0, w, h), new SKSamplingOptions(SKCubicResampler.Mitchell));
        }
        var px = new byte[w * h * 4];
        var ptr = target.GetPixels();
        if (target.RowBytes == w * 4) Marshal.Copy(ptr, px, 0, px.Length);
        else for (var y = 0; y < h; y++) Marshal.Copy(ptr + y * target.RowBytes, px, y * w * 4, w * 4);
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
        if (white > border.Count * 0.9) return;
        if (light + white > border.Count * 0.8) isBackground = p => Min(p) >= 200 && Spread(p) <= 18;
        else if (dark > border.Count * 0.8) isBackground = p => Max(p) <= 45;
        else return;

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
            if (mx < 60 || mx - mn < 0.35 * mx) continue;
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
