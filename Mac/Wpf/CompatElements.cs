using System.ComponentModel;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.VisualTree;
using AInput = Avalonia.Input;

namespace System.Windows
{
    public enum Visibility : byte { Visible, Hidden, Collapsed }
    public enum WindowStyle { None, SingleBorderWindow }
    public enum ResizeMode { NoResize, CanResize }
    public enum MessageBoxButton { OK }
    public enum MessageBoxImage { Warning }
    public enum MessageBoxResult { OK }

    /// <summary>Whole-pixel rectangle.</summary>
    public struct Int32Rect(int x, int y, int w, int h)
    {
        public int X = x, Y = y, Width = w, Height = h;
        public static Int32Rect Empty => default;
        public readonly bool IsEmpty => X == 0 && Y == 0 && Width == 0 && Height == 0;
    }

    public static class FontWeights
    {
        public static FontWeight Light => FontWeight.Light;
        public static FontWeight Normal => FontWeight.Normal;
        public static FontWeight Medium => FontWeight.Medium;
        public static FontWeight SemiBold => FontWeight.SemiBold;
        public static FontWeight Bold => FontWeight.Bold;
        public static FontWeight Black => FontWeight.Black;
    }
    public static class FontStyles
    {
        public static FontStyle Normal => FontStyle.Normal;
        public static FontStyle Italic => FontStyle.Italic;
    }
    public static class FontStretches { public static FontStretch Normal => FontStretch.Normal; }

    public static class SystemParameters
    {
        /// <summary>A screen area in the units of windows. macOS already gives it in points, also on Retina; the development preview gets pixels.</summary>
        public static Rect Units(PixelRect r, double scaling, bool mac) { double k = mac ? 1 : scaling; return new Rect(r.X / k, r.Y / k, r.Width / k, r.Height / k); }
        static Rect Area(bool work)
        {
            try
            {
                var top = Window.Main ?? throw new InvalidOperationException();
                var s = top.Screens.ScreenFromWindow(top) ?? top.Screens.Primary;
                return Units(work ? s.WorkingArea : s.Bounds, s.Scaling, OperatingSystem.IsMacOS());
            }
            catch { return new Rect(0, 0, 1920, 1040); }
        }
        public static Rect WorkArea => Area(true);
        static Rect All
        {
            get
            {
                try { var u = default(Rect); foreach (var s in Window.Main.Screens.All) { var b = Units(s.Bounds, s.Scaling, OperatingSystem.IsMacOS()); u = u.Width == 0 ? b : u.Union(b); } return u; }
                catch { return Area(false); }
            }
        }
        public static double VirtualScreenLeft => All.X;
        public static double VirtualScreenTop => All.Y;
        public static double VirtualScreenWidth => All.Width;
        public static double VirtualScreenHeight => All.Height;
        public static double MinimumHorizontalDragDistance => 4;
        /// <summary>False when "Reduce motion" is on in System Settings.</summary>
        public static bool ClientAreaAnimation => !VideoEditor.MacNative.ReduceMotion;
    }

    /// <summary>Error text outside the editor's own dialogs.</summary>
    public static class MessageBox
    {
        public static void Show(string text, string title, MessageBoxButton b = MessageBoxButton.OK, MessageBoxImage i = MessageBoxImage.Warning) => VideoEditor.App.Alert(title, text);
    }

    /// <summary>The window class of the shared code: the WPF members it uses on an Avalonia window.</summary>
    public class Window : Avalonia.Controls.Window
    {
        public static Window Main;
        protected override Type StyleKeyOverride => typeof(Avalonia.Controls.Window);
        public event EventHandler StateChanged;
        public new event EventHandler<CancelEventArgs> Closing;
        public Window() { Main ??= this; PositionChanged += (_, _) => NoteBounds(); base.Closing += (s, e) => Closing?.Invoke(s, e); }

        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs c)
        {
            base.OnPropertyChanged(c);
            if (c.Property == WindowStateProperty) StateChanged?.Invoke(this, EventArgs.Empty);
            else if (c.Property == WidthProperty || c.Property == HeightProperty) Dispatcher.UIThread.Post(NoteBounds);
        }

        public double ActualWidth => Bounds.Width;
        public double ActualHeight => Bounds.Height;
        public Ev<Input.KeyEventHandler> PreviewKeyDown { get => Ext.get_PreviewKeyDown(this); set { } }
        public Ev<Input.KeyEventHandler> PreviewKeyUp { get => new(h => AddHandler(KeyUpEvent, (s, e) => h(s, e), RoutingStrategies.Tunnel)); set { } }
        public Ev<Input.DragEventHandler> PreviewDragOver { get => Ext.get_PreviewDragOver(this); set { } }
        public Ev<Input.DragEventHandler> PreviewDrop { get => Ext.get_PreviewDrop(this); set { } }

