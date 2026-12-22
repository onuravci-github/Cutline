using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Window = System.Windows.Window;
using AInput = Avalonia.Input;

namespace System.Windows.Input
{
    public enum MouseButton { Left, Middle, Right, XButton1, XButton2, None }
    public enum MouseButtonState { Released, Pressed }

    [Flags] public enum ModifierKeys { None = 0, Alt = 1, Control = 2, Shift = 4, Windows = 8 }
    [Flags] public enum DragDropKeyStates { None = 0, ShiftKey = 4, ControlKey = 8, AltKey = 32 }

    public delegate void MouseEventHandler(object sender, MouseEventArgs e);
    public delegate void MouseButtonEventHandler(object sender, MouseButtonEventArgs e);
    public delegate void MouseWheelEventHandler(object sender, MouseWheelEventArgs e);
    public delegate void DragEventHandler(object sender, DragEventArgs e);
    public delegate void KeyEventHandler(object sender, KeyEventArgs e);

    public class MouseEventArgs : EventArgs
    {
        readonly AInput.PointerEventArgs _e;
        readonly Visual _on;
        public MouseEventArgs(AInput.PointerEventArgs e, Visual on) { _e = e; _on = on; if (e != null) Mouse.Note(e); }
        AInput.PointerPointProperties P => _e?.GetCurrentPoint(null).Properties ?? default;
        public Point GetPosition(Visual relativeTo) => _e?.GetPosition(relativeTo) ?? Mouse.GetPosition(relativeTo);
        public object OriginalSource => _e?.Source;
        public object Source => _e?.Source;
        public bool Handled { get => _e?.Handled ?? false; set { if (_e != null) _e.Handled = value; } }
        public MouseButtonState LeftButton => P.IsLeftButtonPressed ? MouseButtonState.Pressed : MouseButtonState.Released;
        public MouseButtonState RightButton => P.IsRightButtonPressed ? MouseButtonState.Pressed : MouseButtonState.Released;
        public MouseButtonState MiddleButton => P.IsMiddleButtonPressed ? MouseButtonState.Pressed : MouseButtonState.Released;
    }

    public class MouseButtonEventArgs : MouseEventArgs
    {
        public MouseButton ChangedButton { get; }
        public int ClickCount { get; } = 1;
        public MouseButtonEventArgs(AInput.PointerPressedEventArgs e, Visual on) : base(e, on)
        {
            ClickCount = e.ClickCount;
            // Ctrl+click is the Mac's right click for one-button mice and trackpads
            ChangedButton = Of(e.GetCurrentPoint(null).Properties.PointerUpdateKind);
            if (ChangedButton == MouseButton.Left && Mouse.CtrlClickIsRight(e.KeyModifiers)) ChangedButton = MouseButton.Right;
            Mouse.PressedAs = ChangedButton;
        }
        public MouseButtonEventArgs(AInput.PointerReleasedEventArgs e, Visual on) : base(e, on)
        {
            ChangedButton = e.InitialPressMouseButton switch { AInput.MouseButton.Left => MouseButton.Left, AInput.MouseButton.Right => MouseButton.Right, AInput.MouseButton.Middle => MouseButton.Middle, _ => MouseButton.None };
            if (ChangedButton == MouseButton.Left && Mouse.PressedAs == MouseButton.Right) ChangedButton = MouseButton.Right;
        }
        static MouseButton Of(AInput.PointerUpdateKind k) => k switch
        {
            AInput.PointerUpdateKind.LeftButtonPressed => MouseButton.Left, AInput.PointerUpdateKind.RightButtonPressed => MouseButton.Right,
            AInput.PointerUpdateKind.MiddleButtonPressed => MouseButton.Middle, AInput.PointerUpdateKind.XButton1Pressed => MouseButton.XButton1,
            AInput.PointerUpdateKind.XButton2Pressed => MouseButton.XButton2, _ => MouseButton.None,
        };
    }

    public class MouseWheelEventArgs(AInput.PointerWheelEventArgs e, Visual on) : MouseEventArgs(e, on)
    {
        /// <summary>One notch of a wheel = 120; a trackpad gives small steps. The rest is carried over so slow movements are not lost.</summary>
        public int Delta { get; } = Mouse.Wheel(e).y;
        /// <summary>Sideways movement (trackpad), to the right positive.</summary>
        public int DeltaX { get; } = Mouse.Wheel(e).x;
    }

