// Makes a file's thumbnail inside this process, with the decoders Windows already has. Starting ffmpeg took
// over a second per file; this takes 10 to 60 ms for a picture and 0.1 to 0.2 s for a video.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

/// Blue, green, red, three bytes a pixel, no padding.
class Pixels
{
    public readonly int Width, Height;
    public readonly byte[] Data;

    public Pixels(int width, int height)
    {
        Width = width;
        Height = height;
        Data = new byte[width * height * 3];
    }
}

class Preview
{
    /// The thumbnail, and the coarse colors the mod draws until it is painted.
    const int Width = 180, Height = 100, Columns = 36, Rows = 10;
    const int LightPaper = 238;
    static readonly HashSet<string> Images = new HashSet<string> { ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".tif", ".tiff", ".webp" };

    public string Kind = "none", Colors = "", Wave = "";
    public int SourceWidth, SourceHeight, Pages;
    public double Seconds;
    /// Larger copies nobody waits for; run once every thumbnail is out.
    public Action Later;

    public override string ToString()
    {
        return string.Join("\t", Kind, SourceWidth, SourceHeight, Seconds.ToString("0.###", CultureInfo.InvariantCulture), Colors, Wave, Pages);
    }

    public static bool IsImage(string path) { return Images.Contains(Path.GetExtension(path).ToLowerInvariant()); }

    /// `cache` is the path the thumbnail's files share: <cache>.tile.png, <cache>.png, <cache>.first.jpg.
    public static Preview Of(string path, string cache)
    {
        if (Pdf.Is(path)) return OfPdf(path, cache);
        if (Svg.Is(path)) return OfSvg(path, cache);
        if (!IsImage(path)) return MediaReader.Of(path, cache);
        using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        {
            var preview = OfImage(file, cache);
            if (Gif.Is(path)) preview.Seconds = Gif.Length(path);
            return preview;
        }
    }

    public static Dispatcher Screen;

    static Preview OfSvg(string path, string cache)
    {
        // On the window thread: setting up drawing for a thread that is about to end takes longer than the drawing.
        Func<BitmapSource> draw = () => Rasterize(Svg.Read(path, 720), 720);
        var picture = Screen == null ? draw() : Screen.Invoke(draw);
        return OfImage(picture, picture.PixelWidth, picture.PixelHeight, 1, cache);
    }

    /// A drawing as pixels, `longest` along its longer side.
    public static BitmapSource Rasterize(ImageSource drawing, double longest)
    {
        double scale = longest / Math.Max(drawing.Width, drawing.Height);
        var frame = new Rect(0, 0, Math.Max(1, Math.Round(drawing.Width * scale)), Math.Max(1, Math.Round(drawing.Height * scale)));
        var visual = new DrawingVisual();
        using (var context = visual.RenderOpen()) context.DrawImage(drawing, frame);
        var pixels = new RenderTargetBitmap((int)frame.Width, (int)frame.Height, 96, 96, PixelFormats.Pbgra32);
        pixels.Render(visual);
        pixels.Freeze();
        return pixels;
    }

    /// Whether a see-through picture needs light paper to be seen, as a dark logo does.
    public static bool NeedsLightPaper(BitmapSource image)
    {
        if (!HasAlpha(image)) return false;
        double scale = Math.Min(1, 160.0 / Math.Max(image.PixelWidth, image.PixelHeight));
        var small = new FormatConvertedBitmap(new TransformedBitmap(image, new ScaleTransform(scale, scale)), PixelFormats.Bgra32, null, 0);
        var pixels = new byte[small.PixelWidth * small.PixelHeight * 4];
        small.CopyPixels(pixels, small.PixelWidth * 4, 0);
        for (int i = 3; i < pixels.Length; i += 4) if (pixels[i] < 250) return Paper(pixels) == LightPaper;
        return false;
    }

    static bool HasAlpha(BitmapSource image)
    {
        return image.Format == PixelFormats.Bgra32 || image.Format == PixelFormats.Pbgra32 || image.Format == PixelFormats.Rgba64
            || (image.Palette != null && image.Palette.Colors.Any(c => c.A < 255));
    }

    static Preview OfPdf(string path, string cache)
    {
        using (var pdf = new Pdf(path, ProcessPriorityClass.BelowNormal))
        {
            var page = Flatten(pdf.Draw(0, 560, int.MaxValue));
            var preview = new Preview { Kind = "pdf", Pages = pdf.Pages, SourceWidth = page.Width, SourceHeight = page.Height };
            preview.DrawTile(page, cache);
            preview.Later = delegate { Bitmaps.Save(page, cache + ".png"); };
            return preview;
        }
    }

