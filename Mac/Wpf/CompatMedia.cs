using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform;
using ABitmap = Avalonia.Media.Imaging.Bitmap;
using ADrawing = Avalonia.Media.Drawing;

namespace System.Windows.Media
{
    /// <summary>WPF's drawing calls (Push… / Pop) on Avalonia's drawing context.</summary>
    public sealed class DrawingContext(Avalonia.Media.DrawingContext c, bool owns = false) : IDisposable
    {
        readonly Stack<Avalonia.Media.DrawingContext.PushedState> _st = new();
        /// <summary>Live colour adjustment for pictures drawn here.</summary>
        public VideoEditor.ColorEffect Fx;
        public Avalonia.Media.DrawingContext Native => c;

        public void DrawRectangle(Brush b, IPen p, Rect r) { if (r.Width >= 0 && r.Height >= 0) c.DrawRectangle(b, p, r); }
        public void DrawRoundedRectangle(Brush b, IPen p, Rect r, double rx, double ry) { if (r.Width >= 0 && r.Height >= 0) c.DrawRectangle(b, p, r, Math.Min(rx, r.Width / 2), Math.Min(ry, r.Height / 2)); }
        public void DrawEllipse(Brush b, IPen p, Point center, double rx, double ry) => c.DrawEllipse(b, p, center, rx, ry);
        public void DrawLine(IPen p, Point a, Point b) => c.DrawLine(p, a, b);
        public void DrawText(FormattedText t, Point at) => c.DrawText(t, at);
        public void DrawGeometry(Brush b, IPen p, Avalonia.Media.Geometry g) { if (g != null) c.DrawGeometry(b, p, g); }
        public void DrawImage(IImage i, Rect r)
        {
            if (i == null || r.Width <= 0 || r.Height <= 0) return;
            if (Fx is { IsNeutral: false } && i is ABitmap b) Fx.Draw(c, b, new Rect(b.Size), r);
            else c.DrawImage(i, new Rect(i.Size), r);
        }
        public void DrawDrawing(ADrawing d) => d.Draw(c);
        public void PushClip(Avalonia.Media.Geometry g) => _st.Push(g is RectangleGeometry { RadiusX: <= 0, Transform: null } r ? c.PushClip(r.Rect) : c.PushGeometryClip(g));
        public void PushOpacity(double o) => _st.Push(c.PushOpacity(o));
        public void PushTransform(ITransform t) => _st.Push(c.PushTransform(t.Value));
        public void Pop() => _st.Pop().Dispose();
        public void Dispose() { while (_st.Count > 0) Pop(); if (owns) c.Dispose(); }
    }

    /// <summary>A drawing kept in memory to be written into a bitmap.</summary>
    public sealed class DrawingVisual : Control
    {
        DrawingGroup _d;
        public DrawingContext RenderOpen() { _d = new DrawingGroup(); return new DrawingContext(_d.Open(), true); }
        public override void Render(Avalonia.Media.DrawingContext context) { if (_d != null) Paint(context); }
        internal void Paint(Avalonia.Media.DrawingContext context) => _d.Draw(context);
    }

    public class FormattedText : Avalonia.Media.FormattedText
    {
        public FormattedText(string text, Globalization.CultureInfo culture, FlowDirection fd, Typeface tf, double size, Brush b, double dip) : base(text ?? "", culture, fd, tf, size, b) { }
    }

    public sealed class StreamGeometry
    {
        readonly Avalonia.Media.StreamGeometry _g = new();
        public FillRule FillRule = FillRule.EvenOdd;
        public Transform Transform { get => _g.Transform; set => _g.Transform = value; }
        public StreamGeometryContext Open() { var c = _g.Open(); c.SetFillRule(FillRule); return new StreamGeometryContext(c); }
        public void Freeze() { }
        public static implicit operator Avalonia.Media.Geometry(StreamGeometry g) => g._g;
    }

