// Claude Code draws text, and Windows Terminal can draw pictures (Sixel). The painter joins the two.
//
// The mod leaves an 18 x 5 cell tile where a thumbnail belongs. The tile's block characters are the same
// color as their background, so nobody sees them, but which character sits in a cell carries one bit: 18
// bits a row, enough for the tile's number, the row's number and a checksum. The painter reads the screen's
// text, finds those rows and paints the real picture over them.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Threading;
using Microsoft.Win32.SafeHandles;

class Painter
{
    const int Columns = 18, Rows = 5;
    const int RefreshMs = 15000;

    struct Tile { public int Id, X, Y, First, Last; }

    readonly int claudePid;
    readonly AutoResetEvent wake = new AutoResetEvent(false);
    readonly Dictionary<int, string> pictures = new Dictionary<int, string>();
    readonly Dictionary<string, string> encoded = new Dictionary<string, string>();
    // A field on purpose: as a local, the collector would close its handle and Claude would seem gone.
    Process claude;
    IntPtr console;
    Native.Cell[] screen = new Native.Cell[0];
    int width, height;

    /// When set, one line per paint goes to this file.
    public string Log;

    public Painter(int claudePid) { this.claudePid = claudePid; }

    /// The mod calls this when a message with thumbnails enters the screen or moves. With no tile on the
    /// screen the painter sleeps until the next call and never looks.
    public void Wake() { wake.Set(); }

    public void Add(int id, string png)
    {
        lock (pictures) pictures[id] = png;
        wake.Set();
    }

