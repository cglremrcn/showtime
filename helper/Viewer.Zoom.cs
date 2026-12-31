// Getting closer: Ctrl and the wheel zoom at the pointer, dragging or the wheel alone move around.
using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

partial class Viewer
{
    readonly ScaleTransform zoomScale = new ScaleTransform();
    readonly TranslateTransform zoomShift = new TranslateTransform();
    Grid stageArea;
    TextBlock zoomText;
    bool panning;
    Point panFrom;

    double Zoom { get { return zoomScale.ScaleX; } }

    void BuildZoom()
    {
        var transform = new TransformGroup();
        transform.Children.Add(zoomScale);
        transform.Children.Add(zoomShift);
        foreach (var part in StageElements())
        {
            part.RenderTransformOrigin = new Point(0.5, 0.5);
            part.RenderTransform = transform;
        }
        body.PreviewMouseWheel += (sender, e) =>
        {
            if (note.IsVisible) return;
            bool control = (Keyboard.Modifiers & ModifierKeys.Control) != 0, shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
            if (control) ZoomBy(Math.Pow(1.0018, e.Delta), e.GetPosition(stageArea));
            else if (Scrolls && !shift) Glide(e.Delta * 0.9);
            else if (Zoom > 1)
            {
                double was = zoomShift.Y;
                MoveBy(shift ? e.Delta * 0.6 : 0, shift ? 0 : e.Delta * 0.6);
                if (pdf != null && !shift && zoomShift.Y == was) WheelPages(e.Delta);
            }
            else return;
            e.Handled = true;
        };
    }

    double LargestZoom
    {
        get
        {
            var image = isPicture && pdf == null ? picture.Source as BitmapSource : null;
            return image == null || Stage.ActualWidth < 1 ? 8 : Math.Max(8, 4 * image.PixelWidth / Stage.ActualWidth);
        }
    }

    /// Keeps the point under the pointer where it is.
    void ZoomBy(double factor, Point at)
    {
        double from = Zoom, to = Math.Max(1, Math.Min(LargestZoom, from * factor));
        if (to < 1.02) to = 1;
        double x = at.X - stageArea.ActualWidth / 2, y = at.Y - PageCenter;
        zoomScale.ScaleX = zoomScale.ScaleY = to;
        zoomShift.X = x - (x - zoomShift.X) * to / from;
        zoomShift.Y = y - (y - zoomShift.Y) * to / from;
        MoveBy(0, 0);
        ShowZoom();
        if (comparing) MoveLine(split);
        if (to != from) Toast(Strings.Zoom(to));
        if (pdf == null) return;
        sharpen.Stop();
        sharpen.Start();
    }

    void MoveBy(double x, double y)
    {
        if (Scrolls) { Scroll(x, y); return; }
        double sideways = Math.Max(0, (Stage.ActualWidth * Zoom - stageArea.ActualWidth) / 2 + 24), down = Math.Max(0, (Stage.ActualHeight * Zoom - stageArea.ActualHeight) / 2 + 24);
        if (Zoom <= 1) sideways = down = 0;
        zoomShift.X = Math.Max(-sideways, Math.Min(sideways, zoomShift.X + x));
        zoomShift.Y = Math.Max(-down, Math.Min(down, zoomShift.Y + y));
    }

    void ResetZoom()
    {
        zoomScale.ScaleX = zoomScale.ScaleY = 1;
        zoomShift.X = zoomShift.Y = 0;
        ShowZoom();
    }

    /// To the width of the window for a tall page, to its real size for the rest, and back.
    void ToggleZoom(Point at)
    {
        if (Zoom > 1) { ZoomBy(1 / Zoom, at); return; }
        var image = isPicture ? picture.Source as BitmapSource : null;
        double real = image == null || Stage.ActualWidth < 1 ? 2 : image.PixelWidth / Stage.ActualWidth;
        double wide = Stage.ActualWidth < 1 ? 2 : (stageArea.ActualWidth - 192) / Stage.ActualWidth;
        ZoomBy(Math.Max(1.6, Math.Min(real, Math.Max(wide, 2))), at);
    }

    void ZoomFromKeys(double factor) { ZoomBy(factor, new Point(stageArea.ActualWidth / 2, stageArea.ActualHeight / 2)); }

    void ShowZoom()
    {
        if (zoomText == null) return;
        zoomText.Text = Math.Round(Zoom * 100) + "%";
        zoomText.Foreground = Zoom > 1 ? Accent : Text;
        if (!marking) video.Cursor = picture.Cursor = Zoom > 1 ? Cursors.SizeAll : Cursors.Hand;
    }
}
