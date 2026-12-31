// Thumbnails, lengths and waveforms of video and sound, through Media Foundation. Only the frames that are
// looked at get decoded.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;

static class MediaReader
{
    const uint AllStreams = 0xFFFFFFFE, FirstVideo = 0xFFFFFFFC, FirstAudio = 0xFFFFFFFD, Source = 0xFFFFFFFF;
    const int WaveColumns = 18;
    /// A frame that scores this much is good enough; there is no need to look for a better one.
    const double GoodFrame = 0.95;
    /// A frame below this is black or blank.
    const double PoorFrame = 0.25;
    const int PlayOnMs = 400;
    static readonly double[] Places = { 0, 0.1, 0.22, 0.34, 0.48, 0.62, 0.76, 0.9 };

    static readonly object starting = new object();
    static bool started;

    public static Preview Of(string path, string cache)
    {
        lock (starting)
        {
            if (!started) Check(MFStartup(0x20070, 1));
            started = true;
        }
        IAttributes options;
        Check(MFCreateAttributes(out options, 2));
        Check(options.SetUINT32(ref EnableVideoProcessing, 1));
        // The decoder hands over the first frame without collecting the ones after it.
        options.SetUINT32(ref LowLatency, 1);
        IReader reader;
        Check(MFCreateSourceReaderFromURL(path, options, out reader));
        try
        {
            var preview = new Preview();
            Variant length;
            if (reader.GetPresentationAttribute(Source, ref Duration, out length) >= 0) preview.Seconds = length.Value / 1e7;
            reader.SetStreamSelection(AllStreams, false);
            if (ReadVideo(reader, preview, cache)) return preview;
            reader.SetStreamSelection(FirstVideo, false);
            Check(reader.SetStreamSelection(FirstAudio, true));
            Check(reader.SetCurrentMediaType(FirstAudio, IntPtr.Zero, MediaType(Audio, Pcm)));
            preview.Kind = "sound";
            preview.Wave = ReadWave(reader, preview.Seconds);
            return preview;
        }
        finally { Marshal.ReleaseComObject(reader); }
    }

    static bool ReadVideo(IReader reader, Preview preview, string cache)
    {
        IAttributes native;
        if (reader.GetNativeMediaType(FirstVideo, 0, out native) < 0) return false;
        if (reader.SetStreamSelection(FirstVideo, true) < 0) return false;
        if (reader.SetCurrentMediaType(FirstVideo, IntPtr.Zero, MediaType(Video, Rgb32)) < 0) return false;
        int rotation;
        long size;
        if (native.GetUINT32(ref Rotation, out rotation) < 0) rotation = 0;
        if (native.GetUINT64(ref FrameSize, out size) < 0) size = 0;

        double length = Math.Min(preview.Seconds > 0 ? preview.Seconds : 60, 120), bestScore = double.MinValue;
        Pixels first = null, best = null;
        var seen = new HashSet<long>();
        foreach (double place in Places)
        {
            if (place > 0 && !Seek(reader, length * place)) break;
            long time;
            var sample = ReadSample(reader, FirstVideo, out time);
            if (sample == null)
            {
                if (place == 0) return false;
                continue;
            }
            // Seeking lands on a key frame, and two places can share one.
            if (!seen.Add(time)) { Marshal.ReleaseComObject(sample); continue; }
            var frame = ReadFrame(reader, sample, (int)(size >> 32), (int)size);
            if (first == null) first = frame;
            double score = Score(frame, place < 0.34);
            if (score > bestScore) { bestScore = score; best = frame; }
            if (bestScore >= GoodFrame) break;
        }
        // A short clip often has one key frame only, and every jump ends at its first picture. When that is black,
        // the clip is played on for a moment.
        var played = Stopwatch.StartNew();
        for (int i = 1; seen.Count == 1 && bestScore < PoorFrame && played.ElapsedMilliseconds < PlayOnMs; i++)
        {
            long time;
            if (i == 1 && !Seek(reader, 0)) break;
            var sample = ReadSample(reader, FirstVideo, out time);
            if (sample == null) break;
            if (i % 5 != 0) { Marshal.ReleaseComObject(sample); continue; }
            var frame = ReadFrame(reader, sample, (int)(size >> 32), (int)size);
            double score = Score(frame, true);
            if (score > bestScore) { bestScore = score; best = frame; }
        }
        bool same = best == first;
        first = Preview.Rotate(first, rotation);
        best = same ? first : Preview.Rotate(best, rotation);
        preview.Kind = "video";
        preview.SourceWidth = best.Width;
        preview.SourceHeight = best.Height;
        preview.DrawTile(best, cache);
        preview.Later = delegate { Bitmaps.Save(Scaler.Fit(first, 1600, 1080), cache + ".first.jpg"); };
        return true;
    }

