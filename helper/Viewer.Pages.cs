// PDFs in the viewer: pages below each other, as on paper. Only the page in the middle and its two neighbors
// are there at any time; scrolling past the middle hands them on. Pages are drawn in the background, and the
// one being read is drawn again, sharper, when the person zooms in.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

/// Keeps a PDF open on a thread of its own and draws the page that is wanted now, then the ones around it.
class PdfReader : IDisposable
{
    class Drawing { public int Page; public Size Box; public BitmapSource Picture; }

    readonly object gate = new object();
    readonly List<Drawing> kept = new List<Drawing>();
    int page;
    Size box, plain;
    bool wanted, closed;
    Pdf pdf;

    /// All three are called on the reader's thread.
    public Action<int> Opened;
    public Action<int, BitmapSource> Drawn;
    public Action Failed;

    public void Open(string path)
    {
        new Thread(delegate()
        {
            try { Work(path); }
            catch (Exception) { if (!closed) Failed(); }
            finally
            {
                if (pdf != null) pdf.Dispose();
                Service.EndThread();
            }
        }) { IsBackground = true }.Start();
    }

    /// `size` is what this page needs now, `others` what a page needs that is not zoomed in.
    public void Show(int number, Size size, Size others)
    {
        lock (gate)
        {
            page = number;
            box = size;
            plain = others;
            wanted = true;
            Monitor.Pulse(gate);
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            closed = true;
            if (pdf != null) pdf.Dispose(); // Ends a page that is still being drawn, too.
            Monitor.Pulse(gate);
        }
    }

    void Work(string path)
    {
        var opened = new Pdf(path, ProcessPriorityClass.Normal);
        lock (gate) pdf = opened;
        if (!closed) Opened(opened.Pages);
        while (true)
        {
            int number;
            Size size, others;
            lock (gate)
            {
                while (!wanted && !closed) Monitor.Wait(gate);
                if (closed) return;
                wanted = false;
                number = page;
                size = box;
                others = plain;
            }
            Drawn(number, Draw(number, size, others));
            foreach (int near in new[] { number + 1, number - 1, number + 2 })
            {
                if (wanted || closed) break;
                if (near >= 0 && near < opened.Pages) Drawn(near, Draw(near, others, others));
            }
        }
    }

    BitmapSource Draw(int number, Size size, Size others)
    {
        var known = kept.Find(d => d.Page == number && d.Box == size);
        if (known != null) return known.Picture;
        // A zoomed page is large, so there is one at most.
        kept.RemoveAll(d => d.Box != others);
        if (kept.Count == 6) kept.RemoveAt(0);
        kept.Add(new Drawing { Page = number, Box = size, Picture = pdf.Draw(number, (int)size.Width, (int)size.Height) });
        return kept[kept.Count - 1].Picture;
    }
}

partial class Viewer
{
    /// At least this many pixels along the longer side: marks and copies are made from what is on the screen.
    const double SharpPage = 1600;
    const double PageGap = 14, PageTop = 4, NextPageShows = 64;

