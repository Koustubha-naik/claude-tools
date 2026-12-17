using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;

namespace OSCPReportWriter;

public enum AnnKind { Rectangle, Arrow, Ellipse, Highlight, Redact, Text, Step, Pixelate }

/// <summary>One mark drawn on a screenshot. Coordinates are image pixels.</summary>
public sealed class Annotation
{
    public AnnKind Kind { get; init; }
    public Point A { get; set; }
    public Point B { get; set; }
    public Color Color { get; init; } = Colors.Red;
    public double Thickness { get; init; } = 4;
    public string Text { get; set; } = "";
    public int Number { get; init; }

    static readonly Color HighlightColor = Color.FromArgb(0x66, 0xFF, 0xEB, 0x3B);

    // pixelate: the blurred patch is made once per position and reused while drawing
    BitmapSource? pixelCache;
    Rect pixelCacheRect;

    public Annotation Clone() => (Annotation)MemberwiseClone();

    public void Move(Vector d) { A += d; B += d; }

    Rect Box => new(A, B);
    double FontSize => Thickness * 4 + 14;
    double StepRadius => Thickness * 2.5 + 9;
    double Corner => Thickness * 1.2;

    FormattedText MakeText(string text, double size, Brush brush, double dip, bool bold = false) =>
        new(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, bold ? FontWeights.Bold : FontWeights.SemiBold, FontStretches.Normal),
            size, brush, dip);

    public Rect Bounds(double dip = 1.0)
    {
        switch (Kind)
        {
            case AnnKind.Text:
                var ft = MakeText(Text, FontSize, Brushes.Black, dip);
                double pad = FontSize * 0.3;
                return new Rect(A.X - pad, A.Y - pad, ft.WidthIncludingTrailingWhitespace + 2 * pad, ft.Height + 2 * pad);
            case AnnKind.Step:
                return new Rect(A.X - StepRadius, A.Y - StepRadius, 2 * StepRadius, 2 * StepRadius);
            default:
                var r = Box;
                r.Inflate(Thickness / 2, Thickness / 2);
                return r;
        }
    }

    public bool Hit(Point p)
    {
        if (Kind == AnnKind.Arrow)
            return DistanceToSegment(p, A, B) <= Thickness + 8;
        var r = Bounds();
        r.Inflate(6, 6);
        return r.Contains(p);
    }

    static double DistanceToSegment(Point p, Point a, Point b)
    {
        var ab = b - a;
        double len2 = ab.LengthSquared;
        if (len2 < 0.0001) return (p - a).Length;
        double t = Math.Clamp(((p - a) * ab) / len2, 0, 1);
        return (p - (a + t * ab)).Length;
    }

    /// <summary>
    /// Draws the mark. Boxes, circles and arrows get a faint white edge so they stay visible on dark terminal
    /// screenshots; <paramref name="source"/> is needed for the pixelate mark.
    /// </summary>
    public void Draw(DrawingContext dc, double dip, BitmapSource? source = null)
    {
        var brush = new SolidColorBrush(Color);
        var pen = new Pen(brush, Thickness) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        var halo = new Pen(new SolidColorBrush(Color.FromArgb(0x48, 0xFF, 0xFF, 0xFF)), Thickness + Math.Max(2, Thickness * 0.5))
        {
            LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round,
        };

        switch (Kind)
        {
            case AnnKind.Rectangle:
                dc.DrawRoundedRectangle(null, halo, Box, Corner, Corner);
                dc.DrawRoundedRectangle(null, pen, Box, Corner, Corner);
                break;

            case AnnKind.Ellipse:
                var b = Box;
                var c = new Point(b.X + b.Width / 2, b.Y + b.Height / 2);
                dc.DrawEllipse(null, halo, c, b.Width / 2, b.Height / 2);
                dc.DrawEllipse(null, pen, c, b.Width / 2, b.Height / 2);
                break;

            case AnnKind.Highlight:
                dc.DrawRectangle(new SolidColorBrush(HighlightColor), null, Box);
                break;

            case AnnKind.Redact:
                dc.DrawRectangle(Brushes.Black, null, Box);
                break;

            case AnnKind.Pixelate:
                if (source != null) DrawPixelated(dc, source);
                else dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(0x80, 0x80, 0x80, 0x80)), null, Box);
                break;

            case AnnKind.Arrow:
                DrawArrow(dc, brush, pen, halo);
                break;

            case AnnKind.Text:
                var ft = MakeText(Text, FontSize, brush, dip);
                var bg = Bounds(dip);
                dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(0xF0, 0xFF, 0xFF, 0xFF)),
                    new Pen(brush, Math.Max(1, Thickness / 3)), bg, FontSize * 0.25, FontSize * 0.25);
                dc.DrawText(ft, A);
                break;

            case AnnKind.Step:
                dc.DrawEllipse(brush, new Pen(Brushes.White, Math.Max(1.5, Thickness / 2)), A, StepRadius, StepRadius);
                var light = Color.R * 0.299 + Color.G * 0.587 + Color.B * 0.114 > 160;
                var num = MakeText(Number.ToString(), StepRadius * 1.15, light ? Brushes.Black : Brushes.White, dip, bold: true);
                dc.DrawText(num, new Point(A.X - num.Width / 2, A.Y - num.Height / 2));
                break;
        }
    }

    /// <summary>Coarse mosaic of the image under the box (blocks of ~1/70 of the image width, at least 10 px).</summary>
    void DrawPixelated(DrawingContext dc, BitmapSource source)
    {
        var r = Box;
        r.Intersect(new Rect(0, 0, source.PixelWidth, source.PixelHeight));
        if (r.IsEmpty) return;
        var area = new Int32Rect((int)Math.Floor(r.X), (int)Math.Floor(r.Y), (int)Math.Ceiling(r.Width), (int)Math.Ceiling(r.Height));
        area.Width = Math.Min(area.Width, source.PixelWidth - area.X);
        area.Height = Math.Min(area.Height, source.PixelHeight - area.Y);
        if (area.Width < 2 || area.Height < 2) return;
        var rect = new Rect(area.X, area.Y, area.Width, area.Height);

        if (pixelCache == null || pixelCacheRect != rect)
        {
            int block = Math.Max(10, source.PixelWidth / 70);
            int w = Math.Max(1, area.Width / block), h = Math.Max(1, area.Height / block);
            var small = new TransformedBitmap(new CroppedBitmap(source, area), new ScaleTransform((double)w / area.Width, (double)h / area.Height));
            pixelCache = new WriteableBitmap(small); // the averaged blocks, computed now
            pixelCache.Freeze();
            pixelCacheRect = rect;
        }

        var group = new DrawingGroup();
        RenderOptions.SetBitmapScalingMode(group, BitmapScalingMode.NearestNeighbor);
        using (var g = group.Open()) g.DrawImage(pixelCache, rect);
        dc.DrawDrawing(group);
    }

    void DrawArrow(DrawingContext dc, Brush brush, Pen pen, Pen halo)
    {
        var v = B - A;
        double len = v.Length;
        if (len < 1) return;
        v /= len;
        double head = Math.Min(Thickness * 3 + 12, len * 0.6);
        var n = new Vector(-v.Y, v.X);
        var baseCenter = B - v * head;
        var p1 = baseCenter + n * head * 0.45;
        var p2 = baseCenter - n * head * 0.45;

        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            ctx.BeginFigure(B, true, true);
            ctx.LineTo(p1, true, true);
            ctx.LineTo(p2, true, true);
        }
        g.Freeze();

        dc.DrawLine(halo, A, B - v * head * 0.6);
        dc.DrawGeometry(null, halo, g);
        dc.DrawLine(pen, A, B - v * head * 0.6);
        dc.DrawGeometry(brush, new Pen(brush, 1) { LineJoin = PenLineJoin.Round }, g);
    }

    /// <summary>Draws the annotations onto the image and crops it. Result is a new 96-dpi image.</summary>
    public static BitmapSource Render(BitmapSource src, IEnumerable<Annotation> annotations, Rect? crop)
    {
        int w = src.PixelWidth, h = src.PixelHeight;
        var area = crop ?? new Rect(0, 0, w, h);
        area.Intersect(new Rect(0, 0, w, h));
        if (area.IsEmpty || area.Width < 1 || area.Height < 1) area = new Rect(0, 0, w, h);
        area = new Rect(Math.Round(area.X), Math.Round(area.Y), Math.Max(1, Math.Round(area.Width)), Math.Max(1, Math.Round(area.Height)));

        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.PushTransform(new TranslateTransform(-area.X, -area.Y));
            dc.DrawImage(src, new Rect(0, 0, w, h));
            foreach (var a in annotations) a.Draw(dc, 1.0, src);
            dc.Pop();
        }
        var rtb = new RenderTargetBitmap((int)area.Width, (int)area.Height, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(dv);
        return DocHelper.FromBytes(DocHelper.ToPng(new FormatConvertedBitmap(rtb, PixelFormats.Bgr32, null, 0)));
    }

    /// <summary>
    /// The part of the image left after cutting away plain borders: rows / columns at the edges that are all
    /// (99.5 %) the same colour as the corner, e.g. the empty black area of a terminal. Null when nothing to cut.
    /// </summary>
    public static Rect? TrimArea(BitmapSource src, Rect within)
    {
        var bgra = new FormatConvertedBitmap(src, PixelFormats.Bgra32, null, 0);
        int w = bgra.PixelWidth, h = bgra.PixelHeight, stride = w * 4;
        var px = new byte[stride * h];
        bgra.CopyPixels(px, stride, 0);

        int x0 = (int)Math.Max(0, Math.Floor(within.X)), y0 = (int)Math.Max(0, Math.Floor(within.Y));
        int x1 = (int)Math.Min(w, Math.Ceiling(within.Right)), y1 = (int)Math.Min(h, Math.Ceiling(within.Bottom));
        if (x1 - x0 < 4 || y1 - y0 < 4) return null;

        int bi = y0 * stride + x0 * 4;
        byte bb = px[bi], bg = px[bi + 1], br = px[bi + 2];
        bool Same(int x, int y)
        {
            int i = y * stride + x * 4;
            return Math.Abs(px[i] - bb) <= 14 && Math.Abs(px[i + 1] - bg) <= 14 && Math.Abs(px[i + 2] - br) <= 14;
        }
        bool RowPlain(int y) { int n = 0; for (int x = x0; x < x1; x++) if (!Same(x, y)) n++; return n <= (x1 - x0) / 200; }
        bool ColPlain(int x, int top, int bottom) { int n = 0; for (int y = top; y < bottom; y++) if (!Same(x, y)) n++; return n <= (bottom - top) / 200; }

        int t = y0, b = y1, l = x0, r = x1;
        while (t < b - 1 && RowPlain(t)) t++;
        while (b - 1 > t && RowPlain(b - 1)) b--;
        while (l < r - 1 && ColPlain(l, t, b)) l++;
        while (r - 1 > l && ColPlain(r - 1, t, b)) r--;
        if (r - l < 8 || b - t < 8) return null;                    // the whole area is plain
        if (t == y0 && b == y1 && l == x0 && r == x1) return null;  // nothing to cut

        const int margin = 12; // keep a little breathing room around the content
        var res = new Rect(Math.Max(x0, l - margin), Math.Max(y0, t - margin), 0, 0);
        res.Width = Math.Min(x1, r + margin) - res.X;
        res.Height = Math.Min(y1, b + margin) - res.Y;
        return res;
    }
}

