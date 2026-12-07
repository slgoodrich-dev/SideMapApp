using System.Globalization;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace SideMapApp;

/// <summary>
/// One layer of a HandyNotes pin's picture: its file (a game file's ID, or a path), its crop as shares of the file's
/// picture, a color it's multiplied by, its size against the pin, and how it's drawn: 'n' as it is, 'r' cut round,
/// 'a' a glow added on.
/// </summary>
public sealed record HandyLayer(string File, double Left, double Right, double Top, double Bottom, Color Color,
    double Share, char Mode);

/// <summary>
/// A HandyNotes pin's picture as the addon names it: "h:&lt;scale&gt;;&lt;layer&gt;;&lt;layer&gt;...", bottom layer
/// first, each layer "&lt;file&gt;,&lt;left&gt;,&lt;right&gt;,&lt;top&gt;,&lt;bottom&gt;,&lt;rrggbbaa&gt;,&lt;share&gt;,&lt;mode&gt;".
/// Scale is HandyNotes' for the pin (its icon scale times the plugin's), so the pin is 12 x scale across, as HandyNotes
/// draws it. It comes off the screen, where anything could draw, so a file is a number or a path of letters, digits,
/// _, -, \ and / only: nothing that could leave the folder it's looked for in.
/// </summary>
public sealed record HandyPicture(double Scale, IReadOnlyList<HandyLayer> Layers)
{
    const int Unit = 64; // pixels across the pin, as drawn

    /// <summary>The picture a reference names, or null when it isn't one this app trusts.</summary>
    public static HandyPicture? Parse(string reference)
    {
        if (!reference.StartsWith("h:")) return null;
        var parts = reference[2..].Split(';');
        if (parts.Length is < 2 or > 5 || !Number(parts[0], out double scale) || scale is <= 0 or > 10) return null;
        var layers = new List<HandyLayer>();
        foreach (var part in parts.Skip(1))
        {
            var f = part.Split(',');
            if (f.Length != 8 || !Trusted(f[0])) return null;
            var crop = new double[4];
            for (int i = 0; i < 4; i++)
                if (!Number(f[i + 1], out crop[i]) || crop[i] is < -1 or > 2) return null;
            if (f[5].Length != 8 || !uint.TryParse(f[5], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint rgba)
                || !Number(f[6], out double share) || share is <= 0 or > 4 || f[7] is not ("n" or "r" or "a"))
                return null;
            var color = Color.FromArgb((byte)rgba, (byte)(rgba >> 24), (byte)(rgba >> 16), (byte)(rgba >> 8));
            layers.Add(new HandyLayer(f[0], crop[0], crop[1], crop[2], crop[3], color, share, f[7][0]));
        }
        return new HandyPicture(scale, layers);
    }

    /// <summary>
    /// Whether a file named off the screen can be looked for: a path of letters, digits, _, -, \ and / only, so
    /// nothing that could leave the folder it's looked for in.
    /// </summary>
    public static bool Trusted(string file) =>
        file.Length is > 0 and <= 200 && file.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '\\' or '/');

    static bool Number(string text, out double value) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && double.IsFinite(value);

    /// <summary>How far it reaches against the pin: its largest layer (a glow reaches past the pin).</summary>
    public double Reach => Layers.Max(l => l.Share);

    /// <summary>
    /// The picture, BGRA, from each layer's file's pixels: each cropped, colored, sized and laid over the last, in the
    /// middle. Null when a file isn't there (a game picture still loading, say).
    /// </summary>
    public (byte[] Bgra, int W, int H)? Draw(Func<string, (byte[] Bgra, int W, int H)?> file)
    {
        int side = (int)Math.Ceiling(Unit * Reach);
        var canvas = new byte[side * side * 4];
        foreach (var layer in Layers)
        {
            if (file(layer.File) is not { } source) return null;
            int x0 = (int)Math.Round(Math.Clamp(Math.Min(layer.Left, layer.Right), 0, 1) * source.W);
            int x1 = (int)Math.Round(Math.Clamp(Math.Max(layer.Left, layer.Right), 0, 1) * source.W);
            int y0 = (int)Math.Round(Math.Clamp(Math.Min(layer.Top, layer.Bottom), 0, 1) * source.H);
            int y1 = (int)Math.Round(Math.Clamp(Math.Max(layer.Top, layer.Bottom), 0, 1) * source.H);
            if (x1 <= x0 || y1 <= y0) continue;
            int size = Math.Max(1, (int)Math.Round(Unit * layer.Share));
            var pixels = Sized(source, x0, y0, x1 - x0, y1 - y0, size);
            Color c = layer.Color;
            for (int i = 0; i < pixels.Length; i += 4)
            {
                if (layer.Mode == 'a')
                {
                    // A glow the game adds onto what's under it: here the color, as strong as the glow is bright
                    double bright = Math.Max(pixels[i], Math.Max(pixels[i + 1], pixels[i + 2])) / 255.0 * pixels[i + 3] / 255.0;
                    (pixels[i], pixels[i + 1], pixels[i + 2]) = (c.B, c.G, c.R);
                    pixels[i + 3] = (byte)Math.Round(bright * c.A);
                    continue;
                }
                pixels[i] = (byte)(pixels[i] * c.B / 255);
                pixels[i + 1] = (byte)(pixels[i + 1] * c.G / 255);
                pixels[i + 2] = (byte)(pixels[i + 2] * c.R / 255);
                pixels[i + 3] = (byte)(pixels[i + 3] * c.A / 255);
            }
            if (layer.Mode == 'r') Round(pixels, size);
            int at = (side - size) / 2;
            Pixels.Draw(canvas, side, side, pixels, size, size, at, at, blend: true);
        }
        return (canvas, side, side);
    }

    // A part of a picture, smoothly scaled to a square this many pixels across.
    static byte[] Sized((byte[] Bgra, int W, int H) source, int x, int y, int w, int h, int size)
    {
        var part = new byte[w * h * 4];
        for (int row = 0; row < h; row++)
            Buffer.BlockCopy(source.Bgra, ((y + row) * source.W + x) * 4, part, row * w * 4, w * 4);
        var scaled = new FormatConvertedBitmap(new TransformedBitmap(
            BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, part, w * 4),
            new ScaleTransform((double)size / w, (double)size / h)), PixelFormats.Bgra32, null, 0);
        var pixels = new byte[size * size * 4];
        scaled.CopyPixels(new System.Windows.Int32Rect(0, 0, Math.Min(size, scaled.PixelWidth), Math.Min(size, scaled.PixelHeight)),
            pixels, size * 4, 0);
        return pixels;
    }

    // Cut round, as the game's round mask does: a pixel's edge softened over one pixel.
    static void Round(byte[] pixels, int size)
    {
        double r = size / 2.0;
        for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                double d = Math.Sqrt((x + 0.5 - r) * (x + 0.5 - r) + (y + 0.5 - r) * (y + 0.5 - r));
                double keep = Math.Clamp(r - d + 0.5, 0, 1);
                int a = (y * size + x) * 4 + 3;
                pixels[a] = (byte)Math.Round(pixels[a] * keep);
            }
    }
}