    public static class Mouse
    {
        static double RestX, RestY;
        static WeakReference<object> _wheel; static (int x, int y) _wheelXY;
        /// <summary>Counted once for each movement, however many elements hear of it.</summary>
        internal static (int x, int y) Wheel(AInput.PointerWheelEventArgs e)
        {
            if (_wheel != null && _wheel.TryGetTarget(out var o) && ReferenceEquals(o, e)) return _wheelXY;
            _wheel = new(e);
            double dx = e.Delta.X, dy = e.Delta.Y;
            // macOS turns Shift + wheel into a sideways movement; the editor uses Shift itself
            if (OperatingSystem.IsMacOS() && dy == 0 && (e.KeyModifiers & AInput.KeyModifiers.Shift) != 0) (dx, dy) = (0, dx);
            return _wheelXY = (-Notches(dx, ref RestX), Notches(dy, ref RestY));
        }
        static int Notches(double d, ref double rest) { double v = d * 120 + rest; int i = (int)v; rest = v - i; return i; }

        internal static bool CtrlClickIsRight(AInput.KeyModifiers m) => OperatingSystem.IsMacOS() && (m & AInput.KeyModifiers.Control) != 0;
        internal static MouseButton PressedAs;

        static AInput.IPointer _pointer;
        static WeakReference<TopLevel> _top;
        static Point _pos;
        static bool _left;
        /// <summary>The last press: a drag out of the library needs it (Avalonia starts drags from a press).</summary>
        internal static AInput.PointerPressedEventArgs LastPress;
        internal static object LastOver;
        static UIElement _captured;
        public static UIElement Captured => _captured;

        internal static void Note(AInput.PointerEventArgs e)
        {
            _pointer = e.Pointer;
            var top = TopLevel.GetTopLevel(e.Source as Visual);
            if (top != null) { _top = new(top); _pos = e.GetPosition(top); }
            if (e is AInput.PointerPressedEventArgs p) LastPress = p;
            LastOver = e.Source;
            Keyboard.Note(e.KeyModifiers);
        }

        /// <summary>Watches every pointer event of the app (before the elements get it).</summary>
        public static void Install()
        {
            void See(object s, AInput.PointerEventArgs e) { System.Windows.Media.CompositionTarget.Input(); Note(e); _left = e.GetCurrentPoint(null).Properties.IsLeftButtonPressed; }
            AInput.InputElement.PointerPressedEvent.AddClassHandler<TopLevel>((s, e) => See(s, e), RoutingStrategies.Tunnel, true);
            AInput.InputElement.PointerMovedEvent.AddClassHandler<TopLevel>((s, e) => See(s, e), RoutingStrategies.Tunnel, true);
            AInput.InputElement.PointerReleasedEvent.AddClassHandler<TopLevel>((s, e) => See(s, e), RoutingStrategies.Tunnel, true);
            // after the release has reached everyone the explicit capture ends as well
            AInput.InputElement.PointerCaptureLostEvent.AddClassHandler<AInput.InputElement>((s, e) =>
            {
                if (_captured == null || !ReferenceEquals(s, _captured) || !ReferenceEquals(e.Source, _captured)) return;
                Drop();
            }, RoutingStrategies.Direct | RoutingStrategies.Bubble, true);
            AInput.InputElement.KeyDownEvent.AddClassHandler<TopLevel>((s, e) => { System.Windows.Media.CompositionTarget.Input(); Keyboard.Note(e.KeyModifiers); }, RoutingStrategies.Tunnel, true);
            AInput.InputElement.KeyUpEvent.AddClassHandler<TopLevel>((s, e) => Keyboard.Note(e.KeyModifiers & ~Keyboard.Released(e.Key)), RoutingStrategies.Tunnel, true);
        }

        static void Drop()
        {
            var old = _captured; _captured = null;
            if (old != null) Ext.LostCapture(old, new MouseEventArgs(null, old));
        }

        public static bool Capture(UIElement el)
        {
            if (el == _captured) return true;
            Drop();
            if (el == null) { _pointer?.Capture(null); return true; }
            if (_pointer == null) return false;
            _pointer.Capture(el);
            _captured = el;
            return true;
        }