/// <summary>Draws the annotations, the shape being drawn, the selection and the crop area over the image.</summary>
sealed class AnnotationLayer : FrameworkElement
{
    public List<Annotation> Items = new();
    public Annotation? Preview;
    public Annotation? Selected;
    public Rect? Crop;
    public Rect? CropPreview;
    public BitmapSource? Source;

    static readonly Pen SelectPen = MakeDash(Color.FromRgb(0x00, 0x78, 0xD4));
    static readonly Pen CropPen = MakeDash(Colors.White);

    static Pen MakeDash(Color c)
    {
        var p = new Pen(new SolidColorBrush(c), 2) { DashStyle = DashStyles.Dash };
        p.Freeze();
        return p;
    }

    protected override void OnRender(DrawingContext dc)
    {
        var full = new Rect(0, 0, ActualWidth, ActualHeight);
        dc.DrawRectangle(Brushes.Transparent, null, full); // makes the whole area clickable
        double dip = VisualTreeHelper.GetDpi(this).PixelsPerDip;

        foreach (var a in Items) a.Draw(dc, dip, Source);
        Preview?.Draw(dc, dip, Source);

        if (Selected != null)
        {
            var r = Selected.Bounds(dip);
            r.Inflate(4, 4);
            dc.DrawRectangle(null, SelectPen, r);
        }

        if ((CropPreview ?? Crop) is Rect c)
        {
            var outside = new CombinedGeometry(GeometryCombineMode.Exclude, new RectangleGeometry(full), new RectangleGeometry(c));
            dc.DrawGeometry(new SolidColorBrush(Color.FromArgb(0x99, 0, 0, 0)), null, outside);
            dc.DrawRectangle(null, CropPen, c);
        }
    }
}

