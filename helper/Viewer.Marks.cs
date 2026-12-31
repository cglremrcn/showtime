// Pointing at something: drag over a spot, type a note, press Enter. The frame with the spot framed is saved
// as a picture, and the mod puts the mark into the message box.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;

partial class Viewer
{
    /// A spot, in fractions of the frame. Second is -1 where nothing moves, Page 0 where there are none.
    class Mark { public int Number, Item, Page; public double Second, X, Y, Width, Height; }

    static int lastMark;

    readonly List<Mark> marks = new List<Mark>();
    Canvas overlay;
    Border selection, note;
    System.Windows.Shapes.Path shade;
    TextBox noteText;
    TextBlock noteHint;
    bool marking, pressed, dragging;
    Point pressedAt;
    Mark draft;

    void BuildMarks()
    {
        foreach (var element in new FrameworkElement[] { video, picture })
        {
            var stage = element;
            stage.MouseLeftButtonDown += (sender, e) =>
            {
                e.Handled = true;
                if (note.IsVisible) { SaveMark(); return; }
                if (e.ClickCount == 2 && !marking)
                {
                    // The first click of the two paused it.
                    SetPlaying(!playing);
                    if (isPicture) ToggleZoom(e.GetPosition(stageArea));
                    else SetFullScreen(!fullScreen);
                    return;
                }
                pressed = true;
                dragging = false;
                // Zoomed in, a drag moves the picture; the Mark button makes it frame a spot again.
                panning = Zoom > 1 && !marking;
                panFrom = e.GetPosition(stageArea);
                pressedAt = e.GetPosition(stage);
                stage.CaptureMouse();
            };
            stage.MouseMove += (sender, e) =>
            {
                if (!pressed) return;
                if (panning)
                {
                    var now = e.GetPosition(stageArea);
                    if (Math.Abs(now.X - panFrom.X) + Math.Abs(now.Y - panFrom.Y) > 2) dragging = true;
                    MoveBy(now.X - panFrom.X, now.Y - panFrom.Y);
                    panFrom = now;
                    return;
                }
                var at = e.GetPosition(stage);
                if (!dragging && Math.Abs(at.X - pressedAt.X) + Math.Abs(at.Y - pressedAt.Y) < 9) return;
                if (!dragging) HoldStill();
                dragging = true;
                Select(pressedAt, at);
            };
            stage.MouseLeftButtonUp += (sender, e) =>
            {
                e.Handled = true;
                if (!pressed) return;
                pressed = false;
                stage.ReleaseMouseCapture();
                if (panning && dragging) return;
                var at = e.GetPosition(stage);
                if (dragging) AskForNote(pressedAt, at);
                else if (marking)
                {
                    HoldStill();
                    double radius = Math.Max(26, stage.ActualWidth * 0.045);
                    AskForNote(new Point(at.X - radius, at.Y - radius), new Point(at.X + radius, at.Y + radius));
                }
                else if (e.ClickCount < 2) SetPlaying(!playing);
            };
        }
        overlay = new Canvas { IsHitTestVisible = false, ClipToBounds = true };
        Grid.SetRow(overlay, 1);
        body.Children.Add(overlay);
        shade = new System.Windows.Shapes.Path { Fill = Paint("#8C000000"), Visibility = Visibility.Collapsed };
        selection = new Border { BorderBrush = Text, BorderThickness = new Thickness(2.5), CornerRadius = new CornerRadius(5), Visibility = Visibility.Collapsed };
        overlay.Children.Add(shade);
        overlay.Children.Add(selection);
    }

