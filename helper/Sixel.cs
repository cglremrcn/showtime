// Writes part of a palette bitmap as Sixel, the picture format terminals have understood since the VT340.
using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;

static class Sixel
{
    public static string Encode(Bitmap bitmap, int top, int bottom)
    {
        int width = bitmap.Width, height = bottom - top;
        var data = bitmap.LockBits(new Rectangle(0, 0, bitmap.Width, bitmap.Height), ImageLockMode.ReadOnly, PixelFormat.Format8bppIndexed);
        int stride = data.Stride;
        var pixels = new byte[stride * bitmap.Height];
        Marshal.Copy(data.Scan0, pixels, 0, pixels.Length);
        bitmap.UnlockBits(data);

        var text = new StringBuilder();
        text.Append("\x1bP0;1;0q\"1;1;").Append(width).Append(';').Append(height);
        AppendPalette(text, bitmap.Palette.Entries, UsedColors(pixels, stride, width, top, bottom));

        // A band is six pixels tall and is written once for each color it holds.
        for (int band = 0; band < height; band += 6)
        {
            if (band > 0) text.Append('-');
            int rows = Math.Min(6, height - band);
            var used = UsedColors(pixels, stride, width, top + band, top + band + rows);
            bool first = true;
            for (int color = 0; color < 256; color++)
            {
                if (!used[color]) continue;
                if (!first) text.Append('$');
                first = false;
                text.Append('#').Append(color);
                AppendBand(text, pixels, stride, width, top + band, rows, color);
            }
        }
        return text.Append("\x1b\\").ToString();
    }

    static bool[] UsedColors(byte[] pixels, int stride, int width, int top, int bottom)
    {
        var used = new bool[256];
        for (int y = top; y < bottom; y++)
            for (int x = 0; x < width; x++) used[pixels[y * stride + x]] = true;
        return used;
    }

    static void AppendPalette(StringBuilder text, Color[] palette, bool[] used)
    {
        for (int i = 0; i < palette.Length; i++)
        {
            if (!used[i]) continue;
            text.Append('#').Append(i).Append(";2;").Append(Percent(palette[i].R)).Append(';').Append(Percent(palette[i].G)).Append(';').Append(Percent(palette[i].B));
        }
    }

    static int Percent(byte channel) { return (channel * 100 + 127) / 255; }

    static void AppendBand(StringBuilder text, byte[] pixels, int stride, int width, int top, int rows, int color)
    {
        char previous = '\0';
        int count = 0;
        for (int x = 0; x <= width; x++)
        {
            char current = '\0';
            if (x < width)
            {
                int bits = 0;
                for (int y = 0; y < rows; y++) if (pixels[(top + y) * stride + x] == color) bits |= 1 << y;
                current = (char)('?' + bits);
                if (current == previous) { count++; continue; }
            }
            // Empty cells at the end of a line need not be sent.
            if (count > 0 && !(x == width && previous == '?'))
            {
                if (count > 3) text.Append('!').Append(count).Append(previous);
                else text.Append(previous, count);
            }
            previous = current;
            count = 1;
        }
    }
}