    /// Dark, blank and flat frames make poor thumbnails. Contrast and color score, and the opening gets a
    /// small head start.
    static double Score(Pixels frame, bool early)
    {
        double sum = 0, squares = 0, color = 0;
        int count = 0;
        for (int y = frame.Height / 54; y < frame.Height; y += Math.Max(1, frame.Height / 27))
            for (int x = frame.Width / 96; x < frame.Width; x += Math.Max(1, frame.Width / 48))
            {
                int at = (y * frame.Width + x) * 3, blue = frame.Data[at], green = frame.Data[at + 1], red = frame.Data[at + 2];
                double light = 0.3 * red + 0.59 * green + 0.11 * blue;
                sum += light;
                squares += light * light;
                color += Math.Max(red, Math.Max(green, blue)) - Math.Min(red, Math.Min(green, blue));
                count++;
            }
        double mean = sum / count, contrast = Math.Sqrt(Math.Max(0, squares / count - mean * mean));
        return contrast / 64 + color / count / 255 * 0.5 + (early ? 0.12 : 0) - (mean < 22 || mean > 225 ? 0.6 : 0);
    }

    static bool Seek(IReader reader, double seconds)
    {
        var position = new Variant { Type = 20, Value = (long)(seconds * 1e7) };
        return reader.SetCurrentPosition(ref TimeFormat, ref position) >= 0;
    }

    static ISample ReadSample(IReader reader, uint stream, out long time)
    {
        time = 0;
        for (int i = 0; i < 400; i++)
        {
            int index, flags;
            ISample sample;
            // 1: error, 2: end of stream.
            if (reader.ReadSample(stream, 0, out index, out flags, out time, out sample) < 0 || (flags & 1) != 0) return null;
            if (sample != null) return sample;
            if ((flags & 2) != 0) return null;
        }
        return null;
    }

    static T Read<T>(ISample sample, Func<IntPtr, int, T> use)
    {
        IBuffer buffer;
        IntPtr data;
        int capacity, length;
        Check(sample.ConvertToContiguousBuffer(out buffer));
        Check(buffer.Lock(out data, out capacity, out length));
        try { return use(data, length); }
        finally
        {
            buffer.Unlock();
            Marshal.ReleaseComObject(buffer);
            Marshal.ReleaseComObject(sample);
        }
    }

    static Pixels ReadFrame(IReader reader, ISample sample, int nativeWidth, int nativeHeight)
    {
        IAttributes type;
        long size;
        int stride;
        Check(reader.GetCurrentMediaType(FirstVideo, out type));
        Check(type.GetUINT64(ref FrameSize, out size));
        int width = (int)(size >> 32), height = (int)size;
        if (type.GetUINT32(ref DefaultStride, out stride) < 0 || stride == 0) stride = width * 4;
        // Decoders work in blocks of 16 and answer 1088 rows for 1080. The rows nobody should see are dropped.
        int shownWidth = Within(nativeWidth, width), shownHeight = Within(nativeHeight, height);
        return Read(sample, delegate(IntPtr data, int length)
        {
            int row = Math.Abs(stride) * height > length ? length / height : Math.Abs(stride);
            var frame = new Pixels(shownWidth, shownHeight);
            var line = new byte[shownWidth * 4];
            for (int y = 0; y < shownHeight; y++)
            {
                // A negative stride means the picture is stored from the bottom up.
                Marshal.Copy(data + (stride > 0 ? y : height - 1 - y) * row, line, 0, line.Length);
                for (int from = 0, to = y * shownWidth * 3; from < line.Length; from += 4, to += 3)
                {
                    frame.Data[to] = line[from];
                    frame.Data[to + 1] = line[from + 1];
                    frame.Data[to + 2] = line[from + 2];
                }
            }
            return frame;
        });
    }

