// The viewer's bars, buttons and small messages.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Threading;

partial class Viewer
{
    /// Segoe Fluent Icons, which ships with Windows.
    static class Icons
    {
        public const string Play = "\uE768", Pause = "\uE769", Sound = "\uE767", LowSound = "\uE993", Muted = "\uE74F";
        public const string Expand = "\uE740", Shrink = "\uE73F", Close = "\uE711", Left = "\uE76B", Right = "\uE76C", Up = "\uE70E", Down = "\uE70D";
        public const string Folder = "\uE838", OpenWith = "\uE8A7", Copy = "\uE8C8", Mark = "\uED63", Check = "\uE73E";
    }

    const double VolumeWidth = 84;
    static readonly Brush Text = Paint("#F2F2F2"), Dim = Paint("#9A9A9F"), Accent = Paint("#FF5A00"), Track = Paint("#38FFFFFF");
    static readonly Brush Surface = Paint("#26FFFFFF"), SurfaceHover = Paint("#42FFFFFF"), Popup = Paint("#F21C1C1F");
    static readonly Brush Backdrop = MakeBackdrop();
    static readonly FontFamily TextFont = new FontFamily("Segoe UI Variable Text, Segoe UI"), IconFont = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");

    readonly DispatcherTimer toastTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(900) };
    readonly List<UIElement> videoControls = new List<UIElement>();
    /// The buttons' words, the least needed first.
    readonly List<UIElement> words = new List<UIElement>();
    Border topBar, bottomBar, filled, knob, bubble, volumeFilled, speedMenu, toast, playBadge;
    TextBlock title, counter, time, playIcon, soundIcon, speedText, fullScreenIcon, toastText, bubbleText;
    UIElement previous, next, zoomButton, playButton, pickButton;
    DockPanel buttonRow;
    Grid timeline, volumeBar;
    StackPanel speedList;
    Canvas ticks;

    static Brush Paint(string color)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
        brush.Freeze();
        return brush;
    }

    static Brush MakeBackdrop()
    {
        var brush = new RadialGradientBrush(Color.FromRgb(20, 20, 23), Color.FromRgb(8, 8, 9)) { RadiusX = 0.8, RadiusY = 0.85 };
        brush.Freeze();
        return brush;
    }

    static void Fade(UIElement element, double to) { element.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(to, TimeSpan.FromMilliseconds(140))); }

    static TextBlock Label(string text, double size, Brush color, FontWeight weight)
    {
        return new TextBlock
        {
            Text = text, FontSize = size, Foreground = color, FontWeight = weight, FontFamily = TextFont,
            VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis,
        };
    }

    static TextBlock Icon(string icon, double size)
    {
        return new TextBlock
        {
            Text = icon, FontSize = size, Foreground = Text, FontFamily = IconFont,
            VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center,
        };
    }

    static void SetTip(FrameworkElement element, string text)
    {
        element.ToolTip = new ToolTip
        {
            Content = Label(text, 12.5, Text, FontWeights.Normal), Background = Paint("#2A2A2E"), BorderThickness = new Thickness(0),
            Padding = new Thickness(9, 5, 9, 6), HasDropShadow = false,
        };
        ToolTipService.SetInitialShowDelay(element, 450);
        ToolTipService.SetPlacement(element, PlacementMode.Top);
        ToolTipService.SetVerticalOffset(element, -6);
    }

    static Border Button(UIElement content, string tip, bool raised, Action press)
    {
        var background = raised ? Surface : Brushes.Transparent;
        var button = new Border
        {
            Child = content, Padding = new Thickness(11, 0, 11, 0), Height = 36, MinWidth = 40, CornerRadius = new CornerRadius(7),
            Background = background, Cursor = Cursors.Hand, VerticalAlignment = VerticalAlignment.Center,
        };
        button.MouseEnter += delegate { button.Background = raised ? SurfaceHover : Surface; };
        button.MouseLeave += delegate { button.Background = background; };
        button.MouseLeftButtonDown += (sender, e) => e.Handled = true;
        button.MouseLeftButtonUp += (sender, e) => { e.Handled = true; press(); };
        if (tip != null) SetTip(button, tip);
        return button;
    }

    static Border Button(string icon, string text, string tip, Action press) { return Button(Icon(icon, 14), text, tip, press); }

    static Border Button(UIElement icon, string text, string tip, Action press)
    {
        var label = Label(text, 13.5, Text, FontWeights.SemiBold);
        label.Margin = new Thickness(8, -1, 0, 0);
        var content = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        content.Children.Add(icon);
        content.Children.Add(label);
        var button = Button(content, tip, true, press);
        button.Margin = new Thickness(8, 0, 0, 0);
        return button;
    }

    static Border Line(double height, Brush color)
    {
        return new Border { Height = height, CornerRadius = new CornerRadius(height / 2), Background = color };
    }

    void BuildControls()
    {
        playBadge = new Border
        {
            Child = Icon(Icons.Play, 34), Width = 84, Height = 84, CornerRadius = new CornerRadius(42), Background = Paint("#B3000000"),
            IsHitTestVisible = false, Opacity = 0, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetRowSpan(playBadge, 3);
        body.Children.Add(playBadge);

        toastText = Label("", 15, Text, FontWeights.SemiBold);
        toast = new Border
        {
            Child = toastText, Background = Paint("#D9141416"), CornerRadius = new CornerRadius(8), Padding = new Thickness(16, 9, 16, 10),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 22, 0, 0),
            IsHitTestVisible = false, Opacity = 0,
        };
        Grid.SetRow(toast, 1);
        body.Children.Add(toast);
        toastTimer.Tick += delegate
        {
            toastTimer.Stop();
            toast.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(220)));
        };

        previous = SideButton(Icons.Left, HorizontalAlignment.Left, Strings.PreviousTip, -1);
        next = SideButton(Icons.Right, HorizontalAlignment.Right, Strings.NextTip, 1);
        body.Children.Add(previous);
        body.Children.Add(next);
        BuildTopBar();
        BuildBottomBar();
        BuildNote();
        DrawVolume();
        DrawSpeed();
    }

    UIElement SideButton(string icon, HorizontalAlignment side, string tip, int by)
    {
        var button = Button(Icon(icon, 16), tip, true, delegate { Step(by); });
        button.Height = 52;
        button.MinWidth = 42;
        button.HorizontalAlignment = side;
        button.Margin = new Thickness(18, 0, 18, 0);
        Grid.SetRow(button, 1);
        return button;
    }

    void BuildTopBar()
    {
        title = Label("", 16, Text, FontWeights.SemiBold);
        counter = Label("", 13.5, Dim, FontWeights.Normal);
        counter.Margin = new Thickness(12, 2, 0, 0);
        var names = new StackPanel { Orientation = Orientation.Horizontal };
        names.Children.Add(title);
        names.Children.Add(counter);
        var back = Button(Icons.Close, Strings.Back, Strings.BackTip, Close);
        DockPanel.SetDock(back, Dock.Right);
        var pick = PickButton(Strings.Pick, delegate { Pick(Current); });
        DockPanel.SetDock(pick, Dock.Right);
        pickButton = pick;
        var bar = new DockPanel { LastChildFill = true };
        bar.Children.Add(back);
        bar.Children.Add(pick);
        bar.Children.Add(names);
        topBar = new Border { Child = bar, Padding = new Thickness(24, 0, 18, 0) };
        topBar.MouseLeftButtonUp += (sender, e) => e.Handled = true;
        body.Children.Add(topBar);
        BuildSwitcher();
    }

    void BuildBottomBar()
    {
        var bar = new Grid();
        bar.RowDefinitions.Add(new RowDefinition { Height = new GridLength(34) });
        bar.RowDefinitions.Add(new RowDefinition { Height = new GridLength(48) });
        BuildTimeline(bar);

        var row = buttonRow = new DockPanel { LastChildFill = false };
        Grid.SetRow(row, 1);
        bar.Children.Add(row);
        BuildPageButtons();
        playIcon = Icon(Icons.Pause, 17);
        var play = Button(playIcon, Strings.PlayTip, false, delegate { SetPlaying(!playing); });
        play.Margin = new Thickness(-10, 0, 4, 0);
        playButton = play;
        soundIcon = Icon(Icons.Sound, 17);
        var mute = Button(soundIcon, Strings.MuteTip, false, ToggleMute);
        BuildVolumeBar();
        time = Label("", 13.5, Dim, FontWeights.Normal);
        foreach (var control in new UIElement[] { play, mute, volumeBar, time }) row.Children.Add(control);

        // Docked to the right, so listed from the right.
        fullScreenIcon = Icon(Icons.Expand, 15);
        var expand = Button(fullScreenIcon, Strings.FullScreenTip, true, delegate { SetFullScreen(!fullScreen); });
        expand.Margin = new Thickness(8, 0, 0, 0);
        speedText = Label("1x", 14, Text, FontWeights.SemiBold);
        speedText.HorizontalAlignment = HorizontalAlignment.Center;
        var speedButton = Button(speedText, Strings.SpeedTip, true, delegate { speedMenu.Visibility = When(!speedMenu.IsVisible); });
        speedButton.Width = 62;
        zoomText = Label("100%", 14, Text, FontWeights.SemiBold);
        zoomText.HorizontalAlignment = HorizontalAlignment.Center;
        var zoom = Button(zoomText, Strings.ZoomTip, true, delegate { ToggleZoom(new Point(stageArea.ActualWidth / 2, 0)); });
        zoom.Width = 72;
        zoomButton = zoom;
        var withWords = new[]
        {
            Button(Icons.Folder, Strings.Folder, Strings.Folder, OpenFolder),
            Button(Icons.OpenWith, Strings.OpenWith, Strings.OpenWithTip, OpenWithItsProgram),
            Button(Icons.Copy, Strings.Copy, Strings.CopyTip, CopyFrame),
            Button(Icons.Mark, Strings.Mark, Strings.MarkTip, delegate { SetMarking(!marking); }),
        };
        foreach (var button in new[] { expand }.Concat(withWords).Concat(new[] { speedButton, zoom }))
        {
            DockPanel.SetDock(button, Dock.Right);
            row.Children.Add(button);
        }
        foreach (var button in withWords) words.Add(((StackPanel)button.Child).Children[1]);
        videoControls.AddRange(new UIElement[] { timeline, play, mute, volumeBar, time, speedButton });

        bottomBar = new Border { Child = bar, Padding = new Thickness(24, 6, 18, 8), VerticalAlignment = VerticalAlignment.Bottom };
        Grid.SetRow(bottomBar, 2);
        body.Children.Add(bottomBar);
        BuildSpeedMenu(speedButton);
        bottomBar.MouseLeftButtonUp += (sender, e) => { e.Handled = true; speedMenu.Visibility = Visibility.Collapsed; };
        bottomBar.SizeChanged += delegate { FitButtons(); };
    }

    /// Over the page's lower edge, where the eye is while reading.
    void BuildPageButtons()
    {
        pageText = Label("", 15, Text, FontWeights.SemiBold);
        pageText.Margin = new Thickness(8, 0, 8, 0);
        var parts = new StackPanel { Orientation = Orientation.Horizontal };
        parts.Children.Add(Button(Icon(Icons.Up, 14), Strings.PageBackTip, false, delegate { TurnPage(-1); }));
        parts.Children.Add(pageText);
        parts.Children.Add(Button(Icon(Icons.Down, 14), Strings.PageNextTip, false, delegate { TurnPage(1); }));
        pageButtons = new Border
        {
            Child = parts, Background = Paint("#EB1A1A1D"), BorderBrush = Paint("#33FFFFFF"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10),
            Padding = new Thickness(4, 2, 4, 2), Margin = new Thickness(0, 0, 0, 14), HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Bottom, Visibility = Visibility.Collapsed,
        };
        pageButtons.MouseLeftButtonUp += (sender, e) => e.Handled = true;
        Grid.SetRow(pageButtons, 1);
        body.Children.Add(pageButtons);
    }

    void ShowButtons()
    {
        foreach (var control in videoControls) control.Visibility = When(!isPicture);
        playButton.Visibility = time.Visibility = When(CanPlay);
        pageButtons.Visibility = When(pdf != null && pageCount > 1);
        zoomButton.Visibility = When(isPicture);
        pickButton.Visibility = When(CanPick);
        DrawSwitcher();
        FitButtons();
    }

    /// In a narrow window the buttons lose their words, as many as it takes. The tooltips still have them.
    void FitButtons()
    {
        double room = bottomBar.ActualWidth - bottomBar.Padding.Left - bottomBar.Padding.Right;
        if (room <= 0) return;
        foreach (var word in words) word.Visibility = Visibility.Visible;
        foreach (var word in words)
        {
            buttonRow.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            if (buttonRow.DesiredSize.Width <= room) break;
            word.Visibility = Visibility.Collapsed;
        }
        buttonRow.InvalidateMeasure();
    }

    void BuildTimeline(Grid bar)
    {
        timeline = new Grid { Background = Brushes.Transparent, Cursor = Cursors.Hand };
        filled = Line(5, Accent);
        filled.HorizontalAlignment = HorizontalAlignment.Left;
        filled.Width = 0;
        knob = new Border
        {
            Width = 14, Height = 14, CornerRadius = new CornerRadius(7), Background = Text, HorizontalAlignment = HorizontalAlignment.Left,
            Opacity = 0, IsHitTestVisible = false,
        };
        ticks = new Canvas { IsHitTestVisible = false };
        foreach (var part in new UIElement[] { Line(5, Track), filled, ticks, knob }) timeline.Children.Add(part);
        bar.Children.Add(timeline);

        bubbleText = Label("", 12.5, Text, FontWeights.SemiBold);
        bubble = new Border
        {
            Child = bubbleText, Background = Paint("#2A2A2E"), CornerRadius = new CornerRadius(6), Padding = new Thickness(8, 3, 8, 4),
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false, Visibility = Visibility.Collapsed,
        };
        bar.Children.Add(bubble);

        Action leave = delegate { Fade(knob, 0); bubble.Visibility = Visibility.Collapsed; };
        timeline.MouseEnter += delegate { Fade(knob, 1); };
        timeline.MouseLeave += delegate { if (!timeline.IsMouseCaptured) leave(); };
        timeline.MouseLeftButtonDown += (sender, e) =>
        {
            e.Handled = true;
            timeline.CaptureMouse();
            Seek(e.GetPosition(timeline).X / timeline.ActualWidth);
        };
        timeline.MouseMove += (sender, e) =>
        {
            double place = Math.Max(0, Math.Min(1, e.GetPosition(timeline).X / Math.Max(1, timeline.ActualWidth)));
            if (timeline.IsMouseCaptured) Seek(place);
            if (Length <= 0) return;
            bubbleText.Text = Clock(Length * place, true);
            bubble.Visibility = Visibility.Visible;
            bubble.UpdateLayout();
            double left = place * timeline.ActualWidth - bubble.ActualWidth / 2;
            bubble.Margin = new Thickness(Math.Max(0, Math.Min(timeline.ActualWidth - bubble.ActualWidth, left)), -24, 0, 0);
        };
        timeline.MouseLeftButtonUp += (sender, e) =>
        {
            e.Handled = true;
            timeline.ReleaseMouseCapture();
            if (!timeline.IsMouseOver) leave();
        };
    }

    void BuildVolumeBar()
    {
        volumeBar = new Grid { Width = VolumeWidth, Height = 30, Background = Brushes.Transparent, Cursor = Cursors.Hand, Margin = new Thickness(2, 0, 14, 0) };
        volumeFilled = Line(4, Text);
        volumeFilled.HorizontalAlignment = HorizontalAlignment.Left;
        volumeBar.Children.Add(Line(4, Track));
        volumeBar.Children.Add(volumeFilled);
        SetTip(volumeBar, Strings.VolumeTip);
        volumeBar.MouseLeftButtonDown += (sender, e) =>
        {
            e.Handled = true;
            volumeBar.CaptureMouse();
            SetVolume(e.GetPosition(volumeBar).X / VolumeWidth, false);
        };
        volumeBar.MouseMove += (sender, e) => { if (volumeBar.IsMouseCaptured) SetVolume(e.GetPosition(volumeBar).X / VolumeWidth, false); };
        volumeBar.MouseLeftButtonUp += (sender, e) =>
        {
            e.Handled = true;
            volumeBar.ReleaseMouseCapture();
            WriteSettings();
        };
    }

    void BuildSpeedMenu(FrameworkElement button)
    {
        speedList = new StackPanel();
        for (int i = Speeds.Length - 1; i >= 0; i--)
        {
            double value = Speeds[i];
            var label = Label(Times(value), 14, Text, FontWeights.SemiBold);
            label.HorizontalAlignment = HorizontalAlignment.Center;
            var choice = Button(label, null, false, delegate { SetSpeed(value); speedMenu.Visibility = Visibility.Collapsed; });
            choice.Tag = value;
            choice.Width = 66;
            choice.Height = 32;
            speedList.Children.Add(choice);
        }
        speedMenu = new Border
        {
            Child = speedList, Background = Popup, CornerRadius = new CornerRadius(9), Padding = new Thickness(5), Visibility = Visibility.Collapsed,
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom,
            Effect = new DropShadowEffect { BlurRadius = 22, ShadowDepth = 3, Opacity = 0.55 },
        };
        Grid.SetRowSpan(speedMenu, 3);
        body.Children.Add(speedMenu);
        speedMenu.IsVisibleChanged += delegate
        {
            if (!button.IsVisible || body.ActualHeight < 10) return;
            var corner = button.TranslatePoint(new Point(0, 0), body);
            speedMenu.Margin = new Thickness(Math.Max(0, corner.X + button.ActualWidth / 2 - 38), 0, 0, body.ActualHeight - corner.Y + 8);
        };
    }

    void DrawVolume()
    {
        volumeFilled.Width = VolumeWidth * (video.IsMuted ? 0 : volume);
        soundIcon.Text = video.IsMuted || volume == 0 ? Icons.Muted : volume < 0.5 ? Icons.LowSound : Icons.Sound;
    }

    void DrawSpeed()
    {
        speedText.Text = Times(speed);
        speedText.Foreground = speed == 1 ? Text : Accent;
        foreach (Border choice in speedList.Children) ((TextBlock)choice.Child).Foreground = (double)choice.Tag == speed ? Accent : Text;
    }

    void Toast(string text)
    {
        toastText.Text = text;
        toast.BeginAnimation(UIElement.OpacityProperty, null);
        toast.Opacity = 1;
        toastTimer.Stop();
        toastTimer.Start();
    }

    void HidePlayBadge()
    {
        playBadge.BeginAnimation(UIElement.OpacityProperty, null);
        playBadge.Opacity = 0;
    }
}
