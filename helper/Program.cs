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
        if (!File.Exists(path) && !Directory.Exists(path)) return OpenFile(Path.GetDirectoryName(path));
        IntPtr item;
        uint attributes;
        if (Native.SHParseDisplayName(path, IntPtr.Zero, out item, 0, out attributes) != 0) return 7;
        int result = 0;
        // A busy Explorer can take its time.
        Native.StartInFront("CabinetWClass", 12000, delegate { result = Native.SHOpenFolderAndSelectItems(item, 0, IntPtr.Zero, 0); });
        Native.ILFree(item);
        return result;
    }

    static int OpenFile(string path)
    {
        Native.StartInFront(null, 5000, delegate { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); });
        return 0;
    }
}