    static int Within(int native, int decoded) { return native > 0 && native <= decoded && decoded - native < 16 ? native : decoded; }

    /// How loud each of the waveform's columns is. A long sound is sampled in six short places per column
    /// instead of being decoded whole.
    static string ReadWave(IReader reader, double seconds)
    {
        IAttributes type;
        int channels, rate, bits;
        Check(reader.GetCurrentMediaType(FirstAudio, out type));
        Check(type.GetUINT32(ref Channels, out channels));
        Check(type.GetUINT32(ref SamplesPerSecond, out rate));
        if (type.GetUINT32(ref BitsPerSample, out bits) < 0) bits = 16;
        if (seconds <= 0) seconds = 1;
        var squares = new double[WaveColumns];
        var counts = new double[WaveColumns];
        int frameBytes = channels * bits / 8, step = Math.Max(1, rate / 11025);

        Func<bool> readNext = delegate
        {
            long time;
            var sample = ReadSample(reader, FirstAudio, out time);
            if (sample == null) return false;
            Read(sample, delegate(IntPtr data, int length)
            {
                var bytes = new byte[length];
                Marshal.Copy(data, bytes, 0, length);
                for (int i = 0; i < length / frameBytes; i += step)
                {
                    int column = (int)((time / 1e7 + (double)i / rate) / seconds * WaveColumns);
                    if (column < 0 || column >= WaveColumns) continue;
                    double value = 0;
                    for (int c = 0; c < channels; c++) value += Level(bytes, i * frameBytes + c * bits / 8, bits);
                    value /= channels;
                    squares[column] += value * value;
                    counts[column]++;
                }
                return true;
            });
            return true;
        };

        if (seconds <= 90)
        {
            while (readNext()) { }
        }
        else
        {
            for (int place = 0; place < WaveColumns * 6; place++)
            {
                if (!Seek(reader, (place + 0.3) / (WaveColumns * 6) * seconds)) break;
                for (int i = 0; i < 8; i++) if (!readNext()) break;
            }
        }
        return Preview.Bars(squares.Select((sum, i) => counts[i] > 0 ? Math.Sqrt(sum / counts[i]) : 0).ToArray());
    }

    static double Level(byte[] bytes, int at, int bits)
    {
        switch (bits)
        {
            case 8: return (bytes[at] - 128) / 128.0;
            case 16: return BitConverter.ToInt16(bytes, at) / 32768.0;
            case 24: return (bytes[at + 2] << 24 | bytes[at + 1] << 16 | bytes[at] << 8) / 2147483648.0;
            default: return BitConverter.ToInt32(bytes, at) / 2147483648.0;
        }
    }

    static void Check(int result) { if (result < 0) Marshal.ThrowExceptionForHR(result); }

    static IAttributes MediaType(Guid major, Guid sub)
    {
        IAttributes type;
        Check(MFCreateMediaType(out type));
        Check(type.SetGUID(ref MajorType, ref major));
        Check(type.SetGUID(ref SubType, ref sub));
        return type;
    }

    // --- Media Foundation. An interface's methods are called by position, so the ones not needed here are
    // still listed, without their arguments.

    [DllImport("mfplat.dll")] static extern int MFStartup(uint version, uint flags);
    [DllImport("mfplat.dll")] static extern int MFCreateAttributes(out IAttributes attributes, int size);
    [DllImport("mfplat.dll")] static extern int MFCreateMediaType(out IAttributes type);
    [DllImport("mfreadwrite.dll", CharSet = CharSet.Unicode)] static extern int MFCreateSourceReaderFromURL(string url, IAttributes attributes, out IReader reader);