        public object FindResource(object key) => Ext.Find(this, key) ?? throw new KeyNotFoundException("Resource not found: " + key);
        public object TryFindResource(object key) => Ext.Find(this, key);
        public double Left { get => Position.X / DesktopScaling; set { if (!double.IsNaN(value)) Position = new PixelPoint((int)(value * DesktopScaling), Position.Y); } }
        public double Top { get => Position.Y / DesktopScaling; set { if (!double.IsNaN(value)) Position = new PixelPoint(Position.X, (int)(value * DesktopScaling)); } }
        Rect _normal;
        /// <summary>Place and size before it was made larger.</summary>
        public Rect RestoreBounds => _normal.Width > 0 ? _normal : new(Left, Top, Width, Height);
        void NoteBounds() { if (WindowState == WindowState.Normal && IsVisible) _normal = new Rect(Left, Top, Width, Height); }

        /// <summary>For borderless windows: SizeToContent isn't reliable there.</summary>
        protected void FitToContent()
        {
            if (Content is not Control c) return;
            c.Measure(Size.Infinity);
            SizeToContent = SizeToContent.Manual; Width = c.DesiredSize.Width; Height = c.DesiredSize.Height;
        }

        // notification cards
        public event EventHandler SourceInitialized;
        protected override void OnOpened(EventArgs e) { base.OnOpened(e); SourceInitialized?.Invoke(this, e); }
        public WindowStyle WindowStyle { get => WindowDecorations == WindowDecorations.None ? WindowStyle.None : WindowStyle.SingleBorderWindow; set => WindowDecorations = value == WindowStyle.None ? WindowDecorations.None : WindowDecorations.Full; }
        public bool AllowsTransparency { get => false; set { if (value) TransparencyLevelHint = [WindowTransparencyLevel.Transparent]; } }
        public ResizeMode ResizeMode { get => CanResize ? ResizeMode.CanResize : ResizeMode.NoResize; set => CanResize = value == ResizeMode.CanResize; }
        public Ev<Input.MouseEventHandler> MouseEnter { get => Ext.get_MouseEnter(this); set { } }
        public Ev<Input.MouseEventHandler> MouseLeave { get => Ext.get_MouseLeave(this); set { } }
        public void BeginAnimation(AvaloniaProperty p, Media.Animation.DoubleAnimation a) => Media.Animation.Animator.Start(this, p, a);
    }

    /// <summary>Base of the elements that draw themselves (timeline, subtitle, small slider…): WPF's overridable members.</summary>
    public class DrawnElement : Control
    {
        public DrawnElement()
        {
            AddHandler(PointerPressedEvent, (_, e) =>
            {
                var a = new Input.MouseButtonEventArgs(e, this);
                OnMouseDown(a);
                if (!e.Handled && a.ChangedButton == Input.MouseButton.Left) OnMouseLeftButtonDown(a);
            });
            AddHandler(PointerReleasedEvent, (_, e) =>
            {
                var a = new Input.MouseButtonEventArgs(e, this);
                OnMouseUp(a);
                if (e.Handled) return;
                if (a.ChangedButton == Input.MouseButton.Left) OnMouseLeftButtonUp(a);
                else if (a.ChangedButton == Input.MouseButton.Right) OnMouseRightButtonUp(a);
            });
            AddHandler(PointerMovedEvent, (_, e) => OnMouseMove(new Input.MouseEventArgs(e, this)));
            AddHandler(PointerWheelChangedEvent, (_, e) => OnMouseWheel(new Input.MouseWheelEventArgs(e, this)));
            PointerExited += (_, e) => OnMouseLeave(new Input.MouseEventArgs(e, this));
            this.LostMouseCapture += (_, e) => OnLostMouseCapture(e);
        }
        // members the drawing elements use without "this."
        public double ActualWidth => Bounds.Width;
        public double ActualHeight => Bounds.Height;
        public object ToolTip { get => Ext.TipOf(this); set => Ext.SetTip(this, value); }
        public object FocusVisualStyle { get => null; set { } }
        public bool SnapsToDevicePixels { get; set; }
        public object TryFindResource(object key) => Ext.Find(this, key);
        public bool IsMouseCaptured => Input.Mouse.Captured == this;
        public bool CaptureMouse() => Input.Mouse.Capture(this);
        public void ReleaseMouseCapture() { if (IsMouseCaptured) Input.Mouse.Capture(null); }

        protected virtual void OnMouseDown(Input.MouseButtonEventArgs e) { }
        protected virtual void OnMouseUp(Input.MouseButtonEventArgs e) { }
        protected virtual void OnMouseLeftButtonDown(Input.MouseButtonEventArgs e) { }
        protected virtual void OnMouseLeftButtonUp(Input.MouseButtonEventArgs e) { }
        protected virtual void OnMouseRightButtonUp(Input.MouseButtonEventArgs e) { }
        protected virtual void OnMouseMove(Input.MouseEventArgs e) { }
        protected virtual void OnMouseWheel(Input.MouseWheelEventArgs e) { }
        protected virtual void OnMouseLeave(Input.MouseEventArgs e) { }
        protected virtual void OnLostMouseCapture(Input.MouseEventArgs e) { }
        protected virtual void OnRender(Media.DrawingContext dc) { }
        public sealed override void Render(Avalonia.Media.DrawingContext context)
        {
            // the whole area takes the mouse, like the background these elements paint on Windows
            using var dc = new Media.DrawingContext(context) { Fx = VideoEditor.ColorEffect.For(this) };
            OnRender(dc);
        }
    }
}

