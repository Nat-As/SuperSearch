namespace SuperSearch.Core.Ocr;

/// <summary>An 8-bit grayscale image (0 = black, 255 = white), row-major, no padding.</summary>
public sealed record GrayImage(byte[] Pixels, int Width, int Height)
{
    /// <summary>
    /// Converts premultiplied BGRA to gray, compositing over white so that dark text on a
    /// transparent background stays dark (a naive conversion would make it black on black).
    /// </summary>
    public static GrayImage FromPremultipliedBgra(byte[] bgra, int width, int height)
    {
        var gray = new byte[width * height];
        for (int i = 0, p = 0; i < gray.Length; i++, p += 4)
        {
            int b = bgra[p], g = bgra[p + 1], r = bgra[p + 2], a = bgra[p + 3];
            var luma = (r * 299 + g * 587 + b * 114) / 1000; // premultiplied: already scaled by alpha
            gray[i] = (byte)Math.Min(255, luma + 255 - a);
        }

        return new GrayImage(gray, width, height);
    }

    /// <summary>Stretches contrast so the darkest 0.2% maps to black and the lightest 0.2% to white.
    /// Returns null when the image already uses the full range or is (nearly) blank.</summary>
    public GrayImage? Stretched()
    {
        var histogram = new int[256];
        foreach (var v in Pixels)
        {
            histogram[v]++;
        }

        var cut = Pixels.Length / 500;
        int lo = 0, hi = 255, seen = 0;
        for (; lo < 255; lo++)
        {
            seen += histogram[lo];
            if (seen > cut)
            {
                break;
            }
        }

        seen = 0;
        for (; hi > 0; hi--)
        {
            seen += histogram[hi];
            if (seen > cut)
            {
                break;
            }
        }

        if (hi - lo < 12 || (lo <= 8 && hi >= 247))
        {
            return null;
        }

        var map = new byte[256];
        for (var v = 0; v < 256; v++)
        {
            map[v] = (byte)Math.Clamp((v - lo) * 255 / (hi - lo), 0, 255);
        }

        var result = new byte[Pixels.Length];
        for (var i = 0; i < result.Length; i++)
        {
            result[i] = map[Pixels[i]];
        }

        return this with { Pixels = result };
    }

    /// <summary>Doubles the size with bilinear interpolation (small text is read better when larger).</summary>
    public GrayImage Upscaled2x()
    {
        int w = Width * 2, h = Height * 2;
        var result = new byte[w * h];
        for (var y = 0; y < h; y++)
        {
            var sy = Math.Max(0, (y - 0.5) / 2);
            var y0 = Math.Min((int)sy, Height - 1);
            var y1 = Math.Min(y0 + 1, Height - 1);
            var fy = sy - y0;
            for (var x = 0; x < w; x++)
            {
                var sx = Math.Max(0, (x - 0.5) / 2);
                var x0 = Math.Min((int)sx, Width - 1);
                var x1 = Math.Min(x0 + 1, Width - 1);
                var fx = sx - x0;
                var top = Pixels[y0 * Width + x0] * (1 - fx) + Pixels[y0 * Width + x1] * fx;
                var bottom = Pixels[y1 * Width + x0] * (1 - fx) + Pixels[y1 * Width + x1] * fx;
                result[y * w + x] = (byte)(top * (1 - fy) + bottom * fy + 0.5);
            }
        }

        return new GrayImage(result, w, h);
    }

    /// <summary>Rotates clockwise by 90, 180 or 270 degrees.</summary>
    public GrayImage Rotated(int degrees)
    {
        if (degrees == 180)
        {
            var flipped = new byte[Pixels.Length];
            for (var i = 0; i < flipped.Length; i++)
            {
                flipped[i] = Pixels[Pixels.Length - 1 - i];
            }

            return this with { Pixels = flipped };
        }

        int w = Height, h = Width;
        var result = new byte[Pixels.Length];
        for (var y = 0; y < Height; y++)
        {
            for (var x = 0; x < Width; x++)
            {
                var (nx, ny) = degrees == 90 ? (Height - 1 - y, x) : (y, Width - 1 - x);
                result[ny * w + nx] = Pixels[y * Width + x];
            }
        }

        return new GrayImage(result, w, h);
    }
}
