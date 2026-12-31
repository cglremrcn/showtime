// Plays GIFs; WPF shows only their first frame. Windows unpacks each frame when its turn comes, so a long
// one takes no more memory than a short one.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

class Gif
{
    class Frame { public int Left, Top, Width, Height, Disposal; public double Start, Seconds; }

    readonly List<Frame> frames = new List<Frame>();
    readonly DispatcherTimer timer = new DispatcherTimer(DispatcherPriority.Render);
    readonly BitmapDecoder decoder;
    readonly byte[] canvas;
    readonly int width, height;
    byte[] saved;
    int shown = -1;
    DateTime due;

    public readonly WriteableBitmap Picture;
    public readonly double Seconds;
    /// Where the frame on the screen starts.
    public double Second { get { return frames[shown].Start; } }

    public static bool Is(string path) { return path.EndsWith(".gif", StringComparison.OrdinalIgnoreCase); }

    /// How long one round takes; 0 for a GIF that does not move.
    public static double Length(string path)
    {
        var frames = new List<Frame>();
        int width, height;
        ReadFrames(ReadFile(path), frames, out width, out height);
        return frames.Count < 2 ? 0 : frames.Sum(f => f.Seconds);
    }

    public Gif(string path)
    {
        var file = ReadFile(path);
        ReadFrames(file, frames, out width, out height);
        Seconds = frames.Sum(f => f.Seconds);
        decoder = BitmapDecoder.Create(new MemoryStream(file), BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None);
        canvas = new byte[width * height * 4];
        Picture = new WriteableBitmap(width, height, 96, 96, PixelFormats.Pbgra32, null);
        ShowNext();
        timer.Tick += delegate
        {
            // A frame that came late does not push the ones after it back.
            due += TimeSpan.FromSeconds(frames[shown].Seconds);
            if (due < DateTime.UtcNow - TimeSpan.FromSeconds(0.5)) due = DateTime.UtcNow;
            ShowNext();
            SetTimer();
        };
    }

    public void Play(bool on)
    {
        timer.Stop();
        if (!on || frames.Count < 2) return;
        due = DateTime.UtcNow;
        SetTimer();
        timer.Start();
    }

    void SetTimer()
    {
        double wait = (due - DateTime.UtcNow).TotalMilliseconds + frames[shown].Seconds * 1000;
        timer.Interval = TimeSpan.FromMilliseconds(Math.Max(1, wait));
    }

    public void ShowNext()
    {
        int next = (shown + 1) % frames.Count;
        if (next == 0) Array.Clear(canvas, 0, canvas.Length);
        else if (frames[shown].Disposal == 2) Clear(frames[shown]);
        else if (frames[shown].Disposal == 3 && saved != null) Buffer.BlockCopy(saved, 0, canvas, 0, canvas.Length);
        var frame = frames[next];
        if (frame.Disposal == 3)
        {
            if (saved == null) saved = new byte[canvas.Length];
            Buffer.BlockCopy(canvas, 0, saved, 0, canvas.Length);
        }
        int wide = Math.Min(frame.Width, width - frame.Left), high = Math.Min(frame.Height, height - frame.Top);
        if (wide > 0 && high > 0)
        {
            var part = new byte[wide * high * 4];
            new FormatConvertedBitmap(decoder.Frames[next], PixelFormats.Pbgra32, null, 0).CopyPixels(new Int32Rect(0, 0, wide, high), part, wide * 4, 0);
            for (int y = 0; y < high; y++)
                for (int from = y * wide * 4, to = ((frame.Top + y) * width + frame.Left) * 4, end = from + wide * 4; from < end; from += 4, to += 4)
                {
                    if (part[from + 3] == 0) continue;
                    canvas[to] = part[from];
                    canvas[to + 1] = part[from + 1];
                    canvas[to + 2] = part[from + 2];
                    canvas[to + 3] = 255;
                }
        }
        Picture.WritePixels(new Int32Rect(0, 0, width, height), canvas, width * 4, 0);
        shown = next;
    }

    void Clear(Frame frame)
    {
        for (int y = frame.Top; y < Math.Min(height, frame.Top + frame.Height); y++)
            Array.Clear(canvas, (y * width + frame.Left) * 4, Math.Max(0, Math.Min(frame.Width, width - frame.Left)) * 4);
    }

    static byte[] ReadFile(string path)
    {
        using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            return new BinaryReader(file).ReadBytes((int)file.Length);
    }

    /// Walks over the file's blocks without unpacking any of them.
    static void ReadFrames(byte[] file, List<Frame> frames, out int width, out int height)
    {
        Func<int, int> number = place => file[place] | file[place + 1] << 8;
        Func<int, int> colors = flags => (flags & 0x80) == 0 ? 0 : 3 << ((flags & 7) + 1);
        width = number(6);
        height = number(8);
        int at = 13 + colors(file[10]), disposal = 0;
        double seconds = 0.1, start = 0;
        while (at + 1 < file.Length && file[at] != 0x3B)
        {
            if (file[at] == 0x2C)
            {
                frames.Add(new Frame
                {
                    Left = number(at + 1), Top = number(at + 3), Width = number(at + 5), Height = number(at + 7),
                    Disposal = disposal, Start = start, Seconds = seconds,
                });
                start += seconds;
                at += 11 + colors(file[at + 9]);
            }
            else if (file[at] == 0x21)
            {
                if (file[at + 1] == 0xF9)
                {
                    disposal = file[at + 3] >> 2 & 7;
                    // Browsers slow down what claims to run faster than 50 frames a second.
                    int hundredths = number(at + 4);
                    seconds = hundredths < 2 ? 0.1 : hundredths / 100.0;
                }
                at += 2;
            }
            else break;
            while (at < file.Length && file[at] != 0) at += file[at] + 1;
            at++;
        }
    }
}