    public sealed class StreamGeometryContext(Avalonia.Media.StreamGeometryContext c) : IDisposable
    {
        bool _open, _closed;
        void End() { if (_open) c.EndFigure(_closed); _open = false; }
        public void BeginFigure(Point p, bool filled, bool closed) { End(); c.BeginFigure(p, filled); _open = true; _closed = closed; }
        public void LineTo(Point p, bool stroked, bool smooth) => c.LineTo(p, stroked);
        public void PolyLineTo(IEnumerable<Point> l, bool stroked, bool smooth) { foreach (var p in l) c.LineTo(p, stroked); }
        public void BezierTo(Point a, Point b, Point e, bool stroked, bool smooth) => c.CubicBezierTo(a, b, e, stroked);
        public void ArcTo(Point p, Size s, double rot, bool large, SweepDirection d, bool stroked, bool smooth) => c.ArcTo(p, s, rot, large, d, stroked);
        public void Dispose() { End(); c.Dispose(); }
    }

    public sealed class EllipseGeometry
    {
        readonly Avalonia.Media.EllipseGeometry _g;
        public EllipseGeometry(Point c, double rx, double ry) => _g = new Avalonia.Media.EllipseGeometry(new Rect(c.X - rx, c.Y - ry, 2 * rx, 2 * ry));
        public static implicit operator Avalonia.Media.Geometry(EllipseGeometry e) => e._g;
    }

    public sealed class GeometryDrawing(Brush b, IPen p, Avalonia.Media.Geometry g)
    {
        readonly Avalonia.Media.GeometryDrawing _d = new() { Brush = b, Pen = p, Geometry = g };
        public static implicit operator ADrawing(GeometryDrawing d) => d._d;
    }

    public enum BrushMappingMode { Absolute, RelativeToBoundingBox }

    // ---- brushes made of a picture: WPF's Viewbox / Viewport are Avalonia's SourceRect / DestinationRect
    public abstract class TileSettings<T>(T b) where T : TileBrush
    {
        protected readonly T B = b;
        Rect? _box, _port;
        BrushMappingMode _bu = BrushMappingMode.RelativeToBoundingBox, _pu = BrushMappingMode.RelativeToBoundingBox;
        void Upd()
        {
            if (_box is { } x) B.SourceRect = new RelativeRect(x, _bu == BrushMappingMode.Absolute ? RelativeUnit.Absolute : RelativeUnit.Relative);
            if (_port is { } y) B.DestinationRect = new RelativeRect(y, _pu == BrushMappingMode.Absolute ? RelativeUnit.Absolute : RelativeUnit.Relative);
        }
        public Rect Viewbox { get => _box ?? new Rect(0, 0, 1, 1); set { _box = value; Upd(); } }
        public Rect Viewport { get => _port ?? new Rect(0, 0, 1, 1); set { _port = value; Upd(); } }
        public BrushMappingMode ViewboxUnits { get => _bu; set { _bu = value; Upd(); } }
        public BrushMappingMode ViewportUnits { get => _pu; set { _pu = value; Upd(); } }
        public Stretch Stretch { get => B.Stretch; set => B.Stretch = value; }
        public TileMode TileMode { get => B.TileMode; set => B.TileMode = value; }
        public AlignmentX AlignmentX { get => B.AlignmentX; set => B.AlignmentX = value; }
        public AlignmentY AlignmentY { get => B.AlignmentY; set => B.AlignmentY = value; }
        public double Opacity { get => B.Opacity; set => B.Opacity = value; }
        public void Freeze() { }
        public IBrush AsBrush() => B;
    }
    public sealed class DrawingBrush(ADrawing d) : TileSettings<Avalonia.Media.DrawingBrush>(new Avalonia.Media.DrawingBrush(d));
    public sealed class VisualBrush(Visual v) : TileSettings<Avalonia.Media.VisualBrush>(new Avalonia.Media.VisualBrush(v));
    public sealed class ImageBrush(ABitmap i) : TileSettings<Avalonia.Media.ImageBrush>(new Avalonia.Media.ImageBrush(i));

