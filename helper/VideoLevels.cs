// On most graphics drivers, video drawn by WPF comes out washed out: black arrives as 16 and white as 235.
// A clip that is known to be half black and half white is played once and measured; when the levels are off,
// a small shader stretches them back.
using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

class VideoLevels : ShaderEffect
{
    const string Shader = "sampler2D input : register(s0); float2 levels : register(c0);"
        + "float4 main(float2 uv : TEXCOORD) : COLOR { float4 c = tex2D(input, uv); c.rgb = saturate((c.rgb - levels.x) * levels.y); return c; }";

    [ComImport, Guid("8BA5FB08-5195-40e2-AC58-0D989C3A0102"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IBlob { [PreserveSig] IntPtr GetBufferPointer(); [PreserveSig] IntPtr GetBufferSize(); }

    [DllImport("d3dcompiler_47.dll")]
    static extern int D3DCompile(byte[] source, IntPtr length, [MarshalAs(UnmanagedType.LPStr)] string name, IntPtr defines, IntPtr include,
        [MarshalAs(UnmanagedType.LPStr)] string entry, [MarshalAs(UnmanagedType.LPStr)] string target, uint flags1, uint flags2, out IBlob code, out IBlob errors);

    public static readonly DependencyProperty InputProperty = RegisterPixelShaderSamplerProperty("Input", typeof(VideoLevels), 0);
    public static readonly DependencyProperty LevelsProperty = DependencyProperty.Register("Levels", typeof(Point), typeof(VideoLevels),
        new UIPropertyMetadata(new Point(0, 1), PixelShaderConstantCallback(0)));

    VideoLevels(double black, double white)
    {
        var source = Encoding.ASCII.GetBytes(Shader);
        IBlob code, errors;
        if (D3DCompile(source, new IntPtr(source.Length), null, IntPtr.Zero, IntPtr.Zero, "main", "ps_2_0", 0, 0, out code, out errors) < 0)
            throw new InvalidOperationException("The shader did not compile.");
        var compiled = new byte[code.GetBufferSize().ToInt32()];
        Marshal.Copy(code.GetBufferPointer(), compiled, 0, compiled.Length);
        var shader = new PixelShader();
        shader.SetStreamSource(new MemoryStream(compiled));
        PixelShader = shader;
        SetValue(LevelsProperty, new Point(black / 255, 255 / (white - black)));
        UpdateShaderValue(InputProperty);
        UpdateShaderValue(LevelsProperty);
    }

    /// Calls back with the correction, or null when the levels are already right.
    public static void Measure(string clip, Action<VideoLevels> done)
    {
        if (!File.Exists(clip)) return;
        var player = new MediaPlayer { Volume = 0, ScrubbingEnabled = true };
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
        int tries = 0;
        timer.Tick += delegate
        {
            const int Width = 64, Height = 36;
            var drawing = new DrawingVisual();
            using (var context = drawing.RenderOpen()) context.DrawVideo(player, new Rect(0, 0, Width, Height));
            var bitmap = new RenderTargetBitmap(Width, Height, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(drawing);
            var pixels = new byte[Width * Height * 4];
            bitmap.CopyPixels(pixels, Width * 4, 0);
            double black = pixels[(18 * Width + 12) * 4 + 1], white = pixels[(18 * Width + 52) * 4 + 1];
            // The first frames can still be empty.
            if (white < 100 && ++tries < 25) return;
            timer.Stop();
            player.Close();
            if (white < 100) return;
            VideoLevels effect = null;
            try { if (black > 4 || white < 250) effect = new VideoLevels(black, white); }
            catch (Exception) { }
            done(effect);
        };
        player.MediaOpened += delegate { player.Position = TimeSpan.FromMilliseconds(200); timer.Start(); };
        player.Open(new Uri(clip));
        player.Pause();
    }
}