namespace System.Windows.Compat
{
    /// <summary>"element.SomeEvent += handler" for events Avalonia names or shapes differently.</summary>
    public sealed class Ev<T>(Action<T> add, Action<T> remove = null) where T : Delegate
    {
        public static Ev<T> operator +(Ev<T> e, T h) { e.Add(h); return null; }
        public static Ev<T> operator -(Ev<T> e, T h) { e.Remove(h); return null; }
        void Add(T h) => add(h);
        void Remove(T h) => remove?.Invoke(h);
    }

    public delegate void SimpleHandler(object sender, RoutedEventArgs e);
    public delegate void AnyHandler(object sender, EventArgs e);
    public delegate void VisibleChangedHandler(object sender, AvaloniaPropertyChangedEventArgs e);

    /// <summary>Size.Empty (its own class: one class can hold only one "Empty").</summary>
    public static class SizeExt { extension(Size) { public static Size Empty => new(double.NegativeInfinity, double.NegativeInfinity); } }

    /// <summary>WPF members on the Avalonia types (properties, events, methods).</summary>
    public static class Ext
    {
        // ---------------------------------------------------------------- state kept next to an element
        sealed class Bag
        {
            public Visibility Vis;
            public double Opacity = 1; public bool Hit = true;
            public readonly Dictionary<(object ev, Delegate h), Delegate> Handlers = new();
            public List<MouseEventHandler> Lost;   // kept with the element: a static list would keep the element in memory
        }
        static readonly ConditionalWeakTable<object, Bag> Bags = new();
        internal static void LostCapture(Control c, MouseEventArgs e) { if (Bags.TryGetValue(c, out var b) && b.Lost is { } l) foreach (var h in l.ToArray()) h(c, e); }
        static Bag Of(object o) => Bags.GetValue(o, _ => new Bag());

        internal static void On<TArgs>(Interactive el, Avalonia.Interactivity.RoutedEvent<TArgs> ev, RoutingStrategies how, object tag, Delegate user, EventHandler<TArgs> h, bool handledToo = false) where TArgs : RoutedEventArgs
        {
            Of(el).Handlers[(tag, user)] = h;
            el.AddHandler(ev, h, how, handledToo);
        }
        internal static void Off<TArgs>(Interactive el, Avalonia.Interactivity.RoutedEvent<TArgs> ev, object tag, Delegate user) where TArgs : RoutedEventArgs
        {
            if (Of(el).Handlers.Remove((tag, user), out var h)) el.RemoveHandler(ev, (EventHandler<TArgs>)h);
        }

        public static object Find(Control c, object key)
        {
            if (c != null && c.TryFindResource(key, out var v) && v != AvaloniaProperty.UnsetValue) return v;
            return Application.Current != null && Application.Current.TryGetResource(key, null, out v) ? v : null;
        }

        /// <summary>Text shown at the right of a menu item (WPF: InputGestureText).</summary>
        public static readonly AttachedProperty<string> GestureTextProperty = AvaloniaProperty.RegisterAttached<MenuItem, string>("GestureText", typeof(Ext));
        public static string GetGestureText(MenuItem m) => m.GetValue(GestureTextProperty);
        public static void SetGestureText(MenuItem m, string v) => m.SetValue(GestureTextProperty, v);

        /// <summary>Scale / rotation that takes part in the layout (WPF: LayoutTransform): the element is put into a LayoutTransformControl in the axaml or here.</summary>
        static void SetLayoutTransform(Control c, Transform t)
        {
            if (c.Parent is LayoutTransformControl l) { l.LayoutTransform = t; return; }
            if (t == null) return;
            if (c.Parent == null) { Pending.Add(c, t); return; }
            throw new NotSupportedException("LayoutTransform needs a LayoutTransformControl around " + c.Name);
        }
        public static readonly ConditionalWeakTable<Control, Transform> Pending = new();
        /// <summary>For elements created in code: the wrapper that carries the LayoutTransform set in the initializer.</summary>
        public static Control Wrapped(Control c)
        {
            if (!Pending.TryGetValue(c, out var t)) return c;
            Pending.Remove(c);
            return new LayoutTransformControl { LayoutTransform = t, Child = c, HorizontalAlignment = c.HorizontalAlignment, VerticalAlignment = c.VerticalAlignment };
        }