    public sealed class LinearGradientBrush
    {
        readonly Avalonia.Media.LinearGradientBrush _b = new();
        public LinearGradientBrush() { StartPoint = new Point(0, 0); EndPoint = new Point(1, 1); }
        public LinearGradientBrush(Color a, Color b, double angle) : this(a, b, new Point(0, 0), new Point(Math.Cos(angle * Math.PI / 180), Math.Sin(angle * Math.PI / 180))) { }
        public LinearGradientBrush(Color a, Color b, Point p0, Point p1) { StartPoint = p0; EndPoint = p1; _b.GradientStops.Add(new GradientStop(a, 0)); _b.GradientStops.Add(new GradientStop(b, 1)); }
        public Point StartPoint { get => _b.StartPoint.Point; set => _b.StartPoint = new RelativePoint(value, RelativeUnit.Relative); }
        public Point EndPoint { get => _b.EndPoint.Point; set => _b.EndPoint = new RelativePoint(value, RelativeUnit.Relative); }
        public GradientStops GradientStops => _b.GradientStops;
        public BrushMappingMode MappingMode
        {
            get => _b.StartPoint.Unit == RelativeUnit.Absolute ? BrushMappingMode.Absolute : BrushMappingMode.RelativeToBoundingBox;
            set { var u = value == BrushMappingMode.Absolute ? RelativeUnit.Absolute : RelativeUnit.Relative; _b.StartPoint = new RelativePoint(StartPoint, u); _b.EndPoint = new RelativePoint(EndPoint, u); }
        }
        public GradientSpreadMethod SpreadMethod { get => _b.SpreadMethod; set => _b.SpreadMethod = value; }
        public double Opacity { get => _b.Opacity; set => _b.Opacity = value; }
        public void Freeze() { }
        public IBrush AsBrush() => _b;
    }

    public class DoubleCollection : Avalonia.Collections.AvaloniaList<double>
    {
        public DoubleCollection() { }
        public DoubleCollection(IEnumerable<double> d) : base(d) { }
    }
    public class PointCollection : List<Point>
    {
        public PointCollection() { }
        public PointCollection(IEnumerable<Point> p) : base(p) { }
    }

    public static class ColorConverter { public static object ConvertFromString(string s) => Color.Parse(s); }

    public enum BitmapScalingMode { HighQuality, LowQuality, NearestNeighbor, Linear }
    public enum TextFormattingMode { Ideal, Display }

    public readonly struct DpiScale(double s) { public double DpiScaleX => s; public double DpiScaleY => s; public double PixelsPerDip => s; }

    public static class VisualTreeHelper
    {
        public static DpiScale GetDpi(Visual v) => new(TopLevel.GetTopLevel(v)?.RenderScaling ?? 1);
        /// <summary>From inside a list or menu that hangs in its own window, upwards to the control it belongs to.</summary>
        public static AvaloniaObject GetParent(AvaloniaObject o) => o is Visual v and not (Avalonia.Controls.Primitives.PopupRoot or Avalonia.Controls.Primitives.OverlayPopupHost) ? Avalonia.VisualTree.VisualExtensions.GetVisualParent(v) : (o as Avalonia.LogicalTree.ILogical)?.LogicalParent as AvaloniaObject;
        static IReadOnlyList<Visual> Kids(AvaloniaObject o) => o is Visual v ? Avalonia.VisualTree.VisualExtensions.GetVisualChildren(v) as IReadOnlyList<Visual> ?? Avalonia.VisualTree.VisualExtensions.GetVisualChildren(v).ToList() : [];
        public static int GetChildrenCount(AvaloniaObject o) => Kids(o).Count;
        public static AvaloniaObject GetChild(AvaloniaObject o, int i) => Kids(o)[i];
        /// <summary>Area an element itself paints (without its children).</summary>
        public static Rect GetContentBounds(Visual v) => VideoEditor.ContentBounds.Of(v);
    }
    public static class LogicalTreeHelper { public static AvaloniaObject GetParent(AvaloniaObject o) => (o as Avalonia.LogicalTree.ILogical)?.LogicalParent as AvaloniaObject; }

    /// <summary>Called for every frame of the screen while something listens (WPF: CompositionTarget.Rendering).</summary>
    public static class CompositionTarget
    {
        static readonly List<EventHandler> L = new();
        static Avalonia.Threading.DispatcherTimer _t;
        static bool _asked;
        static readonly Diagnostics.Stopwatch Sw = Diagnostics.Stopwatch.StartNew();
        static double _last;

        public static event EventHandler Rendering
        {
            add
            {
                L.Add(value);
                // a hidden or minimised window gets no frames: the timer keeps the player going
                if (_t == null) { _t = new(TimeSpan.FromMilliseconds(15), DispatcherPriority.Render, (_, _) => { if (!_asked || Sw.Elapsed.TotalMilliseconds - _last > 45) Fire(); }); }
                _t.Start(); Ask();
            }
            remove { L.Remove(value); if (L.Count == 0) _t?.Stop(); }
        }
        /// <summary>Set by the window: something moves (playing). Otherwise, and without input for a second, a few looks per second are enough: saves the battery.</summary>
        public static Func<bool> Busy = () => true;
        static double _input;
        internal static void Input() => _input = Sw.Elapsed.TotalMilliseconds;