/// <summary>Window for marking up a screenshot: boxes, arrows, highlight, redact, pixelate, text, numbered steps and crop.</summary>
public sealed class ImageEditorWindow : Window
{
    enum Tool { Select, Rectangle, Arrow, Ellipse, Highlight, Redact, Pixelate, Text, Step, Crop }

    record Snapshot(List<Annotation> Items, Rect? Crop);

    readonly BitmapSource source;
    readonly double currentWidth;
    readonly AnnotationLayer layer = new();
    readonly Grid canvas;
    readonly ScaleTransform zoomTransform = new(1, 1);
    readonly ScrollViewer scroller = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    readonly ComboBox sizeBox = new() { MinWidth = 160, VerticalAlignment = VerticalAlignment.Center };
    readonly TextBlock hint = new() { VerticalAlignment = VerticalAlignment.Center };
    readonly TextBlock zoomText = new() { VerticalAlignment = VerticalAlignment.Center, MinWidth = 44, TextAlignment = TextAlignment.Right };
    readonly Dictionary<Tool, RadioButton> toolButtons = new();
    readonly List<RadioButton> thicknessButtons = new();

    readonly Stack<Snapshot> undo = new();
    readonly Stack<Snapshot> redo = new();

    Tool tool = Tool.Rectangle;
    Color color = Color.FromRgb(0xE5, 0x39, 0x35);
    int thickness = 1; // 0 thin, 1 medium, 2 thick
    double zoom = 1;
    bool fit = true;
    bool changed;

