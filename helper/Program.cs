// Showtime's Windows helper. The mod compiles it once with the C# compiler that ships with Windows and
// talks to it over stdin and stdout. It opens no network connection.
//
//   showtime.exe serve <claude pid> <folder> <language>   runs for the session: thumbnails, previews, sound, viewer
//   showtime.exe view <list file> <index> <language>      opens the viewer on its own
//   showtime.exe pages <pdf>                              draws a PDF's pages for one of the two above
//   showtime.exe folder <path>                            shows a file in its folder, in front
//   showtime.exe open <path>                              opens a file with its own program, in front
using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows.Threading;

static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        try
        {
            // On its own, so that drawing a PDF page does not load the window system with the rest.
            return args.Length > 1 && args[0] == "pages" ? PdfPages.Serve(args[1]) : Run(args);
        }
        catch (Exception e)
        {
            Console.Error.WriteLine(e.Message);
            return 1;
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static int Run(string[] args)
    {
        Native.SetProcessDPIAware();
        string command = args.Length > 1 ? args[0] : "";
        switch (command)
        {
            case "serve":
                Strings.Use(args.Length > 3 ? args[3] : "");
                return new Service().Run(int.Parse(args[1]), args[2]);
            case "view":
                Strings.Use(args.Length > 3 ? args[3] : "");
                return View(args[1], int.Parse(args[2]));
            case "folder":
                return OpenFolder(args[1]);
            case "open":
                return OpenFile(args[1]);
            default:
                return 2;
        }
    }

    static int View(string list, int index)
    {
        var viewer = new Viewer();
        viewer.Closed = delegate { Dispatcher.CurrentDispatcher.BeginInvokeShutdown(DispatcherPriority.Normal); };
        viewer.Create();
        if (!viewer.Open(list, index)) return 2;
        Dispatcher.Run();
        return 0;
    }

    static int OpenFolder(string path)
    {
        // A file that got another name has left its folder behind.
        return ShowFolder(Path.GetDirectoryName(path), File.Exists(path) || Directory.Exists(path) ? Path.GetFileName(path) : null);
    }

    static int OpenFile(string path)
    {
        if (Directory.Exists(path)) return ShowFolder(path, null);
        Native.StartInFront(null, 5000, delegate { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); });
        return 0;
    }

    /// Shows a folder in front, with `file` selected in it. Windows has a call for that, but with it Windows 11
    /// 26H2 hides the window of a folder that is open already, and from then on nothing seems to happen.
    static int ShowFolder(string folder, string file)
    {
        if (!Directory.Exists(folder)) return 7;
        IntPtr window = WindowOf(folder, file);
        string arguments = file == null ? "\"" + folder + "\"" : "/select,\"" + Path.Combine(folder, file) + "\"";
        if (window != IntPtr.Zero) Native.BringToFront(window);
        else Native.StartInFront("CabinetWClass", 12000, delegate { Process.Start("explorer.exe", arguments); });
        return 0;
    }

    /// The window that shows `folder` now, after selecting `file` in it. Zero when there is none.
    static IntPtr WindowOf(string folder, string file)
    {
        object windows = Service.Get(Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application")), "Windows");
        for (int i = 0; i < (int)Service.Get(windows, "Count"); i++)
        {
            try
            {
                object window = Service.Get(windows, "Item", i), view = Service.Get(window, "Document"), shown = Service.Get(view, "Folder");
                var handle = new IntPtr(Convert.ToInt64(Service.Get(window, "HWND")));
                // The list also has windows that are hidden, and the tabs behind the one that is shown.
                if (!string.Equals((string)Service.Get(Service.Get(shown, "Self"), "Path"), folder, StringComparison.OrdinalIgnoreCase)
                    || !Native.IsWindowVisible(handle) || !Native.Title(handle).Contains((string)Service.Get(window, "LocationName"))) continue;
                object item = file == null ? null : Service.Get(shown, "ParseName", file);
                // Select this one and no other, scroll to it and give it the focus.
                if (item != null) Service.Get(view, "SelectItem", item, 1 + 4 + 8 + 16);
                return handle;
            }
            catch (Exception) { }
        }
        return IntPtr.Zero;
    }
}