        static void Ask()
        {
            bool fast = Busy() || Sw.Elapsed.TotalMilliseconds - _input < 1000;
            var every = TimeSpan.FromMilliseconds(fast ? 15 : 60);
            if (_t.Interval != every) _t.Interval = every;
            if (!fast || _asked || L.Count == 0 || Window.Main is not { IsVisible: true, WindowState: not WindowState.Minimized } w) return;
            _asked = true;
            w.RequestAnimationFrame(_ => { _asked = false; Fire(); });
        }
        static void Fire()
        {
            _last = Sw.Elapsed.TotalMilliseconds;
            // an error in one handler is reported as usual, but must not stop the clock
            foreach (var h in L.ToArray())
                try { h(null, EventArgs.Empty); } catch (Exception e) { var x = System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(e); Dispatcher.UIThread.Post(() => x.Throw()); }
            Ask();
        }
    }

    public static class MediaExt
    {
        extension(IBrush b) { public void Freeze() { } }
        extension(Avalonia.Media.Pen p) { public void Freeze() { } }
        extension(Avalonia.Media.DashStyle p) { public void Freeze() { } }
        extension(Avalonia.Media.Geometry g) { public void Freeze() { } }
        extension(ADrawing g) { public void Freeze() { } }
        extension(ABitmap g) { public void Freeze() { } }
        extension(RenderOptions) { public static void SetBitmapScalingMode(Visual v, BitmapScalingMode m) => RenderOptions.SetBitmapInterpolationMode(v, m switch { BitmapScalingMode.NearestNeighbor => Avalonia.Media.Imaging.BitmapInterpolationMode.None, BitmapScalingMode.HighQuality => Avalonia.Media.Imaging.BitmapInterpolationMode.HighQuality, _ => Avalonia.Media.Imaging.BitmapInterpolationMode.LowQuality }); }
        extension(TextOptions) { public static void SetTextFormattingMode(Visual v, TextFormattingMode m) { } }
        extension(Matrix)
        {
            /// <summary>WPF order: the new step comes after the ones already in the matrix.</summary>
            public static Matrix Of(double a, double b, double c, double d, double e, double f) => new(a, b, c, d, e, f);
        }
        // a matrix can't change in Avalonia: these replace the variable, every step is added after the earlier ones
        public static void Translate(this ref Matrix m, double x, double y) => m *= Matrix.CreateTranslation(x, y);
        public static void Rotate(this ref Matrix m, double deg) => m *= Matrix.CreateRotation(deg * Math.PI / 180);
        public static void Scale(this ref Matrix m, double x, double y) => m *= Matrix.CreateScale(x, y);
        public static void RotateAt(this ref Matrix m, double deg, double cx, double cy) { m.Translate(-cx, -cy); m.Rotate(deg); m.Translate(cx, cy); }
        public static void Invert(this ref Matrix m) => m = m.TryInvert(out var i) ? i : m;
        public static void Transform(this ref Rect r, Matrix m) => r = r.TransformToAABB(m);
        extension(Avalonia.Media.MatrixTransform t)
        {
            public Point Transform(Point p) => p.Transform(t.Matrix);
            public Rect TransformBounds(Rect r) => r.TransformToAABB(t.Matrix);
        }
        extension(Panel) { public static void SetZIndex(Control c, int z) => c.ZIndex = z; public static int GetZIndex(Control c) => c.ZIndex; }
        static readonly Avalonia.Media.Transform Same = new Avalonia.Media.MatrixTransform(Matrix.Identity);
        extension(Avalonia.Media.Transform) { public static Avalonia.Media.Transform Identity => Same; }
        extension(Avalonia.Media.Transform t) { public void BeginAnimation(AvaloniaProperty p, Animation.DoubleAnimation a) => Animation.Animator.Start(t, p, a); }

