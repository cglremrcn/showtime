// The part that stays open for the session. It reads commands from stdin and answers on stdout, one line
// each, fields separated by tabs.
//
//   in   tile <id> <png>                a thumbnail to paint when the tile shows up on the screen
//        wake                           a message with thumbnails entered the screen or moved
//        preview <n> <path> <cache>     make a file's thumbnail
//        clipboard <n>                  make the thumbnail of the picture that was just pasted
//        keep <path> <copy>             copy a file, so that its next version can be compared with it
//        view <list file> <index>       open the viewer
//        load <path>                    open a sound ahead of time
//        play <path>, seek <path> <0-1>, speed, stop
//        log <file>, snapshot <png>     for testing
//   out  preview <n> <kind> <width> <height> <seconds> <colors> <wave> <pages>
//        clipboard <n> <path> <cache>, then the same from <kind> on
//        sound <path> <position> <length> <playing 0/1> <speed>
//        error <path>
//        viewer <event>
//        mark <number> <path> <name> <second, p and a page, or -> <x> <y> <width> <height> <picture> <note>
//        pick <name> <path>
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

class Service
{
    /// The mod reads this exit code as "resting, start me again when needed".
    const int Resting = 7;

    readonly StreamReader input;
    readonly StreamWriter output;
    Dispatcher dispatcher;
    Painter painter;
    Viewer viewer;
    Sounds sounds;
    string folder;
    readonly DispatcherTimer rest = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };

    public Service()
    {
        // Attaching to Claude's console replaces both, so they are taken first.
        input = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false));
        output = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };
        afterWork = new Timer(delegate { if (workers == 0) Native.ReleaseMemory(); }, null, Timeout.Infinite, Timeout.Infinite);
    }

    void Send(params object[] fields)
    {
        try { lock (output) output.Write(string.Join("\t", fields) + "\n"); }
        catch (IOException) { Environment.Exit(0); }
    }

    public int Run(int claudePid, string folder)
    {
        if (claudePid > 0) TakeOver(claudePid);
        this.folder = folder;
        dispatcher = Preview.Screen = Dispatcher.CurrentDispatcher;
        Directory.CreateDirectory(folder);
        sounds = new Sounds(folder, Send);
        // Windows' video layer keeps about 150 MB once a video has played. Ending the process gives it back.
        rest.Tick += delegate
        {
            if (sounds.Playing || (viewer != null && viewer.IsOpen) || workers > 0 || !first.IsEmpty) return;
            Environment.Exit(Resting);
        };

        new Thread(ReadCommands) { IsBackground = true }.Start();
        painter = new Painter(claudePid);
        if (claudePid > 0)
        {
            var painting = new Thread(delegate() { if (painter.Run() == 0) Environment.Exit(0); });
            painting.IsBackground = true;
            painting.Priority = ThreadPriority.BelowNormal;
            painting.Start();
        }
        Dispatcher.Run();
        return 0;
    }

    Mutex seat;

    /// One helper for one Claude, and the latest is the one that counts. When the mod is loaded again, Claude Code
    /// lets go of the old helper, but its pipe can stay open: a process started at the same moment inherits it.
    void TakeOver(int claudePid)
    {
        var leave = new EventWaitHandle(false, EventResetMode.AutoReset, "showtime-leave-" + claudePid);
        seat = new Mutex(false, "showtime-seat-" + claudePid);
        try
        {
            for (int i = 0; i < 20 && !seat.WaitOne(i == 0 ? 0 : 150); i++) leave.Set();
        }
        catch (AbandonedMutexException) { } // The other one has left, and the seat is ours.
        leave.Reset();
        new Thread(delegate() { leave.WaitOne(); Environment.Exit(0); }) { IsBackground = true }.Start();
    }

    void ReadCommands()
    {
        string line;
        while ((line = input.ReadLine()) != null)
        {
            var fields = line.Split('\t');
            dispatcher.BeginInvoke((Action)delegate
            {
                try { Execute(fields); }
                catch (Exception e) { Send("error", fields.Length > 1 ? fields[1] : "", e.Message.Replace('\n', ' ')); }
            });
        }
        // Claude closed the pipe.
        Environment.Exit(0);
    }

    void Execute(string[] fields)
    {
        switch (fields[0])
        {
            case "tile": painter.Add(int.Parse(fields[1]), fields[2]); break;
            case "wake": painter.Wake(); break;
            case "preview": Queue(delegate { MakePreview(fields[1], fields[2], fields[3]); }); break;
            case "clipboard": PreviewPasted(fields[1]); break;
            case "keep": later.Enqueue(delegate { Keep(fields[1], fields[2]); }); StartWorker(); break;
            case "view": OpenViewer(fields[1], int.Parse(fields[2])); break;
            case "load": sounds.Load(fields[1]); break;
            case "play": sounds.Toggle(fields[1]); break;
            case "seek": sounds.Seek(fields[1], double.Parse(fields[2], CultureInfo.InvariantCulture)); break;
            case "speed": sounds.NextSpeed(); break;
            case "stop": sounds.Stop(); break;
            case "log": painter.Log = fields[1]; break;
            case "snapshot": viewer.Snapshot(fields[1]); break;
        }
    }

    // --- previews: two workers that live only while there is work. Small thumbnails first; the larger copies
    // are written when every card is out.

    readonly ConcurrentQueue<Action> first = new ConcurrentQueue<Action>(), later = new ConcurrentQueue<Action>();
    readonly Timer afterWork;
    int workers;

    void Queue(Action work)
    {
        first.Enqueue(work);
        StartWorker();
    }

    void StartWorker()
    {
        if (Interlocked.Increment(ref workers) > 2) { Interlocked.Decrement(ref workers); return; }
        new Thread(delegate()
        {
            Action work;
            while (true)
            {
                bool waitedFor = first.TryDequeue(out work);
                if (!waitedFor && !later.TryDequeue(out work)) break;
                Thread.CurrentThread.Priority = waitedFor ? ThreadPriority.Normal : ThreadPriority.Lowest;
                try { work(); }
                catch (Exception) { }
            }
            EndThread();
            // Decoded frames are large. Handing the memory back at once would slow the next preview down.
            if (Interlocked.Decrement(ref workers) == 0) afterWork.Change(10000, Timeout.Infinite);
            if (!first.IsEmpty) StartWorker();
        }) { IsBackground = true }.Start();
    }

    /// WPF gives every thread that touches a picture a hidden window, and keeps its class until told otherwise.
    public static void EndThread()
    {
        var mine = Dispatcher.FromThread(Thread.CurrentThread);
        if (mine != null) mine.InvokeShutdown();
    }

    void MakePreview(string number, string path, string cache)
    {
        Preview preview;
        try { preview = Preview.Of(path, cache); }
        catch (Exception) { preview = new Preview(); }
        Send("preview", number, preview);
        if (preview.Later != null) later.Enqueue(preview.Later);
    }

    // --- earlier versions. Copied when everything else is done, and never in the way of a program that wants
    // to write the file.

    const long LargestKept = 60L << 20, MostKept = 200L << 20;

    static void Keep(string path, string copy)
    {
        if (File.Exists(copy)) return;
        using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        {
            if (file.Length > LargestKept) return;
            using (var target = File.Create(copy + ".new")) file.CopyTo(target, 1 << 20);
        }
        Bitmaps.Replace(copy + ".new", copy);
        long sum = 0;
        foreach (var kept in new DirectoryInfo(Path.GetDirectoryName(copy)).GetFiles("*.kept.*").OrderByDescending(f => f.LastWriteTimeUtc))
        {
            sum += kept.Length;
            if (sum <= MostKept) continue;
            try { kept.Delete(); }
            catch (IOException) { } // It is being looked at.
        }
    }

    // --- the picture that was just pasted. It has no file until the message is sent, so it is looked for
    // where it came from.

    uint usedClipboard;

    void PreviewPasted(string number)
    {
        uint sequence = Native.GetClipboardSequenceNumber();
        // The clipboard has not changed since the last preview: this picture was probably dragged in.
        bool stale = sequence == usedClipboard;
        usedClipboard = sequence;
        string cache = Path.Combine(folder, "pasted-" + number);
        for (int i = 0; i < 5; i++)
        {
            try
            {
                string path = ImageFileOnClipboard();
                bool picture = path == null && Clipboard.ContainsImage();
                if (path == null && (!picture || stale)) path = SelectedInExplorer();
                if (path != null)
                {
                    Queue(delegate
                    {
                        var preview = Preview.Of(path, cache);
                        Send("clipboard", number, path, cache, preview);
                        later.Enqueue(preview.Later);
                    });
                    return;
                }
                if (!picture) return;
                // Screenshots arrive with their transparency set to zero, so it is dropped.
                var copy = new WriteableBitmap(new FormatConvertedBitmap(Clipboard.GetImage(), PixelFormats.Bgr24, null, 0));
                copy.Freeze();
                Queue(delegate
                {
                    var preview = Preview.OfImage(copy, copy.PixelWidth, copy.PixelHeight, 1, cache);
                    Send("clipboard", number, cache + ".source.png", cache, preview);
                    later.Enqueue(preview.Later);
                    Save(copy, cache + ".source.png");
                });
                return;
            }
            catch (COMException) { Thread.Sleep(40); } // Another program holds the clipboard.
        }
    }

    static void Save(BitmapSource image, string file)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using (var stream = File.Create(file + ".new")) encoder.Save(stream);
        Bitmaps.Replace(file + ".new", file);
    }

    /// A picture copied in Explorer is a file on the clipboard; a copied path is text.
    static string ImageFileOnClipboard()
    {
        if (Clipboard.ContainsFileDropList()) return Clipboard.GetFileDropList().Cast<string>().FirstOrDefault(IsImageFile);
        if (!Clipboard.ContainsText()) return null;
        string text = Clipboard.GetText().Trim().Trim('"');
        return text.Length < 400 && !text.Contains("\n") && IsImageFile(text) ? text : null;
    }

    static bool IsImageFile(string path)
    {
        try { return Preview.IsImage(path) && File.Exists(path); }
        catch (Exception) { return false; }
    }

    /// Claude Code does not say which file was dragged in, but a dragged file stays selected in its folder.
    /// Only the folder window right behind the terminal is asked, or else the desktop.
    static string SelectedInExplorer()
    {
        object shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application")), windows = Get(shell, "Windows");
        var selected = new Dictionary<IntPtr, string>();
        int count = (int)Get(windows, "Count");
        for (int i = 0; i < count; i++)
        {
            try
            {
                object window = Get(windows, "Item", i);
                string path = SelectedImage(window);
                if (path != null) selected[new IntPtr(Convert.ToInt64(Get(window, "HWND")))] = path;
            }
            catch (Exception) { }
        }
        string found = null;
        int seen = 0;
        Native.EnumWindows(delegate(IntPtr window, IntPtr parameter)
        {
            Native.Rect rect;
            if (!Native.IsWindowVisible(window) || Native.IsIconic(window)) return true;
            Native.GetWindowRect(window, out rect);
            if (rect.Width < 200 || rect.Height < 120) return true;
            return !selected.TryGetValue(window, out found) && ++seen < 4;
        }, IntPtr.Zero);
        if (found != null) return found;
        try
        {
            // The desktop is window class 8; 1 asks for its automation object.
            var arguments = new object[] { 0, 0, 8, 0, 1 };
            var byReference = new ParameterModifier(5);
            byReference[3] = true;
            object desktop = windows.GetType().InvokeMember("FindWindowSW", BindingFlags.InvokeMethod, null, windows, arguments, new[] { byReference }, null, null);
            return SelectedImage(desktop);
        }
        catch (Exception) { return null; }
    }

    static string SelectedImage(object window)
    {
        object items = Get(Get(window, "Document"), "SelectedItems");
        int count = Math.Min(20, (int)Get(items, "Count"));
        for (int i = 0; i < count; i++)
        {
            string path = (string)Get(Get(items, "Item", i), "Path");
            if (IsImageFile(path)) return path;
        }
        return null;
    }

    public static object Get(object target, string member, params object[] arguments)
    {
        return target.GetType().InvokeMember(member, BindingFlags.GetProperty | BindingFlags.InvokeMethod, null, target, arguments);
    }

    void OpenViewer(string list, int index)
    {
        if (viewer == null)
        {
            string data = Path.GetDirectoryName(folder);
            viewer = new Viewer { SettingsFile = Path.Combine(data, "viewer.ini"), LevelsClip = Path.Combine(data, "levels.mp4"), MarkFolder = folder };
            viewer.Opened = delegate { sounds.Pause(); };
            viewer.Closed = delegate { rest.Stop(); rest.Start(); };
            viewer.Event = delegate(string text) { Send("viewer", text); };
            viewer.Marked = delegate(string text) { Send("mark", text); };
            viewer.Picked = delegate(string text) { Send("pick", text); };
            viewer.Create();
        }
        viewer.Open(list, index);
    }
}