        extension(Control c)
        {
            public Visibility Visibility
            {
                get => !c.IsVisible ? Visibility.Collapsed : Of(c).Vis == Visibility.Hidden ? Visibility.Hidden : Visibility.Visible;
                set
                {
                    var b = Of(c);
                    if (b.Vis == Visibility.Hidden && value != Visibility.Hidden) { c.Opacity = b.Opacity; c.IsHitTestVisible = b.Hit; }
                    if (value == Visibility.Hidden && b.Vis != Visibility.Hidden) { b.Opacity = c.Opacity; b.Hit = c.IsHitTestVisible; c.Opacity = 0; c.IsHitTestVisible = false; }
                    b.Vis = value;
                    c.IsVisible = value != Visibility.Collapsed;
                }
            }
            public double ActualWidth => c.Bounds.Width;
            public double ActualHeight => c.Bounds.Height;
            public Size RenderSize => c.Bounds.Size;
            public object ToolTip
            {
                get => TipOf(c);
                set => SetTip(c, value);
            }
            public object FocusVisualStyle { get => null; set { } }
            public bool SnapsToDevicePixels { get => true; set { } }
            public bool AllowDrop { get => AInput.DragDrop.GetAllowDrop(c); set => AInput.DragDrop.SetAllowDrop(c, value); }
            public Style Style { get => c.Theme; set => c.Theme = value; }
            public Transform LayoutTransform { get => (c.Parent as LayoutTransformControl)?.LayoutTransform as Transform; set => SetLayoutTransform(c, value); }

            public bool IsMouseOver => c.IsPointerOver;
            public bool IsMouseCaptured => Mouse.Captured == c;
            public bool IsKeyboardFocused => c.IsFocused;
            public bool IsKeyboardFocusWithin => c.IsKeyboardFocusWithin;
            public bool CaptureMouse() => Mouse.Capture(c);
            public void ReleaseMouseCapture() { if (Mouse.Captured == c) Mouse.Capture(null); }

            public object FindResource(object key) => Find(c, key) ?? throw new KeyNotFoundException("Resource not found: " + key);
            public object TryFindResource(object key) => Find(c, key);
            public Point TranslatePoint(Point p, Visual to) => Avalonia.VisualExtensions.TranslatePoint(c, p, to) ?? p;
            public Point PointFromScreen(Point p) => c.PointToClient(new PixelPoint((int)p.X, (int)p.Y));
            public bool IsAncestorOf(Visual v) => v != null && v != c && c.IsVisualAncestorOf(v);
            /// <summary>Follows another element's property (only what the shared code binds: Height, Image.Source).</summary>
            public void SetBinding(AvaloniaProperty p, Data.Binding b)
            {
                var src = (AvaloniaObject)b.Source;
                var sp = AvaloniaPropertyRegistry.Instance.GetRegistered(src).First(x => x.Name == b.Path);
                c.SetValue(p, src.GetValue(sp));
                src.PropertyChanged += (_, e) => { if (e.Property == sp) c.SetValue(p, src.GetValue(sp)); };
            }
            public void BeginAnimation(AvaloniaProperty p, Media.Animation.DoubleAnimation a) => Media.Animation.Animator.Start(c, p, a);

