// Resizing: Lanczos, cut to any rectangle of the source, and the blur and sharpening a thumbnail needs.
using System;
using System.Linq;

static class Scaler
{
    /// Fills the target and cuts what does not fit.
    public static Pixels Cover(Pixels source, int width, int height)
    {
        double scale = Math.Max((double)width / source.Width, (double)height / source.Height);
        double w = width / scale, h = height / scale;
        return Resize(source, (source.Width - w) / 2, (source.Height - h) / 2, w, h, width, height);
    }

    /// Shrinks to fit inside the limits; never enlarges.
    public static Pixels Fit(Pixels source, int maxWidth, int maxHeight)
    {
        double scale = Math.Min((double)maxWidth / source.Width, (double)maxHeight / source.Height);
        if (scale >= 1) return source;
        int width = Math.Max(1, (int)(source.Width * scale)), height = Math.Max(1, (int)(source.Height * scale));
        return Resize(source, 0, 0, source.Width, source.Height, width, height);
    }

    public static Pixels Resize(Pixels source, double left, double top, double w, double h, int width, int height)
    {
        int[] startX, startY;
        var weightsX = Weights(left, w, source.Width, width, out startX);
        var weightsY = Weights(top, h, source.Height, height, out startY);
        int firstRow = startY.Min(), lastRow = Enumerable.Range(0, height).Max(i => startY[i] + weightsY[i].Length);

        // Across, then down.
        var across = new float[(lastRow - firstRow) * width * 3];
        for (int y = firstRow; y < lastRow; y++)
        {
            int row = y * source.Width * 3, to = (y - firstRow) * width * 3;
            for (int x = 0; x < width; x++, to += 3)
            {
                float blue = 0, green = 0, red = 0;
                int from = row + startX[x] * 3;
                foreach (float weight in weightsX[x])
                {
                    blue += weight * source.Data[from];
                    green += weight * source.Data[from + 1];
                    red += weight * source.Data[from + 2];
                    from += 3;
                }
                across[to] = blue;
                across[to + 1] = green;
                across[to + 2] = red;
            }
        }
        var result = new Pixels(width, height);
        int stride = width * 3;
        for (int y = 0; y < height; y++)
            for (int i = 0; i < stride; i++)
            {
                float value = 0;
                int from = (startY[y] - firstRow) * stride + i;
                foreach (float weight in weightsY[y]) { value += weight * across[from]; from += stride; }
                result.Data[y * stride + i] = Clamp(value + 0.5f);
            }
        return result;
    }

    static float[][] Weights(double offset, double length, int source, int target, out int[] start)
    {
        double step = length / target, blur = Math.Max(1, step), radius = 3 * blur;
        start = new int[target];
        var weights = new float[target][];
        for (int i = 0; i < target; i++)
        {
            double center = offset + (i + 0.5) * step - 0.5;
            int first = (int)Math.Ceiling(center - radius), last = (int)Math.Floor(center + radius);
            int low = Math.Max(0, first), high = Math.Min(source - 1, last);
            var row = new float[high - low + 1];
            double total = 0;
            for (int x = first; x <= last; x++)
            {
                double weight = Lanczos((x - center) / blur);
                row[Math.Max(low, Math.Min(high, x)) - low] += (float)weight;
                total += weight;
            }
            for (int x = 0; x < row.Length; x++) row[x] /= (float)total;
            start[i] = low;
            weights[i] = row;
        }
        return weights;
    }

    static double Lanczos(double x)
    {
        x = Math.Abs(x);
        if (x < 1e-9) return 1;
        if (x >= 3) return 0;
        double angle = Math.PI * x;
        return 3 * Math.Sin(angle) * Math.Sin(angle / 3) / (angle * angle);
    }

    public static Pixels Blur(Pixels source)
    {
        const int Radius = 6;
        var kernel = Enumerable.Range(-Radius, 2 * Radius + 1).Select(i => (float)Math.Exp(-i * i / 10.0)).ToArray();
        float total = kernel.Sum();
        var across = new float[source.Data.Length];
        var result = new Pixels(source.Width, source.Height);
        for (int y = 0; y < source.Height; y++)
            for (int x = 0; x < source.Width; x++)
                for (int c = 0; c < 3; c++)
                {
                    float sum = 0;
                    for (int i = -Radius; i <= Radius; i++)
                        sum += kernel[i + Radius] * source.Data[(y * source.Width + Math.Max(0, Math.Min(source.Width - 1, x + i))) * 3 + c];
                    across[(y * source.Width + x) * 3 + c] = sum / total;
                }
        for (int y = 0; y < source.Height; y++)
            for (int x = 0; x < source.Width; x++)
                for (int c = 0; c < 3; c++)
                {
                    float sum = 0;
                    for (int i = -Radius; i <= Radius; i++)
                        sum += kernel[i + Radius] * across[(Math.Max(0, Math.Min(source.Height - 1, y + i)) * source.Width + x) * 3 + c];
                    result.Data[(y * source.Width + x) * 3 + c] = Clamp(sum / total);
                }
        return result;
    }

    public static Pixels Sharpen(Pixels source)
    {
        var result = new Pixels(source.Width, source.Height);
        var p = source.Data;
        int stride = source.Width * 3;
        Buffer.BlockCopy(p, 0, result.Data, 0, p.Length);
        for (int y = 1; y < source.Height - 1; y++)
            for (int i = y * stride + 3; i < (y + 1) * stride - 3; i++)
            {
                int sides = p[i - 3] + p[i + 3] + p[i - stride] + p[i + stride];
                int corners = p[i - stride - 3] + p[i - stride + 3] + p[i + stride - 3] + p[i + stride + 3];
                int soft = (4 * p[i] + 2 * sides + corners) >> 4;
                result.Data[i] = Clamp(p[i] + (p[i] - soft) / 2);
            }
        return result;
    }

    public static byte Clamp(float value) { return value <= 0 ? (byte)0 : value >= 255 ? (byte)255 : (byte)value; }
}