    readonly DispatcherTimer sharpen = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(160) };
    readonly DispatcherTimer glide = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(12) };
    readonly TranslateTransform placeAbove = new TranslateTransform(), placeBelow = new TranslateTransform();
    PdfReader pdf;
    Image pageAbove, pageBelow;
    Border pageButtons;
    TextBlock pageText;
    int page, pageCount;
    double turned, toGlide;

    /// Pages lie below each other, except in a comparison, which has one page at a time.
    bool Scrolls { get { return pdf != null && !comparing; } }
    /// The middle of the page's own place.
    double PageCenter { get { return Scrolls ? (PageTop + stageArea.ActualHeight - NextPageShows) / 2 : stageArea.ActualHeight / 2; } }

    void BuildPages()
    {
        pageAbove = NeighborPage(placeAbove, -1);
        pageBelow = NeighborPage(placeBelow, 1);
        picture.SizeChanged += delegate { PlaceNeighbors(); };
        glide.Tick += delegate
        {
            double step = Math.Abs(toGlide) < 1 ? toGlide : toGlide * 0.28;
            toGlide -= step;
            if (toGlide == 0) glide.Stop();
            MoveBy(0, step);
        };
    }

    Image NeighborPage(TranslateTransform place, int by)
    {
        var neighbor = new Image { Stretch = Stretch.Uniform, Cursor = Cursors.Hand };
        var transform = new TransformGroup();
        transform.Children.Add(place);
        transform.Children.Add(zoomScale);
        transform.Children.Add(zoomShift);
        PrepareStage(neighbor, after);
        neighbor.RenderTransformOrigin = new Point(0.5, 0.5);
        neighbor.RenderTransform = transform;
        neighbor.SizeChanged += delegate { PlaceNeighbors(); };
        neighbor.MouseLeftButtonUp += (sender, e) => { e.Handled = true; TurnPage(by); };
        return neighbor;
    }

    void LayOutPages()
    {
        foreach (var neighbor in new[] { pageAbove, pageBelow })
        {
            FitStage(neighbor);
            neighbor.Visibility = When(Scrolls);
        }
    }

    double DistanceTo(Image neighbor) { return picture.ActualHeight / 2 + neighbor.ActualHeight / 2 + PageGap; }

    void PlaceNeighbors()
    {
        placeAbove.Y = -DistanceTo(pageAbove);
        placeBelow.Y = DistanceTo(pageBelow);
    }

    void OpenPdf()
    {
        page = pageCount = 0;
        turned = 0;
        pageText.Text = "";
        var reader = pdf = new PdfReader();
        reader.Opened = count => OnScreen(delegate
        {
            if (pdf != reader) return;
            pageCount = count;
            counter.Text = Strings.Pages(count) + (items.Count > 1 ? "     " + Strings.FileNumber(index + 1, items.Count) : "");
            ShowPageNumber();
        });
        reader.Drawn = (number, image) => OnScreen(delegate
        {
            if (pdf != reader) return;
            if (number == page + 1) pageBelow.Source = image;
            else if (number == page - 1) pageAbove.Source = image;
            if (number != page) return;
            picture.Source = image;
            cover.Source = null;
            Report("page " + sinceRequest.ElapsedMilliseconds);
        });
        reader.Failed = () => OnScreen(delegate { if (pdf == reader) OpenWithItsProgram(); });
        reader.Open(Current.File);
        ShowPage();
    }

    void ClosePdf()
    {
        sharpen.Stop();
        glide.Stop();
        toGlide = 0;
        if (pdf != null) pdf.Dispose();
        pdf = null;
        pageAbove.Source = pageBelow.Source = null;
    }

    void OnScreen(Action work) { window.Dispatcher.BeginInvoke(work); }

    /// How large a page has to be drawn to look sharp at this zoom.
    Size PageBox(double zoom)
    {
        var source = PresentationSource.FromVisual(window);
        double dots = (source == null ? 1 : source.CompositionTarget.TransformToDevice.M11) * zoom;
        return new Size(Math.Max(SharpPage, Math.Ceiling(stageArea.ActualWidth * dots)), Math.Max(SharpPage, Math.Ceiling(stageArea.ActualHeight * dots)));
    }

    void ShowPage()
    {
        sharpen.Stop();
        if (pdf != null) pdf.Show(page, PageBox(Zoom), PageBox(1));
        if (beforePdf != null) beforePdf.Show(page, PageBox(Zoom), PageBox(1));
    }

    /// Makes another page the current one. A neighbor is there already and only changes its place.
    void GoToPage(int target)
    {
        if (target == page + 1)
        {
            pageAbove.Source = picture.Source;
            picture.Source = pageBelow.Source ?? picture.Source;
            pageBelow.Source = null;
        }
        else if (target == page - 1)
        {
            pageBelow.Source = picture.Source;
            picture.Source = pageAbove.Source ?? picture.Source;
            pageAbove.Source = null;
        }
        else pageAbove.Source = pageBelow.Source = null;
        page = target;
        stageArea.UpdateLayout();
        ShowPageNumber();
        ShowPage();
    }

    /// Slides to the page before or after.
    void TurnPage(int by)
    {
        int target = Math.Max(0, Math.Min(pageCount - 1, page + by));
        if (pdf == null || pageCount == 0 || target == page) return;
        CancelNote();
        glide.Stop();
        toGlide = 0;
        var neighbor = target > page ? pageBelow : pageAbove;
        bool near = Scrolls && Math.Abs(target - page) == 1 && neighbor.Source != null;
        double from = zoomShift.Y + Math.Sign(target - page) * DistanceTo(neighbor) * Zoom;
        zoomShift.BeginAnimation(TranslateTransform.YProperty, null);
        GoToPage(target);
        zoomShift.Y = TopOfPage();
        if (!near) return;
        var slide = new DoubleAnimation(from, zoomShift.Y, TimeSpan.FromMilliseconds(220)) { FillBehavior = FillBehavior.Stop, EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
        zoomShift.BeginAnimation(TranslateTransform.YProperty, slide);
    }

    /// The shift at which the page's upper edge is at the top of the window; 0 for a page that fits.
    double TopOfPage() { return Math.Max(0, PageTop - PageCenter + picture.ActualHeight * Zoom / 2); }
    double EndOfPage() { return Math.Min(0, stageArea.ActualHeight - NextPageShows - PageCenter - picture.ActualHeight * Zoom / 2); }

    void Scroll(double x, double y)
    {
        double now = zoomShift.Y + y;
        zoomShift.BeginAnimation(TranslateTransform.YProperty, null);
        double sideways = Zoom <= 1 ? 0 : Math.Max(0, (picture.ActualWidth * Zoom - stageArea.ActualWidth) / 2 + 24);
        zoomShift.X = Math.Max(-sideways, Math.Min(sideways, zoomShift.X + x));
        // Past the middle between two pages the other one takes over.
        double below = DistanceTo(pageBelow) * Zoom, above = DistanceTo(pageAbove) * Zoom;
        if (page + 1 < pageCount && now < -below / 2)
        {
            if (pageBelow.Source == null) now = -below / 2;
            else
            {
                GoToPage(page + 1);
                now += below;
            }
        }
        else if (page > 0 && now > above / 2)
        {
            if (pageAbove.Source == null) now = above / 2;
            else
            {
                GoToPage(page - 1);
                now -= above;
            }
        }
        if (page == 0) now = Math.Min(now, TopOfPage());
        if (page == pageCount - 1) now = Math.Max(now, EndOfPage());
        zoomShift.Y = now;
    }

    void Glide(double distance)
    {
        if (toGlide * distance < 0) toGlide = 0;
        toGlide += distance;
        glide.Start();
    }

    void ShowPageNumber()
    {
        pageButtons.Visibility = When(pageCount > 1);
        pageText.Text = (page + 1) + " / " + pageCount;
    }

    /// In a comparison a notch of the wheel turns one page; a touchpad's small steps add up to one.
    void WheelPages(int delta)
    {
        if (turned * delta < 0) turned = 0;
        turned += delta;
        if (Math.Abs(turned) < 120) return;
        TurnPage(turned < 0 ? 1 : -1);
        turned = 0;
    }
}
