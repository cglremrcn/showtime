// Before and after: the earlier version shows on the left of a line that follows the mouse, the new one on
// the right of it. Videos run together.
using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Threading;

partial class Viewer
{
    readonly RectangleGeometry beforePart = new RectangleGeometry(), afterPart = new RectangleGeometry();
    readonly DispatcherTimer startTogether = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(180) };
    Grid before, after, line;
    Border compareSurface, beforeLabel, afterLabel;
    MediaElement beforeVideo;
    Image beforePicture;
    PdfReader beforePdf;
    Gif beforeGif;
    Point heldAt;
    bool comparing, held, heldMoved;
    double split = 0.5, catchUp = 1;
    /// Where the line stays; below 0 it follows the mouse.
    double fixedSplit = -1;

    bool CanCompare { get { return items.Count > 0 && !string.IsNullOrEmpty(Current.Before) && File.Exists(Current.Before); } }

    /// Made with the first comparison; most sessions never need it.
    void BuildCompare()
    {
        beforeVideo = MakeVideo();
        beforeVideo.IsMuted = true;
        beforeVideo.Effect = video.Effect;
        // The viewer can be closed again by the time a video is open; touching the player then would wake it up.
        beforeVideo.MediaOpened += delegate { if (comparing && !isPicture) LineUp(); };
        beforeVideo.MediaEnded += delegate { beforeVideo.Pause(); };
        startTogether.Tick += delegate
        {
            startTogether.Stop();
            if (!comparing || !playing) return;
            Run(video, true);
            Run(beforeVideo, true);
        };
        beforePicture = new Image { Stretch = Stretch.Uniform };
        before = new Grid { Clip = beforePart, IsHitTestVisible = false };
        foreach (var part in new FrameworkElement[] { beforeVideo, beforePicture })
        {
            PrepareStage(part, before);
            part.RenderTransformOrigin = new Point(0.5, 0.5);
            part.RenderTransform = video.RenderTransform;
        }

        var arrows = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        foreach (var icon in new[] { Icons.Left, Icons.Right })
        {
            var arrow = Icon(icon, 10);
            arrow.Foreground = Paint("#1A1A1C");
            arrow.Margin = new Thickness(1.5, 0, 1.5, 0);
            arrows.Children.Add(arrow);
        }
        var knob = new Border
        {
            Child = arrows, Width = 34, Height = 34, CornerRadius = new CornerRadius(17), Background = Text,
            VerticalAlignment = VerticalAlignment.Center,
        };
        line = new Grid
        {
            Width = 34, HorizontalAlignment = HorizontalAlignment.Left, IsHitTestVisible = false,
            Effect = new DropShadowEffect { BlurRadius = 10, ShadowDepth = 0, Opacity = 0.7 },
        };
        line.Children.Add(new Border { Width = 2, Background = Text, HorizontalAlignment = HorizontalAlignment.Center });
        line.Children.Add(knob);
        beforeLabel = VersionLabel(Strings.Before, HorizontalAlignment.Left);
        afterLabel = VersionLabel(Strings.After, HorizontalAlignment.Right);

        // Takes the mouse for both versions: the line follows it, a press plays or pauses, a drag moves a zoomed picture.
        compareSurface = new Border { Background = Brushes.Transparent, Cursor = Cursors.SizeWE };
        compareSurface.MouseLeftButtonDown += (sender, e) =>
        {
            e.Handled = held = true;
            heldMoved = false;
            heldAt = e.GetPosition(stageArea);
            compareSurface.CaptureMouse();
        };
        compareSurface.MouseMove += (sender, e) =>
        {
            var at = e.GetPosition(stageArea);
            if (!held || Zoom <= 1)
            {
                if (fixedSplit < 0) MoveLine(at.X / Math.Max(1, stageArea.ActualWidth));
                return;
            }
            if (Math.Abs(at.X - heldAt.X) + Math.Abs(at.Y - heldAt.Y) < 3) return;
            heldMoved = true;
            MoveBy(at.X - heldAt.X, at.Y - heldAt.Y);
            heldAt = at;
        };
        compareSurface.MouseLeftButtonUp += (sender, e) =>
        {
            e.Handled = true;
            held = false;
            compareSurface.ReleaseMouseCapture();
            if (!heldMoved && CanPlay) SetPlaying(!playing);
        };
        foreach (var part in new UIElement[] { before, line, beforeLabel, afterLabel, compareSurface }) stageArea.Children.Add(part);
        stageArea.SizeChanged += delegate { if (comparing) MoveLine(split); };
    }

    static Border VersionLabel(string text, HorizontalAlignment side)
    {
        return new Border
        {
            Child = Label(text, 13, Text, FontWeights.SemiBold), Background = Paint("#CC141416"), CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10, 4, 10, 5), Margin = new Thickness(12), HorizontalAlignment = side,
            VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false,
        };
    }

    void SetComparing(bool on)
    {
        if (on == comparing || (on && !CanCompare)) return;
        if (on)
        {
            CancelNote();
            SetMarking(false);
            if (before == null) BuildCompare();
            comparing = true;
            LayOut();
            LoadBefore();
            HoldLine(-1);
            Toast(Strings.CompareHint);
        }
        else
        {
            comparing = false;
            UnloadBefore();
            after.Clip = null;
            LayOut();
        }
        foreach (var part in new UIElement[] { before, compareSurface }) part.Visibility = When(comparing);
        if (!comparing) foreach (var part in new UIElement[] { line, beforeLabel, afterLabel }) part.Visibility = Visibility.Collapsed;
        DrawSwitcher();
    }

    /// 1 shows the earlier version alone; below 0 the line follows the mouse, starting in the middle.
    void HoldLine(double place)
    {
        fixedSplit = place;
        foreach (var part in new UIElement[] { line, beforeLabel, afterLabel }) part.Visibility = When(place < 0);
        compareSurface.Cursor = place < 0 ? Cursors.SizeWE : Cursors.Hand;
        MoveLine(place < 0 ? 0.5 : place);
    }

    void LoadBefore()
    {
        string file = Current.Before;
        beforeVideo.Visibility = When(!isPicture);
        beforePicture.Visibility = When(isPicture);
        beforePicture.StretchDirection = picture.StretchDirection;
        if (!isPicture) beforeVideo.Source = new Uri(file);
        if (!isPicture) beforeVideo.Play(); // Opens it; the two are lined up as soon as it has.
        else if (pdf != null)
        {
            var reader = beforePdf = new PdfReader();
            reader.Opened = delegate { };
            reader.Failed = () => OnScreen(delegate { if (beforePdf == reader) SetComparing(false); });
            reader.Drawn = (number, image) => OnScreen(delegate { if (beforePdf == reader && number == page) beforePicture.Source = image; });
            reader.Open(file);
            reader.Show(page, PageBox(Zoom), PageBox(1));
        }
        else if (gif != null)
        {
            beforeGif = OpenGif(file);
            beforePicture.Source = beforeGif == null ? LoadImage(file) : beforeGif.Picture;
            if (beforeGif != null) beforeGif.Play(playing);
        }
        else beforePicture.Source = LoadImage(file);
    }

    void UnloadBefore()
    {
        if (before == null) return;
        beforeVideo.Stop();
        beforeVideo.Close();
        beforeVideo.Source = null;
        beforePicture.Source = null;
        if (beforePdf != null) beforePdf.Dispose();
        if (beforeGif != null) beforeGif.Play(false);
        beforePdf = null;
        beforeGif = null;
    }

    void LayOutCompare()
    {
        foreach (var part in new FrameworkElement[] { beforeVideo, beforePicture }) FitStage(part);
    }

    void MoveLine(double to)
    {
        split = Math.Max(0, Math.Min(1, to));
        double width = stageArea.ActualWidth, height = stageArea.ActualHeight, x = Math.Round(split * width);
        beforePart.Rect = new Rect(0, 0, x, height);
        afterPart.Rect = new Rect(x, 0, Math.Max(0, width - x), height);
        after.Clip = afterPart;
        // The line and the labels keep to the picture, unless that is larger than the window.
        double aside = Math.Max(0, (width - Stage.ActualWidth * Zoom) / 2), above = Math.Max(0, (height - Stage.ActualHeight * Zoom) / 2);
        line.Margin = new Thickness(x - line.Width / 2, above, -line.Width, above);
        beforeLabel.Margin = afterLabel.Margin = new Thickness(aside + 12, Math.Max(above + 12, fullScreen ? 70 : 0), aside + 12, 0);
        beforeLabel.Opacity = split > 0.2 ? 1 : 0;
        afterLabel.Opacity = split < 0.8 ? 1 : 0;
    }

    /// Stops both, gives the earlier version time to reach the same moment, and starts them together.
    void LineUp()
    {
        video.Pause();
        beforeVideo.Pause();
        beforeVideo.Position = video.Position;
        startTogether.Stop();
        startTogether.Start();
    }

    /// Two players never start at quite the same moment. The earlier version runs a little faster or slower
    /// until it has caught up, which nobody sees; after a jump both stop for a moment.
    void KeepTogether()
    {
        if (isPicture || startTogether.IsEnabled || !beforeVideo.NaturalDuration.HasTimeSpan) return;
        double end = beforeVideo.NaturalDuration.TimeSpan.TotalSeconds, target = Math.Min(end, video.Position.TotalSeconds);
        double behind = target - beforeVideo.Position.TotalSeconds, apart = Math.Abs(behind);
        if (!playing)
        {
            if (apart > 0.02) beforeVideo.Position = TimeSpan.FromSeconds(target);
            return;
        }
        if (apart > 0.6) { LineUp(); return; }
        if (apart < 0.015) catchUp = 1;
        else if (apart > 0.035) catchUp = behind > 0 ? 1.15 : 0.85;
        if (beforeVideo.SpeedRatio != speed * catchUp) beforeVideo.SpeedRatio = speed * catchUp;
    }
}