    // mouse drag state
    Point dragStart;
    bool dragging;
    bool moved;
    Point lastMove;

    public BitmapSource? Result { get; private set; }
    public double ResultWidth { get; private set; }

    static readonly (string Name, Color Color)[] Palette =
    {
        ("Red", Color.FromRgb(0xE5, 0x39, 0x35)),
        ("Orange", Color.FromRgb(0xFB, 0x8C, 0x00)),
        ("Yellow", Color.FromRgb(0xFD, 0xD8, 0x35)),
        ("Green", Color.FromRgb(0x43, 0xA0, 0x47)),
        ("Blue", Color.FromRgb(0x1E, 0x88, 0xE5)),
        ("Black", Colors.Black),
        ("White", Colors.White),
    };

    /// <summary>Opens the editor. Returns true with <see cref="Result"/> and <see cref="ResultWidth"/> set when saved.</summary>
    public static bool Edit(Window owner, BitmapSource src, double currentWidth, out BitmapSource? result, out double width)
    {
        var w = new ImageEditorWindow(src, currentWidth) { Owner = owner };
        bool ok = w.ShowDialog() == true;
        result = w.Result;
        width = w.ResultWidth;
        return ok && result != null;
    }

    /// <summary>Builds the window without showing it (used by the self-test to catch layout/style errors).</summary>
    internal static Window CreateForTest(BitmapSource src) => new ImageEditorWindow(src, 500);

