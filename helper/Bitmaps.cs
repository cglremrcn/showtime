// Writing pictures: PNG and JPEG copies, and the 128 color version the terminal gets.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

static class Bitmaps
{
    const int PaletteSize = 128;

    public static void Save(Pixels pixels, string file)
    {
        using (var bitmap = new Bitmap(pixels.Width, pixels.Height, PixelFormat.Format24bppRgb))
        {
            var data = bitmap.LockBits(new Rectangle(0, 0, pixels.Width, pixels.Height), ImageLockMode.WriteOnly, bitmap.PixelFormat);
            for (int y = 0; y < pixels.Height; y++) Marshal.Copy(pixels.Data, y * pixels.Width * 3, data.Scan0 + y * data.Stride, pixels.Width * 3);
            bitmap.UnlockBits(data);
            Write(bitmap, file);
        }
    }

    /// Writes beside the target first, so that nobody reads half a picture.
    static void Write(Bitmap bitmap, string file)
    {
        string draft = file + "." + Thread.CurrentThread.ManagedThreadId + ".new";
        bitmap.Save(draft, file.EndsWith(".jpg") ? ImageFormat.Jpeg : ImageFormat.Png);
        Replace(draft, file);
    }

    public static void Replace(string draft, string file)
    {
        if (File.Exists(file)) File.Delete(file);
        File.Move(draft, file);
    }

    /// Splits the colors where they vary most until the palette is full, then spreads what each pixel lost
    /// over its neighbors.
    public static void SavePalette(Pixels pixels, string file)
    {
        var palette = Palette(pixels.Data);
        var indexes = Dither(pixels, palette);
        using (var bitmap = new Bitmap(pixels.Width, pixels.Height, PixelFormat.Format8bppIndexed))
        {
            var colors = bitmap.Palette;
            for (int i = 0; i < 256; i++) colors.Entries[i] = i < palette.Length ? Color.FromArgb(palette[i][2], palette[i][1], palette[i][0]) : Color.Black;
            bitmap.Palette = colors;
            var data = bitmap.LockBits(new Rectangle(0, 0, pixels.Width, pixels.Height), ImageLockMode.WriteOnly, PixelFormat.Format8bppIndexed);
            for (int y = 0; y < pixels.Height; y++) Marshal.Copy(indexes, y * pixels.Width, data.Scan0 + y * data.Stride, pixels.Width);
            bitmap.UnlockBits(data);
            Write(bitmap, file);
        }
    }

    class Box
    {
        public int Start, End, Channel;
        public double Spread;
        public double[] Mean;

        public Box(byte[] data, int[] order, int start, int end)
        {
            Start = start;
            End = end;
            var sum = new double[3];
            var squares = new double[3];
            for (int i = start; i < end; i++)
                for (int c = 0; c < 3; c++)
                {
                    double value = data[order[i] * 3 + c];
                    sum[c] += value;
                    squares[c] += value * value;
                }
            double count = end - start;
            Mean = sum.Select(s => s / count).ToArray();
            for (int c = 0; c < 3; c++)
            {
                double spread = squares[c] - sum[c] * sum[c] / count;
                if (c > 0 && spread <= Spread) continue;
                Spread = spread;
                Channel = c;
            }
        }
    }

    static int[][] Palette(byte[] data)
    {
        var order = Enumerable.Range(0, data.Length / 3).ToArray();
        var boxes = new List<Box> { new Box(data, order, 0, order.Length) };
        while (boxes.Count < PaletteSize)
        {
            var widest = boxes[0];
            foreach (var box in boxes) if (box.Spread > widest.Spread) widest = box;
            if (widest.Spread < 1) break;
            int middle = Partition(data, order, widest);
            if (middle == widest.Start || middle == widest.End) { widest.Spread = 0; continue; }
            boxes.Remove(widest);
            boxes.Add(new Box(data, order, widest.Start, middle));
            boxes.Add(new Box(data, order, middle, widest.End));
        }
        return boxes.Select(box => box.Mean.Select(SixelLevel).ToArray()).ToArray();
    }

    static int Partition(byte[] data, int[] order, Box box)
    {
        int low = box.Start, high = box.End - 1;
        double mean = box.Mean[box.Channel];
        while (low <= high)
        {
            while (low <= high && data[order[low] * 3 + box.Channel] <= mean) low++;
            while (low <= high && data[order[high] * 3 + box.Channel] > mean) high--;
            if (low >= high) continue;
            int swap = order[low];
            order[low] = order[high];
            order[high] = swap;
        }
        return low;
    }

    /// Sixel writes colors in percent. Rounding the palette to that first keeps colors from shifting twice.
    static int SixelLevel(double value) { return ((int)Math.Round(value / 2.55) * 255 + 50) / 100; }

    static byte[] Dither(Pixels pixels, int[][] palette)
    {
        int width = pixels.Width, line = (width + 2) * 3;
        var nearest = Enumerable.Repeat((short)-1, 32768).ToArray();
        var lost = new float[line * 2];
        var indexes = new byte[width * pixels.Height];
        for (int y = 0; y < pixels.Height; y++)
        {
            Buffer.BlockCopy(lost, line * 4, lost, 0, line * 4);
            Array.Clear(lost, line, line);
            for (int x = 0; x < width; x++)
            {
                int at = (y * width + x) * 3, here = (x + 1) * 3, below = here + line;
                float blue = Limit(pixels.Data[at] + lost[here]), green = Limit(pixels.Data[at + 1] + lost[here + 1]), red = Limit(pixels.Data[at + 2] + lost[here + 2]);
                int key = ((int)blue >> 3) << 10 | ((int)green >> 3) << 5 | (int)red >> 3;
                if (nearest[key] < 0) nearest[key] = Nearest(palette, blue, green, red);
                int color = nearest[key];
                indexes[y * width + x] = (byte)color;
                for (int c = 0; c < 3; c++)
                {
                    float error = (c == 0 ? blue : c == 1 ? green : red) - palette[color][c];
                    lost[here + 3 + c] += error / 2;
                    lost[below - 3 + c] += error / 4;
                    lost[below + c] += error / 4;
                }
            }
        }
        return indexes;
    }

    static float Limit(float value) { return value < 0 ? 0 : value > 255 ? 255 : value; }

    static short Nearest(int[][] palette, float blue, float green, float red)
    {
        int best = 0;
        double shortest = double.MaxValue;
        for (int i = 0; i < palette.Length; i++)
        {
            double b = palette[i][0] - blue, g = palette[i][1] - green, r = palette[i][2] - red;
            double distance = b * b * 0.8 + g * g * 1.6 + r * r;
            if (distance >= shortest) continue;
            shortest = distance;
            best = i;
        }
        return (short)best;
    }
}