        public static MouseButtonState LeftButton => _left ? MouseButtonState.Pressed : MouseButtonState.Released;
        internal static void ForceReleased() => _left = false;

        public static Point GetPosition(Visual relativeTo)
        {
            if (_top == null || !_top.TryGetTarget(out var top)) return new Point(-1, -1);
            if (relativeTo == null || relativeTo == top) return _pos;
            return TopLevel.GetTopLevel(relativeTo) == top ? Avalonia.VisualExtensions.TranslatePoint(top, _pos, relativeTo) ?? new Point(-1, -1)
                : relativeTo.PointToClient(top.PointToScreen(_pos));
        }
    }

    public static class Keyboard
    {
        static AInput.KeyModifiers _mods;
        internal static void Note(AInput.KeyModifiers m) => _mods = m;
        internal static AInput.KeyModifiers Released(Key k) => k switch
        {
            Key.LeftCtrl or Key.RightCtrl => AInput.KeyModifiers.Control, Key.LeftShift or Key.RightShift => AInput.KeyModifiers.Shift,
            Key.LeftAlt or Key.RightAlt => AInput.KeyModifiers.Alt, Key.LWin or Key.RWin => AInput.KeyModifiers.Meta, _ => 0,
        };

        /// <summary>The shared code says "Control" for its main shortcut key: on a Mac that is ⌘. The Mac's own Control key is reported as Windows.</summary>
        public static ModifierKeys ToWpf(AInput.KeyModifiers m)
        {
            bool mac = OperatingSystem.IsMacOS();
            var r = ModifierKeys.None;
            if ((m & AInput.KeyModifiers.Alt) != 0) r |= ModifierKeys.Alt;
            if ((m & AInput.KeyModifiers.Shift) != 0) r |= ModifierKeys.Shift;
            if ((m & AInput.KeyModifiers.Control) != 0) r |= mac ? ModifierKeys.Windows : ModifierKeys.Control;
            if ((m & AInput.KeyModifiers.Meta) != 0) r |= mac ? ModifierKeys.Control : ModifierKeys.Windows;
            return r;
        }
        public static ModifierKeys Modifiers => ToWpf(_mods);
        static AInput.IFocusManager Focus_ => Window.Main?.FocusManager;
        public static object FocusedElement => Focus_?.GetFocusedElement();
        /// <summary>An invisible element that takes the keyboard (set by the window). With "no focus" Avalonia would return it to the last box.</summary>
        internal static Control Nothing;
        public static void ClearFocus() { if (Nothing?.Focus() != true) Focus_?.Focus(null, AInput.NavigationMethod.Unspecified, AInput.KeyModifiers.None); }
    }

    /// <summary>What is dragged: either one of the app's own items or files from Finder.</summary>
    public interface IDataObject { bool GetDataPresent(string format); object GetData(string format); }

    public sealed class DragEventArgs(AInput.DragEventArgs e, Visual on) : EventArgs
    {
        readonly TopLevel _top = DragDrop.Note(e, on);
        public IDataObject Data { get; } = (IDataObject)DragDrop.Own ?? new FinderData(e.DataTransfer);
        public Point GetPosition(Visual v) => e.GetPosition(v);
        /// <summary>The innermost element under the mouse (Avalonia only names the one that takes the drop).</summary>
        public object OriginalSource => (_top == null ? null : AInput.InputExtensions.InputHitTest(_top, e.GetPosition(_top))) ?? e.Source;
        public object Source => on;
        public bool Handled { get => e.Handled; set => e.Handled = value; }
        public DragDropEffects Effects { get => e.DragEffects; set => e.DragEffects = value; }
        public DragDropKeyStates KeyStates
        {
            get
            {
                var m = Keyboard.ToWpf(e.KeyModifiers); var r = DragDropKeyStates.None;
                if ((m & ModifierKeys.Alt) != 0) r |= DragDropKeyStates.AltKey;
                if ((m & ModifierKeys.Control) != 0) r |= DragDropKeyStates.ControlKey;
                if ((m & ModifierKeys.Shift) != 0) r |= DragDropKeyStates.ShiftKey;
                return r;
            }
        }