    void BuildNote()
    {
        noteText = new TextBox
        {
            Width = 330, Background = Brushes.Transparent, Foreground = Text, CaretBrush = Accent, BorderThickness = new Thickness(0),
            FontSize = 15, FontFamily = TextFont, VerticalContentAlignment = VerticalAlignment.Center, FocusVisualStyle = null,
        };
        noteHint = Label(Strings.NoteHint, 15, Dim, FontWeights.Normal);
        noteHint.IsHitTestVisible = false;
        noteHint.Margin = new Thickness(3, 0, 0, 1);
        noteText.TextChanged += delegate { noteHint.Visibility = When(noteText.Text == ""); };
        var content = new Grid();
        content.Children.Add(noteHint);
        content.Children.Add(noteText);
        note = new Border
        {
            Child = content, Background = Paint("#F5202024"), BorderBrush = Accent, BorderThickness = new Thickness(0, 0, 0, 2), CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 9, 12, 10), Visibility = Visibility.Collapsed, HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top, Effect = new DropShadowEffect { BlurRadius = 24, ShadowDepth = 3, Opacity = 0.6 },
        };
        note.MouseLeftButtonDown += (sender, e) => e.Handled = true;
        note.MouseLeftButtonUp += (sender, e) => e.Handled = true;
        Grid.SetRowSpan(note, 3);
        body.Children.Add(note);
    }

    void SetMarking(bool on)
    {
        marking = on;
        video.Cursor = picture.Cursor = on ? Cursors.Cross : Zoom > 1 ? Cursors.SizeAll : Cursors.Hand;
        if (!on) return;
        SetComparing(false);
        HoldStill();
        Toast(Strings.MarkHint);
    }

    void HoldStill()
    {
        if (playing) SetPlaying(false);
        HidePlayBadge();
    }

    void Select(Point from, Point to)
    {
        double left = Math.Max(0, Math.Min(from.X, to.X)), top = Math.Max(0, Math.Min(from.Y, to.Y));
        double right = Math.Min(Stage.ActualWidth, Math.Max(from.X, to.X)), bottom = Math.Min(Stage.ActualHeight, Math.Max(from.Y, to.Y));
        double width = Math.Max(6, right - left), height = Math.Max(6, bottom - top), corner = fullScreen ? 0 : 10;
        Func<double, double, Point> onOverlay = (x, y) => Stage.TranslatePoint(new Point(x, y), overlay);
        var frame = new RectangleGeometry(new Rect(onOverlay(0, 0), onOverlay(Stage.ActualWidth, Stage.ActualHeight)), corner, corner);
        var spot = new Rect(onOverlay(left, top), onOverlay(left + width, top + height));
        var hole = new RectangleGeometry(spot, 5, 5);
        shade.Data = new CombinedGeometry(GeometryCombineMode.Exclude, frame, hole);
        Canvas.SetLeft(selection, spot.X);
        Canvas.SetTop(selection, spot.Y);
        selection.Width = spot.Width;
        selection.Height = spot.Height;
        shade.Visibility = selection.Visibility = Visibility.Visible;
        draft = new Mark
        {
            Item = index, Second = Moment, Page = pdf == null ? 0 : page + 1, X = left / Stage.ActualWidth, Y = top / Stage.ActualHeight,
            Width = (right - left) / Stage.ActualWidth, Height = (bottom - top) / Stage.ActualHeight,
        };
    }

    void AskForNote(Point from, Point to)
    {
        Select(from, to);
        SetMarking(false);
        noteText.Text = "";
        note.Visibility = Visibility.Visible;
        body.UpdateLayout();
        // Below the spot, or above it when there is no room.
        var below = selection.TranslatePoint(new Point(0, selection.Height), body);
        double top = below.Y + 10;
        if (top + note.ActualHeight > body.ActualHeight - 110) top = below.Y - selection.Height - note.ActualHeight - 10;
        double left = Math.Max(12, Math.Min(body.ActualWidth - note.ActualWidth - 12, below.X));
        note.Margin = new Thickness(left, Math.Max(12, top), 0, 0);
        noteText.Focus();
    }

    void CancelNote()
    {
        note.Visibility = selection.Visibility = shade.Visibility = Visibility.Collapsed;
        draft = null;
        if (window.IsVisible) window.Focus();
    }

    void SaveMark()
    {
        var mark = draft;
        if (mark == null) { CancelNote(); return; }
        string text = noteText.Text.Replace('\t', ' ').Trim(), file;
        do
        {
            mark.Number = ++lastMark;
            file = System.IO.Path.Combine(MarkFolder ?? System.IO.Path.GetTempPath(), "mark-" + mark.Number + ".png");
        } while (File.Exists(file)); // Never over an earlier mark's picture.
        try { SavePng(Capture(mark, text), file); }
        catch (Exception) { file = ""; }
        marks.Add(mark);
        var item = items[mark.Item];
        CancelNote();
        DrawTicks();
        if (Marked != null)
        {
            string place = mark.Page > 0 ? "p" + mark.Page : mark.Second < 0 ? "-" : Number(mark.Second);
            Marked(string.Join("\t", mark.Number, item.File, item.Name, place,
                Number(mark.X), Number(mark.Y), Number(mark.Width), Number(mark.Height), file, text));
        }
        Toast(Strings.MarkAdded(mark.Number));
    }

    static string Number(double value) { return value.ToString("0.###", CultureInfo.InvariantCulture); }

    /// A small tick on the timeline for every mark in this video.
    void DrawTicks()
    {
        ticks.Children.Clear();
        if (isPicture || Length <= 0) return;
        foreach (var mark in marks)
        {
            if (mark.Item != index || mark.Second < 0) continue;
            var tick = new Rectangle { Width = 3, Height = 13, RadiusX = 1.5, RadiusY = 1.5, Fill = Text };
            Canvas.SetLeft(tick, mark.Second / Length * timeline.ActualWidth - 1.5);
            Canvas.SetTop(tick, timeline.ActualHeight / 2 - 6.5);
            ticks.Children.Add(tick);
        }
    }

    /// The frame, with its name and time written underneath. A mark's spot is framed and the rest dimmed.
    BitmapSource Capture(Mark mark, string text)
    {
        const int Strip = 46;
        var still = isPicture ? picture.Source as BitmapSource : null;
        if (isPicture && still == null && picture.Source != null) still = Preview.Rasterize(picture.Source, 1600);
        if (isPicture && (still == null || (mark == null && !CanPlay && pdf == null))) return still;
        int sourceWidth = isPicture ? still.PixelWidth : video.NaturalVideoWidth, sourceHeight = isPicture ? still.PixelHeight : video.NaturalVideoHeight;
        if (sourceWidth < 1) return null;
        double scale = Math.Min(1, 1600.0 / Math.Max(sourceWidth, sourceHeight));
        int width = (int)(sourceWidth * scale), height = (int)(sourceHeight * scale);
        var frame = new Rect(0, 0, width, height);

        string caption = mark != null ? Strings.MarkNumber(mark.Number) + "   " : "";
        caption += title.Text;
        if (CanPlay) caption += "   " + Clock(mark != null ? mark.Second : Moment, true);
        if (pdf != null) caption += "   " + Strings.Page(page + 1);
        if (!string.IsNullOrEmpty(text)) caption += "   " + text;

        var rounded = video.Clip;
        video.Clip = null;
        var drawing = new DrawingVisual();
        using (var context = drawing.RenderOpen())
        {
            context.DrawRectangle(Paint("#141416"), null, new Rect(0, 0, width, height + Strip));
            if (isPicture) context.DrawImage(still, frame);
            else context.DrawRectangle(new VisualBrush(video) { Stretch = Stretch.Fill }, null, frame);
            if (mark != null) DrawSpot(context, mark, frame);
            var face = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
            var line = new FormattedText(caption, Strings.Culture, FlowDirection.LeftToRight, face, 21, Text, 1)
            {
                MaxTextWidth = Math.Max(60, width - 32), MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis,
            };
            context.DrawText(line, new Point(16, height + 8));
        }
        var image = new RenderTargetBitmap(width, height + Strip, 96, 96, PixelFormats.Pbgra32);
        image.Render(drawing);
        video.Clip = rounded;
        return image;
    }

    static void DrawSpot(DrawingContext context, Mark mark, Rect frame)
    {
        double line = Math.Max(2.5, frame.Width / 420);
        var spot = new Rect(mark.X * frame.Width, mark.Y * frame.Height, Math.Max(4, mark.Width * frame.Width), Math.Max(4, mark.Height * frame.Height));
        var around = new CombinedGeometry(GeometryCombineMode.Exclude, new RectangleGeometry(frame), new RectangleGeometry(spot, 6, 6));
        context.DrawGeometry(Paint("#66000000"), null, around);
        // White on black shows on any picture.
        context.DrawRoundedRectangle(null, new Pen(Brushes.Black, line * 2.4), spot, 6, 6);
        context.DrawRoundedRectangle(null, new Pen(Text, line), spot, 6, 6);
    }

    void CopyFrame()
    {
        var frame = Capture(null, null);
        if (frame == null) return;
        for (int i = 0; i < 4; i++)
        {
            try
            {
                Clipboard.SetDataObject(new DataObject(DataFormats.Bitmap, frame), true);
                Toast(Strings.Copied);
                return;
            }
            catch (System.Runtime.InteropServices.COMException) { Thread.Sleep(60); }
        }
        Toast(Strings.NotCopied);
    }
}
