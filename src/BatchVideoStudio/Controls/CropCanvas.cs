using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using BatchVideoStudio.Models;
using BatchVideoStudio.ViewModels;

namespace BatchVideoStudio.Controls;

/// <summary>
/// Shows one frame of a source video with the replacement region drawn on top
/// (filled with a frame of the replacement clip). The region can be moved and
/// resized with the mouse: a plain drag edits every video at once, Ctrl+drag
/// edits only this video.
/// </summary>
public sealed class CropCanvas : FrameworkElement
{
    public static readonly DependencyProperty SourceProperty = DependencyProperty.Register(
        nameof(Source), typeof(ImageSource), typeof(CropCanvas),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty OverlayProperty = DependencyProperty.Register(
        nameof(Overlay), typeof(ImageSource), typeof(CropCanvas),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty CropProperty = DependencyProperty.Register(
        nameof(Crop), typeof(CropRect), typeof(CropCanvas),
        new FrameworkPropertyMetadata(CropRect.Default, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty IsCustomProperty = DependencyProperty.Register(
        nameof(IsCustom), typeof(bool), typeof(CropCanvas),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty HeightRatioProperty = DependencyProperty.Register(
        nameof(HeightRatio), typeof(double), typeof(CropCanvas),
        new FrameworkPropertyMetadata(16.0 / 9.0, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty VideoProperty = DependencyProperty.Register(
        nameof(Video), typeof(SourceVideo), typeof(CropCanvas), new PropertyMetadata(null));

    public static readonly DependencyProperty EditorProperty = DependencyProperty.Register(
        nameof(Editor), typeof(ICropEditor), typeof(CropCanvas), new PropertyMetadata(null));

    public ImageSource? Source { get => (ImageSource?)GetValue(SourceProperty); set => SetValue(SourceProperty, value); }
    public ImageSource? Overlay { get => (ImageSource?)GetValue(OverlayProperty); set => SetValue(OverlayProperty, value); }
    public CropRect Crop { get => (CropRect)GetValue(CropProperty); set => SetValue(CropProperty, value); }
    public bool IsCustom { get => (bool)GetValue(IsCustomProperty); set => SetValue(IsCustomProperty, value); }
    public double HeightRatio { get => (double)GetValue(HeightRatioProperty); set => SetValue(HeightRatioProperty, value); }
    public SourceVideo? Video { get => (SourceVideo?)GetValue(VideoProperty); set => SetValue(VideoProperty, value); }
    public ICropEditor? Editor { get => (ICropEditor?)GetValue(EditorProperty); set => SetValue(EditorProperty, value); }

    [Flags]
    private enum Edge { None = 0, Left = 1, Right = 2, Top = 4, Bottom = 8, Move = 16 }

    private const double Tolerance = 8;

    private static readonly Brush Background = Freeze(new SolidColorBrush(Color.FromRgb(0x0B, 0x12, 0x20)));
    private static readonly Brush EmptyRegion = Freeze(new SolidColorBrush(Color.FromArgb(90, 0xEF, 0x44, 0x44)));
    private static readonly Brush KeptShade = Freeze(new SolidColorBrush(Color.FromArgb(0, 0, 0, 0)));
    private static readonly Brush LabelBack = Freeze(new SolidColorBrush(Color.FromArgb(200, 0x0B, 0x12, 0x20)));
    private static readonly Brush LabelText = Freeze(new SolidColorBrush(Color.FromRgb(0xF8, 0xFA, 0xFC)));
    private static readonly Pen SharedPen = Freeze(new Pen(new SolidColorBrush(Color.FromRgb(0xFB, 0x3F, 0x55)), 2));
    private static readonly Pen CustomPen = Freeze(new Pen(new SolidColorBrush(Color.FromRgb(0xF5, 0x9E, 0x0B)), 2.5));
    private static readonly Pen HandlePen = Freeze(new Pen(new SolidColorBrush(Color.FromRgb(0x0B, 0x12, 0x20)), 1));

    private Edge _drag = Edge.None;
    private Point _start;
    private CropRect _startCrop;
    private bool _single;

    public CropCanvas()
    {
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);
        Focusable = false;
        ClipToBounds = true;
        ToolTip = "کشیدن کادر: تغییر برای همه ویدیوها\nCtrl + کشیدن: تغییر فقط برای همین ویدیو";
    }

    private static T Freeze<T>(T f) where T : Freezable
    {
        f.Freeze();
        return f;
    }

    protected override Size MeasureOverride(Size available)
    {
        double ratio = HeightRatio > 0.1 && HeightRatio < 10 ? HeightRatio : 16.0 / 9.0;
        double w = double.IsInfinity(available.Width) ? 220 : available.Width;
        double h = w * ratio;
        if (!double.IsInfinity(available.Height) && h > available.Height)
        {
            h = available.Height;
            w = h / ratio;
        }
        return new Size(w, h);
    }

    private Rect FrameArea()
    {
        double w = ActualWidth, h = ActualHeight;
        if (w < 2 || h < 2) return new Rect(0, 0, Math.Max(w, 1), Math.Max(h, 1));
        double ratio = HeightRatio > 0.1 && HeightRatio < 10 ? HeightRatio : 16.0 / 9.0;
        double aw = w, ah = w * ratio;
        if (ah > h)
        {
            ah = h;
            aw = h / ratio;
        }
        return new Rect((w - aw) / 2, (h - ah) / 2, aw, ah);
    }

    private static Rect ToPixels(Rect area, CropRect c) =>
        new(area.X + c.X * area.Width, area.Y + c.Y * area.Height, c.W * area.Width, c.H * area.Height);

    protected override void OnRender(DrawingContext dc)
    {
        var full = new Rect(0, 0, ActualWidth, ActualHeight);
        dc.DrawRectangle(Background, null, full);
        var area = FrameArea();
        var source = Source;
        if (source == null)
        {
            DrawLabel(dc, "در حال بارگذاری…", new Point(area.X + area.Width / 2, area.Y + area.Height / 2), center: true);
            return;
        }

        DrawCover(dc, source, area);
        var r = ToPixels(area, Crop);
        var overlay = Overlay;
        if (overlay != null) DrawCover(dc, overlay, r);
        else dc.DrawRectangle(EmptyRegion, null, r);

        var pen = IsCustom ? CustomPen : SharedPen;
        dc.DrawRectangle(KeptShade, pen, r);

        foreach (var p in HandlePoints(r))
        {
            dc.DrawRectangle(Brushes.White, HandlePen, new Rect(p.X - 3.5, p.Y - 3.5, 7, 7));
        }

        string pct = string.Format(CultureInfo.InvariantCulture, "{0:0.0}٪", Crop.Y * 100);
        double labelY = r.Top > 22 ? r.Top - 20 : r.Top + 4;
        DrawLabel(dc, pct, new Point(area.X + 6, labelY), center: false);
    }

    private static IEnumerable<Point> HandlePoints(Rect r)
    {
        double cx = r.X + r.Width / 2, cy = r.Y + r.Height / 2;
        yield return new Point(r.Left, r.Top);
        yield return new Point(cx, r.Top);
        yield return new Point(r.Right, r.Top);
        yield return new Point(r.Left, cy);
        yield return new Point(r.Right, cy);
        yield return new Point(r.Left, r.Bottom);
        yield return new Point(cx, r.Bottom);
        yield return new Point(r.Right, r.Bottom);
    }

    private void DrawLabel(DrawingContext dc, string text, Point at, bool center)
    {
        var ft = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal),
            11, LabelText, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        double x = center ? at.X - ft.Width / 2 : at.X;
        double y = center ? at.Y - ft.Height / 2 : at.Y;
        dc.DrawRoundedRectangle(LabelBack, null, new Rect(x - 4, y - 1, ft.Width + 8, ft.Height + 2), 3, 3);
        dc.DrawText(ft, new Point(x, y));
    }

    private static void DrawCover(DrawingContext dc, ImageSource img, Rect target)
    {
        if (target.Width < 1 || target.Height < 1) return;
        double iw = img.Width, ih = img.Height;
        if (iw <= 0 || ih <= 0) return;
        double s = Math.Max(target.Width / iw, target.Height / ih);
        double dw = iw * s, dh = ih * s;
        var dest = new Rect(target.X + (target.Width - dw) / 2, target.Y + (target.Height - dh) / 2, dw, dh);
        dc.PushClip(new RectangleGeometry(target));
        dc.DrawImage(img, dest);
        dc.Pop();
    }

    private Edge HitTestEdges(Point p)
    {
        var r = ToPixels(FrameArea(), Crop);
        bool inX = p.X >= r.Left - Tolerance && p.X <= r.Right + Tolerance;
        bool inY = p.Y >= r.Top - Tolerance && p.Y <= r.Bottom + Tolerance;
        if (!inX || !inY) return Edge.None;
        var e = Edge.None;
        if (Math.Abs(p.X - r.Left) <= Tolerance) e |= Edge.Left;
        else if (Math.Abs(p.X - r.Right) <= Tolerance) e |= Edge.Right;
        if (Math.Abs(p.Y - r.Top) <= Tolerance) e |= Edge.Top;
        else if (Math.Abs(p.Y - r.Bottom) <= Tolerance) e |= Edge.Bottom;
        if (e == Edge.None && r.Contains(p)) e = Edge.Move;
        return e;
    }

    private static Cursor CursorFor(Edge e)
    {
        if (e == Edge.None) return Cursors.Arrow;
        if (e == Edge.Move) return Cursors.SizeAll;
        bool h = (e & (Edge.Left | Edge.Right)) != 0;
        bool v = (e & (Edge.Top | Edge.Bottom)) != 0;
        if (h && v)
        {
            bool nwse = (e & Edge.Left) != 0 == ((e & Edge.Top) != 0);
            return nwse ? Cursors.SizeNWSE : Cursors.SizeNESW;
        }
        return h ? Cursors.SizeWE : Cursors.SizeNS;
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (Source == null || Video == null || Editor == null) return;
        var p = e.GetPosition(this);
        var hit = HitTestEdges(p);
        if (hit == Edge.None) return;
        _drag = hit;
        _start = p;
        _startCrop = Crop;
        _single = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
        CaptureMouse();
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var p = e.GetPosition(this);
        if (_drag == Edge.None)
        {
            Cursor = Source == null ? Cursors.Arrow : CursorFor(HitTestEdges(p));
            return;
        }
        var area = FrameArea();
        double dx = (p.X - _start.X) / Math.Max(area.Width, 1);
        double dy = (p.Y - _start.Y) / Math.Max(area.Height, 1);
        var c = _startCrop;
        double l = c.X, t = c.Y, r = c.Right, b = c.Bottom;
        const double mn = CropRect.MinSize;

        if (_drag == Edge.Move)
        {
            l = Math.Clamp(c.X + dx, 0, 1 - c.W);
            t = Math.Clamp(c.Y + dy, 0, 1 - c.H);
            r = l + c.W;
            b = t + c.H;
        }
        else
        {
            if ((_drag & Edge.Left) != 0) l = Math.Clamp(c.X + dx, 0, r - mn);
            if ((_drag & Edge.Right) != 0) r = Math.Clamp(c.Right + dx, l + mn, 1);
            if ((_drag & Edge.Top) != 0) t = Math.Clamp(c.Y + dy, 0, b - mn);
            if ((_drag & Edge.Bottom) != 0) b = Math.Clamp(c.Bottom + dy, t + mn, 1);
            // snap to the frame borders
            if (l < 0.006) l = 0;
            if (t < 0.006) t = 0;
            if (r > 0.994) r = 1;
            if (b > 0.994) b = 1;
        }

        var video = Video;
        if (video != null) Editor?.ApplyCrop(video, CropRect.FromEdges(l, t, r, b), _single);
        e.Handled = true;
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (_drag == Edge.None) return;
        _drag = Edge.None;
        ReleaseMouseCapture();
        Editor?.EndCropEdit();
        e.Handled = true;
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        if (_drag != Edge.None)
        {
            _drag = Edge.None;
            Editor?.EndCropEdit();
        }
    }
}