            // ---- events
            public Ev<MouseButtonEventHandler> MouseLeftButtonDown { get => Press(c, "mld", RoutingStrategies.Bubble, MouseButton.Left); set { } }
            public Ev<MouseButtonEventHandler> PreviewMouseLeftButtonDown { get => Press(c, "pmld", RoutingStrategies.Tunnel, MouseButton.Left); set { } }
            public Ev<MouseButtonEventHandler> PreviewMouseDown { get => Press(c, "pmd", RoutingStrategies.Tunnel, null); set { } }
            public Ev<MouseButtonEventHandler> MouseDown { get => Press(c, "md", RoutingStrategies.Bubble, null); set { } }
            public Ev<MouseButtonEventHandler> MouseRightButtonDown { get => Press(c, "mrd", RoutingStrategies.Bubble, MouseButton.Right); set { } }
            public Ev<MouseButtonEventHandler> MouseLeftButtonUp { get => Release(c, "mlu", RoutingStrategies.Bubble, MouseButton.Left); set { } }
            public Ev<MouseButtonEventHandler> PreviewMouseLeftButtonUp { get => Release(c, "pmlu", RoutingStrategies.Tunnel, MouseButton.Left); set { } }
            public Ev<MouseButtonEventHandler> MouseRightButtonUp { get => Release(c, "mru", RoutingStrategies.Bubble, MouseButton.Right); set { } }
            public Ev<MouseButtonEventHandler> PreviewMouseUp { get => Release(c, "pmu", RoutingStrategies.Tunnel, null); set { } }
            public Ev<MouseButtonEventHandler> MouseUp { get => Release(c, "mu", RoutingStrategies.Bubble, null); set { } }
            public Ev<MouseButtonEventHandler> MouseDoubleClick
            {
                get => new(h => On(c, InputElementEvents.Pressed, RoutingStrategies.Tunnel, "dbl", h, (s, e) => { if (e.ClickCount == 2) h(c, new MouseButtonEventArgs(e, c)); }), h => Off(c, InputElementEvents.Pressed, "dbl", h));
                set { }
            }
            public Ev<MouseEventHandler> MouseMove { get => Move(c, "mm", RoutingStrategies.Bubble); set { } }
            public Ev<MouseEventHandler> PreviewMouseMove { get => Move(c, "pmm", RoutingStrategies.Tunnel); set { } }
            public Ev<MouseEventHandler> MouseEnter
            {
                get => new(h => On(c, InputElementEvents.Entered, RoutingStrategies.Direct, "me", h, (s, e) => h(c, new MouseEventArgs(e, c))), h => Off(c, InputElementEvents.Entered, "me", h));
                set { }
            }
            public Ev<MouseEventHandler> MouseLeave
            {
                get => new(h => On(c, InputElementEvents.Exited, RoutingStrategies.Direct, "ml", h, (s, e) => h(c, new MouseEventArgs(e, c))), h => Off(c, InputElementEvents.Exited, "ml", h));
                set { }
            }
            public Ev<MouseWheelEventHandler> MouseWheel { get => Wheel(c, "mw", RoutingStrategies.Bubble); set { } }
            public Ev<MouseWheelEventHandler> PreviewMouseWheel { get => Wheel(c, "pmw", RoutingStrategies.Tunnel); set { } }
            public Ev<MouseEventHandler> LostMouseCapture { get => new(h => (Of(c).Lost ??= new()).Add(h), h => Of(c).Lost?.Remove(h)); set { } }
            public Ev<KeyEventHandler> PreviewKeyDown
            {
                get => new(h => On(c, AInput.InputElement.KeyDownEvent, RoutingStrategies.Tunnel, "pkd", h, (s, e) => h(c, e)), h => Off(c, AInput.InputElement.KeyDownEvent, "pkd", h));
                set { }
            }
            public Ev<SimpleHandler> LostKeyboardFocus
            {
                get => new(h => On(c, AInput.InputElement.LostFocusEvent, RoutingStrategies.Bubble, "lkf", h, (s, e) => h(c, e)), h => Off(c, AInput.InputElement.LostFocusEvent, "lkf", h));
                set { }
            }
            public Ev<VisibleChangedHandler> IsVisibleChanged { get => new(h => c.PropertyChanged += (s, e) => { if (e.Property == Visual.IsVisibleProperty) h(c, e); }); set { } }
            public Ev<SimpleHandler> RequestBringIntoView
            {
                get => new(h => On(c, Control.RequestBringIntoViewEvent, RoutingStrategies.Bubble, "rbv", h, (s, e) => h(c, e)));
                set { }
            }
            public Ev<DragEventHandler> DragOver { get => Drag(c, AInput.DragDrop.DragOverEvent, "do", RoutingStrategies.Bubble); set { } }
            public Ev<DragEventHandler> Drop { get => Drag(c, AInput.DragDrop.DropEvent, "dr", RoutingStrategies.Bubble); set { } }
            public Ev<DragEventHandler> DragLeave { get => Drag(c, AInput.DragDrop.DragLeaveEvent, "dl", RoutingStrategies.Bubble); set { } }
            // Avalonia has no tunnelling drag events: these come last instead of first, but always
            public Ev<DragEventHandler> PreviewDragOver { get => Drag(c, AInput.DragDrop.DragOverEvent, "pdo", RoutingStrategies.Bubble, true); set { } }
            public Ev<DragEventHandler> PreviewDrop { get => Drag(c, AInput.DragDrop.DropEvent, "pdr", RoutingStrategies.Bubble, true); set { } }
        }

        public static object TipOf(Control c) => Avalonia.Controls.ToolTip.GetTip(c);
        public static void SetTip(Control c, object v) => Avalonia.Controls.ToolTip.SetTip(c, v is "" ? null : v);