        sealed class FinderData(AInput.IDataTransfer d) : IDataObject
        {
            public bool GetDataPresent(string f) => f == DataFormats.FileDrop && d.Formats.Contains(AInput.DataFormat.File);
            public object GetData(string f)
            {
                if (f != DataFormats.FileDrop) return null;
                var l = new List<string>();
                foreach (var it in d.Items)
                    if (AInput.DataTransferItemExtensions.TryGetFile(it) is { } file && Avalonia.Platform.Storage.StorageProviderExtensions.TryGetLocalPath(file) is { } p) l.Add(p);
                return l.ToArray();
            }
        }
    }

    public static class DataFormats { public const string FileDrop = "FileDrop"; }

    public sealed class DataObject : IDataObject
    {
        readonly Dictionary<string, object> _d = new();
        public DataObject() { }
        public DataObject(string format, object data) => _d[format] = data;
        public void SetData(string format, object data) => _d[format] = data;
        public bool GetDataPresent(string f) => _d.ContainsKey(f);
        public object GetData(string f) => _d.GetValueOrDefault(f);
    }

    public static class DragDrop
    {
        /// <summary>The item being dragged inside the app (Avalonia's own data formats are not needed for it).</summary>
        internal static DataObject Own { get; private set; }

        static WeakReference<TopLevel> _over; static Point _at;
        internal static TopLevel Note(AInput.DragEventArgs e, Visual on)
        {
            var top = TopLevel.GetTopLevel(on);
            if (top != null) { _over = new(top); _at = e.GetPosition(top); }
            return top;
        }
        /// <summary>Where the mouse was last seen during a drag.</summary>
        public static Point GetPosition(Visual v) => _over != null && _over.TryGetTarget(out var top) ? Avalonia.VisualExtensions.TranslatePoint(top, _at, v) ?? new Point(-1, -1) : new Point(-1, -1);

        /// <summary>Drags until the mouse button is released, like in WPF: the call returns when it is over.</summary>
        public static DragDropEffects DoDragDrop(UIElement source, DataObject data, DragDropEffects allowed)
        {
            var press = Mouse.LastPress;
            if (press == null || Own != null) return DragDropEffects.None;
            var t = new AInput.DataTransfer();
            var item = new AInput.DataTransferItem();
            item.Set(AInput.DataFormat.CreateStringApplicationFormat("creaps-cutline-item"), "1");
            t.Add(item);
            Own = data;
            try { return Waiting.For(AInput.DragDrop.DoDragDropAsync(press, t, allowed)); }
            finally { Own = null; Mouse.ForceReleased(); Mouse.Capture(null); }
        }
    }

    public static class Cursors
    {
        static readonly Dictionary<AInput.StandardCursorType, Cursor> C = new();
        static Cursor Get(AInput.StandardCursorType t) => C.TryGetValue(t, out var c) ? c : C[t] = new Cursor(t);
        public static Cursor Arrow => Get(AInput.StandardCursorType.Arrow);
        public static Cursor Hand => Get(AInput.StandardCursorType.Hand);
        public static Cursor Cross => Get(AInput.StandardCursorType.Cross);
        public static Cursor Help => Get(AInput.StandardCursorType.Help);
        public static Cursor No => Get(AInput.StandardCursorType.No);
        public static Cursor SizeAll => Get(AInput.StandardCursorType.SizeAll);
        public static Cursor SizeWE => Get(AInput.StandardCursorType.SizeWestEast);
        public static Cursor SizeNS => Get(AInput.StandardCursorType.SizeNorthSouth);
        public static Cursor SizeNWSE => Get(AInput.StandardCursorType.TopLeftCorner);
        public static Cursor SizeNESW => Get(AInput.StandardCursorType.TopRightCorner);
        public static Cursor ScrollAll => Get(AInput.StandardCursorType.SizeAll);
        public static Cursor ScrollWE => Get(AInput.StandardCursorType.SizeWestEast);
        public static Cursor IBeam => Get(AInput.StandardCursorType.Ibeam);
        public static Cursor Wait => Get(AInput.StandardCursorType.Wait);
    }
}

