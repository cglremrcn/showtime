// PDF pages, drawn by the renderer that is part of Windows. Once it has drawn a page it holds on to over
// 100 MB, and a broken file can take it down. So it runs in a process of its own, which ends with the PDF.
using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
#if PDF
using System.Threading;
using Windows.Data.Pdf;
using Windows.Foundation;
using Windows.Storage.Streams;
#endif

/// This side: asks for pages. The methods wait for the answer and belong on a background thread.
class Pdf : IDisposable
{
    readonly Process process;
    readonly BinaryReader answers;
    readonly BinaryWriter questions;
    public readonly int Pages;

    public static bool Is(string path) { return path.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase); }

    public Pdf(string path, ProcessPriorityClass priority)
    {
        process = Process.Start(new ProcessStartInfo(Assembly.GetExecutingAssembly().Location, "pages \"" + path + "\"")
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true,
        });
        process.PriorityClass = priority;
        answers = new BinaryReader(process.StandardOutput.BaseStream);
        questions = new BinaryWriter(process.StandardInput.BaseStream);
        Pages = answers.ReadInt32(); // Throws when the other side could not open the file and ended.
    }

    /// The page as large as it fits into the box, in pixels, up to 12 million of them.
    public BitmapSource Draw(int page, int width, int height)
    {
        questions.Write(page);
        questions.Write(width);
        questions.Write(height);
        questions.Flush();
        int wide = answers.ReadInt32(), high = answers.ReadInt32();
        var picture = BitmapSource.Create(wide, high, 96, 96, PixelFormats.Bgr32, null, answers.ReadBytes(wide * high * 4), wide * 4);
        picture.Freeze();
        return picture;
    }

    public void Dispose()
    {
        try { process.Kill(); }
        catch (Exception) { } // It has ended by itself.
        process.Dispose();
    }
}

/// The other side: draws pages until its input closes.
static class PdfPages
{
#if PDF
    public static int Serve(string path)
    {
        var questions = new BinaryReader(Console.OpenStandardInput());
        var answers = new BinaryWriter(Console.OpenStandardOutput());
        // Read into memory, so that the file can be replaced while it is on the screen.
        var content = new InMemoryRandomAccessStream();
        var writer = new DataWriter(content.GetOutputStreamAt(0));
        using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            writer.WriteBytes(new BinaryReader(file).ReadBytes((int)file.Length));
        Wait(writer.StoreAsync());
        var document = Wait(PdfDocument.LoadFromStreamAsync(content));
        answers.Write((int)document.PageCount);
        answers.Flush();
        CreateRenderer();
        while (true)
        {
            int page, width, height;
            try
            {
                page = questions.ReadInt32();
                width = questions.ReadInt32();
                height = questions.ReadInt32();
            }
            catch (EndOfStreamException) { return 0; }
            using (var sheet = document.GetPage((uint)page))
            {
                double scale = Math.Min(width / sheet.Size.Width, height / sheet.Size.Height);
                scale = Math.Min(scale, Math.Sqrt(12e6 / (sheet.Size.Width * sheet.Size.Height)));
                scale = Math.Min(scale, LongestSide / Math.Max(sheet.Size.Width, sheet.Size.Height));
                width = Math.Max(1, (int)Math.Round(sheet.Size.Width * scale));
                height = Math.Max(1, (int)Math.Round(sheet.Size.Height * scale));
                var picture = Draw(sheet, width, height);
                answers.Write(width);
                answers.Write(height);
                answers.Write(picture);
                answers.Flush();
            }
        }
    }

    static T Wait<T>(IAsyncOperation<T> work)
    {
        var done = new ManualResetEvent(false);
        work.Completed = delegate { done.Set(); };
        done.WaitOne();
        return work.GetResults();
    }

    // --- Direct3D. PdfPage.RenderToStreamAsync would be simpler, but it loads the graphics driver first, which
    // takes longer than everything else together. Here Windows' software device does the drawing.

    // A texture has at most 16384 rows.
    const int LongestSide = 16000;
    const int SoftwareDevice = 5, RenderTarget = 0x20, ForReading = 0x20000, Staging = 3, Bgra = 87;

    static IntPtr device, context;
    static IRenderer renderer;

