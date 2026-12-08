#:package System.Drawing.Common@10.0.0
// Builds the app icon and logo from src/icon.png (a square PNG on a white background).
// - Makes the outer white background transparent (flood fill from the edges, so the white inside
//   the magnifier lens stays white) and un-blends the anti-aliased edge so there is no white halo.
// - Trims the margin, then writes a multi-size .ico (16-256 px) and PNG logos.
// Usage: dotnet run tools/make-icon.cs   (run from the repository root)
#pragma warning disable CA1416 // Windows-only tool
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

const string Source = "src/icon.png";
const string IcoOut = "src/SuperSearch.App/Assets/SuperSearch.ico";
const string AppLogoOut = "src/SuperSearch.App/Assets/logo.png";
const string DocsLogoOut = "docs/logo.png";
int[] sizes = [16, 20, 24, 32, 40, 48, 64, 96, 128, 256];

using var original = new Bitmap(Source);
var w = original.Width;
var h = original.Height;
var px = ReadPixels(original);

// 1. Background = near-white, unsaturated pixels connected to the image border.
bool NearWhite(int i)
{
    int b = px[i] & 0xFF, g = (px[i] >> 8) & 0xFF, r = (px[i] >> 16) & 0xFF;
    int min = Math.Min(r, Math.Min(g, b)), max = Math.Max(r, Math.Max(g, b));
    return min >= 225 && max - min <= 30;
}

var background = new bool[w * h];
var queue = new Queue<int>();
for (var x = 0; x < w; x++) { Seed(x); Seed((h - 1) * w + x); }
for (var y = 0; y < h; y++) { Seed(y * w); Seed(y * w + w - 1); }
while (queue.Count > 0)
{
    var i = queue.Dequeue();
    int x = i % w, y = i / w;
    if (x > 0) Seed(i - 1);
    if (x < w - 1) Seed(i + 1);
    if (y > 0) Seed(i - w);
    if (y < h - 1) Seed(i + w);
}

void Seed(int i)
{
    if (!background[i] && NearWhite(i))
    {
        background[i] = true;
        queue.Enqueue(i);
    }
}

// 2. The outer edge is the blue ring/handle blended with white: recover alpha against that blue.
var blue = DominantBlue();
var result = new int[w * h];
for (var i = 0; i < px.Length; i++)
{
    if (background[i])
    {
        result[i] = 0;
        continue;
    }

    if (TouchesBackground(i, 3))
    {
        int b = px[i] & 0xFF, g = (px[i] >> 8) & 0xFF, r = (px[i] >> 16) & 0xFF;
        var a = Math.Clamp(Math.Max((255.0 - r) / (255 - blue.R), Math.Max((255.0 - g) / (255 - blue.G), (255.0 - b) / Math.Max(1, 255 - blue.B))), 0, 1);
        result[i] = a >= 0.999 ? px[i] : ((int)(a * 255) << 24) | (blue.R << 16) | (blue.G << 8) | blue.B;
    }
    else
    {
        result[i] = px[i] | unchecked((int)0xFF000000);
    }
}

bool TouchesBackground(int i, int radius)
{
    int x0 = i % w, y0 = i / w;
    for (var dy = -radius; dy <= radius; dy++)
    {
        for (var dx = -radius; dx <= radius; dx++)
        {
            int x = x0 + dx, y = y0 + dy;
            if (x >= 0 && y >= 0 && x < w && y < h && background[y * w + x])
            {
                return true;
            }
        }
    }

    return false;
}

Color DominantBlue()
{
    var picks = new List<(int R, int G, int B)>();
    for (var i = 0; i < px.Length; i += 7)
    {
        int b = px[i] & 0xFF, g = (px[i] >> 8) & 0xFF, r = (px[i] >> 16) & 0xFF;
        if (b > 180 && r < 80 && g > 80 && g < 160)
        {
            picks.Add((r, g, b));
        }
    }

    int Median(Func<(int R, int G, int B), int> f) => picks.Select(f).OrderBy(v => v).ElementAt(picks.Count / 2);
    return Color.FromArgb(Median(p => p.R), Median(p => p.G), Median(p => p.B));
}

// 3. Trim to the artwork, square, with a small margin.
int minX = w, minY = h, maxX = 0, maxY = 0;
for (var i = 0; i < result.Length; i++)
{
    if (((result[i] >> 24) & 0xFF) > 8)
    {
        int x = i % w, y = i / w;
        minX = Math.Min(minX, x); maxX = Math.Max(maxX, x);
        minY = Math.Min(minY, y); maxY = Math.Max(maxY, y);
    }
}