namespace System.Windows.Compat
{
    /// <summary>Waits for an async system dialog or drag while the app keeps running (the shared code calls these synchronously).</summary>
    public static class Waiting
    {
        public static T For<T>(Task<T> t)
        {
            if (!t.IsCompleted)
            {
                var frame = new Avalonia.Threading.DispatcherFrame();
                t.ContinueWith(_ => Dispatcher.UIThread.Post(() => frame.Continue = false), TaskScheduler.Default);
                Dispatcher.UIThread.PushFrame(frame);
            }
            return t.GetAwaiter().GetResult();
        }
    }
}

namespace Microsoft.Win32
{
    using Avalonia.Platform.Storage;

    public abstract class FileDialog
    {
        /// <summary>WPF form: "Videos|*.mp4;*.mov|All files|*.*"</summary>
        public string Filter = "", Title, FileName = "", InitialDirectory, DefaultExt;
        public int FilterIndex = 1;
        public string[] FileNames = [];
        public bool AddExtension = true, OverwritePrompt = true, CheckFileExists = true;
        /// <summary>Tests answer the dialog instead of the user.</summary>
        public static Func<FileDialog, string[]> Answer;

        protected List<FilePickerFileType> Types()
        {
            var l = new List<FilePickerFileType>();
            var p = (Filter ?? "").Split('|');
            for (int i = 0; i + 1 < p.Length; i += 2)
            {
                var pat = p[i + 1].Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(x => x == "*.*" ? "*" : x).ToArray();
                l.Add(pat.Contains("*") ? new FilePickerFileType(p[i]) { Patterns = ["*"], AppleUniformTypeIdentifiers = ["public.data"] } : new FilePickerFileType(p[i]) { Patterns = pat });
            }
            return l;
        }
        protected IStorageProvider Sp => Window.Main.StorageProvider;
        protected IStorageFolder Start()
        {
            try { return !string.IsNullOrEmpty(InitialDirectory) && System.IO.Directory.Exists(InitialDirectory) ? Waiting.For(Sp.TryGetFolderFromPathAsync(new Uri(InitialDirectory))) : null; } catch { return null; }
        }
        protected abstract string[] Run();
        public bool? ShowDialog(Window owner = null)
        {
            var r = Answer != null ? Answer(this) : Run();
            if (r == null || r.Length == 0) return false;
            FileNames = r; FileName = r[0];
            return true;
        }
    }

    public sealed class OpenFileDialog : FileDialog
    {
        public bool Multiselect;
        protected override string[] Run() =>
            Waiting.For(Sp.OpenFilePickerAsync(new FilePickerOpenOptions { Title = Title, AllowMultiple = Multiselect, FileTypeFilter = Types(), SuggestedStartLocation = Start() }))
                .Select(f => f.TryGetLocalPath()).Where(x => x != null).ToArray();
    }

    public sealed class SaveFileDialog : FileDialog
    {
        protected override string[] Run()
        {
            var types = Types();
            var ext = DefaultExt?.TrimStart('.');
            if (string.IsNullOrEmpty(ext)) ext = types.ElementAtOrDefault(Math.Max(0, FilterIndex - 1))?.Patterns?.FirstOrDefault()?.TrimStart('*', '.');
            string name = System.IO.Path.GetFileName(FileName ?? "");
            if (string.IsNullOrEmpty(InitialDirectory) && !string.IsNullOrEmpty(FileName)) InitialDirectory = System.IO.Path.GetDirectoryName(FileName);
            var f = Waiting.For(Sp.SaveFilePickerAsync(new FilePickerSaveOptions { Title = Title, SuggestedFileName = name, DefaultExtension = ext, FileTypeChoices = types, SuggestedStartLocation = Start(), ShowOverwritePrompt = OverwritePrompt }));
            var p = f?.TryGetLocalPath();
            if (p == null) return null;
            if (AddExtension && !string.IsNullOrEmpty(ext) && System.IO.Path.GetExtension(p).Length == 0) p += "." + ext;
            return [p];
        }
    }

    public sealed class OpenFolderDialog : FileDialog
    {
        public string FolderName { get => FileName; set => FileName = value; }
        protected override string[] Run() =>
            Waiting.For(Sp.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = Title, SuggestedStartLocation = Start() })).Select(f => f.TryGetLocalPath()).Where(x => x != null).ToArray();
    }
}
