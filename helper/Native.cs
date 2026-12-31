// The Win32 calls the helper needs.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

static class Native
{
    [StructLayout(LayoutKind.Sequential)]
    public struct Coord { public short X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    public struct SmallRect { public short Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    public struct ScreenInfo { public Coord Size, Cursor; public short Attributes; public SmallRect Window; public Coord Maximum; }

    [StructLayout(LayoutKind.Sequential)]
    public struct Cell { public ushort Char; public ushort Attributes; }

    [StructLayout(LayoutKind.Sequential)]
    public struct Rect
    {
        public int Left, Top, Right, Bottom;
        public int Width { get { return Right - Left; } }
        public int Height { get { return Bottom - Top; } }
    }

    // Console
    [DllImport("kernel32.dll", SetLastError = true)] public static extern bool AttachConsole(int pid);
    [DllImport("kernel32.dll")] public static extern bool FreeConsole();
    [DllImport("kernel32.dll")] public static extern bool SetConsoleCtrlHandler(IntPtr handler, bool add);
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] public static extern IntPtr CreateFileW(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)] public static extern bool GetConsoleScreenBufferInfo(IntPtr console, out ScreenInfo info);
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] public static extern bool ReadConsoleOutputW(IntPtr console, [Out] Cell[] cells, Coord size, Coord origin, ref SmallRect region);
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] public static extern bool WriteConsoleW(IntPtr console, string text, int length, out int written, IntPtr reserved);

    // Windows
    public delegate bool EnumProc(IntPtr window, IntPtr parameter);
    [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc callback, IntPtr parameter);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr window);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("user32.dll")] public static extern bool BringWindowToTop(IntPtr window);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr window, int command);
    [DllImport("user32.dll")] public static extern bool AttachThreadInput(uint thread, uint other, bool attach);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr window, IntPtr process);
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] public static extern IntPtr SetWindowLongPtr(IntPtr window, int index, IntPtr value);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr window, out Rect rect);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr window, StringBuilder name, int size);
    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")] public static extern uint GetClipboardSequenceNumber();
    [DllImport("dwmapi.dll")] public static extern int DwmGetWindowAttribute(IntPtr window, int attribute, out Rect value, int size);

    // Process and shell
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    [DllImport("kernel32.dll")] static extern bool SetProcessWorkingSetSize(IntPtr process, IntPtr minimum, IntPtr maximum);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] public static extern int SHParseDisplayName(string name, IntPtr context, out IntPtr item, uint attributes, out uint result);
    [DllImport("shell32.dll")] public static extern int SHOpenFolderAndSelectItems(IntPtr item, uint count, IntPtr items, uint flags);
    [DllImport("shell32.dll")] public static extern void ILFree(IntPtr item);

    public static string ClassName(IntPtr window)
    {
        var name = new StringBuilder(200);
        GetClassName(window, name, name.Capacity);
        return name.ToString();
    }

    /// A program started in the background opens its window behind the others. Borrowing the foreground
    /// thread's input lets it come to the front.
    public static void BringToFront(IntPtr window)
    {
        IntPtr front = GetForegroundWindow();
        if (front == window) return;
        uint mine = GetCurrentThreadId(), theirs = GetWindowThreadProcessId(front, IntPtr.Zero);
        bool attached = theirs != 0 && theirs != mine && AttachThreadInput(mine, theirs, true);
        if (IsIconic(window)) ShowWindow(window, 9);
        BringWindowToTop(window);
        SetForegroundWindow(window);
        if (attached) AttachThreadInput(mine, theirs, false);
    }

    public static HashSet<IntPtr> VisibleWindows(string className)
    {
        var windows = new HashSet<IntPtr>();
        EnumWindows(delegate(IntPtr window, IntPtr parameter)
        {
            if (IsWindowVisible(window) && (className == null || ClassName(window) == className)) windows.Add(window);
            return true;
        }, IntPtr.Zero);
        return windows;
    }

    /// Waits for a window that was not there before and brings it to the front. When none appears, the
    /// program reused one of its own windows and there is nothing to do.
    public static void BringNewWindowToFront(HashSet<IntPtr> before, string className, int timeoutMs)
    {
        var waited = Stopwatch.StartNew();
        while (waited.ElapsedMilliseconds < timeoutMs)
        {
            Thread.Sleep(60);
            foreach (var window in VisibleWindows(className))
            {
                Rect rect;
                GetWindowRect(window, out rect);
                if (before.Contains(window) || rect.Width < 200 || rect.Height < 120) continue;
                Thread.Sleep(80);
                BringToFront(window);
                return;
            }
        }
    }

    /// Collects garbage and hands unused pages back to Windows.
    public static void ReleaseMemory()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        SetProcessWorkingSetSize(Process.GetCurrentProcess().Handle, new IntPtr(-1), new IntPtr(-1));
    }
}