        static Ev<MouseButtonEventHandler> Press(Control c, string tag, RoutingStrategies how, MouseButton? only) =>
            new(h => On(c, InputElementEvents.Pressed, how, tag, h, (s, e) => { var a = new MouseButtonEventArgs(e, c); if (only == null || a.ChangedButton == only) h(c, a); }), h => Off(c, InputElementEvents.Pressed, tag, h));
        static Ev<MouseButtonEventHandler> Release(Control c, string tag, RoutingStrategies how, MouseButton? only) =>
            new(h => On(c, InputElementEvents.Released, how, tag, h, (s, e) => { var a = new MouseButtonEventArgs(e, c); if (only == null || a.ChangedButton == only) h(c, a); }), h => Off(c, InputElementEvents.Released, tag, h));
        static Ev<MouseEventHandler> Move(Control c, string tag, RoutingStrategies how) =>
            new(h => On(c, InputElementEvents.Moved, how, tag, h, (s, e) => h(c, new MouseEventArgs(e, c))), h => Off(c, InputElementEvents.Moved, tag, h));
        static Ev<MouseWheelEventHandler> Wheel(Control c, string tag, RoutingStrategies how) =>
            new(h => On(c, InputElementEvents.Wheel, how, tag, h, (s, e) => { var a = new MouseWheelEventArgs(e, c); if (a.Delta != 0) h(c, a); }), h => Off(c, InputElementEvents.Wheel, tag, h));
        static Ev<DragEventHandler> Drag(Control c, Avalonia.Interactivity.RoutedEvent<AInput.DragEventArgs> ev, string tag, RoutingStrategies how, bool handledToo = false) =>
            new(h => On(c, ev, how, tag, h, (s, e) => h(c, new Input.DragEventArgs(e, c)), handledToo), h => Off(c, ev, tag, h));

        static class InputElementEvents
        {
            public static readonly Avalonia.Interactivity.RoutedEvent<AInput.PointerPressedEventArgs> Pressed = AInput.InputElement.PointerPressedEvent;
            public static readonly Avalonia.Interactivity.RoutedEvent<AInput.PointerReleasedEventArgs> Released = AInput.InputElement.PointerReleasedEvent;
            public static readonly Avalonia.Interactivity.RoutedEvent<AInput.PointerEventArgs> Moved = AInput.InputElement.PointerMovedEvent, Entered = AInput.InputElement.PointerEnteredEvent, Exited = AInput.InputElement.PointerExitedEvent;
            public static readonly Avalonia.Interactivity.RoutedEvent<AInput.PointerWheelEventArgs> Wheel = AInput.InputElement.PointerWheelChangedEvent;
        }

        extension(Visual v)
        {
            public Avalonia.Media.MatrixTransform TransformToVisual(Visual to) => new(Avalonia.VisualExtensions.TransformToVisual(v, to) ?? Matrix.Identity);
            public Avalonia.Media.MatrixTransform TransformToAncestor(Visual to) => new(Avalonia.VisualExtensions.TransformToVisual(v, to) ?? Matrix.Identity);
        }

        extension(Avalonia.Controls.Primitives.ToggleButton t)
        {
            public Ev<SimpleHandler> Checked { get => new(h => t.IsCheckedChanged += (s, e) => { if (t.IsChecked == true) h(t, e); }); set { } }
            public Ev<SimpleHandler> Indeterminate { get => new(h => t.IsCheckedChanged += (s, e) => { if (t.IsChecked == null) h(t, e); }); set { } }
            public Ev<SimpleHandler> Unchecked { get => new(h => t.IsCheckedChanged += (s, e) => { if (t.IsChecked == false) h(t, e); }); set { } }
        }

        extension(ScrollViewer s)
        {
            public double VerticalOffset => s.Offset.Y;
            public double HorizontalOffset => s.Offset.X;
            public double ViewportHeight => s.Viewport.Height;
            public double ScrollableHeight => Math.Max(0, s.Extent.Height - s.Viewport.Height);
            public void ScrollToVerticalOffset(double y) => s.Offset = new Vector(s.Offset.X, Math.Clamp(y, 0, Math.Max(0, s.Extent.Height - s.Viewport.Height)));
            public void ScrollToTop() => s.Offset = new Vector(s.Offset.X, 0);
            public object PanningMode { get => null; set { } }
        }
        extension(Avalonia.Controls.ScrollChangedEventArgs e)
        {
            public double VerticalOffset => ((ScrollViewer)e.Source).Offset.Y;
            public double ViewportHeight => ((ScrollViewer)e.Source).Viewport.Height;
            public double VerticalChange => e.OffsetDelta.Y;
            public double ExtentHeightChange => e.ExtentDelta.Y;
            public double ViewportHeightChange => e.ViewportDelta.Y;
        }

        extension(MenuItem m)
        {
            public string InputGestureText { get => GetGestureText(m); set => SetGestureText(m, value?.Contains("Ctrl") == true ? VideoEditor.KeyMap.Pretty(value) : value); }
            public bool IsCheckable { get => m.ToggleType != MenuItemToggleType.None; set => m.ToggleType = value ? MenuItemToggleType.CheckBox : MenuItemToggleType.None; }
        }

