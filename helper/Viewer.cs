// The window that covers the terminal while a video, picture or PDF is open. It is created once, hidden instead
// of closed, and follows the terminal when that moves.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using Path = System.IO.Path;

partial class Viewer
{
    class Item { public string Name, File, Cover, Before, Group; }

    const string WindowsTerminal = "CASCADIA_HOSTING_WINDOW_CLASS";
    const uint NoActivateNoOrder = 0x0014;
    const int OffScreen = -32000;
    static readonly double[] Speeds = { 0.5, 0.75, 1, 1.25, 1.5, 2 };

    public Action Opened, Closed;
    public Action<string> Event, Marked, Picked;
    public string SettingsFile, LevelsClip, MarkFolder;

    readonly List<Item> items = new List<Item>();
    readonly DispatcherTimer clock = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(50) };
    readonly DispatcherTimer hideControls = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(2200) };
    readonly DispatcherTimer releaseMemory = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
    readonly Stopwatch sinceRequest = new Stopwatch();

    Window window;
    IntPtr handle, terminal;
    Native.Rect bounds;
    Grid root, body;
    Rectangle backdrop;
    MediaElement video;
    Image picture, cover;
    Gif gif;
    int index;
    bool playing, fullScreen, isPicture;
    double volume = 1, speed = 1;

    public bool IsOpen { get { return window.IsVisible; } }
    Item Current { get { return items[index]; } }
    FrameworkElement Stage { get { return isPicture ? (FrameworkElement)picture : video; } }
    bool CanPlay { get { return !isPicture || gif != null; } }
    /// Where a video or GIF is; -1 for what stands still.
    double Moment { get { return gif != null ? gif.Second : isPicture ? -1 : video.Position.TotalSeconds; } }
    double Length { get { return video.NaturalDuration.HasTimeSpan ? video.NaturalDuration.TimeSpan.TotalSeconds : 0; } }

    // --- building

    public void Create()
    {
        ReadSettings();
        window = new Window
        {
            WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, ShowActivated = false, Title = "Showtime",
            WindowStartupLocation = WindowStartupLocation.Manual, Left = OffScreen, Top = OffScreen, Width = 800, Height = 500,
            Background = Paint("#0B0B0C"), UseLayoutRounding = true, SnapsToDevicePixels = true,
        };
        TextOptions.SetTextFormattingMode(window, TextFormattingMode.Display);
        window.Closing += (sender, e) => { e.Cancel = true; Close(); };

        root = new Grid();
        window.Content = root;
        backdrop = new Rectangle { Fill = Backdrop };
        root.Children.Add(backdrop);
        body = new Grid { Background = Brushes.Transparent };
        body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(58) });
        body.RowDefinitions.Add(new RowDefinition());
        body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(96) });
        root.Children.Add(body);
        body.MouseLeftButtonUp += delegate
        {
            if (speedMenu.IsVisible) speedMenu.Visibility = Visibility.Collapsed;
            else if (!fullScreen) Close();
        };
        body.MouseMove += delegate { ShowControls(); };
        body.MouseWheel += (sender, e) =>
        {
            if (pdf != null) WheelPages(e.Delta);
            else if (!isPicture) SetVolume(volume + (e.Delta > 0 ? 0.05 : -0.05), true);
        };

        stageArea = new Grid { ClipToBounds = true };
        after = new Grid();
        stageArea.Children.Add(after);
        stageArea.SizeChanged += delegate { if (pdf != null) sharpen.Start(); };
        sharpen.Tick += delegate { ShowPage(); };
        body.Children.Add(stageArea);
        BuildStage();
        BuildZoom();
        BuildMarks();
        BuildControls();

        window.PreviewKeyDown += OnKey;
        window.PreviewTextInput += (sender, e) => OnText(e.Text);
        clock.Tick += delegate
        {
            ShowProgress();
            if (comparing) KeepTogether();
            if (terminal != IntPtr.Zero) FollowTerminal();
        };
        hideControls.Tick += delegate
        {
            hideControls.Stop();
            if (!fullScreen || !playing) return;
            Fade(topBar, 0);
            Fade(bottomBar, 0);
            window.Cursor = Cursors.None;
        };
        releaseMemory.Tick += delegate
        {
            releaseMemory.Stop();
            if (!window.IsVisible) Native.ReleaseMemory();
        };

        // The first showing is slow, so it happens off the screen.
        window.Show();
        handle = new WindowInteropHelper(window).Handle;
        window.Hide();
        if (LevelsClip != null) VideoLevels.Measure(LevelsClip, delegate(VideoLevels effect) { video.Effect = effect; });
    }

    void BuildStage()
    {
        video = MakeVideo();
        picture = new Image { Stretch = Stretch.Uniform, Cursor = Cursors.Hand };
        // The first frame or page, shown until the real one is ready.
        cover = new Image { Stretch = Stretch.Uniform, IsHitTestVisible = false };
        foreach (var part in StageElements()) PrepareStage(part, after);
        BuildPages();
        video.MediaOpened += delegate
        {
            Report("video " + sinceRequest.ElapsedMilliseconds);
            DrawTicks();
            video.SpeedRatio = speed;
            video.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(120)));
        };
        video.MediaEnded += delegate { video.Position = TimeSpan.Zero; video.Play(); };
        video.MediaFailed += delegate { if (video.Source != null) OpenWithItsProgram(); };
    }

    static MediaElement MakeVideo()
    {
        return new MediaElement
        {
            LoadedBehavior = MediaState.Manual, UnloadedBehavior = MediaState.Manual, Stretch = Stretch.Uniform, ScrubbingEnabled = true, Cursor = Cursors.Hand,
        };
    }

    void PrepareStage(FrameworkElement part, Panel layer)
    {
        RenderOptions.SetBitmapScalingMode(part, BitmapScalingMode.HighQuality);
        part.HorizontalAlignment = HorizontalAlignment.Center;
        part.VerticalAlignment = VerticalAlignment.Center;
        part.SizeChanged += delegate
        {
            RoundCorners(part);
            if (comparing) MoveLine(split);
        };
        layer.Children.Add(part);
    }

    void FitStage(FrameworkElement part)
    {
        // Under a page the next one looks out.
        double below = pdf != null && !comparing ? NextPageShows : 4;
        part.Margin = fullScreen && pdf == null ? new Thickness(0) : new Thickness(96, 4, 96, below);
        if (fullScreen || part.ActualWidth > 0) RoundCorners(part);
    }

    IEnumerable<FrameworkElement> StageElements()
    {
        yield return cover;
        yield return video;
        yield return picture;
    }

    void RoundCorners(FrameworkElement part)
    {
        part.Clip = fullScreen ? null : new RectangleGeometry(new Rect(0, 0, part.ActualWidth, part.ActualHeight), 10, 10);
    }

    void Report(string text) { if (Event != null) Event(text); }

    // --- opening and closing

    /// The list has one item a line: name, file, first frame, earlier version, and what pictures that can
    /// stand side by side share (hooks/draw.tsx); separated by tabs.
    public bool Open(string list, int start)
    {
        sinceRequest.Restart();
        items.Clear();
        marks.Clear();
        foreach (var line in File.ReadAllLines(list, Encoding.UTF8))
        {
            var fields = line.Split('\t');
            Array.Resize(ref fields, 5);
            if (fields[1] != null) items.Add(new Item { Name = fields[0], File = fields[1], Cover = fields[2], Before = fields[3], Group = fields[4] });
        }
        if (items.Count == 0) return false;
        index = Math.Max(0, Math.Min(start, items.Count - 1));
        if (Opened != null) Opened();

        // The clicked terminal is in front. If something else is, the whole screen under the mouse is used.
        IntPtr front = Native.GetForegroundWindow();
        if (front == handle) front = terminal;
        terminal = Native.ClassName(front) == WindowsTerminal ? front : IntPtr.Zero;
        bounds = terminal != IntPtr.Zero ? FrameOf(terminal) : WorkArea();
        fullScreen = false;
        LayOut();
        speedMenu.Visibility = Visibility.Collapsed;
        Native.SetWindowLongPtr(handle, -8, terminal); // Owner: stays above the terminal and nothing else.

        root.BeginAnimation(UIElement.OpacityProperty, null);
        root.Opacity = 0;
        MoveTo(bounds);
        window.Show();
        // A process started from a hidden console gets its first window hidden; asking again shows it.
        Native.ShowWindow(handle, 5);
        MoveTo(bounds);
        Native.BringToFront(handle);
        window.Activate();
        window.Focus();
        root.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(110)));
        ShowItem();
        clock.Start();
        Report("window " + sinceRequest.ElapsedMilliseconds);
        return true;
    }

    void Close()
    {
        if (fullScreen) { SetFullScreen(false); return; }
        CancelNote();
        SetMarking(false);
        clock.Stop();
        hideControls.Stop();
        Unload();
        root.BeginAnimation(UIElement.OpacityProperty, null);
        root.Opacity = 0;
        window.Cursor = null;
        if (terminal != IntPtr.Zero) Native.SetForegroundWindow(terminal);
        window.Hide();
        Native.SetWindowPos(handle, IntPtr.Zero, OffScreen, OffScreen, 320, 200, NoActivateNoOrder);
        WriteSettings();
        releaseMemory.Stop();
        releaseMemory.Start();
        if (Closed != null) Closed();
    }

    static Native.Rect FrameOf(IntPtr window)
    {
        Native.Rect rect;
        // The visible frame, without the shadow Windows counts in.
        if (Native.DwmGetWindowAttribute(window, 9, out rect, 16) != 0) Native.GetWindowRect(window, out rect);
        return rect;
    }

    static Native.Rect WorkArea()
    {
        var area = System.Windows.Forms.Screen.FromPoint(System.Windows.Forms.Cursor.Position).WorkingArea;
        return new Native.Rect { Left = area.Left, Top = area.Top, Right = area.Right, Bottom = area.Bottom };
    }

    void MoveTo(Native.Rect rect) { Native.SetWindowPos(handle, IntPtr.Zero, rect.Left, rect.Top, rect.Width, rect.Height, NoActivateNoOrder); }

    void FollowTerminal()
    {
        if (fullScreen || Native.IsIconic(terminal)) return;
        var now = FrameOf(terminal);
        if (now.Left == bounds.Left && now.Top == bounds.Top && now.Right == bounds.Right && now.Bottom == bounds.Bottom) return;
        bounds = now;
        MoveTo(bounds);
    }

    void SetFullScreen(bool on)
    {
        fullScreen = on;
        var target = bounds;
        if (on)
        {
            var screen = System.Windows.Forms.Screen.FromHandle(handle).Bounds;
            target = new Native.Rect { Left = screen.Left, Top = screen.Top, Right = screen.Right, Bottom = screen.Bottom };
        }
        LayOut();
        MoveTo(target);
        ShowControls();
    }

    void LayOut()
    {
        ResetZoom();
        Grid.SetRow(stageArea, fullScreen ? 0 : 1);
        Grid.SetRowSpan(stageArea, fullScreen ? 3 : 1);
        foreach (var part in StageElements()) FitStage(part);
        if (comparing) LayOutCompare();
        LayOutPages();
        var clear = Color.FromArgb(0, 0, 0, 0);
        topBar.Background = fullScreen ? new LinearGradientBrush(Color.FromArgb(200, 0, 0, 0), clear, 90) : null;
        bottomBar.Background = fullScreen ? new LinearGradientBrush(clear, Color.FromArgb(215, 0, 0, 0), 90) : null;
        backdrop.Fill = fullScreen ? Brushes.Black : Backdrop;
        fullScreenIcon.Text = fullScreen ? Icons.Shrink : Icons.Expand;
        foreach (var bar in new[] { topBar, bottomBar })
        {
            bar.BeginAnimation(UIElement.OpacityProperty, null);
            bar.Opacity = 1;
        }
    }

    void ShowControls()
    {
        if (window.Cursor == Cursors.None) window.Cursor = null;
        if (!fullScreen) return;
        Fade(topBar, 1);
        Fade(bottomBar, 1);
        hideControls.Stop();
        hideControls.Start();
    }

    // --- what is showing

    void Unload()
    {
        SetComparing(false);
        ShowSideBySide(false);
        ClosePdf();
        if (gif != null) gif.Play(false);
        gif = null;
        playing = false;
        video.Stop();
        video.Close();
        video.Source = null;
        picture.Source = cover.Source = null;
    }

    void ShowItem()
    {
        Unload();
        ResetZoom();
        string file = Current.File;
        bool isPdf = Pdf.Is(file), isSvg = Svg.Is(file);
        isPicture = isPdf || isSvg || Preview.IsImage(file);
        title.Text = Current.Name;
        counter.Text = items.Count > 1 ? Strings.FileNumber(index + 1, items.Count) : "";
        previous.Visibility = next.Visibility = When(items.Count > 1);
        video.Visibility = When(!isPicture);
        picture.Visibility = When(isPicture);
        // A page or drawing fills the space there is; a small picture is not blown up.
        picture.StretchDirection = isPdf || isSvg ? StretchDirection.Both : StretchDirection.DownOnly;
        filled.Width = 0;
        time.Text = "";
        HidePlayBadge();

        if (!File.Exists(file)) title.Text = Current.Name + "  (" + Strings.Missing + ")";
        else if (isPdf)
        {
            cover.Source = LoadImage(Current.Cover);
            OpenPdf();
            LayOut();
        }
        else if (isPicture)
        {
            gif = OpenGif(file);
            picture.Source = gif != null ? gif.Picture : LoadImage(file);
            if (picture.Source == null) { OpenWithItsProgram(); return; }
            SetPlaying(true);
        }
        else
        {
            cover.Source = LoadImage(Current.Cover);
            video.BeginAnimation(UIElement.OpacityProperty, null);
            video.Opacity = 0;
            video.Volume = Sounds.Silent ? 0 : volume;
            video.Source = new Uri(file);
            SetPlaying(true);
        }
        // What changed is the first question about a file that has changed.
        SetComparing(true);
        ShowButtons();
    }

    static Visibility When(bool condition) { return condition ? Visibility.Visible : Visibility.Collapsed; }

    /// Null for one that does not move; it is shown like any picture.
    static Gif OpenGif(string file)
    {
        try { return Gif.Is(file) && Gif.Length(file) > 0 ? new Gif(file) : null; }
        catch (Exception) { return null; }
    }

    static ImageSource LoadImage(string file)
    {
        if (string.IsNullOrEmpty(file)) return null;
        try
        {
            if (Svg.Is(file))
            {
                var drawing = Svg.Read(file, 1600);
                return Preview.NeedsLightPaper(Preview.Rasterize(drawing, 160)) ? OnPaper(drawing) : drawing;
            }
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.UriSource = new Uri(file);
            image.EndInit();
            image.Freeze();
            return Preview.NeedsLightPaper(image) ? Preview.Rasterize(OnPaper(image), Math.Max(image.PixelWidth, image.PixelHeight)) : image;
        }
        catch (Exception) { return null; }
    }

    static ImageSource OnPaper(ImageSource image)
    {
        var frame = new Rect(0, 0, image.Width, image.Height);
        var both = new DrawingGroup();
        both.Children.Add(new GeometryDrawing(Paint("#EEEEEE"), null, new RectangleGeometry(frame)));
        both.Children.Add(new ImageDrawing(image, frame));
        var result = new DrawingImage(both);
        result.Freeze();
        return result;
    }

    void Step(int by)
    {
        CancelNote();
        SetMarking(false);
        if (items.Count < 2) return;
        index = (index + by + items.Count) % items.Count;
        ShowItem();
    }

    // --- playback

    void SetPlaying(bool on)
    {
        if (!CanPlay || (!isPicture && video.Source == null)) return;
        if (on && note.IsVisible) CancelNote();
        playing = on;
        if (gif != null) gif.Play(on);
        else Run(video, on);
        if (beforeGif != null) beforeGif.Play(on);
        else if (comparing && !isPicture) Run(beforeVideo, on);
        playIcon.Text = on ? Icons.Pause : Icons.Play;
        Fade(playBadge, on || comparing ? 0 : 1);
        ShowControls();
    }

    void Run(MediaElement player, bool on)
    {
        if (on) { player.Play(); player.SpeedRatio = speed; }
        else player.Pause();
    }

    void Seek(double place)
    {
        if (Length <= 0) return;
        video.Position = TimeSpan.FromSeconds(Length * Math.Max(0, Math.Min(0.9995, place)));
        ShowProgress();
    }

    void Skip(double seconds)
    {
        video.Position += TimeSpan.FromSeconds(seconds);
        Toast(seconds > 0 ? Strings.Forward : Strings.Backward);
    }

    void StepFrame(int by)
    {
        if (playing) SetPlaying(false);
        video.Position += TimeSpan.FromSeconds(by / 30.0);
        ShowProgress();
        Toast(Clock(video.Position.TotalSeconds, true));
    }

    void ShowProgress()
    {
        if (gif != null) time.Text = Clock(gif.Second, true) + " / " + Clock(gif.Seconds, false);
        if (isPicture || video.Source == null || Length <= 0) return;
        double position = video.Position.TotalSeconds, width = Math.Max(0, Math.Min(1, position / Length)) * timeline.ActualWidth;
        filled.Width = width;
        knob.Margin = new Thickness(width - 7, 0, 0, 0);
        time.Text = Clock(position, true) + " / " + Clock(Length, false);
    }

    void SetVolume(double value, bool say)
    {
        volume = Math.Max(0, Math.Min(1, Math.Round(value, 2)));
        video.IsMuted = false;
        video.Volume = Sounds.Silent ? 0 : volume;
        DrawVolume();
        if (say) Toast(Strings.Volume(volume));
    }

    void ToggleMute()
    {
        video.IsMuted = !video.IsMuted;
        DrawVolume();
        Toast(video.IsMuted ? Strings.Muted : Strings.Unmuted);
    }

    void StepSpeed(int by)
    {
        int at = Array.IndexOf(Speeds, speed);
        SetSpeed(Speeds[Math.Max(0, Math.Min(Speeds.Length - 1, at + by))]);
    }

    void SetSpeed(double value)
    {
        speed = value;
        if (video.Source != null) video.SpeedRatio = speed;
        if (comparing && !isPicture) beforeVideo.SpeedRatio = speed;
        DrawSpeed();
        Toast(Strings.Speed(Times(speed)));
    }

    static string Times(double value) { return value.ToString("0.##", Strings.Culture) + "x"; }

    static string Clock(double seconds, bool tenths)
    {
        seconds = Math.Max(0, seconds);
        int minutes = (int)(seconds / 60);
        double rest = seconds - minutes * 60;
        return minutes + ":" + (tenths ? (Math.Floor(rest * 10) / 10).ToString("00.0", Strings.Culture) : ((int)rest).ToString("00"));
    }

    // --- keys

    void OnKey(object sender, KeyEventArgs e)
    {
        if (note.IsVisible)
        {
            if (e.Key != Key.Enter && e.Key != Key.Escape) return;
            e.Handled = true;
            if (e.Key == Key.Enter) SaveMark();
            else CancelNote();
            return;
        }
        bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
        e.Handled = true;
        ShowControls();
        if ((Keyboard.Modifiers & ModifierKeys.Control) != 0)
        {
            if (e.Key == Key.OemPlus || e.Key == Key.Add) ZoomFromKeys(1.25);
            else if (e.Key == Key.OemMinus || e.Key == Key.Subtract) ZoomFromKeys(0.8);
            else if (e.Key == Key.D0 || e.Key == Key.NumPad0) ResetZoom();
            else if (e.Key == Key.C) CopyFrame();
            return;
        }
        switch (e.Key)
        {
            case Key.Escape:
                if (marking) SetMarking(false);
                else if (speedMenu.IsVisible) speedMenu.Visibility = Visibility.Collapsed;
                else if (Zoom > 1) ResetZoom();
                else Close();
                break;
            case Key.Enter: if (CanPick && !sideBySide) Pick(Current); break;
            case Key.B: if (Together.Count > 1 && !CanCompare) ShowSideBySide(!sideBySide); else SetComparing(!comparing); break;
            case Key.Q: case Key.Back: Close(); break;
            case Key.Space: case Key.K: if (CanPlay) SetPlaying(!playing); else TurnPage(1); break;
            case Key.N: Step(1); break;
            case Key.P: Step(-1); break;
            case Key.PageDown: if (pdf != null) TurnPage(1); else Step(1); break;
            case Key.PageUp: if (pdf != null) TurnPage(-1); else Step(-1); break;
            case Key.Home: TurnPage(-pageCount); break;
            case Key.End: TurnPage(pageCount); break;
            case Key.Left: if (pdf != null && !shift) TurnPage(-1); else if (isPicture || shift) Step(-1); else Skip(-3); break;
            case Key.Right: if (pdf != null && !shift) TurnPage(1); else if (isPicture || shift) Step(1); else Skip(3); break;
            case Key.Up: if (Scrolls) Glide(110); else if (Zoom > 1) MoveBy(0, 90); else if (!isPicture) SetVolume(volume + 0.05, true); break;
            case Key.Down: if (Scrolls) Glide(-110); else if (Zoom > 1) MoveBy(0, -90); else if (!isPicture) SetVolume(volume - 0.05, true); break;
            case Key.M: ToggleMute(); break;
            case Key.F: case Key.F11: SetFullScreen(!fullScreen); break;
            case Key.I: SetMarking(!marking); break;
            case Key.C: CopyFrame(); break;
            case Key.O: OpenWithItsProgram(); break;
            default: e.Handled = false; break;
        }
    }

    void OnText(string text)
    {
        if (note.IsVisible || text.Length != 1) return;
        if (gif != null && text == ".")
        {
            SetPlaying(false);
            gif.ShowNext();
        }
        if (isPicture) return;
        switch (text[0])
        {
            case '+': case '>': StepSpeed(1); break;
            case '-': case '<': StepSpeed(-1); break;
            case '.': StepFrame(1); break;
            case ',': StepFrame(-1); break;
            default: if (char.IsDigit(text[0])) Seek((text[0] - '0') / 10.0); break;
        }
    }

    // --- other programs and settings

    void Launch(string command)
    {
        string file = Current.File;
        fullScreen = false;
        Close();
        Process.Start(new ProcessStartInfo(Assembly.GetExecutingAssembly().Location, command + " \"" + file + "\"") { UseShellExecute = false });
    }

    void OpenWithItsProgram() { Launch("open"); }
    void OpenFolder() { Launch("folder"); }

    void ReadSettings()
    {
        try
        {
            foreach (var line in File.ReadAllLines(SettingsFile))
            {
                var pair = line.Split('=');
                if (pair[0] == "volume") volume = Math.Max(0.05, Math.Min(1, double.Parse(pair[1], CultureInfo.InvariantCulture)));
            }
        }
        catch (Exception) { }
    }

    void WriteSettings()
    {
        if (SettingsFile == null) return;
        try { File.WriteAllText(SettingsFile, "volume=" + volume.ToString(CultureInfo.InvariantCulture)); }
        catch (IOException) { }
    }

    /// For tests: the window as it looks now.
    public void Snapshot(string file)
    {
        window.UpdateLayout();
        var bitmap = new RenderTargetBitmap((int)root.ActualWidth, (int)root.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(root);
        SavePng(bitmap, file);
    }

    static void SavePng(BitmapSource image, string file)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using (var stream = File.Create(file)) encoder.Save(stream);
    }
}