        // shapes
        extension(Avalonia.Controls.Shapes.Shape s)
        {
            public PenLineCap StrokeStartLineCap { get => s.StrokeLineCap; set => s.StrokeLineCap = value; }
            public PenLineCap StrokeEndLineCap { get => s.StrokeLineCap; set => s.StrokeLineCap = value; }
            public PenLineJoin StrokeLineJoin { get => s.StrokeJoin; set => s.StrokeJoin = value; }
        }
        extension(Line l)
        {
            public double X1 { get => l.StartPoint.X; set => l.StartPoint = new Point(value, l.StartPoint.Y); }
            public double Y1 { get => l.StartPoint.Y; set => l.StartPoint = new Point(l.StartPoint.X, value); }
            public double X2 { get => l.EndPoint.X; set => l.EndPoint = new Point(value, l.EndPoint.Y); }
            public double Y2 { get => l.EndPoint.Y; set => l.EndPoint = new Point(l.EndPoint.X, value); }
        }

        // bitmaps
        extension(ABitmap b)
        {
            public int PixelWidth => b.PixelSize.Width;
            public int PixelHeight => b.PixelSize.Height;
            public double Width => b.Size.Width;
            public double Height => b.Size.Height;
            public void CopyPixels(byte[] buf, int stride, int offset) => CopyPixels(b, new Int32Rect(0, 0, b.PixelSize.Width, b.PixelSize.Height), buf, stride, offset);
            public void CopyPixels(Int32Rect r, byte[] buf, int stride, int offset)
            {
                var h = GCHandle.Alloc(buf, GCHandleType.Pinned);
                try { b.CopyPixels(new PixelRect(r.X, r.Y, r.Width, r.Height), h.AddrOfPinnedObject() + offset, buf.Length - offset, stride); } finally { h.Free(); }
            }
            public static ABitmap Create(int w, int h, double dx, double dy, Media.PixelFormat f, object pal, byte[] px, int stride)
            {
                var g = GCHandle.Alloc(px, GCHandleType.Pinned);
                try { return new ABitmap(Avalonia.Platform.PixelFormat.Bgra8888, f.Alpha, g.AddrOfPinnedObject(), new PixelSize(w, h), new Avalonia.Vector(dx, dy), stride); } finally { g.Free(); }
            }
        }
    }

    public sealed record PixelFormat(AlphaFormat Alpha);
    public static class PixelFormats
    {
        public static readonly PixelFormat Pbgra32 = new(AlphaFormat.Premul), Bgra32 = new(AlphaFormat.Unpremul), Bgr32 = new(AlphaFormat.Opaque);
    }
}

namespace System.Windows.Media.Imaging
{
    public enum BitmapCacheOption { OnLoad, Default }
    public enum BitmapCreateOptions { None, IgnoreColorProfile }

    /// <summary>Loads a picture the WPF way (BeginInit … EndInit) and becomes a bitmap.</summary>
    public sealed class BitmapImage
    {
        ABitmap _b;
        public BitmapCacheOption CacheOption; public BitmapCreateOptions CreateOptions;
        public IO.Stream StreamSource; public Uri UriSource; public int DecodePixelWidth, DecodePixelHeight;
        public void BeginInit() { }
        public void EndInit()
        {
            using var f = StreamSource ?? IO.File.OpenRead(UriSource.LocalPath);
            _b = VideoEditor.MacImage.Load(f, DecodePixelWidth, DecodePixelHeight);
        }
        public void Freeze() { }
        public int PixelWidth => _b.PixelSize.Width; public int PixelHeight => _b.PixelSize.Height;
        public static implicit operator ABitmap(BitmapImage i) => i?._b;
    }

    /// <summary>The player's picture: written frame by frame; elements showing it are told to redraw.</summary>
    public sealed class WriteableBitmap : Avalonia.Media.Imaging.WriteableBitmap
    {
        public event Action Written;
        public int Version { get; private set; }
        public WriteableBitmap(int w, int h, double dx, double dy, Media.PixelFormat f, object pal) : base(new PixelSize(w, h), new Avalonia.Vector(dx, dy), Avalonia.Platform.PixelFormat.Bgra8888, f.Alpha) { _bytes = 4L * w * h; GC.AddMemoryPressure(_bytes); Clear(); }
        // the pixels are outside .NET's memory: without this it wouldn't know when to clean up
        readonly long _bytes;
        ~WriteableBitmap() => GC.RemoveMemoryPressure(_bytes);
        unsafe void Clear() { using var l = Lock(); new Span<uint>((void*)l.Address, l.RowBytes / 4 * l.Size.Height).Fill(0xFF000000); }
        public unsafe void WritePixels(Int32Rect r, byte[] buf, int stride, int offset)
        {
            using (var l = Lock())
                for (int y = 0; y < r.Height; y++)
                {
                    var row = new Span<uint>((void*)(l.Address + y * l.RowBytes), r.Width);
                    MemoryMarshal.Cast<byte, uint>(buf.AsSpan(offset + y * stride, r.Width * 4)).CopyTo(row);
                }
            Version++;
            Written?.Invoke();
        }
    }