    ImageEditorWindow(BitmapSource src, double currentWidth)
    {
        source = src;
        this.currentWidth = currentWidth;
        Title = "Edit Screenshot";
        var area = SystemParameters.WorkArea;
        Width = Math.Min(1500, area.Width * 0.9);
        Height = Math.Min(1000, area.Height * 0.9);
        MinWidth = 900;
        MinHeight = 500;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;

        layer.Width = src.PixelWidth;
        layer.Height = src.PixelHeight;
        layer.Source = src;
        layer.MouseLeftButtonDown += Layer_Down;
        layer.MouseMove += Layer_Move;
        layer.MouseLeftButtonUp += Layer_Up;
        layer.LostMouseCapture += (_, _) => { if (dragging) FinishDrag(dragStart); };

        canvas = new Grid
        {
            Width = src.PixelWidth, Height = src.PixelHeight,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(28),
            LayoutTransform = zoomTransform,
            Effect = new DropShadowEffect { BlurRadius = 18, ShadowDepth = 2, Opacity = 0.18, Direction = 270 },
        };
        canvas.Children.Add(new Image { Source = src, Stretch = Stretch.Fill, Width = src.PixelWidth, Height = src.PixelHeight });
        canvas.Children.Add(layer);
        RenderOptions.SetBitmapScalingMode(canvas, BitmapScalingMode.HighQuality);

        scroller.Content = canvas;
        scroller.Background = new SolidColorBrush(Color.FromRgb(0xEC, 0xEC, 0xEE));
        scroller.SizeChanged += (_, _) => { if (fit) ApplyZoom(); };
        scroller.PreviewMouseWheel += Scroller_Wheel;

        var root = new DockPanel();
        var top = BuildToolbar();
        DockPanel.SetDock(top, Dock.Top);
        root.Children.Add(top);
        var status = BuildStatusBar();
        DockPanel.SetDock(status, Dock.Bottom);
        root.Children.Add(status);
        root.Children.Add(scroller);
        Content = root;

        PreviewKeyDown += Window_Key;
        Closing += (_, e) =>
        {
            if (DialogResult != true && changed &&
                MessageBox.Show(this, "Discard the changes to this screenshot?", Title,
                    MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
                e.Cancel = true;
        };

        SelectTool(Tool.Rectangle);
        ApplyZoom();
    }

    // ---------- toolbar ----------

    double Unit => Math.Max(2, Math.Round(source.PixelWidth / 480.0));

    double CurrentThickness => Unit * thickness switch { 0 => 1, 2 => 3, _ => 2 };

    Style Res(string key) => (Style)FindResource(key);

    TextBlock Glyph(string glyph, double size = 15) => new() { Text = glyph, Style = Res("Icon"), FontSize = size };

    FrameworkElement Divider() => new Border { Style = Res("Divider") };

    FrameworkElement BuildToolbar()
    {
        var left = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };

        void AddTool(Tool t, object content, string tip)
        {
            var b = new RadioButton { Content = content, GroupName = "tool", Style = Res("FlatRadio"), ToolTip = tip, Padding = new Thickness(8, 6, 8, 6) };
            AutomationName(b, tip);
            b.Checked += (_, _) => SelectTool(t);
            toolButtons[t] = b;
            left.Children.Add(b);
        }

        var redactIcon = new Border { Width = 15, Height = 11, Background = Brushes.Black, CornerRadius = new CornerRadius(2) };
        var stepIcon = new Border
        {
            Width = 18, Height = 18, CornerRadius = new CornerRadius(9), Background = (Brush)FindResource("Ink"),
            Child = new TextBlock { Text = "1", Foreground = Brushes.White, FontSize = 11, FontWeight = FontWeights.Bold,
                                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
        };

        AddTool(Tool.Select, Glyph("\uE8B0"), "Select, move and delete marks (V)");
        AddTool(Tool.Rectangle, Glyph("\uE739"), "Box around something (R)");
        AddTool(Tool.Arrow, Glyph("\uE72A"), "Arrow pointing at something (A)");
        AddTool(Tool.Ellipse, Glyph("\uEA3A"), "Circle (E)");
        AddTool(Tool.Highlight, Glyph("\uE7E6"), "Yellow highlighter over text (H)");
        AddTool(Tool.Text, Glyph("\uE8D2"), "Text label: click where it goes; double-click a label to change it (T)");
        AddTool(Tool.Step, stepIcon, "Numbered steps 1, 2, 3…: click to place the next one (N)");
        left.Children.Add(Divider());
        AddTool(Tool.Redact, redactIcon, "Redact: solid black box, the safe way to hide passwords and hashes (B)");
        AddTool(Tool.Pixelate, Glyph("\uE8B3"), "Pixelate: blur an area that should not be read (P). For passwords, Redact is safer.");
        AddTool(Tool.Crop, Glyph("\uE7A8"), "Crop: drag the area to keep (C)");
        var trim = FlatButton(new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Children = { Glyph("\uE740", 13), new TextBlock { Text = "Trim", Style = Res("IconLabel") } },
        }, "Trim: cut away plain borders (e.g. the empty black part of a terminal) (Ctrl+T)", Trim);
        left.Children.Add(trim);

        left.Children.Add(Divider());
        foreach (var (name, c) in Palette)
        {
            var dot = new Ellipse
            {
                Width = 16, Height = 16, Fill = new SolidColorBrush(c),
                Stroke = c == Colors.White ? Brushes.Gray : null, StrokeThickness = 1,
            };
            var b = new RadioButton { Content = dot, GroupName = "color", Style = Res("FlatRadio"), ToolTip = name, IsChecked = c == color, Padding = new Thickness(5, 6, 5, 6) };
            AutomationName(b, name);
            var col = c;
            b.Checked += (_, _) => color = col;
            left.Children.Add(b);
        }

        left.Children.Add(Divider());
        string[] sizes = { "Thin", "Medium", "Thick" };
        for (int i = 0; i < 3; i++)
        {
            double d = 4 + i * 3;
            var b = new RadioButton
            {
                Content = new Grid { Width = 14, Height = 14, Children = { new Ellipse { Width = d, Height = d, Fill = (Brush)FindResource("Ink") } } },
                GroupName = "size", Style = Res("FlatRadio"), ToolTip = sizes[i] + " lines and text", IsChecked = i == thickness,
                Padding = new Thickness(6, 6, 6, 6),
            };
            AutomationName(b, sizes[i]);
            int idx = i;
            b.Checked += (_, _) => thickness = idx;
            thicknessButtons.Add(b);
            left.Children.Add(b);
        }

        left.Children.Add(Divider());
        left.Children.Add(FlatButton(Glyph("\uE7A7"), "Undo (Ctrl+Z)", Undo));
        left.Children.Add(FlatButton(Glyph("\uE7A6"), "Redo (Ctrl+Y)", Redo));
        left.Children.Add(FlatButton(Glyph("\uE74D"), "Delete the selected mark (Del)", DeleteSelected));

        // right side: size in report, cancel, save
        var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        foreach (var s in new[] { "Keep current size", "Small (40%)", "Medium (60%)", "Large (80%)", "Full page width" })
            sizeBox.Items.Add(s);
        sizeBox.SelectedIndex = 0;
        sizeBox.Focusable = false;
        sizeBox.ToolTip = "How wide the screenshot is in the report";
        sizeBox.Margin = new Thickness(8, 0, 10, 0);
        sizeBox.SelectionChanged += (_, _) => changed = true;
        right.Children.Add(sizeBox);
        right.Children.Add(FlatButton(new TextBlock { Text = "Cancel" }, "Close without saving (Esc)", Close));
        var save = new Button
        {
            Style = Res("PrimaryButton"), Margin = new Thickness(6, 0, 0, 0), ToolTip = "Put the edited screenshot into the report (Ctrl+S / Enter)",
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Children = { Glyph("\uE73E", 13), new TextBlock { Text = "Save", Style = Res("IconLabel") } },
            },
        };
        save.Click += (_, _) => Save();
        right.Children.Add(save);

        var bar = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(right, Dock.Right);
        bar.Children.Add(right);
        bar.Children.Add(left);

        return new Border
        {
            Child = bar, Padding = new Thickness(10, 7, 12, 7),
            BorderThickness = new Thickness(0, 0, 0, 1), BorderBrush = (Brush)FindResource("Hairline"),
        };
    }