    static Guid MajorType = new Guid("48EBA18E-F8C9-4687-BF11-0A74C9F96A8F"), SubType = new Guid("F7E34C9A-42E8-4714-B74B-CB29D72C35E5");
    static Guid Video = new Guid("73646976-0000-0010-8000-00AA00389B71"), Audio = new Guid("73647561-0000-0010-8000-00AA00389B71");
    static Guid Rgb32 = new Guid("00000016-0000-0010-8000-00AA00389B71"), Pcm = new Guid("00000001-0000-0010-8000-00AA00389B71");
    static Guid FrameSize = new Guid("1652C33D-D6B2-4012-B834-72030849A37D"), DefaultStride = new Guid("644B4E48-1E02-4516-B0EB-C01CA9D49AC6");
    static Guid Rotation = new Guid("C380465D-2271-428C-9B83-ECEA3B4A85C1"), Duration = new Guid("6C990D33-BB8E-477A-8598-0D5D96FCD88A");
    static Guid Channels = new Guid("37E48BF5-645E-4C5B-89DE-ADA9E29B696A"), SamplesPerSecond = new Guid("5FAEEAE7-0290-4C31-9E8A-C534F68D9DBA");
    static Guid BitsPerSample = new Guid("F2DEB57F-40FA-4764-AA33-ED4F2D1FF669");
    static Guid EnableVideoProcessing = new Guid("FB394F3D-CCF1-42EE-BBB3-F9B845D5681D"), LowLatency = new Guid("9C27891A-ED7A-40E1-88E8-B22727A024EE");
    static Guid TimeFormat = Guid.Empty;

    [StructLayout(LayoutKind.Sequential)]
    struct Variant { public short Type, Reserved1, Reserved2, Reserved3; public long Value, Value2; }

    [ComImport, Guid("2CD2D921-C447-44A7-A13C-4ADABFC247E3"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAttributes
    {
        void GetItem(); void GetItemType(); void CompareItem(); void Compare();
        [PreserveSig] int GetUINT32(ref Guid key, out int value);
        [PreserveSig] int GetUINT64(ref Guid key, out long value);
        void GetDouble(); void GetGUID(); void GetStringLength(); void GetString(); void GetAllocatedString(); void GetBlobSize();
        void GetBlob(); void GetAllocatedBlob(); void GetUnknown(); void SetItem(); void DeleteItem(); void DeleteAllItems();
        [PreserveSig] int SetUINT32(ref Guid key, int value);
        void SetUINT64(); void SetDouble();
        [PreserveSig] int SetGUID(ref Guid key, ref Guid value);
    }

    [ComImport, Guid("C40A00F2-B93A-4D80-AE8C-5A1C634F58E4"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface ISample
    {
        // IMFAttributes
        void GetItem(); void GetItemType(); void CompareItem(); void Compare(); void GetUINT32(); void GetUINT64(); void GetDouble(); void GetGUID();
        void GetStringLength(); void GetString(); void GetAllocatedString(); void GetBlobSize(); void GetBlob(); void GetAllocatedBlob(); void GetUnknown();
        void SetItem(); void DeleteItem(); void DeleteAllItems(); void SetUINT32(); void SetUINT64(); void SetDouble(); void SetGUID(); void SetString();
        void SetBlob(); void SetUnknown(); void LockStore(); void UnlockStore(); void GetCount(); void GetItemByIndex(); void CopyAllItems();
        // IMFSample
        void GetSampleFlags(); void SetSampleFlags(); void GetSampleTime(); void SetSampleTime(); void GetSampleDuration(); void SetSampleDuration();
        void GetBufferCount(); void GetBufferByIndex();
        [PreserveSig] int ConvertToContiguousBuffer(out IBuffer buffer);
    }

    [ComImport, Guid("045FA593-8799-42B8-BC8D-8968C6453507"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IBuffer
    {
        [PreserveSig] int Lock(out IntPtr data, out int capacity, out int length);
        [PreserveSig] int Unlock();
    }

    [ComImport, Guid("70AE66F2-C809-4E4F-8915-BDCB406B7993"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IReader
    {
        void GetStreamSelection();
        [PreserveSig] int SetStreamSelection(uint stream, bool selected);
        [PreserveSig] int GetNativeMediaType(uint stream, int index, out IAttributes type);
        [PreserveSig] int GetCurrentMediaType(uint stream, out IAttributes type);
        [PreserveSig] int SetCurrentMediaType(uint stream, IntPtr reserved, IAttributes type);
        [PreserveSig] int SetCurrentPosition(ref Guid format, ref Variant position);
        [PreserveSig] int ReadSample(uint stream, int control, out int index, out int flags, out long time, out ISample sample);
        void Flush(); void GetServiceForStream();
        [PreserveSig] int GetPresentationAttribute(uint stream, ref Guid key, out Variant value);
    }
}