    static Preview OfImage(Stream file, string cache)
    {
        var frame = BitmapDecoder.Create(file, BitmapCreateOptions.DelayCreation | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None).Frames[0];
        int width = frame.PixelWidth, height = frame.PixelHeight, orientation = Orientation(frame);
        file.Position = 0;
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
        // A large picture is decoded small, but with enough left over for a sharp reduction.
        double scale = Math.Max(1120.0 / width, 640.0 / height);
        if (scale < 0.75) image.DecodePixelWidth = Math.Max(1, (int)Math.Round(width * scale));
        image.StreamSource = file;
        image.EndInit();
        image.Freeze();
        return OfImage(image, width, height, orientation, cache);
    }

    public static Preview OfImage(BitmapSource image, int width, int height, int orientation, string cache)
    {
        var pixels = Turn(Flatten(image), orientation);
        bool sideways = orientation > 4;
        var preview = new Preview { Kind = "image", SourceWidth = sideways ? height : width, SourceHeight = sideways ? width : height };
        preview.DrawTile(pixels, cache);
        preview.Later = delegate { Bitmaps.Save(Scaler.Fit(pixels, 560, 420), cache + ".png"); };
        return preview;
    }

    /// The thumbnail itself. A wide picture fills it; a tall or square one is shown whole, over a blurred
    /// copy of itself. A PDF looks like a pile of paper.
    public void DrawTile(Pixels source, string cache)
    {
        double ratio = (double)SourceWidth / SourceHeight;
        Pixels tile;
        if (Kind == "pdf") tile = Pile(source, ratio, Math.Min(3, Pages));
        else if (ratio >= 1.2) tile = Scaler.Cover(source, Width, Height);
        else
        {
            var backdrop = Scaler.Blur(Scaler.Cover(source, 45, 25));
            tile = Scaler.Resize(backdrop, 0, 0, 45, 25, Width, Height);
            for (int i = 0; i < tile.Data.Length; i++) tile.Data[i] = (byte)(tile.Data[i] * 7 / 10);
            int inner = Math.Max(2, Math.Min(Width, (int)Math.Round(Height * ratio / 2) * 2)), left = (Width - inner) / 2;
            var whole = Scaler.Resize(source, 0, 0, source.Width, source.Height, inner, Height);
            for (int y = 0; y < Height; y++) Buffer.BlockCopy(whole.Data, y * inner * 3, tile.Data, (y * Width + left) * 3, inner * 3);
        }
        tile = Scaler.Sharpen(tile);
        Bitmaps.SavePalette(tile, cache + ".tile.png");
        Colors = Convert.ToBase64String(Average(tile));
    }

    static Pixels Pile(Pixels page, double ratio, int sheets)
    {
        const int Edge = 6;
        // Shades that Sixel can write exactly; others would come out dotted.
        const byte Ground = 31;
        var shades = new byte[] { 0, 179, 143 };
        int behind = (sheets - 1) * Edge, height = Height - 8 - behind / 2, width = (int)Math.Round(height * ratio);
        if (width > Width - 16 - behind)
        {
            width = Width - 16 - behind;
            height = (int)Math.Round(width / ratio);
        }
        int left = (Width - width - behind) / 2, top = (Height - height + behind / 2) / 2;
        var tile = new Pixels(Width, Height);
        for (int i = 0; i < tile.Data.Length; i++) tile.Data[i] = Ground;
        for (int sheet = sheets - 1; sheet > 0; sheet--) Fill(tile, left + sheet * Edge, top - sheet * Edge / 2, width, height, shades[sheet]);
        Fill(tile, left - 1, top - 1, width + 2, height + 2, Ground);
        var first = Scaler.Resize(page, 0, 0, page.Width, page.Height, width, height);
        for (int y = 0; y < height; y++) Buffer.BlockCopy(first.Data, y * width * 3, tile.Data, ((y + top) * Width + left) * 3, width * 3);
        return tile;
    }

    static void Fill(Pixels tile, int left, int top, int width, int height, byte shade)
    {
        for (int y = Math.Max(0, top); y < Math.Min(tile.Height, top + height); y++)
            for (int i = (y * tile.Width + Math.Max(0, left)) * 3; i < (y * tile.Width + Math.Min(tile.Width, left + width)) * 3; i++) tile.Data[i] = shade;
    }