var side = (int)(Math.Max(maxX - minX, maxY - minY) * 1.04);
var cx = (minX + maxX) / 2;
var cy = (minY + maxY) / 2;
using var cut = new Bitmap(w, h, PixelFormat.Format32bppArgb);
WritePixels(cut, result);
using var square = new Bitmap(side, side, PixelFormat.Format32bppArgb);
using (var gfx = Graphics.FromImage(square))
{
    gfx.Clear(Color.Transparent);
    gfx.DrawImage(cut, new Rectangle(0, 0, side, side), new Rectangle(cx - side / 2, cy - side / 2, side, side), GraphicsUnit.Pixel);
}

// 4. Write the icon (PNG-compressed entries) and logos.
byte[] Png(int size)
{
    using var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
    using (var gfx = Graphics.FromImage(bmp))
    {
        gfx.CompositingQuality = CompositingQuality.HighQuality;
        gfx.InterpolationMode = InterpolationMode.HighQualityBicubic;
        gfx.PixelOffsetMode = PixelOffsetMode.HighQuality;
        gfx.SmoothingMode = SmoothingMode.HighQuality;
        gfx.Clear(Color.Transparent);
        gfx.DrawImage(square, new Rectangle(0, 0, size, size));
    }

    using var ms = new MemoryStream();
    bmp.Save(ms, ImageFormat.Png);
    return ms.ToArray();
}

// Classic 32-bit DIB icon entry: BITMAPINFOHEADER (double height), bottom-up BGRA rows, then an all-zero
// 1-bit AND mask. Used below 256 px because older Windows image APIs cannot decode PNG entries there.
byte[] Dib(int size)
{
    using var src = new Bitmap(new MemoryStream(Png(size)));
    var pixels = ReadPixels(src);
    var maskStride = ((size + 31) / 32) * 4;
    using var ms = new MemoryStream();
    using var bw = new BinaryWriter(ms);
    bw.Write(40); bw.Write(size); bw.Write(size * 2); bw.Write((short)1); bw.Write((short)32);
    bw.Write(0); bw.Write(size * size * 4 + maskStride * size); bw.Write(0); bw.Write(0); bw.Write(0); bw.Write(0);
    for (var y = size - 1; y >= 0; y--)
    {
        for (var x = 0; x < size; x++)
        {
            bw.Write(pixels[y * size + x]); // little-endian ARGB int = B,G,R,A bytes
        }
    }

    bw.Write(new byte[maskStride * size]);
    bw.Flush();
    return ms.ToArray();
}

Directory.CreateDirectory(Path.GetDirectoryName(IcoOut)!);
var images = sizes.Select(s => (Size: s, Data: s >= 256 ? Png(s) : Dib(s))).ToList();
using (var ico = new BinaryWriter(File.Create(IcoOut)))
{
    ico.Write((short)0);
    ico.Write((short)1);
    ico.Write((short)images.Count);
    var offset = 6 + 16 * images.Count;
    foreach (var (size, data) in images)
    {
        ico.Write((byte)(size >= 256 ? 0 : size));
        ico.Write((byte)(size >= 256 ? 0 : size));
        ico.Write((byte)0);
        ico.Write((byte)0);
        ico.Write((short)1);
        ico.Write((short)32);
        ico.Write(data.Length);
        ico.Write(offset);
        offset += data.Length;
    }

    foreach (var (_, data) in images)
    {
        ico.Write(data);
    }
}

File.WriteAllBytes(AppLogoOut, Png(128));
File.WriteAllBytes(DocsLogoOut, Png(256));
Console.WriteLine($"Wrote {IcoOut} ({string.Join(", ", sizes)} px), {AppLogoOut}, {DocsLogoOut}. Edge colour {blue.R},{blue.G},{blue.B}; trimmed to {side}px.");

static int[] ReadPixels(Bitmap bmp)
{
    using var argb = bmp.Clone(new Rectangle(0, 0, bmp.Width, bmp.Height), PixelFormat.Format32bppArgb);
    var data = argb.LockBits(new Rectangle(0, 0, argb.Width, argb.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
    var pixels = new int[argb.Width * argb.Height];
    Marshal.Copy(data.Scan0, pixels, 0, pixels.Length);
    argb.UnlockBits(data);
    return pixels;
}

static void WritePixels(Bitmap bmp, int[] pixels)
{
    var data = bmp.LockBits(new Rectangle(0, 0, bmp.Width, bmp.Height), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
    Marshal.Copy(pixels, 0, data.Scan0, pixels.Length);
    bmp.UnlockBits(data);
}