    public sealed class RenderTargetBitmap
    {
        readonly Avalonia.Media.Imaging.RenderTargetBitmap _b;
        public RenderTargetBitmap(int w, int h, double dx, double dy, Media.PixelFormat f) { _b = new(new PixelSize(w, h), new Avalonia.Vector(dx, dy)); _bytes = 4L * w * h; GC.AddMemoryPressure(_bytes); }
        readonly long _bytes;
        ~RenderTargetBitmap() => GC.RemoveMemoryPressure(_bytes);
        bool _used;
        public void Render(Visual v)
        {
            if (v is not DrawingVisual dv)
            {
                if (!_used) { _used = true; _b.Render(v); return; }
                // Avalonia empties the bitmap first: draw on a second one and add that
                using var t = new Avalonia.Media.Imaging.RenderTargetBitmap(_b.PixelSize, _b.Dpi);
                t.Render(v);
                using var add = _b.CreateDrawingContext(false);
                add.DrawImage(t, new Rect(_b.Size));
                return;
            }
            using var c = _b.CreateDrawingContext(!_used);
            _used = true;
            dv.Paint(c);
        }
        public void Freeze() { }
        public void CopyPixels(byte[] buf, int stride, int offset) => ((ABitmap)_b).CopyPixels(buf, stride, offset);
        public static implicit operator ABitmap(RenderTargetBitmap r) => r?._b;
    }

    public static class BitmapFrame { public static ABitmap Create(ABitmap b) => b; }
    public sealed class PngBitmapEncoder
    {
        public readonly List<ABitmap> Frames = new();
        public void Save(IO.Stream s) => Frames[0].Save(s, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
    }
}

namespace System.Windows.Media.Effects
{
    public enum KernelType { Gaussian }
    public enum RenderingBias { Performance, Quality }
    public static class EffectExt
    {
        extension(Avalonia.Media.BlurEffect b)
        {
            public KernelType KernelType { get => KernelType.Gaussian; set { } }
            public RenderingBias RenderingBias { get => RenderingBias.Quality; set { } }
        }
    }
}

namespace System.Windows.Media.Animation
{
    public enum EasingMode { EaseIn, EaseOut, EaseInOut }
    public sealed class CubicEase { public EasingMode EasingMode; }
    public sealed class DoubleAnimation
    {
        public double? From; public double To; public TimeSpan Duration; public CubicEase EasingFunction;
        public event EventHandler Completed;
        public DoubleAnimation(double to, TimeSpan d) { To = to; Duration = d; }
        public DoubleAnimation(double from, double to, TimeSpan d) : this(to, d) => From = from;
        internal void Done() => Completed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Runs a short value animation (toasts).</summary>
    static class Animator
    {
        static readonly Dictionary<(AvaloniaObject, AvaloniaProperty), Avalonia.Threading.DispatcherTimer> Running = new();
        public static void Start(AvaloniaObject o, AvaloniaProperty p, DoubleAnimation a)
        {
            if (Running.Remove((o, p), out var old)) old.Stop();
            if (a == null) return;
            double from = a.From ?? (double)o.GetValue(p);
            var sw = Diagnostics.Stopwatch.StartNew();
            o.SetValue(p, from);
            var t = new Avalonia.Threading.DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(15) };
            t.Tick += (_, _) =>
            {
                double k = Math.Min(1, sw.Elapsed.TotalMilliseconds / Math.Max(1, a.Duration.TotalMilliseconds));
                double e = a.EasingFunction?.EasingMode switch { null => k, EasingMode.EaseIn => k * k * k, _ => 1 - Math.Pow(1 - k, 3) };
                o.SetValue(p, from + (a.To - from) * e);
                if (k >= 1) { t.Stop(); Running.Remove((o, p)); a.Done(); }
            };
            Running[(o, p)] = t;
            t.Start();
        }
    }
}
