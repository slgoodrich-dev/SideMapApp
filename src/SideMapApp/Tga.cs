using System.IO;

namespace SideMapApp;

/// <summary>
/// Reads the TGA pictures Questie ships (node.tga, node_cut.tga, the "mono" icons): true color, 24 or 32 bits a pixel,
/// plain or run-length packed, rows stored bottom up or top down. Windows has no TGA decoder of its own.
/// </summary>
public static class Tga
{
    /// <summary>The picture as top-down BGRA pixels.</summary>
    public static (byte[] Bgra, int W, int H) Read(byte[] file)
    {
        int idLength = file[0], colorMap = file[1], type = file[2];
        int w = file[12] | file[13] << 8, h = file[14] | file[15] << 8, bits = file[16], descriptor = file[17];
        if (colorMap != 0 || type is not (2 or 10) || bits is not (24 or 32))
            throw new InvalidDataException($"Not a true-color TGA (type {type}, {bits} bits)");

        int size = bits / 8, at = 18 + idLength, n = 0;
        var pixels = new byte[w * h * 4];
        void Put(int from)
        {
            pixels[n * 4] = file[from];
            pixels[n * 4 + 1] = file[from + 1];
            pixels[n * 4 + 2] = file[from + 2];
            pixels[n * 4 + 3] = size == 4 ? file[from + 3] : (byte)255;
            n++;
        }

        if (type == 2)
        {
            for (; n < w * h; at += size) Put(at);
        }
        else
        {
            while (n < w * h)
            {
                int head = file[at++], count = (head & 127) + 1;
                bool repeat = (head & 128) != 0; // one pixel, repeated; otherwise that many pixels follow
                for (int k = 0; k < count && n < w * h; k++)
                {
                    Put(at);
                    if (!repeat) at += size;
                }
                if (repeat) at += size;
            }
        }

        if ((descriptor & 0x20) == 0) // bottom row first: turn it the right way up
        {
            var row = new byte[w * 4];
            for (int y = 0; y < h / 2; y++)
            {
                int top = y * w * 4, bottom = (h - 1 - y) * w * 4;
                Buffer.BlockCopy(pixels, top, row, 0, row.Length);
                Buffer.BlockCopy(pixels, bottom, pixels, top, row.Length);
                Buffer.BlockCopy(row, 0, pixels, bottom, row.Length);
            }
        }
        return (pixels, w, h);
    }
}