        // ---------------------------------------------------------------- numbers and places
        extension(Point p)
        {
            public double Length => Math.Sqrt(p.X * p.X + p.Y * p.Y);
            public double LengthSquared => p.X * p.X + p.Y * p.Y;
        }
        extension(Size s) { public bool IsEmpty => s.Width < 0; }
        extension(Rect)
        {
            /// <summary>"Nothing": negative size, like in WPF.</summary>
            public static Rect Empty => new(double.PositiveInfinity, double.PositiveInfinity, double.NegativeInfinity, double.NegativeInfinity);
            public static Rect Intersect(Rect a, Rect b)
            {
                if (a.IsEmpty || b.IsEmpty) return Rect.Empty;
                double x0 = Math.Max(a.X, b.X), y0 = Math.Max(a.Y, b.Y), x1 = Math.Min(a.Right, b.Right), y1 = Math.Min(a.Bottom, b.Bottom);
                return x1 < x0 || y1 < y0 ? Rect.Empty : new Rect(x0, y0, x1 - x0, y1 - y0);
            }
            public static Rect Union(Rect a, Rect b) => Join(a, b);
        }
        static Rect Join(Rect a, Rect b)
        {
            if (a.Width < 0) return b;
            if (b.Width < 0) return a;
            double x0 = Math.Min(a.X, b.X), y0 = Math.Min(a.Y, b.Y), x1 = Math.Max(a.Right, b.Right), y1 = Math.Max(a.Bottom, b.Bottom);
            return new Rect(x0, y0, x1 - x0, y1 - y0);
        }
        extension(Rect r)
        {
            public bool IsEmpty => r.Width < 0 || r.Height < 0;
            public bool IntersectsWith(Rect o) => !r.IsEmpty && !o.IsEmpty && o.Left <= r.Right && o.Right >= r.Left && o.Top <= r.Bottom && o.Bottom >= r.Top;
        }
        /// <summary>Rect is a value that can't change in Avalonia: these replace the variable.</summary>
        public static void Inflate(this ref Rect r, double x, double y)
        {
            if (r.Width < 0) return;
            double w = r.Width + 2 * x, h = r.Height + 2 * y;
            r = w < 0 || h < 0 ? Rect.Empty : new Rect(r.X - x, r.Y - y, w, h);
        }
        public static void Union(this ref Rect r, Rect o) => r = Join(r, o);
        public static void Union(this ref Rect r, Point p) => r = Join(r, new Rect(p.X, p.Y, 0, 0));
        public static void Offset(this ref Rect r, double x, double y) => r = new Rect(r.X + x, r.Y + y, r.Width, r.Height);

        // ---------------------------------------------------------------- dispatcher
        extension(Dispatcher d)
        {
            public void BeginInvoke(Action a) => d.Post(a, DispatcherPriority.Default);
            public void BeginInvoke(Action a, DispatcherPriority p) => d.Post(a, p);
            public void BeginInvoke(DispatcherPriority p, Action a) => d.Post(a, p);
        }
        extension(Application a)
        {
            public Dispatcher Dispatcher => Dispatcher.UIThread;
            public object FindResource(object key) => a.TryGetResource(key, null, out var v) ? v : throw new KeyNotFoundException("Resource not found: " + key);
            public object TryFindResource(object key) => a.TryGetResource(key, null, out var v) ? v : null;
        }
        extension(KeyEventArgs e) { public Key SystemKey => e.Key; }
        extension(PlacementMode) { public static PlacementMode MousePoint => PlacementMode.Pointer; }
        extension(Slider s) { public bool IsMoveToPointEnabled { get => true; set { } } }
        extension(ListBox l) { public Style ItemContainerStyle { get => l.ItemContainerTheme; set => l.ItemContainerTheme = value; } }
        extension(ScrollViewer) { public static void SetCanContentScroll(Control c, bool v) { } }
    }
}

namespace System.Windows.Data
{
    public sealed class Binding(string path) { public string Path => path; public object Source { get; set; } }
}

namespace System.Windows.Threading { sealed class Here; }
namespace System.Windows.Interop { sealed class Here; }
namespace System.Windows.Markup { sealed class Here; }

namespace System.Windows.Media.Media3D { public abstract class Visual3D : AvaloniaObject; }

namespace System.Windows.Documents
{
    public sealed class Run : Avalonia.Controls.Documents.Run { public Run() { } public Run(string t) : base(t) { } }
    public sealed class LineBreak : Avalonia.Controls.Documents.LineBreak;
}

namespace System.Windows.Controls
{
    /// <summary>Lists make their rows on demand by themselves in Avalonia.</summary>
    public static class VirtualizingPanel
    {
        public static void SetIsVirtualizing(Control c, bool v) { }
        public static void SetVirtualizationMode(Control c, VirtualizationMode m) { }
    }
    public enum VirtualizationMode { Recycling }

    public static class ToolTipService
    {
        public static void SetShowOnDisabled(Control c, bool v) => Avalonia.Controls.ToolTip.SetShowOnDisabled(c, v);
        public static void SetShowDuration(Control c, int ms) { }
        public static void SetInitialShowDelay(Control c, int ms) => Avalonia.Controls.ToolTip.SetShowDelay(c, ms);
    }