    /// Runs until Claude exits (0) or the console cannot be used.
    public int Run()
    {
        Native.FreeConsole();
        if (!Native.AttachConsole(claudePid)) return 3;
        Native.SetConsoleCtrlHandler(IntPtr.Zero, true);
        console = Native.CreateFileW("CONOUT$", 0xC0000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
        if (console == new IntPtr(-1)) return 4;
        try { claude = Process.GetProcessById(claudePid); }
        catch (ArgumentException) { return 5; }

        var exited = new ManualResetEvent(false) { SafeWaitHandle = new SafeWaitHandle(claude.Handle, false) };
        var signals = new WaitHandle[] { exited, wake };
        var clock = Stopwatch.StartNew();
        ulong last = 0, painted = 0;
        long paintedAt = 0;
        int still = 0, empty = 0, top = 0, bottom = 0;
        bool asleep = true;

        while (true)
        {
            // Look often right after a wake-up, then only at the tiles' own rows, eight times a second.
            int wait = asleep ? Timeout.Infinite : still < 12 ? 16 : still < 40 ? 60 : 120;
            int signal = WaitHandle.WaitAny(signals, wait);
            if (signal == 0)
            {
                if (claude.HasExited) return 0;
                Thread.Sleep(500);
                continue;
            }
            if (signal == 1) { asleep = false; still = 0; empty = 0; }

            bool fresh = clock.ElapsedMilliseconds - paintedAt < RefreshMs;
            if (still >= 40 && painted != 0 && last == painted && fresh && RowsUnchanged(top, bottom)) continue;

            if (!ReadScreen()) return 6;
            ulong mark;
            var tiles = FindTiles(out mark);
            still++;
            if (tiles.Count == 0)
            {
                last = painted = 0;
                if (++empty > 25) asleep = true;
                else if (empty > 3) Thread.Sleep(40);
                continue;
            }
            empty = 0;
            top = height;
            bottom = 0;
            foreach (var tile in tiles)
            {
                top = Math.Min(top, tile.Y + tile.First);
                bottom = Math.Max(bottom, tile.Y + tile.Last);
            }
            if (mark != last) { last = mark; still = 1; continue; }
            if (mark == painted && fresh) continue;

            // Never write into the middle of Claude's own drawing: the whole screen has to hold still.
            ulong whole = HashScreen();
            Thread.Sleep(6);
            if (!ReadScreen() || HashScreen() != whole)
            {
                if (still > 11) Thread.Sleep(20);
                continue;
            }
            if (Paint(tiles, clock.ElapsedMilliseconds)) painted = mark;
            paintedAt = clock.ElapsedMilliseconds;
        }
    }

    bool Paint(List<Tile> tiles, long now)
    {
        bool complete = true;
        int length = 0;
        var took = Stopwatch.StartNew();
        foreach (var tile in tiles)
        {
            // A picture on the last line could scroll the whole screen up, so that line stays unpainted.
            var visible = tile;
            visible.Last = Math.Min(visible.Last, height - 2 - visible.Y);
            if (visible.Last < visible.First) continue;
            string picture = Encode(visible);
            if (picture == null) { complete = false; continue; }
            // Save the cursor, move, draw, restore.
            string text = "\x1b" + "7\x1b[" + (visible.Y + visible.First + 1) + ";" + (visible.X + 1) + "H" + picture + "\x1b" + "8";
            int written;
            Native.WriteConsoleW(console, text, text.Length, out written, IntPtr.Zero);
            length += text.Length;
        }
        if (Log != null) File.AppendAllText(Log, now + " ms: " + tiles.Count + " tiles, " + length / 1024 + " KB, " + took.ElapsedMilliseconds + " ms\n");
        return complete;
    }

    bool ReadScreen()
    {
        Native.ScreenInfo info;
        if (!Native.GetConsoleScreenBufferInfo(console, out info)) return false;
        width = info.Size.X;
        height = info.Window.Bottom - info.Window.Top + 1;
        if (screen.Length != width * height) screen = new Native.Cell[width * height];
        int step = Math.Max(1, 15000 / width);
        for (int y = 0; y < height; y += step)
        {
            var rows = ReadRows(info, y, Math.Min(step, height - y));
            if (rows == null) return false;
            Array.Copy(rows, 0, screen, y * width, rows.Length);
        }
        return true;
    }

    Native.Cell[] ReadRows(Native.ScreenInfo info, int y, int count)
    {
        var cells = new Native.Cell[width * count];
        var region = new Native.SmallRect
        {
            Left = 0,
            Top = (short)(info.Window.Top + y),
            Right = (short)(width - 1),
            Bottom = (short)(info.Window.Top + y + count - 1),
        };
        var size = new Native.Coord { X = (short)width, Y = (short)count };
        return Native.ReadConsoleOutputW(console, cells, size, new Native.Coord(), ref region) ? cells : null;
    }

    bool RowsUnchanged(int top, int bottom)
    {
        Native.ScreenInfo info;
        if (!Native.GetConsoleScreenBufferInfo(console, out info)) return false;
        if (info.Size.X != width || info.Window.Bottom - info.Window.Top + 1 != height) return false;
        var rows = ReadRows(info, top, bottom - top + 1);
        if (rows == null) return false;
        for (int i = 0; i < rows.Length; i++)
        {
            var before = screen[top * width + i];
            if (rows[i].Char != before.Char || rows[i].Attributes != before.Attributes) return false;
        }
        return true;
    }

    /// The block characters whose top left quarter is filled are ones, the other block characters zeros.
    static int Bit(ushort character)
    {
        switch (character)
        {
            case 0x2598: case 0x2580: case 0x258C: case 0x259A: case 0x259B: case 0x259C: case 0x2599: case 0x2588: return 1;
            case 0x259D: case 0x2596: case 0x2597: case 0x2584: case 0x2590: case 0x259E: case 0x259F: return 0;
            default: return -1;
        }
    }

    /// Finds the tiles on the screen, and a hash of every row that holds one.
    List<Tile> FindTiles(out ulong mark)
    {
        var found = new SortedDictionary<long, Tile>();
        mark = 14695981039346656037UL;
        for (int y = 0; y < height; y++)
        {
            bool any = false;
            int run = 0;
            for (int x = 0; x < width; x++)
            {
                run = Bit(screen[y * width + x].Char) >= 0 ? run + 1 : 0;
                if (run < Columns) continue;
                int left = x - Columns + 1, id, row;
                if (!ReadRowId(y * width + left, out id, out row)) continue;
                any = true;
                run = 0;
                long key = (long)(y - row + 100) << 32 | (uint)(left << 16) | (uint)id;
                Tile tile;
                if (!found.TryGetValue(key, out tile)) tile = new Tile { Id = id, X = left, Y = y - row, First = row, Last = row };
                tile.First = Math.Min(tile.First, row);
                tile.Last = Math.Max(tile.Last, row);
                found[key] = tile;
            }
            if (any) for (int x = 0; x < width; x++) mark = Mix(mark, screen[y * width + x], y * width + x);
        }
        return new List<Tile>(found.Values);
    }

    /// 11 bits of tile number, 3 of row number, 4 of checksum. hooks/tile.ts writes the same.
    bool ReadRowId(int start, out int id, out int row)
    {
        uint bits = 0;
        for (int i = 0; i < Columns; i++) bits |= (uint)Bit(screen[start + i].Char) << i;
        uint payload = bits & 0x3FFF;
        id = (int)(payload & 0x7FF);
        row = (int)(payload >> 11);
        return id != 0 && row < Rows && bits >> 14 == unchecked((payload + 1) * 0x9E3779B1u) >> 28;
    }

    static ulong Mix(ulong hash, Native.Cell cell, int position)
    {
        return unchecked((hash ^ cell.Char ^ ((ulong)cell.Attributes << 16) ^ ((ulong)(uint)position << 32)) * 1099511628211UL);
    }

    ulong HashScreen()
    {
        ulong hash = 14695981039346656037UL;
        for (int i = 0; i < screen.Length; i++) hash = Mix(hash, screen[i], 0);
        return hash;
    }

    string Encode(Tile tile)
    {
        string file, sixel;
        lock (pictures) if (!pictures.TryGetValue(tile.Id, out file)) return null;
        string key = file + ":" + tile.First + "-" + tile.Last;
        if (encoded.TryGetValue(key, out sixel)) return sixel;
        try
        {
            // Read whole, so that the file is not held open.
            using (var bytes = new MemoryStream(File.ReadAllBytes(file)))
            using (var bitmap = new Bitmap(bytes))
            {
                if (bitmap.PixelFormat != PixelFormat.Format8bppIndexed) return null;
                int row = bitmap.Height / Rows;
                sixel = Sixel.Encode(bitmap, tile.First * row, (tile.Last + 1) * row);
            }
        }
        catch (Exception) { return null; }
        if (encoded.Count > 200) encoded.Clear();
        encoded[key] = sixel;
        return sixel;
    }
}