    static void CreateRenderer()
    {
        const uint BgraSupport = 0x20, SdkVersion = 7;
        Check(D3D11CreateDevice(IntPtr.Zero, SoftwareDevice, IntPtr.Zero, BgraSupport, IntPtr.Zero, 0, SdkVersion, out device, IntPtr.Zero, out context));
        IntPtr dxgi;
        var id = new Guid("54EC77FA-1377-44E6-8C32-88FD5F44C84C"); // IDXGIDevice
        Check(Marshal.QueryInterface(device, ref id, out dxgi));
        Check(PdfCreateRenderer(dxgi, out renderer));
        Marshal.Release(dxgi);
    }

    /// Four bytes a pixel, blue first, no padding.
    static byte[] Draw(PdfPage sheet, int width, int height)
    {
        IntPtr drawn = CreateTexture(width, height, 0, RenderTarget, 0), readable = CreateTexture(width, height, Staging, 0, ForReading), surface;
        var id = new Guid("CAFCB56C-6AC3-4889-BF47-9E23BBD260EC"); // IDXGISurface
        Check(Marshal.QueryInterface(drawn, ref id, out surface));
        var options = new RenderParameters { Width = (uint)width, Height = (uint)height, Red = 1, Green = 1, Blue = 1, Alpha = 1, IgnoreHighContrast = 1 };
        Check(renderer.RenderPageToSurface(sheet, surface, new Point(), ref options));

        Mapped mapped;
        Method<CopyResource>(context, 47)(context, readable, drawn);
        Check(Method<Map>(context, 14)(context, readable, 0, 1, 0, out mapped));
        var picture = new byte[width * height * 4];
        for (int y = 0; y < height; y++) Marshal.Copy(mapped.Data + y * mapped.Row, picture, y * width * 4, width * 4);
        Method<Unmap>(context, 15)(context, readable, 0);
        foreach (var used in new[] { surface, drawn, readable }) Marshal.Release(used);
        return picture;
    }

    static IntPtr CreateTexture(int width, int height, int usage, int bind, int access)
    {
        IntPtr texture;
        var description = new Texture { Width = width, Height = height, Levels = 1, Count = 1, Format = Bgra, Samples = 1, Usage = usage, Bind = bind, Access = access };
        Check(Method<CreateTexture2D>(device, 5)(device, ref description, IntPtr.Zero, out texture));
        return texture;
    }

    static void Check(int result) { if (result < 0) Marshal.ThrowExceptionForHR(result); }

    /// A method of a COM object, by its place in the interface.
    static T Method<T>(IntPtr target, int place)
    {
        return (T)(object)Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(Marshal.ReadIntPtr(target), place * IntPtr.Size), typeof(T));
    }

    delegate int CreateTexture2D(IntPtr device, ref Texture description, IntPtr data, out IntPtr texture);
    delegate void CopyResource(IntPtr context, IntPtr target, IntPtr source);
    delegate int Map(IntPtr context, IntPtr resource, uint part, int type, uint flags, out Mapped mapped);
    delegate void Unmap(IntPtr context, IntPtr resource, uint part);

    [DllImport("d3d11.dll")] static extern int D3D11CreateDevice(IntPtr adapter, int type, IntPtr software, uint flags, IntPtr levels, uint count, uint version, out IntPtr device, IntPtr level, out IntPtr context);
    [DllImport("Windows.Data.Pdf.dll")] static extern int PdfCreateRenderer(IntPtr device, out IRenderer renderer);

    [StructLayout(LayoutKind.Sequential)]
    struct Texture { public int Width, Height, Levels, Count, Format, Samples, Quality, Usage, Bind, Access, Other; }

    [StructLayout(LayoutKind.Sequential)]
    struct Mapped { public IntPtr Data; public int Row, Slice; }

    [StructLayout(LayoutKind.Sequential)]
    struct Point { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    struct RenderParameters { public float Left, Top, Right, Bottom; public uint Width, Height; public float Red, Green, Blue, Alpha; public byte IgnoreHighContrast; }

    [ComImport, Guid("7D9DCD91-D277-4947-8527-07A0DAEDA94A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IRenderer
    {
        [PreserveSig] int RenderPageToSurface([MarshalAs(UnmanagedType.IUnknown)] object page, IntPtr surface, Point offset, ref RenderParameters options);
    }
#else
    // A Windows without this renderer: PDFs keep a plain card.
    public static int Serve(string path) { return 1; }
#endif
}