    /// <summary>A context menu that opens with IsOpen = true.</summary>
    public class ContextMenu : Avalonia.Controls.ContextMenu
    {
        protected override Type StyleKeyOverride => typeof(Avalonia.Controls.ContextMenu);
        public static ContextMenu LastOpened;
        public new bool IsOpen
        {
            get => base.IsOpen;
            set
            {
                if (!value) { Close(); return; }
                LastOpened = this;
                if (Placement == PlacementMode.Pointer) Open(Mouse.LastOver as Control ?? PlacementTarget ?? Window.Main);
                else Open(PlacementTarget ?? Window.Main);
            }
        }
        public new PlacementMode Placement { get => base.Placement; set => base.Placement = value; }
    }

    /// <summary>TextChanged comes at once and only for a real change (Avalonia: later, also for the text a new box starts with).</summary>
    public class TextBox : Avalonia.Controls.TextBox
    {
        protected override Type StyleKeyOverride => typeof(Avalonia.Controls.TextBox);
        public new event EventHandler<TextChangedEventArgs> TextChanged;
        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs c)
        {
            base.OnPropertyChanged(c);
            if (c.Property == TextProperty && (c.OldValue as string ?? "") != (c.NewValue as string ?? "")) TextChanged?.Invoke(this, new TextChangedEventArgs(TextChangedEvent, this));
        }
    }

    /// <summary>Picture that is redrawn when the player writes a new frame into its bitmap, with the live colour adjustment.</summary>
    public class Image : Control
    {
        public static readonly StyledProperty<Avalonia.Media.IImage> SourceProperty = AvaloniaProperty.Register<Image, Avalonia.Media.IImage>(nameof(Source));
        public static readonly StyledProperty<Stretch> StretchProperty = AvaloniaProperty.Register<Image, Stretch>(nameof(Stretch), Stretch.Uniform);
        static Image() { AffectsRender<Image>(SourceProperty, StretchProperty); AffectsMeasure<Image>(SourceProperty, StretchProperty); AffectsArrange<Image>(SourceProperty, StretchProperty); }
        public Avalonia.Media.IImage Source { get => GetValue(SourceProperty); set => SetValue(SourceProperty, value); }
        public Stretch Stretch { get => GetValue(StretchProperty); set => SetValue(StretchProperty, value); }

        Media.Imaging.WriteableBitmap _wb;
        protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs c)
        {
            base.OnPropertyChanged(c);
            if (c.Property != SourceProperty) return;
            if (_wb != null) _wb.Written -= InvalidateVisual;
            _wb = Source as Media.Imaging.WriteableBitmap;
            if (_wb != null) _wb.Written += InvalidateVisual;
        }
        protected override Size MeasureOverride(Size a) => Source == null ? default : Stretch.CalculateSize(a, Source.Size);
        protected override Size ArrangeOverride(Size f) => Source == null ? default : Stretch.CalculateSize(f, Source.Size);
        public override void Render(Avalonia.Media.DrawingContext context)
        {
            if (Source == null || Bounds.Width <= 0 || Bounds.Height <= 0) return;
            var view = new Rect(Bounds.Size); var src = Source.Size;
            var scale = Stretch.CalculateScaling(Bounds.Size, src);
            var dest = view.CenterRect(new Rect(src * scale)).Intersect(view);
            var from = new Rect(src).CenterRect(new Rect(dest.Size / scale));
            var fx = VideoEditor.ColorEffect.For(this);
            if (fx is { IsNeutral: false } && Source is Avalonia.Media.Imaging.Bitmap b) fx.Draw(context, b, from, dest);
            else context.DrawImage(Source, from, dest);
        }
    }
}

namespace System.Windows.Controls.Primitives
{
    public class UniformGrid : Avalonia.Controls.Primitives.UniformGrid;
    public enum PopupAnimation { None, Fade }
    public class Popup : Avalonia.Controls.Primitives.Popup
    {
        public bool StaysOpen { get => !IsLightDismissEnabled; set => IsLightDismissEnabled = !value; }
        public bool AllowsTransparency { get; set; }
        public PopupAnimation PopupAnimation { get; set; }
        bool _lent;
        /// <summary>A popup made in code belongs to its target while it is open: that is where it finds the app's styles.</summary>
        public new bool IsOpen
        {
            get => base.IsOpen;
            set
            {
                if (value && Parent == null && PlacementTarget is { } t) { ((ISetLogicalParent)this).SetParent(t); _lent = true; }
                base.IsOpen = value;
            }
        }
        public Popup() => Closed += (_, _) => { if (_lent) { _lent = false; ((ISetLogicalParent)this).SetParent(null); } };
    }
}

namespace System.Windows.Shapes { public class Path : Avalonia.Controls.Shapes.Path; }