    static byte[] Average(Pixels tile)
    {
        var colors = new byte[Columns * Rows * 3];
        int blockWidth = Width / Columns, blockHeight = Height / Rows;
        for (int row = 0; row < Rows; row++)
            for (int column = 0; column < Columns; column++)
                for (int channel = 0; channel < 3; channel++)
                {
                    int sum = 0;
                    for (int y = 0; y < blockHeight; y++)
                        for (int x = 0; x < blockWidth; x++)
                            sum += tile.Data[((row * blockHeight + y) * Width + column * blockWidth + x) * 3 + channel];
                    // Red first, as the mod reads them.
                    colors[(row * Columns + column) * 3 + 2 - channel] = (byte)(sum / (blockWidth * blockHeight));
                }
        return colors;
    }

    /// The way a phone was held, from the photo's EXIF data (1 to 8).
    static int Orientation(BitmapFrame frame)
    {
        try
        {
            var metadata = frame.Metadata as BitmapMetadata;
            object value = metadata == null ? null : metadata.GetQuery("System.Photo.Orientation");
            return value == null ? 1 : Convert.ToInt32(value);
        }
        catch (Exception) { return 1; }
    }

    static Pixels Flatten(BitmapSource image)
    {
        bool transparent = HasAlpha(image);
        int width = image.PixelWidth, height = image.PixelHeight;
        var source = new byte[width * height * 4];
        new FormatConvertedBitmap(image, transparent ? PixelFormats.Bgra32 : PixelFormats.Bgr32, null, 0).CopyPixels(source, width * 4, 0);
        int paper = transparent ? Paper(source) : 0;
        var pixels = new Pixels(width, height);
        for (int from = 0, to = 0; from < source.Length; from += 4, to += 3)
        {
            int alpha = transparent ? source[from + 3] : 255;
            for (int c = 0; c < 3; c++)
                pixels.Data[to + c] = alpha == 255 ? source[from + c] : (byte)((source[from + c] * alpha + paper * (255 - alpha) + 127) / 255);
        }
        return pixels;
    }

    /// A dark logo on a transparent ground gets light paper, a light one dark, and rounded corners stay dark.
    static int Paper(byte[] bgra)
    {
        double light = 0, weight = 0;
        int count = 0;
        for (int i = 0; i < bgra.Length; i += bgra.Length > 1 << 18 ? 16 : 4)
        {
            double alpha = bgra[i + 3];
            count++;
            weight += alpha;
            light += alpha * (0.114 * bgra[i] + 0.587 * bgra[i + 1] + 0.299 * bgra[i + 2]);
        }
        bool mostlyFilled = weight / count > 255 * 0.92;
        return weight > 0 && light / weight < 90 && !mostlyFilled ? LightPaper : 28;
    }

    public static Pixels Rotate(Pixels source, int degrees)
    {
        return Turn(source, degrees == 90 ? 6 : degrees == 180 ? 3 : degrees == 270 ? 8 : 1);
    }

    static Pixels Turn(Pixels source, int orientation)
    {
        if (orientation < 2) return source;
        bool swap = orientation > 4;
        bool flipX = orientation == 2 || orientation == 3 || orientation == 7 || orientation == 8;
        bool flipY = orientation == 3 || orientation == 4 || orientation == 6 || orientation == 7;
        var turned = new Pixels(swap ? source.Height : source.Width, swap ? source.Width : source.Height);
        for (int y = 0; y < turned.Height; y++)
            for (int x = 0; x < turned.Width; x++)
            {
                int fromX = swap ? y : x, fromY = swap ? x : y;
                if (flipX) fromX = source.Width - 1 - fromX;
                if (flipY) fromY = source.Height - 1 - fromY;
                Buffer.BlockCopy(source.Data, (fromY * source.Width + fromX) * 3, turned.Data, (y * turned.Width + x) * 3, 3);
            }
        return turned;
    }

    /// Bar heights from 1 to 8. The quietest and the loudest moment span the full height, so that music
    /// mastered loud does not come out as a solid block.
    public static string Bars(double[] loudness)
    {
        var sorted = loudness.OrderBy(v => v).ToArray();
        double low = sorted[(int)(loudness.Length * 0.08)], high = sorted[(int)(loudness.Length * 0.95)];
        return string.Join(",", loudness.Select(v =>
        {
            double level = high - low < 0.004 ? 0.5 : Math.Max(0, Math.Min(1, (v - low) / (high - low)));
            return 1 + (int)Math.Round(level * 7);
        }));
    }
}