    FrameworkElement BuildStatusBar()
    {
        hint.Foreground = (Brush)FindResource("Muted");
        hint.FontSize = 12;
        zoomText.Foreground = (Brush)FindResource("Muted");
        zoomText.FontSize = 12;

        var zoomBar = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        zoomBar.Children.Add(new TextBlock
        {
            Text = $"{source.PixelWidth} × {source.PixelHeight} px", Foreground = (Brush)FindResource("Muted"), FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 14, 0),
        });
        zoomBar.Children.Add(FlatButton(Glyph("\uE738", 11), "Zoom out (Ctrl+−)", () => ZoomBy(1 / 1.25)));
        zoomBar.Children.Add(zoomText);
        zoomBar.Children.Add(FlatButton(Glyph("\uE710", 11), "Zoom in (Ctrl++)", () => ZoomBy(1.25)));
        zoomBar.Children.Add(FlatButton(Glyph("\uE9A6", 12), "Fit to window (Ctrl+0)", () => { fit = true; ApplyZoom(); }));
        zoomBar.Children.Add(FlatButton(new TextBlock { Text = "100%", FontSize = 12 }, "Actual size (Ctrl+1)", () => { fit = false; zoom = 1; ApplyZoom(); }));

        var dock = new DockPanel();
        DockPanel.SetDock(zoomBar, Dock.Right);
        dock.Children.Add(zoomBar);
        dock.Children.Add(hint);
        return new Border
        {
            Child = dock, Padding = new Thickness(14, 3, 10, 3),
            BorderThickness = new Thickness(0, 1, 0, 0), BorderBrush = (Brush)FindResource("Hairline"),
        };
    }

    Button FlatButton(object content, string tip, Action action)
    {
        var b = new Button { Content = content, ToolTip = tip, Style = Res("FlatButton") };
        AutomationName(b, tip);
        b.Click += (_, _) => action();
        return b;
    }

    static void AutomationName(FrameworkElement e, string tip) =>
        System.Windows.Automation.AutomationProperties.SetName(e, tip.Split(':', '(')[0].Trim());

    // ---------- zoom ----------

    void ApplyZoom()
    {
        if (fit)
        {
            double vw = scroller.ViewportWidth > 0 ? scroller.ViewportWidth : scroller.ActualWidth;
            double vh = scroller.ViewportHeight > 0 ? scroller.ViewportHeight : scroller.ActualHeight;
            if (vw <= 0 || vh <= 0) { vw = Width - 40; vh = Height - 140; }
            zoom = Math.Min(1, Math.Min((vw - 60) / source.PixelWidth, (vh - 60) / source.PixelHeight));
            zoom = Math.Max(0.05, zoom);
        }
        zoomTransform.ScaleX = zoomTransform.ScaleY = zoom;
        zoomText.Text = $"{Math.Round(zoom * 100)}%";
    }

    void ZoomBy(double factor)
    {
        fit = false;
        zoom = Math.Clamp(zoom * factor, 0.1, 4);
        ApplyZoom();
    }

    void Scroller_Wheel(object sender, MouseWheelEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.Control) return;
        ZoomBy(e.Delta > 0 ? 1.15 : 1 / 1.15);
        e.Handled = true;
    }

    // ---------- tools ----------

    void SelectTool(Tool t)
    {
        tool = t;
        if (toolButtons.TryGetValue(t, out var b) && b.IsChecked != true) b.IsChecked = true;
        if (t != Tool.Select) { layer.Selected = null; layer.InvalidateVisual(); }
        layer.Cursor = t == Tool.Select ? Cursors.Arrow : Cursors.Cross;
        hint.Text = t switch
        {
            Tool.Select => "Click a mark to select it · drag to move · Del to delete · double-click a text label to change it",
            Tool.Text => "Click where the text should go",
            Tool.Step => "Click to place the next step number",
            Tool.Crop => "Drag the area you want to keep · Shift = square · Trim cuts plain borders automatically",
            Tool.Arrow => "Drag from the tail to the point · hold Shift for straight / 45° arrows",
            Tool.Pixelate => "Drag over the area to blur · for passwords and hashes Redact (B) is safer",
            _ => "Drag on the image to draw · hold Shift for a square / circle",
        } + "   ·   Ctrl+scroll to zoom";
    }

    void Trim()
    {
        var within = layer.Crop ?? new Rect(0, 0, source.PixelWidth, source.PixelHeight);
        var area = Annotation.TrimArea(source, within);
        if (area == null)
        {
            hint.Text = "Nothing to trim: there is no plain border around the image.";
            return;
        }
        PushUndo();
        layer.Crop = area;
        layer.InvalidateVisual();
        hint.Text = $"Trimmed to {Math.Round(area.Value.Width)} × {Math.Round(area.Value.Height)} px · Ctrl+Z to undo";
    }

    // ---------- undo ----------

    Snapshot Take() => new(layer.Items.Select(a => a.Clone()).ToList(), layer.Crop);

    void PushUndo()
    {
        undo.Push(Take());
        redo.Clear();
        changed = true;
    }

    void Restore(Snapshot s)
    {
        layer.Items = s.Items.Select(a => a.Clone()).ToList();
        layer.Crop = s.Crop;
        layer.Selected = null;
        layer.InvalidateVisual();
    }

    void Undo()
    {
        if (undo.Count == 0) return;
        redo.Push(Take());
        Restore(undo.Pop());
    }

    void Redo()
    {
        if (redo.Count == 0) return;
        undo.Push(Take());
        Restore(redo.Pop());
    }

    void DeleteSelected()
    {
        if (layer.Selected == null) return;
        PushUndo();
        layer.Items.Remove(layer.Selected);
        layer.Selected = null;
        layer.InvalidateVisual();
    }

    // ---------- mouse ----------

    Point Clamp(Point p) => new(Math.Clamp(p.X, 0, source.PixelWidth), Math.Clamp(p.Y, 0, source.PixelHeight));

    /// <summary>With Shift held: arrows snap to 0° / 45° / 90°, boxes and circles become squares.</summary>
    Point Constrain(Point start, Point p)
    {
        if ((Keyboard.Modifiers & ModifierKeys.Shift) == 0) return p;
        var v = p - start;
        if (tool == Tool.Arrow)
        {
            double len = v.Length;
            double angle = Math.Round(Math.Atan2(v.Y, v.X) / (Math.PI / 4)) * (Math.PI / 4);
            return Clamp(start + new Vector(Math.Cos(angle) * len, Math.Sin(angle) * len));
        }
        double side = Math.Max(Math.Abs(v.X), Math.Abs(v.Y));
        return Clamp(start + new Vector(Math.Sign(v.X == 0 ? 1 : v.X) * side, Math.Sign(v.Y == 0 ? 1 : v.Y) * side));
    }

    void Layer_Down(object sender, MouseButtonEventArgs e)
    {
        var p = Clamp(e.GetPosition(layer));

        switch (tool)
        {
            case Tool.Select:
                layer.Selected = layer.Items.LastOrDefault(a => a.Hit(p));
                layer.InvalidateVisual();
                if (layer.Selected == null) return;
                if (e.ClickCount == 2 && layer.Selected.Kind == AnnKind.Text)
                {
                    EditText(layer.Selected);
                    e.Handled = true;
                    return;
                }
                break;

            case Tool.Text:
                // clicking an existing label changes it instead of adding a new one
                if (layer.Items.LastOrDefault(a => a.Kind == AnnKind.Text && a.Hit(p)) is { } existing)
                {
                    EditText(existing);
                    return;
                }
                var text = Dialogs.Ask(this, "Text label", "Text to show on the screenshot:");
                if (string.IsNullOrWhiteSpace(text)) return;
                PushUndo();
                layer.Items.Add(new Annotation { Kind = AnnKind.Text, A = p, B = p, Color = color, Thickness = CurrentThickness, Text = text });
                layer.InvalidateVisual();
                return;

            case Tool.Step:
                PushUndo();
                int next = layer.Items.Where(a => a.Kind == AnnKind.Step).Select(a => a.Number).DefaultIfEmpty(0).Max() + 1;
                layer.Items.Add(new Annotation { Kind = AnnKind.Step, A = p, B = p, Color = color, Thickness = CurrentThickness, Number = next });
                layer.InvalidateVisual();
                return;

            case Tool.Crop:
                layer.CropPreview = new Rect(p, p);
                break;

            default:
                layer.Preview = new Annotation
                {
                    Kind = tool switch
                    {
                        Tool.Arrow => AnnKind.Arrow,
                        Tool.Ellipse => AnnKind.Ellipse,
                        Tool.Highlight => AnnKind.Highlight,
                        Tool.Redact => AnnKind.Redact,
                        Tool.Pixelate => AnnKind.Pixelate,
                        _ => AnnKind.Rectangle,
                    },
                    A = p, B = p, Color = color, Thickness = CurrentThickness,
                };
                break;
        }

        dragStart = lastMove = p;
        dragging = true;
        moved = false;
        layer.CaptureMouse();
        e.Handled = true;
    }

    void EditText(Annotation label)
    {
        var text = Dialogs.Ask(this, "Text label", "Text to show on the screenshot:", label.Text);
        if (text == null || text == label.Text) return;
        PushUndo();
        if (string.IsNullOrWhiteSpace(text)) layer.Items.Remove(label); // emptied = removed
        else label.Text = text;
        layer.Selected = null;
        layer.InvalidateVisual();
    }

    void Layer_Move(object sender, MouseEventArgs e)
    {
        var raw = e.GetPosition(layer);
        if (!dragging)
        {
            if (tool == Tool.Select)
                layer.Cursor = layer.Items.Any(a => a.Hit(raw)) ? Cursors.SizeAll : Cursors.Arrow;
            return;
        }

        var p = Clamp(raw);
        if (tool == Tool.Select && layer.Selected != null)
        {
            if (!moved) { PushUndo(); moved = true; }
            // the undo snapshot holds clones, so the selected object is still the live one
            layer.Selected.Move(p - lastMove);
            lastMove = p;
        }
        else if (tool == Tool.Crop)
            layer.CropPreview = new Rect(dragStart, Constrain(dragStart, p));
        else if (layer.Preview != null)
            layer.Preview.B = Constrain(dragStart, p);

        layer.InvalidateVisual();
    }

    void Layer_Up(object sender, MouseButtonEventArgs e)
    {
        if (!dragging) return;
        FinishDrag(Clamp(e.GetPosition(layer)));
        layer.ReleaseMouseCapture();
    }

    void FinishDrag(Point p)
    {
        dragging = false;
        if (tool != Tool.Select) p = Constrain(dragStart, p);
        bool bigEnough = Math.Abs(p.X - dragStart.X) > 4 || Math.Abs(p.Y - dragStart.Y) > 4;

        if (tool == Tool.Crop)
        {
            var r = new Rect(dragStart, p);
            layer.CropPreview = null;
            if (r.Width > 10 && r.Height > 10)
            {
                PushUndo();
                layer.Crop = r;
            }
        }
        else if (layer.Preview != null)
        {
            if (bigEnough)
            {
                PushUndo();
                layer.Preview.B = p;
                layer.Items.Add(layer.Preview);
            }
            layer.Preview = null;
        }
        layer.InvalidateVisual();
    }

    // ---------- keys / save ----------

    void Window_Key(object sender, KeyEventArgs e)
    {
        var mods = Keyboard.Modifiers;
        if (mods == ModifierKeys.Control)
        {
            switch (e.Key)
            {
                case Key.Z: Undo(); break;
                case Key.Y: Redo(); break;
                case Key.S: Save(); break;
                case Key.T: Trim(); break;
                case Key.D0: case Key.NumPad0: fit = true; ApplyZoom(); break;
                case Key.D1: case Key.NumPad1: fit = false; zoom = 1; ApplyZoom(); break;
                case Key.OemPlus: case Key.Add: ZoomBy(1.25); break;
                case Key.OemMinus: case Key.Subtract: ZoomBy(1 / 1.25); break;
                default: return;
            }
            e.Handled = true;
            return;
        }
        if (mods != ModifierKeys.None) return;

        switch (e.Key)
        {
            case Key.V: SelectTool(Tool.Select); break;
            case Key.R: SelectTool(Tool.Rectangle); break;
            case Key.A: SelectTool(Tool.Arrow); break;
            case Key.E: SelectTool(Tool.Ellipse); break;
            case Key.H: SelectTool(Tool.Highlight); break;
            case Key.B: SelectTool(Tool.Redact); break;
            case Key.P: SelectTool(Tool.Pixelate); break;
            case Key.T: SelectTool(Tool.Text); break;
            case Key.N: SelectTool(Tool.Step); break;
            case Key.C: SelectTool(Tool.Crop); break;
            case Key.Delete: DeleteSelected(); break;
            case Key.Enter: Save(); break;
            case Key.Escape:
                if (layer.Selected != null) { layer.Selected = null; layer.InvalidateVisual(); }
                else Close();
                break;
            default: return;
        }
        e.Handled = true;
    }

    void Save()
    {
        var result = Annotation.Render(source, layer.Items, layer.Crop);
        double max = DocHelper.MaxImageWidth;
        ResultWidth = sizeBox.SelectedIndex switch
        {
            1 => max * 0.4,
            2 => max * 0.6,
            3 => max * 0.8,
            4 => max,
            // keep the size it had; after a crop, never blow the smaller image up past its real pixels
            _ => result.PixelWidth == source.PixelWidth
                ? currentWidth
                : Math.Min(currentWidth, DocHelper.DefaultWidth(result)),
        };
        Result = result;
        DialogResult = true;
    }
}
